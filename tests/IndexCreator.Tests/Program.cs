using VehicleVision.PleasanterTools.IndexCreator;

try
{
var passed = 0;
void Check(bool condition, string name)
{
    if (!condition)
    {
        Console.Error.WriteLine("FAIL: " + name);
        throw new Exception("FAIL: " + name);
    }

    passed++;
}
void Reject(Action action, string name)
{
    try { action(); } catch (UserError) { passed++; return; }
    Console.Error.WriteLine("FAIL: " + name);
    throw new Exception("FAIL: " + name);
}
Site SiteWith(string settings, long count = 20000, string table = "Results") => new(1, table, Json.Parse(settings), count);
string Normalized(params string[] input) => string.Join(' ', CommonSyntax.Normalize(input));
Check(Normalized("plan", "--dbms:SQLServer", "-sites=s.json") == "plan /sites s.json /dbms SQLServer", "Common option syntax is rewritten to the existing syntax");
Check(Normalized("_rds", "--yes", "-P", "/opt/pleasanter") == "_rds /y /p /opt/pleasanter", "Apply actions keep their names and short options");
Check(Normalized("PLAN", "-C") == "plan /c", "Common syntax ignores case");
Check(Normalized("plan", "/y") == "plan /y", "Existing syntax is passed through");
Check(Normalized("plan", "--opt-c") == "plan --opt-c" && Normalized("x-apply-rds", "-y") == "x-apply-rds -y", "Internal placeholder names are not accepted");
Check(Normalized("plan", "--bogus") == "plan --bogus", "Unknown options keep the existing error");
Check(Normalized("plan", "-?") == "help" && Normalized("--help") == "help" && Normalized("--version") == "--version", "Common help and version forms");
using (var completionOut = new StringWriter())
using (var completionError = new StringWriter())
{
    var code = await CommonSyntax.RunCompletionAsync(["completion", "bash"], completionOut, completionError);
    Check(code == 0 && completionOut.ToString().Contains("include-site-delta", StringComparison.Ordinal)
        && !completionOut.ToString().Contains("opt-c", StringComparison.Ordinal), "Completion script lists options without placeholders");
}
var review = Options.Parse(["query-store", "/p", "/opt/pleasanter", "/output", "/tmp/review.sql", "/c"]);
Check(review.Action == "query-store" && review.Path == "/opt/pleasanter" && review.Output == "/tmp/review.sql" && !review.QueryStoreCpu, "Query Store remains a live read-only action");
Check(Options.Parse(["query-store", "/cpu", "/c"]).QueryStoreCpu, "CPU ranking is explicit and permits the read-only alias");
Reject(() => Options.Parse(["_rds", "/cpu"]), "CPU ranking cannot run in apply mode");
Reject(() => Options.Parse(["query-store", "/cpu", "/y"]), "CPU ranking rejects write flags");
var cpuCandidate = new QueryStoreCpuCandidate(31, 0x0102030405060708, 17, 9, 3000, 15.25, false, true);
Check(cpuCandidate.Describe().Contains("executions 9  total pages 3000  total CPU ms 15.25  row goal False  optimization timeout True", StringComparison.Ordinal),
    "CPU diagnostics show combined runtime and representative plan characteristics");
foreach (var unsupported in new[] { "/sites", "/prune", "/y", "/f" })
{
    var optionArgs = unsupported == "/sites" ? new[] { "query-store", unsupported, "sites.json" } : new[] { "query-store", unsupported };
    Reject(() => Options.Parse(optionArgs), "Query Store rejects incompatible index options");
}
var reviewSql = new QueryStoreCandidate(31, 0x0102030405060708, 17, 5, 3100, 15).ReviewSql();
Check(reviewSql.StartsWith("-- Query ", StringComparison.Ordinal) && reviewSql.EndsWith("*/", StringComparison.Ordinal)
    && System.Text.RegularExpressions.Regex.Replace(reviewSql, @"/\*.*?\*/", "", System.Text.RegularExpressions.RegexOptions.Singleline)
        .Split('\n').All(line => string.IsNullOrWhiteSpace(line) || line.StartsWith("--", StringComparison.Ordinal))
    && reviewSql.Contains("q.query_id = 31 AND q.query_hash = 0x0102030405060708 AND p.plan_id = 17", StringComparison.Ordinal)
    && reviewSql.Contains("is_forced_plan = 1", StringComparison.Ordinal)
    && reviewSql.Contains("sp_query_store_clear_hints", StringComparison.Ordinal), "Query Store exports guarded commented SQL only");
ScriptExtensionTests.Run(Check, Reject);
CalendarTests.Run(Check);
DashboardCalendarTests.Run(Check, Reject);
Check(Options.Parse(["plan", "/include-period-calendars"]).IncludePeriodCalendars, "Interval planning is explicit");
Reject(() => Options.Parse(["_rds", "/include-period-calendars"]), "Interval review cannot auto-apply");
Reject(() => Options.Parse(["plan", "/include-period-calendars", "/prune"]), "Interval review cannot prune");
var deltaSpec = SiteDeltaPlanner.Candidate;
Check(IndexSpec.IsManaged("Sites", deltaSpec.Name), "Shared delta index has a dedicated managed namespace");
Check(!IndexSpec.IsManaged("Sites", "IX_vvplic_Sites_1_TenantId_0123456789abcdef"), "Sites indexes are not record-site managed indexes");
Check(Options.Parse(["plan", "/include-site-delta"]).IncludeSiteDelta, "Delta planning requires explicit flag");
Check(!Options.Parse(["plan"]).IncludeSiteDelta, "Delta is opt-in");
Reject(() => Options.Parse(["views", "/include-site-delta"]), "Delta is not a view option");
Reject(() => Options.Parse(["plan", "/sites", "synthetic.json", "/include-site-delta"]), "Delta requires live schema validation");
var existingDelta = new ExistingIndex("Sites", deltaSpec.Name, deltaSpec.Keys);
Check(Reconciler.Plan([], SiteDeltaPlanner.Scope([existingDelta], false), true).Count == 0, "Default prune never drops shared Sites index");
Check(Reconciler.Plan([deltaSpec], [new("Sites", "custom_delta", deltaSpec.Keys)], true).Single().Kind == ChangeKind.Keep, "Custom delta covering index is reused");
Reject(() => Reconciler.Plan([deltaSpec], [existingDelta with { Keys = [new("UpdatedTime"), new("TenantId")] }], false), "Delta name conflicts fail closed");
var permissionSpec = SitePermissionPlanner.Candidate;
var existingPermission = new ExistingIndex("Sites", permissionSpec.Name, permissionSpec.Keys);
Check(Options.Parse(["plan", "/site-permissions"]).SitePermissionOnly &&
    Options.Parse(["_rds", "/site-permissions", "/y"]).Action == "apply" &&
    Options.Parse(["_rds", "/site-permissions", "/c"]).Action == "plan" &&
    !Options.Parse(["plan"]).SitePermissionOnly, "Site permissions is an explicit live mode");
foreach (var incompatible in new[] { new[] { "/prune" }, new[] { "/f" }, new[] { "/binary-size" },
    new[] { "/include-site-delta" }, new[] { "/sites", "fixture.json" } })
{
    Reject(() => Options.Parse(["plan", "/site-permissions", .. incompatible]), "Site permissions rejects other index options");
}
Reject(() => Options.Parse(["views", "/site-permissions"]), "Site permissions is not a view option");
Check(IndexSpec.IsManaged("Sites", permissionSpec.Name) &&
    permissionSpec.Name.StartsWith("IX_vvplic_Sites_0_InheritPermission_", StringComparison.Ordinal) &&
    !IndexSpec.IsManaged("Sites", "IX_vvplic_Sites_0_InheritPermission_0000000000000000"),
    "Site permissions owns exactly one name outside the legacy delta namespace");
Check(Reconciler.Plan([deltaSpec], SiteDeltaPlanner.Scope([existingDelta, existingPermission], true), true)
    .Single().Kind == ChangeKind.Keep &&
    Reconciler.Plan([], SiteDeltaPlanner.Scope([existingDelta, existingPermission], false), true).Count == 0,
    "Both ordinary and delta prune leave the inheritance index out of scope");
Check(Reconciler.Plan([permissionSpec], [existingPermission with { Name = "custom_permission" }], false)
    .Single().Kind == ChangeKind.Keep, "A compatible external index is kept");
Reject(() => Reconciler.Plan([permissionSpec], [existingPermission with { IncludedColumns = ["Title"] }], false),
    "Same-name inheritance index with extra included columns stops planning");
Reject(() => Reconciler.Plan([permissionSpec], [existingPermission with { Keys = deltaSpec.Keys }], false),
    "Same-name inheritance index with different keys stops planning");
var binarySize = new IndexSpec("Binaries", [new("TenantId"), new("Size")], 0);
Check(Options.Parse(["_rds", "/binary-size", "/c"]).BinarySizeOnly &&
    !Options.Parse(["plan"]).BinarySizeOnly, "Binary size is a dedicated opt-in index mode");
foreach (var options in new[] { new[] { "/prune" }, new[] { "/include-site-delta" }, new[] { "/sites", "fixture.json" } })
{
    Reject(() => Options.Parse(["plan", "/binary-size", .. options]), "Binary size rejects site or prune options");
}
Reject(() => Options.Parse(["views", "/binary-size"]), "Binary size is not a view option");
Check(IndexSpec.IsManaged("Binaries", binarySize.Name) &&
    !IndexSpec.IsManaged("Binaries", "IX_vvplic_Binaries_0_TenantId_0000000000000000"), "Only the exact binary index name is owned");
var coveringBinary = new ExistingIndex("Binaries", "custom_binary_size", [new("TenantId", Desc: true)]) { IncludedColumns = ["Size"] };
Check(Reconciler.Plan([binarySize], [coveringBinary], false, true).Single().Kind == ChangeKind.Keep,
    "A valid covering custom index is kept even with force");
Check(Reconciler.Plan([binarySize], [coveringBinary with { Plain = false }, new("Binaries", "tenant_only", [new("TenantId")])], false).Single().Kind == ChangeKind.Create,
    "A filtered or uncovered binary index is not reused");
Reject(() => Reconciler.Plan([binarySize], [coveringBinary with { Name = binarySize.Name }], false), "Binary name conflicts fail closed");
Analysis Plan(Dbms db, string settings) => new Planner(db).Analyze([SiteWith(settings)]);
IReadOnlyList<Diagnostic> ScriptNotes(string body, bool disabled = false) => ServerScriptDiagnostics.Analyze([SiteWith(System.Text.Json.JsonSerializer.Serialize(new { ServerScripts = new[] { new { Body = body, Disabled = disabled } } }))]);
Check(ScriptNotes("// items.Get(1)\nconst text='view.Filters.ClassA=1';").Count == 0, "Script comments and strings are not calls");
Check(ScriptNotes("view.Filters.ClassA = secret;").Single().Message.Contains("ClassA"), "Dynamic filter values retain column evidence");
Check(ScriptNotes("view['Sorters']['NumA']='desc';").Single().Message.Contains("Sorters"), "Literal bracket sorter syntax");
Check(ScriptNotes("view.Filters[column] = secret;").Single().Message.Contains("dynamic/unsupported"), "Computed column remains unresolved");
Check(ScriptNotes("const data={View:{ColumnFilterHash:{CheckB:'PRIVATE_VALUE'},ColumnSorterHash:{ClassA:'asc'}}}; items.Get(10,JSON.stringify(data));").Count == 4, "Query declarations, calls and resolved target diagnosed separately");
IReadOnlyList<ScriptQuery> ResolveScript(string body) => ScriptQueryResolver.Resolve(new Acornima.Parser().ParseScript(body));
var literalQuery = "let data={View:{ColumnFilterHash:{CheckB:'true'},ColumnSorterHash:{ClassA:'asc'}}}; let records=items.Get(10,JSON.stringify(data));";
var scriptSource = SiteWith(System.Text.Json.JsonSerializer.Serialize(new { ServerScripts = new[] { new { Body = literalQuery } } }), 1) with { SiteId = 99 };
var scriptTarget = SiteWith("{}") with { SiteId = 10 };
var standaloneQuery = literalQuery.Replace("let records=", "");
var literalJson = """{"View":{"ColumnFilterHash":{"CheckB":"true"},"ColumnSorterHash":{"ClassA":"asc"}}}""";
string JsonStringQuery(string json) => "items.Get(10," + System.Text.Json.JsonSerializer.Serialize(json) + ");";
var jsonStringQuery = JsonStringQuery(literalJson);
var jsonStringSource = scriptSource with { SiteSettings = Json.Parse(System.Text.Json.JsonSerializer.Serialize(new { ServerScripts = new[] { new { Body = jsonStringQuery } } })) };
var standaloneSource = scriptSource with { SiteSettings = Json.Parse(System.Text.Json.JsonSerializer.Serialize(new { ServerScripts = new[] { new { Body = standaloneQuery } } })) };
var disabledSource = scriptSource with { SiteSettings = Json.Parse(System.Text.Json.JsonSerializer.Serialize(new { ServerScriptsAllDisabled = true, ServerScripts = new[] { new { Body = literalQuery }, new { Body = "invalid {" } } })) };
Check(ServerScriptDiagnostics.Analyze([disabledSource]).Count == 0, "Site-wide disabled scripts are not parsed or diagnosed");
foreach (var scriptDb in new[] { Dbms.SQLServer, Dbms.PostgreSQL, Dbms.MySQL })
{
    var scriptPlan = ScriptQueryPlanner.Analyze([scriptSource, scriptTarget], scriptDb);
    Check(scriptPlan.Indexes.Single().SiteId == 10 && scriptPlan.Indexes.Single().Keys.Select(k => k.Column).SequenceEqual(new[] { "SiteId", "CheckB" }), "Script candidates use target, not source; wrapped sort excluded");
    Check(ScriptQueryPlanner.Analyze([standaloneSource, scriptTarget], scriptDb).Indexes.Single().Signature == scriptPlan.Indexes.Single().Signature, "Standalone query has the same candidate on " + scriptDb);
    Check(ScriptQueryPlanner.Analyze([jsonStringSource, scriptTarget], scriptDb).Indexes.Single().Signature == scriptPlan.Indexes.Single().Signature, "Literal JSON has the same candidate on " + scriptDb);
    Check(ScriptQueryPlanner.Analyze([jsonStringSource, scriptTarget with { ReferenceType = "Issues" }], scriptDb).Indexes.Single().Table == "Issues", "Literal JSON also targets Issues on " + scriptDb);
    Check(ScriptQueryPlanner.Analyze([jsonStringSource, scriptTarget with { RecordCount = 1 }], scriptDb).Indexes.Count == 0, "Literal JSON respects target threshold on " + scriptDb);
    Check(ScriptQueryPlanner.Analyze([disabledSource, scriptTarget], scriptDb).Indexes.Count == 0, "Site-wide disabled scripts produce no candidates on " + scriptDb);
    Check(ScriptQueryPlanner.Analyze([standaloneSource, scriptTarget with { RecordCount = 1 }], scriptDb).Indexes.Count == 0, "Standalone query respects threshold on " + scriptDb);
}
Check(ResolveScript(standaloneQuery).Count == 1, "Standalone Get resolved");
Check(ResolveScript(jsonStringQuery).Single().View.Get("ColumnFilterHash").Get("CheckB").Text() == "true", "Literal JSON survives parser document disposal");
Check(ResolveScript("let records=" + jsonStringQuery).Count == 1, "Literal JSON in variable initializer resolved");
Check(ResolveScript("const request=" + System.Text.Json.JsonSerializer.Serialize(literalJson) + "; items.Get(10,request);").Count == 1, "Literal JSON string variable resolved");
Check(ResolveScript("try {" + jsonStringQuery + "} catch(e){}").Count == 1, "Literal JSON in whole-script try resolved");
foreach (var invalidJson in new[] { "invalid PRIVATE_VALUE", "[]", "null", "{}", "{\"View\":null}", "{\"View\":[]}", "{\"View\":{},\"View\":{}}", "{\"View\":{},\"view\":{}}", "{\"View\":{\"ColumnFilterHash\":{\"Status\":\"100\",\"Status\":\"200\"}}}", "{\"View\":{\"ColumnFilterHash\":{\"Status\":\"100\",\"status\":\"200\"}}}", "{\"View\":{},}", "{/*comment*/\"View\":{}}" })
{
    Check(ResolveScript(JsonStringQuery(invalidJson)).Count == 0, "Invalid or ambiguous JSON does not resolve");
}
Check(ResolveScript("unknown();" + jsonStringQuery).Count == 0, "Literal JSON does not bypass prior effects");
Check(ResolveScript("const request=" + System.Text.Json.JsonSerializer.Serialize(literalJson) + "; request=other; items.Get(10,request);").Count == 0, "Reassigned JSON string does not resolve");
Check(ResolveScript("items.Get(10,context.Request); ").Count == 0, "Runtime JSON string does not resolve");
Check(ScriptNotes(JsonStringQuery("invalid PRIVATE_VALUE")).All(d => !d.Message.Contains("PRIVATE_VALUE")), "Malformed JSON does not leak parser input");
Check(ScriptNotes(JsonStringQuery("{\"View\":{\"ColumnFilterHash\":{\"ClassA\":\"PRIVATE_VALUE\"}}}")).All(d => !d.Message.Contains("PRIVATE_VALUE")), "Resolved JSON does not leak filter values");
Check(ResolveScript("try {" + standaloneQuery + "} catch(e){}").Count == 1, "Standalone Get in whole-script try resolved");
Check(ResolveScript("items.Get(10,JSON.stringify({View:{ColumnFilterHash:{Status:'100'}}}));").Count == 1, "Standalone inline View resolved");
foreach (var standalonePrefix in new[] { "unknown();", "if(context.Id){}", "const items=other;", "const JSON=other;" })
{
    Check(ResolveScript(standalonePrefix + standaloneQuery).Count == 0, "Standalone query does not bypass effects or shadowing");
}
Check(ResolveScript(standaloneQuery.Replace("items.Get", "other.Get")).Count == 0, "Other standalone API is not a query");
Check(ResolveScript(standaloneQuery.Replace("items.Get", "unknown(); items.Get")).Count == 0, "Unknown call after declarations stops resolution");
Check(ResolveScript(standaloneQuery + "items.Get(20,JSON.stringify(data));").Count == 1, "Standalone query stops before subsequent calls");
Check(ResolveScript(standaloneQuery.Replace("Get(10,", "Get(context.Id,")).Count == 0, "Standalone dynamic target remains unresolved");
Check(ScriptQueryPlanner.Analyze([scriptSource], Dbms.SQLServer).Indexes.Count == 0, "Missing target never invents an index");
Check(ScriptQueryPlanner.Analyze([scriptSource, scriptTarget with { RecordCount = 1 }], Dbms.SQLServer).Indexes.Count == 0, "Target threshold respected");
Check(ScriptQueryPlanner.Analyze([scriptSource, scriptTarget with { RecordCount = 1 }], Dbms.SQLServer, 0).Indexes.Count == 1, "Explicit lower threshold enables target candidate");
Check(ScriptQueryPlanner.Analyze([scriptSource, scriptSource with { SiteId = 98 }, scriptTarget], Dbms.SQLServer).Indexes.Count == 1, "Duplicate script queries compacted");
Check(!Options.Parse(["plan"]).IncludeScriptQueries && Options.Parse(["plan", "/include-script-queries"]).IncludeScriptQueries, "Script planning is opt-in");
Reject(() => Options.Parse(["_rds", "/include-script-queries"]), "Script candidates cannot be automatically applied");
Reject(() => Options.Parse(["plan", "/include-script-queries", "/prune"]), "Partial script analysis cannot drive pruning");
Check(ResolveScript(literalQuery).Single().TargetSiteId == 10, "Literal query resolves target site");
Check(ResolveScript("try {" + literalQuery + "} catch(e){}").Count == 1, "Whole-script try wrapper supported");
Check(ResolveScript("unknown(); try {" + literalQuery + "} catch(e){}").Count == 0, "Prior side effects before try rejected");
Check(ResolveScript(literalQuery).Single().View.Get("ColumnFilterHash").Get("CheckB").Text() == "true", "Literal view retained structurally");
Check(ResolveScript("const target=10;" + literalQuery.Replace("Get(10,", "Get(target,")).Count == 1, "Scalar target variable resolved");
foreach (var scriptPrefix in new[] { "unknown();", "if(context.Id){}", "const items=other;", "const JSON=other;", "const {items}=other;" })
{
    Check(ResolveScript(scriptPrefix + literalQuery).Count == 0, "Unknown effects or bindings do not resolve query");
}
Check(ResolveScript(literalQuery.Replace("let records=", "data.View.ColumnFilterHash.CheckB='false'; let records=")).Count == 0, "Mutation invalidates literal query");
Check(ResolveScript(literalQuery + "class items {}").Count == 0, "Later lexical API shadow rejected");
Check(ResolveScript(literalQuery.Replace("'true'", "context.UserId")).Count == 0, "Runtime values not resolved");
Check(ResolveScript(literalQuery.Replace("CheckB:'true'", "...other")).Count == 0, "Object spread not resolved");
Check(ResolveScript(literalQuery.Replace("CheckB:'true'", "get CheckB(){return 'true'}")).Count == 0, "Getter never evaluated");
Check(ResolveScript(literalQuery.Replace("Get(10,", "Get(10.5,")).Count == 0, "Fractional target rejected");
Check(ScriptNotes("const data={ColumnFilterHash:{'PRIVATE_KEY':'PRIVATE_VALUE'}};").All(d => !d.Message.Contains("PRIVATE")), "Arbitrary keys and values are not logged");
Check(ScriptNotes("invalid {", true).Count == 0, "Disabled script skipped");
Reject(() => ScriptNotes("invalid {"), "Malformed script stops analysis");
Check(ScriptNotes("if (context.Id) return; items.Get(model.ClassA);").Count == 1, "Top-level return supported without execution");
Check(ScriptNotes("function f(items){items.Get(1);}").Single().Message.Contains("Possible"), "Shadowed API is not asserted as definite use");

Check(Plan(Dbms.SQLServer, "{}").Indexes.Count == 1, "SQL Server default sort");
Check(Plan(Dbms.MySQL, "{}").Indexes.Count == 1, "MySQL default sort");
Check(Plan(Dbms.PostgreSQL, "{}").Indexes.Count == 0, "PostgreSQL primary key covers default sort");
Check(new Planner(Dbms.SQLServer).Analyze([SiteWith("{}", 9999)]).Indexes.Count == 0, "Minimum record threshold");
var smallLookupSites = new[] { SiteWith("{}", 1) with { SiteId = 10 }, SiteWith("{}", 0) with { SiteId = 20 } };
var idLookupPlan = RecordIdLookupPlanner.Complete(new Planner(Dbms.SQLServer).Analyze(smallLookupSites), smallLookupSites);
Check(idLookupPlan.Indexes.Single().Keys.Select(k => k.Column).SequenceEqual(["ResultId"]), "Record lookup bypasses per-site record threshold");
Check(idLookupPlan.Indexes.Single().SiteId == 10, "Record lookup shared by table uses lowest source site");
Check(RecordIdLookupPlanner.Complete(idLookupPlan, smallLookupSites.Reverse().ToArray()).Indexes.Single().Name == idLookupPlan.Indexes.Single().Name, "Lookup completion is idempotent and source-order independent");
foreach (var table in new[] { "Results", "Issues", "Wikis" })
{
    var lookupSite = SiteWith("{}", 0, table);
    var lookup = RecordIdLookupPlanner.Complete(new([], []), [lookupSite]).Indexes.Single();
    Check(lookup.Keys.Single().Column == table[..^1] + "Id", "Record lookup identifier maps " + table);
    var standardLookup = new ExistingIndex(table, "standard_id", [new(table[..^1] + "Id")]);
    var keptLookup = Reconciler.Plan([lookup], [standardLookup], true);
    Check(keptLookup.Single().Kind == ChangeKind.Keep && keptLookup.Single().Name == "standard_id", "Standard lookup covers supplemental candidate " + table);
    var createdLookup = new ExistingIndex(table, lookup.Name, lookup.Keys);
    Check(Reconciler.Plan([lookup], [createdLookup], true).Single().Kind == ChangeKind.Keep, "Lookup survives subsequent apply with prune " + table);
    Check(Reconciler.Plan([lookup], [standardLookup with { Valid = false }], false).Single().Kind == ChangeKind.Create, "Disabled standard lookup does not hide missing coverage " + table);
    Check(Reconciler.Plan([lookup], [standardLookup with { Plain = false }], false).Single().Kind == ChangeKind.Create, "Filtered lookup does not cover all record IDs " + table);
    Check(!new SqlDialect(Dbms.SQLServer, "dbo").Create(lookup).Contains("UNIQUE", StringComparison.Ordinal), "Lookup DDL does not restore a uniqueness constraint " + table);
}
Check(RecordIdLookupPlanner.Complete(new([], []), []).Indexes.Count == 0, "Empty database adds no invented table lookup");
var siteLeading = new ExistingIndex("Results", "site_then_id", [new("SiteId"), new("ResultId")]);
Check(Reconciler.Plan(idLookupPlan.Indexes, [siteLeading], false).Single().Kind == ChangeKind.Create, "Site-first index cannot cover ID-only lookup");
Check(RecordIdLookupPlanner.Complete(new([], []), [SiteWith("{}") with { ReferenceType = "Sites" }]).Indexes.Count == 0, "Lookup completion does not manage Sites or Items");
var filtered = """
    {"Columns":[{"ColumnName":"ClassA","ChoicesText":"A\nB"},{"ColumnName":"NumA","Nullable":true}],
     "Views":[{"ColumnFilterHash":{"ClassA":"A"},"ColumnSorterHash":{"NumA":"desc"}}]}
    """;
var analysis = Plan(Dbms.SQLServer, filtered);
var spec = analysis.Indexes.Single(i => i.Keys.Any(k => k.Column == "ClassA"));
Check(spec.Keys.Select(k => k.Column).SequenceEqual(["SiteId", "ClassA", "NumA", "UpdatedTime", "ResultId"]), "Equality before sort and tie breakers");
Check(spec.Keys[2].Desc, "Sort descending");
Check(Plan(Dbms.MySQL, filtered).Indexes.Any(i => i.Keys.Any(k => k.Column == "ClassA" && k.Prefix == 100)), "MySQL TEXT prefix");
var partial = Plan(Dbms.PostgreSQL, """{"Columns":[{"ColumnName":"ClassA","SearchType":"PartialMatch","ChoicesText":"10,受付"}],"Views":[{"ColumnFilterHash":{"ClassA":"[\"10\"]"}}]}""");
Check(!partial.Indexes.Any(i => i.Keys.Any(k => k.Column == "ClassA")) && partial.Diagnostics.Any(d => d.Message.Contains("search type to exact match", StringComparison.Ordinal)), "Partial-match choice filter explains how to enable an index");
var range = Plan(Dbms.PostgreSQL, """{"Views":[{"ColumnFilterHash":{"DateA":"[\"2026-01-01,2026-12-31\"]"},"ColumnSorterHash":{"CreatedTime":"desc"}}]}""");
Check(range.Indexes.Single().Keys.Select(k => k.Column).SequenceEqual(["SiteId", "DateA"]), "Range stops sort coverage");
var ownSettings = """{"Views":[{"Own":true}]}""";
var ownIndexes = Plan(Dbms.PostgreSQL, ownSettings).Indexes;
Check(ownIndexes.Count == 2 && ownIndexes.Any(i => i.Keys.Select(k => k.Column).SequenceEqual(["SiteId", "Manager", "UpdatedTime", "ResultId"])) && ownIndexes.Any(i => i.Keys.Select(k => k.Column).SequenceEqual(["SiteId", "Owner", "UpdatedTime", "ResultId"])), "Own OR uses separate equality branches, not Manager/Owner composite");
Check(!Plan(Dbms.PostgreSQL, """{"UseNegativeFilters":true,"Views":[{"Own":true,"ColumnFilterNegatives":["ViewFilters_Own"]}]}""").Indexes.Any(), "Negative Own is excluded");
Check(Plan(Dbms.PostgreSQL, """{"Views":[{"Own":true,"ColumnFilterNegatives":["ViewFilters_Own"]}]}""").Indexes.Count == 2, "Inactive negative-filter setting does not negate Own");
Check(Plan(Dbms.PostgreSQL, """{"Views":[{"Own":true,"ColumnSorterHash":{"NumA":"desc"}}]}""").Indexes.All(i => i.Keys.Count == 2), "Own equality survives unsupported sort without claiming sort coverage");
Analysis IssuePlan(string settings) => new Planner(Dbms.PostgreSQL, 0).Analyze([SiteWith(settings) with { ReferenceType = "Issues" }]);
foreach (var delayDb in Enum.GetValues<Dbms>())
{
    var delaySite = SiteWith("{}") with { ReferenceType = "Issues" };
    Analysis DelayQuery(string view, Site? target = null) => new Planner(delayDb, 0).AnalyzeQuery(target ?? delaySite, Json.Parse(view));
    var delay = DelayQuery("""{"Delay":true}""");
    Check(delay.Indexes.Single().Keys.Select(k => k.Column).SequenceEqual(["SiteId", "Status"]), "Delay adds only Status range on " + delayDb);
    Check(delay.Diagnostics.Any(d => d.Message.Contains("time-dependent ProgressRate expression")), "Delay residual expression is explicit on " + delayDb);
    Check(DelayQuery("""{"Delay":true,"ColumnFilterHash":{"Manager":"1"},"ColumnSorterHash":{"CreatedTime":"desc"}}""").Indexes.Single().Keys.Select(k => k.Column).SequenceEqual(["SiteId", "Manager", "Status"]), "Delay retains equality prefix and does not claim sorting on " + delayDb);
    Check(DelayQuery("""{"Delay":true,"Own":true}""").Indexes.Count == 2, "Delay combines separate Own branches on " + delayDb);
    Check(DelayQuery("""{"Delay":true,"Incomplete":true}""").Indexes.Count == 1, "Delay and Incomplete deduplicate Status on " + delayDb);
    var negative = DelayQuery("""{"Delay":true,"ColumnFilterNegatives":["ViewFilters_Delay"]}""", delaySite with { SiteSettings = Json.Parse("""{"UseNegativeFilters":true}""") });
    Check(negative.Indexes.Count == 0 && negative.Diagnostics.Any(d => d.Message.Contains("negative Delay")), "Negative Delay is not treated as positive range on " + delayDb);
    Check(DelayQuery("""{"Delay":true,"ColumnFilterNegatives":["ViewFilters_Delay"]}""").Indexes.Count == 1, "Inactive negative option retains Delay on " + delayDb);
    Check(DelayQuery("""{"Delay":true}""", delaySite with { ReferenceType = "Results" }).Indexes.Count == 0, "Delay does not invent Issues predicates on Results on " + delayDb);
    Check(new Planner(delayDb, long.MaxValue).AnalyzeQuery(delaySite, Json.Parse("""{"Delay":true}""")).Indexes.Count == 0, "Delay respects workload threshold on " + delayDb);
}
var nearIndexes = IssuePlan("""{"Views":[{"NearCompletionTime":true}]}""").Indexes;
Check(nearIndexes.Single().Keys.Select(k => k.Column).SequenceEqual(["SiteId", "CompletionTime"]), "Near deadline uses CompletionTime range");
var overdueIndexes = IssuePlan("""{"Views":[{"Overdue":true}]}""").Indexes;
Check(overdueIndexes.Count == 2 && overdueIndexes.Select(i => i.Keys[1].Column).ToHashSet().SetEquals(["CompletionTime", "Status"]), "Overdue exposes both range access paths");
Check(IssuePlan("""{"Views":[{"Own":true,"Overdue":true}]}""").Indexes.Count == 4, "Own and overdue combine each OR branch with each range");
Check(!IssuePlan("""{"UseNegativeFilters":true,"Views":[{"NearCompletionTime":true,"Overdue":true,"Incomplete":true,"ColumnFilterNegatives":["ViewFilters_NearCompletionTime","ViewFilters_Overdue","ViewFilters_Incomplete"]}]}""").Indexes.Any(), "Negative deadline and incomplete flags are excluded");
Check(!Plan(Dbms.PostgreSQL, """{"Views":[{"NearCompletionTime":true,"Overdue":true}]}""").Indexes.Any(), "Deadline columns are not invented on Results");
var multipleRanges = """{"Views":[{"ColumnFilterHash":{"DateA":"range","DateB":"range"},"ColumnSorterHash":{"CreatedTime":"desc"}}]}""";
var rangeIndexes = Plan(Dbms.PostgreSQL, multipleRanges).Indexes;
Check(rangeIndexes.Count == 2 && rangeIndexes.All(i => i.Keys.Count == 2), "Each range gets an access path without claiming sort coverage");
Check(rangeIndexes.Select(i => i.Name).SequenceEqual(Plan(Dbms.PostgreSQL, """{"Views":[{"ColumnFilterHash":{"DateB":"range","DateA":"range"},"ColumnSorterHash":{"CreatedTime":"desc"}}]}""").Indexes.Select(i => i.Name)), "Range candidates are independent of JSON property order");
Check(IssuePlan("""{"Views":[{"Incomplete":true,"Overdue":true}]}""").Indexes.Count == 2, "Repeated Status range is deduplicated");
var prefix = Plan(Dbms.PostgreSQL, """{"Columns":[{"ColumnName":"ClassA","SearchType":3}],"Views":[{"ColumnFilterHash":{"ClassA":"A"}}]}""");
Check(prefix.Indexes.Single().Keys[1].Pattern, "PostgreSQL prefix opclass");
Check(!Plan(Dbms.SQLServer, """{"Columns":[{"ColumnName":"ClassA","MultipleSelections":true,"ChoicesText":"A"}],"Views":[{"ColumnFilterHash":{"ClassA":"A"}}]}""").Indexes.Any(i => i.Keys.Any(k => k.Column == "ClassA")), "Multiple selections excluded");
Check(!Plan(Dbms.SQLServer, """{"Views":[{"ColumnSorterHash":{"NumA":"desc"}}]}""").Indexes.Any(i => i.Keys.Any(k => k.Column == "NumA")), "Wrapped sort excluded");
Check(Plan(Dbms.PostgreSQL, """{"Views":[{"Incomplete":true}]}""").Indexes.Single().Keys[1].Column == "Status", "Incomplete range");
Check(Plan(Dbms.PostgreSQL, """{"Columns":[{"ColumnName":"ClassA","ChoicesText":"[[123]]"}]}""").Indexes.Single().Keys[1].Column == "ClassA", "Link choices");
Check(Plan(Dbms.PostgreSQL, """{"Summaries":[{"LinkColumn":"ClassB"}]}""").Indexes.Single().Keys[1].Column == "ClassB", "Summary link");
var linkSource = new Site(10, "Results", Json.Parse("""{"Links":[{"ColumnName":"ClassA","SiteId":20,"View":{"ColumnFilterHash":{"Status":"100","DateA":"range"}}}]}"""), 1);
var linkTarget = new Site(20, "Issues", Json.Parse("{}"), 20000);
var linkAnalysis = new Planner(Dbms.PostgreSQL).Analyze([linkSource, linkTarget]);
Check(linkAnalysis.Indexes.Single().Table == "Issues" && linkAnalysis.Indexes.Single().SiteId == 20 && linkAnalysis.Indexes.Single().Keys.Select(k => k.Column).SequenceEqual(["SiteId", "Status", "DateA"]), "Choice filters belong to target master even when source is small");
Check(new Planner(Dbms.PostgreSQL).Analyze([linkSource, linkTarget with { RecordCount = 1 }]).Indexes.Count == 0, "Choice master retains record threshold");
Check(new Planner(Dbms.PostgreSQL).Analyze([linkSource]).Diagnostics.Any(d => d.Message.Contains("target site 20 is unavailable", StringComparison.Ordinal)), "Missing choice target is diagnosed");
var equalityLink = linkSource with { SiteSettings = Json.Parse("""{"Links":[{"ColumnName":"ClassA","SiteId":20,"View":{"ColumnFilterHash":{"Status":"100"}}}]}""") };
Check(new Planner(Dbms.PostgreSQL).Analyze([equalityLink, linkTarget]).Indexes.Single().Keys.Select(k => k.Column).SequenceEqual(["SiteId", "Status"]), "Choice filters do not invent UpdatedTime sort for Title order");
var sortedLink = equalityLink with { SiteSettings = Json.Parse("""{"Links":[{"ColumnName":"ClassA","SiteId":20,"View":{"ColumnFilterHash":{"Status":"100"},"ColumnSorterHash":{"CreatedTime":"desc"}}}]}""") };
Check(new Planner(Dbms.PostgreSQL).Analyze([sortedLink, linkTarget]).Indexes.Single().Keys.Select(k => k.Column).SequenceEqual(["SiteId", "Status", "CreatedTime"]), "Explicit choice sort has no unrequested tie breakers");
Check(new Planner(Dbms.PostgreSQL).Analyze([linkSource, linkTarget with { ReferenceType = "Wikis" }]).Indexes.Count == 0, "Wiki body choices do not use table choice filters");
var relatingSource = new Site(10, "Results", Json.Parse("""{"Links":[{"ColumnName":"ClassA","SiteId":30},{"ColumnName":"ClassB","SiteId":20}],"RelatingColumns":[{"Columns":["ClassA","ClassB"]}]}"""), 1);
var relatingTarget = linkTarget with { SiteSettings = Json.Parse("""{"Links":[{"ColumnName":"ClassA","SiteId":30}]}""") };
var relatingPlan = new Planner(Dbms.PostgreSQL).Analyze([relatingSource, relatingTarget]);
Check(relatingPlan.Indexes.Single().Table == "Issues" && relatingPlan.Indexes.Single().SiteId == 20 && relatingPlan.Indexes.Single().Keys.Select(k => k.Column).SequenceEqual(["SiteId", "ClassA", "IssueId"]), "Relation indexes child master parent column and projected ID");
Check(relatingPlan.Diagnostics.Any(d => d.Message.Contains("residual condition, not an indexed seek", StringComparison.Ordinal)), "Relation conversion remains explicitly unsupported as seek");
Check(new Planner(Dbms.MySQL).Analyze([relatingSource, relatingTarget]).Diagnostics.Any(d => d.Message.Contains("does not cover the full value", StringComparison.Ordinal)), "MySQL prefix is not claimed as conversion coverage");
var multiTarget = relatingTarget with { SiteSettings = Json.Parse("""{"Links":[{"ColumnName":"ClassA","SiteId":30}],"Columns":[{"ColumnName":"ClassA","MultipleSelections":true}]}""") };
Check(new Planner(Dbms.PostgreSQL).Analyze([relatingSource, multiTarget]).Indexes.All(i => i.Keys.Count == 2), "Multiple selection relation adds no record-ID covering candidate");
Check(new Planner(Dbms.PostgreSQL).Analyze([relatingSource, relatingTarget with { RecordCount = 1 }]).Diagnostics.Any(d => d.Message.Contains("below the minimum record threshold", StringComparison.Ordinal)), "Small relation master explains omission");
Check(new Planner(Dbms.PostgreSQL).Analyze([relatingSource]).Diagnostics.Any(d => d.Message.Contains("target site 20 is unavailable", StringComparison.Ordinal)), "Unavailable relation master is diagnosed");
var missingRelationLink = relatingSource with { SiteSettings = Json.Parse("""{"Links":[{"ColumnName":"ClassA","SiteId":30}],"RelatingColumns":[{"Columns":["ClassA","ClassB"]}]}""") };
Check(new Planner(Dbms.PostgreSQL).Analyze([missingRelationLink]).Diagnostics.Any(d => d.Message.Contains("link settings are missing", StringComparison.Ordinal)), "Missing relation child is diagnosed instead of throwing on undefined JSON");
var userTableLink = SiteWith("""{"Links":[{"TableName":"Users","ColumnName":"Owner","View":{"ColumnFilterHash":{"Disabled":"false"}}}]}""");
Check(new Planner(Dbms.SQLServer).Analyze([userTableLink]).Indexes.Count == 1, "Non-site user choice does not require numeric SiteId");
var orderedTarget = relatingTarget with { SiteSettings = Json.Parse("""{"Links":[{"ColumnName":"ClassA","SiteId":30},{"ColumnName":"ClassB","SiteId":30}],"EditorColumnHash":{"General":["ClassB","ClassA"]}}""") };
Check(new Planner(Dbms.PostgreSQL).Analyze([relatingSource, orderedTarget]).Indexes.Any(i => i.Keys.Select(k => k.Column).SequenceEqual(["SiteId", "ClassB", "IssueId"])), "Relation uses child master editor order rather than Links order");
var ambiguousTarget = relatingTarget with { SiteSettings = Json.Parse("""{"Links":[{"ColumnName":"ClassA","SiteId":30},{"ColumnName":"ClassB","SiteId":30}]}""") };
Check(new Planner(Dbms.PostgreSQL).Analyze([relatingSource, ambiguousTarget]).Diagnostics.Any(d => d.Message.Contains("editor order is unavailable", StringComparison.Ordinal)), "Missing default editor order does not guess a parent column");
Check(!new Planner(Dbms.PostgreSQL).Analyze([relatingSource, relatingTarget with { ReferenceType = "Wikis" }]).Indexes.Any(i => i.Keys.Count == 3), "Wiki relation does not invent table selection query");
Check(new Planner(Dbms.PostgreSQL).Analyze([relatingTarget, relatingSource]).Indexes.Select(i => i.Name).SequenceEqual(relatingPlan.Indexes.Select(i => i.Name)), "Relation names are independent of input site order");
var deepSource = relatingSource with { SiteSettings = Json.Parse("""{"Links":[{"ColumnName":"ClassA","SiteId":30},{"ColumnName":"ClassB","SiteId":20},{"ColumnName":"ClassC","SiteId":40}],"RelatingColumns":[{"Columns":["ClassA","ClassB","ClassC"]},{"Columns":["ClassA","ClassB"]}]}""") };
var deepTarget = new Site(40, "Results", Json.Parse("""{"Links":[{"ColumnName":"ClassA","SiteId":20}]}"""), 20000);
var deepPlan = new Planner(Dbms.PostgreSQL).Analyze([deepSource, relatingTarget, deepTarget]);
Check(deepPlan.Indexes.Count == 2 && deepPlan.Indexes.Select(i => i.Table).ToHashSet().SetEquals(["Results", "Issues"]), "Multi-level relations cover adjacent masters and deduplicate repeated edges");
Check(new Planner(Dbms.PostgreSQL).Analyze([relatingSource, relatingTarget with { SiteSettings = Json.Parse("""{"Links":[{"ColumnName":"ClassA","SiteId":30}],"EditorColumnHash":{"General":null}}""") }]).Indexes.Single().Keys.Count == 3, "Null editor tab is accepted as an empty tab");
Reject(() => Plan(Dbms.PostgreSQL, """{"RelatingColumns":[{"Columns":"ClassA"}]}"""), "Malformed relation fails closed");
Reject(() => Plan(Dbms.PostgreSQL, """{"Links":[{"SiteId":20,"View":{"ColumnFilterHash":[]}}]}"""), "Malformed linked view fails before target lookup");
Reject(() => Plan(Dbms.PostgreSQL, """{"EditorColumnHash":{"General":"ClassA"}}"""), "Malformed editor order fails closed");
Check(Plan(Dbms.PostgreSQL, """{"Views":[{"ColumnFilterExpressions":{"ClassA":"[ClassB]"}}]}""").Diagnostics.Any(d => d.Message.Contains("ColumnFilterExpressions", StringComparison.Ordinal)), "Expression filter dictionary reports unsupported planning");
Reject(() => Plan(Dbms.PostgreSQL, """{"Views":[{"ColumnFilterExpressions":[]}]}"""), "Expression filter arrays do not match Pleasanter view dictionaries");
var expressionLink = linkSource with { SiteSettings = Json.Parse("""{"Links":[{"ColumnName":"ClassA","SiteId":20,"View":{"ColumnFilterExpressions":{"ClassA":"[ClassB]"}}}]}""") };
Check(new Planner(Dbms.PostgreSQL).Analyze([expressionLink, linkTarget]).Diagnostics.Any(d => d.Message.Contains("ColumnFilterExpressions", StringComparison.Ordinal)), "Linked choice expression dictionary is accepted and diagnosed");
Check(!Plan(Dbms.SQLServer, """{"Columns":[{"ColumnName":"ClassA","ChoicesText":"A"}],"Views":[{"ColumnFilterHash":{"ClassA":"A"},"ColumnFilterNegatives":["ClassA"]}]}""").Indexes.Any(i => i.Keys.Any(k => k.Column == "ClassA")), "Negative filters excluded");
Check(Plan(Dbms.PostgreSQL, """{"Views":[{"ColumnFilterHash":{"and_1":"{\"Status\":\"[100]\"}"}}]}""").Indexes.Single().Keys[1].Column == "Status", "Nested AND filters");
Check(!Plan(Dbms.SQLServer, """{"Views":[{"ColumnFilterHash":{"ClassA~2,ClassB":"A"}}]}""").Indexes.Any(i => i.Keys.Any(k => k.Column.Contains('~'))), "Joined filters excluded");
Check(spec.Name == new IndexSpec(spec.Table, spec.Keys.ToArray()).Name, "Stable index name");
Check(spec.Name.Length < 63 && IndexSpec.IsManaged(spec.Table, spec.Name), "Portable owned name");
Check(!IndexSpec.IsManaged("Results", "vvic_v1_Results_standard"), "Unrelated prefix not owned");
Check(spec.Name.StartsWith("IX_vvplic_Results_1_ClassA_", StringComparison.Ordinal), "Readable index purpose");
var sharedSites = new[] { SiteWith("{}") with { SiteId = 12 }, SiteWith("{}") with { SiteId = 3 } };
var sharedIndex = new Planner(Dbms.SQLServer).Analyze(sharedSites).Indexes.Single();
Check(sharedIndex.SiteId == 3 && new Planner(Dbms.SQLServer).Analyze(sharedSites.Reverse().ToArray()).Indexes.Single().Name == sharedIndex.Name, "Shared index uses deterministic representative site");
Check((spec with { SiteId = long.MaxValue }).Name.Length <= 63 && IndexSpec.IsManaged("Results", (spec with { SiteId = long.MaxValue }).Name), "Large site ID remains portable");
Check(!IndexSpec.IsManaged("Issues", spec.Name), "Ownership requires matching table");
var existing = new ExistingIndex(spec.Table, spec.Name, spec.Keys);
Check(Reconciler.Plan([spec], [existing], true).Single().Kind == ChangeKind.Keep, "Repeat is no-op");
Check(Reconciler.Plan([spec], [existing with { Valid = false }], false).Single().Kind == ChangeKind.Repair, "Invalid index repair");
Reject(() => Reconciler.Plan([spec], [existing with { Keys = [new("SiteId")] }], false), "Definition collision");
Check(Reconciler.Plan([spec], [existing with { Name = "standard" }], true).Single().Kind == ChangeKind.Keep, "Existing unmanaged coverage");
Check(Reconciler.Plan([], [existing with { Name = "standard" }], true).Count == 0, "Never prune standard indexes");
Check(Reconciler.Plan([], [existing], false).Count == 0, "Prune opt-in");
Check(Reconciler.Plan([], [existing], true).Single().Kind == ChangeKind.Drop, "Obsolete owned index prune");
var shorter = new IndexSpec("Results", [new("SiteId"), new("ClassA")]);
var reconciliation = Reconciler.Plan([shorter], [existing], true);
Check(reconciliation[0].Kind == ChangeKind.Create && reconciliation[1].Kind == ChangeKind.Drop, "Replace owned covering index before prune");
Check(Reconciler.Plan([shorter], [existing], false).Single().Kind == ChangeKind.Keep, "Existing wider managed index prevents duplicate when prune is off");
Check(Reconciler.Plan([shorter], [existing with { Valid = false }], false).Single().Kind == ChangeKind.Create, "Invalid wider managed index cannot replace a valid candidate");
Check(Reconciler.Plan([spec], [existing], false, true).Single().Kind == ChangeKind.Repair, "Force rebuild only owned matching index");
Check(Reconciler.Plan([spec], [existing with { Name = "standard" }], false, true).Single().Kind == ChangeKind.Keep, "Force preserves standard index");
var slash = Options.Parse(["_rds", "/p", "/opt/pleasanter app/Implem.Pleasanter", "/y"]);
Check(slash.Action == "apply" && slash.Path == "/opt/pleasanter app/Implem.Pleasanter" && slash.Yes, "CodeDefiner slash options and absolute path");
Check(Options.Parse(["_rds", "/c", "/f"]).Action == "plan", "Check always prevents apply");
Reject(() => Options.Parse(["_rds", "/p", "app", "/p", "other"]), "Duplicate path option");
Reject(() => Options.Parse(["_rds", "/y", "/y"]), "Duplicate yes option");
Reject(() => Json.ReadSites("""[{"SiteId":1,"ReferenceType":"Results","RecordCount":1,"SiteSettings":{"Views":"broken"}}]"""), "Malformed collection fails closed");
var layout = Path.Combine(Path.GetTempPath(), "vvic-layout", "IndexCreator", "nested", "bin");
Check(Configuration.ResolvePath(null, layout) == Path.Combine(Path.GetTempPath(), "vvic-layout", "Implem.Pleasanter"), "Default sibling path independent of working directory");
var configRoot = Path.Combine(Path.GetTempPath(), "IndexCreator-config-" + Guid.NewGuid().ToString("N"));
var appRoot = Path.Combine(configRoot, "Pleasanter app");
var parameters = Path.Combine(appRoot, "App_Data", "Parameters");
var redirected = Path.Combine(configRoot, "parameters with spaces");
Directory.CreateDirectory(parameters);
Directory.CreateDirectory(redirected);
try
{
    File.WriteAllText(Path.Combine(parameters, "Env.json"), System.Text.Json.JsonSerializer.Serialize(new { ParametersPath = redirected }));
    File.WriteAllText(Path.Combine(redirected, "Rds.json"), """{"Dbms":"PostgreSQL","OwnerConnectionString":"Database=#ServiceName#;Username=test;Password=test-only","DisableIndexChangeDetection":true}""");
    File.WriteAllText(Path.Combine(redirected, "Service.json"), """{"Name":"ExampleService"}""");
    var config = Configuration.Load(Options.Parse(["_rds", "/p", appRoot, "/c"]));
    Check(config.Dbms == Dbms.PostgreSQL && config.ConnectionString.Contains("Database=ExampleService", StringComparison.Ordinal), "Env redirect and service placeholder");
    Check(config.Schema == "ExampleService" && config.DisableIndexChangeDetection, "Service schema and safety setting");
}
finally { Directory.Delete(configRoot, true); }
Reject(() => Options.Parse(["apply", "/sites", "sites.json"]), "Offline apply refused");
Reject(() => Options.Parse(["plan", "/mysql-prefix", "0"]), "Invalid prefix");
Reject(() => Options.Parse(["plan", "/unknown"]), "Unknown option");
Reject(() => Options.Parse(["plan", "--min-records", "5"]), "The former -- options are not accepted");
Reject(() => Options.Parse(["_rds", "-y"]), "The former -y is not accepted");
Check(Options.Parse(["plan", "/output", "/tmp/plan.sql"]).Output == "/tmp/plan.sql", "Path options take a value that starts with a slash");
Reject(() => Options.Parse(["plan", "/min-records", "/y"]), "A non-path option does not swallow the next option");
Check(Options.Parse(["views"]).ColumnNames == "label" && Options.Parse(["_views", "/names", "column"]).ColumnNames == "column", "Column names default to display names");
Reject(() => Options.Parse(["views", "/names", "physical"]), "Unknown column name mode");
Reject(() => Options.Parse(["plan", "/names", "column"]), "Column name mode is limited to views");
Reject(() => Options.Parse(["choice-lists", "/names", "column"]), "Choice view columns are fixed");
var physical = new ViewPlanner(Dbms.SQLServer).Generate([SiteWith("""{"GridColumns":["ResultId","TitleBody","ClassA"],"Columns":[{"ColumnName":"ClassA","LabelText":"分類"},{"ColumnName":"TitleBody","LabelText":"件名"}]}""")]).Single();
var physicalColumns = new ViewPlanner(Dbms.SQLServer, null, true).Generate([SiteWith("""{"GridColumns":["ResultId","TitleBody","ClassA"],"Columns":[{"ColumnName":"ClassA","LabelText":"分類"},{"ColumnName":"TitleBody","LabelText":"件名"}]}""")]).Single();
Check(physical.Columns.Select(c => c.Alias).SequenceEqual(["ResultId", "件名", "分類"]), "Display names are the default column names");
Check(physicalColumns.Columns.Select(c => c.Alias).SequenceEqual(["ResultId", "TitleBody", "ClassA"]) && physicalColumns.Columns[1].Source == "Title", "Column name mode uses ColumnName and keeps the Items title");
Reject(() => new ViewPlanner(Dbms.SQLServer, null, true).Generate([SiteWith("""{"GridColumns":["ClassA","ClassA"]}""")]), "A column listed twice stops in column name mode");
try { Json.ReadSites("""[{"SiteId":1,"ReferenceType":"Results","RecordCount":1,"SiteSettings":"broken"}]"""); throw new Exception("Invalid settings accepted"); }
catch (System.Text.Json.JsonException) { passed++; }
var viewSettings = """{"GridColumns":["ClassA","Title","ResultId"],"Columns":[{"ColumnName":"ClassA","GridLabelText":"分類見出し","LabelText":"分類"},{"ColumnName":"Title","LabelText":"タイトル"}]}""";
var siteView = new ViewPlanner(Dbms.PostgreSQL).Generate([SiteWith(viewSettings)]).Single();
Check(siteView.Name == "View_vvplic_Results_1_Untitled", "Site ID and name rule");
Check(siteView.Columns.Select(c => c.Source).SequenceEqual(["ClassA", "Title", "ResultId"]), "Grid column order");
Check(siteView.Columns[0].Alias == "分類見出し", "Grid label takes precedence");
Check(siteView.Select(new(Dbms.PostgreSQL, "Implem.Pleasanter")).Contains("INNER JOIN", StringComparison.Ordinal), "Title sourced from Items");
Check(!SiteView.IsManaged("View_vvplic_Results_0_invalid") && !SiteView.IsManaged("standard"), "Strict view ownership rule");
Check((siteView with { SiteName = "顧客 / 一覧" }).Name == "View_vvplic_Results_1_顧客_一覧", "Readable normalized site name");
Check(System.Text.Encoding.UTF8.GetByteCount((siteView with { SiteName = new string('顧', 100) }).Name) <= 63, "Portable UTF8 identifier length");
Check(new ViewPlanner(Dbms.MySQL).Generate([SiteWith(viewSettings)]).Single().Name == siteView.Name, "View name independent of DBMS");
Reject(() => new ViewPlanner(Dbms.SQLServer).Generate([SiteWith("""{"GridColumns":["ClassA~2,Title"]}""")]), "Joined grid cannot be silently omitted");
Reject(() => new ViewPlanner(Dbms.SQLServer).Generate([SiteWith("{}")]), "Missing defaults fail closed");
Reject(() => Options.Parse(["_views", "/sites", "sites.json"]), "Offline view apply refused");
Check(Options.Parse(["_views", "/c"]).Action == "views", "Views check prevents mutation");
Check(RuntimeLog.FileName(new DateTime(2026, 10, 7, 12, 34, 56)) == "VehicleVision.PleasanterTools.IndexCreator_20261007_123456.log", "CodeDefiner log naming convention");
Check(Plan(Dbms.SQLServer, "{}").Indexes.Single().Keys[^1].Column == "ResultId", "Result identifier mapping");
Check(new Planner(Dbms.SQLServer).Analyze([SiteWith("{}", table: "Wikis")]).Indexes.Single().Keys[^1].Column == "WikiId", "Wiki identifier mapping");
Reject(() => new ViewPlanner(Dbms.SQLServer).Generate([SiteWith("""{"GridColumns":["WikiId","ClassA"]}""", table: "Wikis")]), "Wiki sites reject columns the table lacks");
Reject(() => new ViewPlanner(Dbms.SQLServer).Generate([SiteWith("""{"GridColumns":["WikiId","Status"]}""", table: "Wikis")]), "Wiki sites reject Status");
Check(new ChoicePlanner().Generate([SiteWith("""{"Columns":[{"ColumnName":"ClassA","ControlType":"Spinner","ChoicesText":"1"},{"ColumnName":"ClassB","ControlType":"ChoicesText","ChoicesText":"1"}]}""")]).Single().ChoiceColumn == "ClassB", "Choice export follows ControlType");
Check(Json.ReadSites("""[{"SiteId":3,"ReferenceType":"Wikis","RecordCount":1,"SiteSettings":{}}]""").Count == 1, "Wiki sites accepted");
var choiceSite = SiteWith("""{"Columns":[{"ColumnName":"ClassA","ChoicesText":"100,受付\n200,完了\n100,duplicate\n300\\,x,引用'名称"}]}""") with { Title = "選択肢" };
var choiceView = new ChoicePlanner().Generate([choiceSite]).Single();
Check(choiceView.Choices!.Count == 3 && choiceView.Choices[1].Text == "完了", "Choice labels and duplicate values");
Check(choiceView.Choices![2].Value == "300,x", "Escaped choice comma");
Check(choiceView.Columns.Select(c => c.Alias).SequenceEqual(["Value", "Text", "TextMini"]), "Choice view has exactly three fixed columns");
var multipleChoices = new ChoicePlanner().Generate([SiteWith("""{"Columns":[{"ColumnName":"ClassA","ChoicesText":"1,表示,短縮"},{"ColumnName":"ClassB","ChoicesText":"1,別表示"}]}""")]);
Check(multipleChoices.Count == 2 && multipleChoices.Select(v => v.Name).Distinct().Count() == 2, "Multiple choice columns create distinct views in one site");
Check(multipleChoices[0].Choices![0].TextMini == "短縮" && multipleChoices[1].Choices![0].TextMini == "別表示", "Short label and fallback");
Check(SiteView.IsManaged(choiceView.Name, true) && !SiteView.IsManaged(choiceView.Name), "Separate choice ownership scope");
Check(Options.Parse(["_choice-lists", "/c"]).Action == "views-choices", "Choice check prevents writes");
Check(!new SqlDialect(Dbms.MySQL, "s").ChoiceSelect(1, "ClassA").Contains('\\'), "MySQL choice view does not depend on backslash escaping");
var onlineCreate = new SqlDialect(Dbms.SQLServer, "dbo").Create(new IndexSpec("Results", [new("SiteId"), new("ClassA")]));
Check(onlineCreate.Contains("WAIT_AT_LOW_PRIORITY", StringComparison.Ordinal) && onlineCreate.Split("CREATE INDEX").Length == onlineCreate.Split("ONLINE = ON").Length, "SQL Server online creation never silently falls back to offline");
Check(Options.Parse(["_rds", "/lock-timeout", "3"]).LockTimeout == 3 && Options.Parse(["_rds"]).LockTimeout == 5, "Lock wait limit option");
Reject(() => Options.Parse(["_rds", "/lock-timeout", "0"]), "Unlimited lock waits are refused");
var tree = """
    [{"SiteId":1,"ReferenceType":"Sites","ParentId":0,"RecordCount":0,"SiteSettings":{}},
     {"SiteId":2,"ReferenceType":"Sites","ParentId":1,"RecordCount":0,"SiteSettings":{}},
     {"SiteId":3,"ReferenceType":"Results","ParentId":2,"RecordCount":0,"SiteSettings":{}},
     {"SiteId":4,"ReferenceType":"Results","ParentId":0,"RecordCount":0,"SiteSettings":{}},
     {"SiteId":5,"ReferenceType":"Issues","ParentId":1,"RecordCount":0,"SiteSettings":{}}]
    """;
IReadOnlyList<long> Remaining(params string[] args) => Options.Parse(["views", "/sites", "s.json", .. args]).Exclusion!.Apply(Json.ReadSites(tree), Json.ReadSiteParents(tree)).Select(s => s.SiteId).ToArray();
Check(Remaining("/exclude-tree", "2").SequenceEqual([4L, 5L]), "Folder exclusion removes the whole branch");
Check(Remaining("/exclude-tree", "1").SequenceEqual([4L]), "Nested folders are excluded with their parent");
Check(Remaining("/exclude-site", "3,5").SequenceEqual([4L]), "Single site exclusion keeps siblings");
Check(Remaining("/exclude-site", "1").SequenceEqual([3L, 4L, 5L]), "Single folder exclusion does not cascade");
Check(Remaining("/exclude-tree", "2", "/exclude-site", "4").SequenceEqual([5L]), "Both exclusion modes combine");
Reject(() => Remaining("/exclude-tree", "99"), "Unknown excluded SiteId stops instead of being ignored");
var flat = """[{"SiteId":8,"ReferenceType":"Results","RecordCount":0,"SiteSettings":{}},{"SiteId":9,"ReferenceType":"Results","RecordCount":0,"SiteSettings":{}}]""";
Check(Options.Parse(["views", "/sites", "s.json", "/exclude-tree", "8"]).Exclusion!.Apply(Json.ReadSites(flat), Json.ReadSiteParents(flat)).Single().SiteId == 9, "Sites without ParentId are treated as top level");
Reject(() => Options.Parse(["plan", "/exclude-site", "3"]), "Exclusions are limited to views");
Reject(() => Options.Parse(["views", "/exclude-site", "3,3"]), "Duplicate excluded SiteId");
Check(Options.Parse(["_choice-lists", "/exclude-tree", "1, 2"]).Exclusion!.Trees.SetEquals([1L, 2L]), "Choice lists accept exclusions");
Reject(() => new ChoicePlanner().Generate([SiteWith("""{"Columns":[{"ColumnName":"ClassA","ChoicesText":"[[123]]"}]}""")]), "Dynamic choices cannot silently become static values");
var wikiMaster = new Site(30, "Wikis", Json.Parse("{}"), 0, "Master");
Site Linked(string choices, string links) => new(31, "Results", Json.Parse(System.Text.Json.JsonSerializer.Serialize(new { Columns = new object[] { new { ColumnName = "ClassA", ChoicesText = choices } }, Links = System.Text.Json.JsonSerializer.Deserialize<object>(links) })), 0, "Linked");
const string wikiLink = """[{"ColumnName":"ClassA","SiteId":30}]""";
var wikiChoices = new ChoicePlanner().Generate([Linked("[[30]]", wikiLink)], [Linked("[[30]]", wikiLink), wikiMaster]).Single();
Check(wikiChoices.WikiSources!.Single() == new WikiChoiceSource(1, 30) && wikiChoices.Choices!.Count == 0, "Wiki link choice is read from the Wiki body");
Check(wikiChoices.RequiredColumns().Single().Table == "Wikis", "Wiki body column is validated before applying");
var mixedChoices = new ChoicePlanner().Generate([Linked("own,自項目\n[[30,NoAddButton]]\nafter,後続", wikiLink)], [wikiMaster]).Single();
Check(mixedChoices.WikiSources!.Single() == new WikiChoiceSource(1, 30) && mixedChoices.Choices!.Count == 0, "A linked column ignores its plain lines, as Pleasanter does");
Check(new ChoicePlanner().Generate([Linked("[[30]]", wikiLink)], [wikiMaster]).Count == 1, "Excluded Wiki site can still be a choice source");
Reject(() => new ChoicePlanner().Generate([Linked("[[30]]", wikiLink)]), "Unknown linked site stops instead of producing an empty view");
Reject(() => new ChoicePlanner().Generate([Linked("[[30]]", "[]")], [wikiMaster]), "A [[N]] line without a Links setting is not a link");
Check(new ChoicePlanner().Generate([Linked("[[30]]", """[{"ColumnName":"ClassA","SiteId":30,"JsonFormat":true}]""")], [wikiMaster]).Single().WikiSources!.Single() == new WikiChoiceSource(1, 30), "A JSON-format link to a Wiki reads the Wiki body too");
Reject(() => new ChoicePlanner().Generate([Linked("[[30]]", wikiLink)], [new Site(30, "Results", Json.Parse("{}"), 0, "Table")]), "Links to tables stop until supported");
var secondWiki = new Site(32, "Wikis", Json.Parse("{}"), 0, "Second");
var twoLinks = new ChoicePlanner().Generate([Linked("[[32]]\n[[30]]", """[{"ColumnName":"ClassA","SiteId":32},{"ColumnName":"ClassA","SiteId":30}]""")], [wikiMaster, secondWiki]).Single();
Check(twoLinks.WikiSources!.SequenceEqual([new WikiChoiceSource(1, 32), new WikiChoiceSource(2, 30)]), "Multiple Wiki links keep the Links order");
Check(new ChoicePlanner().Generate([Linked("""[{"SiteId":30,"View":{"ColumnFilterExpressions":{}}}]""", """[{"ColumnName":"ClassA","SiteId":30,"JsonFormat":true}]""")], [wikiMaster]).Single().WikiSources!.Single().SiteId == 30, "JSON notation with extra settings still expands the Wiki body");
Reject(() => new ChoicePlanner().Generate([Linked("""[{"SiteId":30}]""", """[{"ColumnName":"ClassA","SiteId":30,"JsonFormat":true}]""")], [new Site(30, "Results", Json.Parse("{}"), 0, "Table")]), "JSON-format links to tables stop");
Check(new ChoicePlanner().Generate([Linked("""[{"SiteId":32},{"SiteId":30}]""", """[{"ColumnName":"ClassA","SiteId":32,"JsonFormat":true},{"ColumnName":"ClassA","SiteId":30,"JsonFormat":true}]""")], [wikiMaster, secondWiki]).Single().WikiSources!.Select(w => w.SiteId).SequenceEqual([32L, 30L]), "JSON-format links keep the Links order");
Reject(() => new ChoicePlanner().Generate([Linked("""[{"SiteId":30}]""", "[]")], [wikiMaster]), "JSON notation without Links is not read as a plain choice");
Check(new ChoicePlanner().Generate([Linked("[A],表示", "[]")]).Single().Choices!.Single().Value == "[A]", "A bracketed plain choice is still a choice");
Console.WriteLine($"Unit checks passed: {passed}");

if (args.Contains("--integration"))
{
    var dbName = Environment.GetEnvironmentVariable("INDEXCREATOR_TEST_DBMS");
    var cs = Environment.GetEnvironmentVariable("INDEXCREATOR_TEST_CONNECTION");
    if (!Enum.TryParse<Dbms>(dbName, out var dbms) || string.IsNullOrWhiteSpace(cs))
    {
        throw new Exception("Integration requires INDEXCREATOR_TEST_DBMS and INDEXCREATOR_TEST_CONNECTION.");
    }

    var target = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = cs };
    if (!target.ContainsKey("Database") || target["Database"].ToString() != "IndexCreatorTest")
    {
        throw new Exception("Integration only accepts the dedicated IndexCreatorTest database.");
    }
    // 専用検証 DB だけを使用。実運用 DB を渡さないこと。
    var schema = dbms == Dbms.SQLServer ? "dbo" : "IndexCreatorTest";
    var configuration = new Configuration(dbms, schema, cs, true, 120);
    await using var database = new Database(configuration);
    await database.Open(default);
    var d = new SqlDialect(dbms, schema);
    if (dbms == Dbms.PostgreSQL)
    {
        await database.Execute($"CREATE SCHEMA IF NOT EXISTS {d.Quote(schema)}");
    }
    // 本体の MySQL は utf8mb4_general_ci で DB を作る（Definitions/Sqls/MySQL/CreateDatabase.sql）。
    await AdminWorkloadTests.Run(dbms, cs, d, Check);
    await AdminDirectoryWorkloadTests.Run(dbms, cs, d, Check);
    await SitesWorkloadTests.Run(dbms, cs, d, Check);
    await SysLogsWorkloadTests.Run(dbms, cs, d, Check);
    await GanttWorkloadTests.Run(dbms, cs, d, Check);
    await PeriodCalendarWorkloadTests.Run(dbms, cs, d, Check);
    await PermissionWorkloadTests.Run(dbms, cs, d, Check);
    await RecordPermissionWorkloadTests.Run(dbms, cs, d, Check);
    if (dbms == Dbms.MySQL)
    {
        await database.Execute("ALTER DATABASE `IndexCreatorTest` COLLATE utf8mb4_general_ci");
    }

    var str = dbms switch { Dbms.SQLServer => "nvarchar(max)", Dbms.MySQL => "longtext", _ => "text" };
    var classType = dbms switch { Dbms.SQLServer => "nvarchar(1024)", Dbms.PostgreSQL => "varchar(1024)", _ => "text" };
    foreach (var table in new[] { "Results", "Issues", "Wikis" })
    {
        await database.Execute($"CREATE TABLE {d.Table(table)} ({d.Quote("SiteId")} bigint NOT NULL, {d.Quote(table[..^1] + "Id")} bigint NOT NULL, {d.Quote("UpdatedTime")} timestamp NOT NULL, {d.Quote("ClassA")} {classType}, {d.Quote("ClassB")} {classType}, {d.Quote("Status")} int, {d.Quote("Manager")} int NOT NULL DEFAULT 0, {d.Quote("Owner")} int NOT NULL DEFAULT 0, {d.Quote("DateA")} timestamp NULL, {d.Quote("DateB")} timestamp NULL{(table == "Issues" ? $", {d.Quote("CompletionTime")} timestamp NULL" : "")}{(table == "Wikis" ? $", {d.Quote("Body")} {str}" : "")})".Replace(dbms == Dbms.SQLServer ? "timestamp" : "__unused__", "datetime2", StringComparison.Ordinal));
    }

    await database.Execute($"CREATE TABLE {d.Table("Sites")} ({d.Quote("SiteId")} bigint NOT NULL, {d.Quote("ReferenceType")} varchar(20) NOT NULL, {d.Quote("SiteSettings")} {str}, {d.Quote("Title")} {str}, {d.Quote("ParentId")} bigint NOT NULL DEFAULT 0)");
    await database.Execute($"CREATE TABLE {d.Table("Items")} ({d.Quote("SiteId")} bigint NOT NULL, {d.Quote("ReferenceId")} bigint NOT NULL, {d.Quote("Title")} {str})");
    if (dbms == Dbms.MySQL)
    {
        await database.Execute($"CREATE FULLTEXT INDEX {d.Quote("fulltext_Items")} ON {d.Table("Items")} ({d.Quote("Title")})");
        Check((await database.ReadIndexes(default)).Any(i => i.Name == "fulltext_Items" && !i.Plain), "Fulltext catalog null collation does not break planning");
    }
    await database.Execute($"INSERT INTO {d.Table("Items")} VALUES (1,1,'Display Title')");
    foreach (var table in new[] { "Results", "Issues", "Wikis" })
    {
        await database.Execute($"INSERT INTO {d.Table(table)} ({d.Quote("SiteId")},{d.Quote(table[..^1] + "Id")},{d.Quote("UpdatedTime")},{d.Quote("ClassA")},{d.Quote("Status")}) VALUES ({(table == "Results" ? 1 : table == "Issues" ? 2 : 3)},1,'2026-01-01','123',100)");
        await database.Execute($"INSERT INTO {d.Table("Sites")} ({d.Quote("SiteId")},{d.Quote("ReferenceType")},{d.Quote("SiteSettings")},{d.Quote("Title")}) VALUES ({(table == "Results" ? 1 : table == "Issues" ? 2 : 3)},'{table}', '{{\"Columns\":[{{\"ColumnName\":\"ClassA\",\"ChoicesText\":\"A\"}}],\"Views\":[{{\"ColumnFilterHash\":{{\"ClassA\":\"A\"}}}}]}}', 'Test site')");
        await database.Execute($"CREATE INDEX {d.Quote("standard_" + table)} ON {d.Table(table)} ({d.Quote(table[..^1] + "Id")})");
    }
    await database.AcquireLock(default);
    await database.Execute($"CREATE TABLE {d.Table("Binaries")} ({d.Quote("BinaryId")} bigint PRIMARY KEY, {d.Quote("TenantId")} int NOT NULL, {d.Quote("Size")} bigint NULL)");
    await database.Execute($"INSERT INTO {d.Table("Binaries")} VALUES (1,1,200),(2,1,200),(3,1,NULL),(4,2,1000),(5,3,NULL)");
    await database.ValidateBinarySizeColumns(default);
    var binaryAggregate = $"SELECT {d.Quote("TenantId")}, SUM({d.Quote("Size")}) FROM {d.Table("Binaries")} GROUP BY {d.Quote("TenantId")} ORDER BY {d.Quote("TenantId")}";
    async Task<string> ReadBinaryAggregate()
    {
        await using System.Data.Common.DbConnection aggregateConnection = dbms switch
        {
            Dbms.SQLServer => new Microsoft.Data.SqlClient.SqlConnection(cs),
            Dbms.PostgreSQL => new Npgsql.NpgsqlConnection(cs),
            _ => new MySqlConnector.MySqlConnection(cs)
        };
        await aggregateConnection.OpenAsync();
        await using var command = aggregateConnection.CreateCommand();
        command.CommandText = binaryAggregate;
        await using var rows = await command.ExecuteReaderAsync();
        var values = new List<string>();
        while (await rows.ReadAsync())
        {
            values.Add($"{rows.GetValue(0)}:{(rows.IsDBNull(1) ? "NULL" : rows.GetValue(1))}");
        }
        return string.Join(",", values);
    }
    var binaryBefore = await ReadBinaryAggregate();
    var binaryChanges = Reconciler.Plan([binarySize], await database.ReadIndexes(default, binarySizeOnly: true), false);
    Check(binaryChanges.Single().Kind == ChangeKind.Create, "Missing covering index is planned on " + dbms);
    await database.Apply(binaryChanges, default, binarySizeOnly: true);
    var binaryIndexes = await database.ReadIndexes(default, binarySizeOnly: true);
    Check(Reconciler.Plan([binarySize], binaryIndexes, false).Single().Kind == ChangeKind.Keep && binaryIndexes.All(i => i.Table == "Binaries"), "Binary index roundtrip is isolated on " + dbms);
    Check((await database.ReadIndexes(default)).All(i => i.Table != "Binaries"), "Normal inventory excludes Binaries on " + dbms);
    Check(binaryBefore == "1:400,2:1000,3:NULL" && await ReadBinaryAggregate() == binaryBefore, "Tenant sums, duplicate values and NULL match after creation on " + dbms);
    await database.Execute(d.Drop("Binaries", binarySize.Name));
    var customKey = dbms == Dbms.MySQL ? $"{d.Quote("TenantId")}, {d.Quote("Size")}" : d.Quote("TenantId");
    var customInclude = dbms == Dbms.MySQL ? "" : $" INCLUDE ({d.Quote("Size")})";
    await database.Execute($"CREATE INDEX {d.Quote("custom_binary_size")} ON {d.Table("Binaries")} ({customKey}){customInclude}");
    var reuse = Reconciler.Plan([binarySize], await database.ReadIndexes(default, binarySizeOnly: true), false, true);
    Check(reuse.Single().Kind == ChangeKind.Keep && reuse[0].Name == "custom_binary_size", "Compatible external binary index is reused on " + dbms);
    await database.Execute($"DROP TABLE {d.Table("Binaries")}");
    try
    {
        await database.ValidateBinarySizeColumns(default);
        Check(false, "Missing binary table must stop");
    }
    catch (UserError)
    {
        Check(true, "Missing binary table stops on " + dbms);
    }
    try
    {
        await database.ValidateColumns([SiteDeltaPlanner.Candidate], default);
        Check(false, "Delta missing columns must stop");
    }
    catch (UserError)
    {
        Check(true, "Delta missing columns stop on " + dbms);
    }
    await database.Execute($"ALTER TABLE {d.Table("Sites")} ADD {d.Quote("TenantId")} int NOT NULL DEFAULT 1");
    await database.Execute($"ALTER TABLE {d.Table("Sites")} ADD {d.Quote("UpdatedTime")} {(dbms == Dbms.SQLServer ? "datetime2" : "timestamp")} NULL");
    await database.ValidateColumns([SiteDeltaPlanner.Candidate], default);
    await database.Apply(Reconciler.Plan([SiteDeltaPlanner.Candidate], await database.ReadIndexes(default), false), default);
    var deltaCatalog = await database.ReadIndexes(default);
    Check(Reconciler.Plan([SiteDeltaPlanner.Candidate], deltaCatalog, false).Single().Kind == ChangeKind.Keep, "Shared delta roundtrip on " + dbms);
    Check(!Reconciler.Plan([], SiteDeltaPlanner.Scope(deltaCatalog, false), true).Any(c => c.Spec.Table == "Sites"), "Ordinary prune excludes delta on " + dbms);
    await database.Execute(d.Drop("Sites", SiteDeltaPlanner.Candidate.Name));
    if (dbms == Dbms.SQLServer)
    {
        try
        {
            await database.ValidateSitePermissionColumns(default);
            Check(false, "Missing inheritance columns must stop");
        }
        catch (UserError)
        {
            Check(true, "Missing inheritance columns stop");
        }
        await database.Execute($"ALTER TABLE {d.Table("Sites")} ADD {d.Quote("InheritPermission")} bigint NULL");
        await database.ValidateSitePermissionColumns(default);
        var permission = SitePermissionPlanner.Candidate;
        var permissionCatalog = await database.ReadIndexes(default, sitePermissionOnly: true);
        Check(permissionCatalog.All(i => i.Table == "Sites"), "Permission catalog is restricted to Sites");
        var firstPermissions = Reconciler.Plan([permission], permissionCatalog, false);
        Check(firstPermissions.Single().Kind == ChangeKind.Create, "Missing inheritance index is planned");
        await database.Apply(firstPermissions, default, sitePermissionOnly: true);
        permissionCatalog = await database.ReadIndexes(default, sitePermissionOnly: true);
        Check(Reconciler.Plan([permission], permissionCatalog, false).Single().Kind == ChangeKind.Keep,
            "Inheritance index roundtrips and repeat apply is a no-op");
        Check(!SiteDeltaPlanner.Scope(permissionCatalog, true).Any(i => i.Name == permission.Name),
            "Delta prune never sees the inheritance index");
        await database.Execute(d.Drop("Sites", permission.Name));
        await database.Execute($"CREATE INDEX {d.Quote(permission.Name)} ON {d.Table("Sites")} ({string.Join(", ", permission.Keys.Select(k => d.Quote(k.Column)))}) INCLUDE ({d.Quote("Title")})");
        var conflict = await database.ReadIndexes(default, sitePermissionOnly: true);
        Reject(() => Reconciler.Plan([permission], conflict, false), "SQL Server catalog exposes a same-name INCLUDE collision");
        await database.Execute(d.Drop("Sites", permission.Name));
    }
    var dashboardJson = """{"DashboardParts":[{"Type":4,"CalendarSites":"1","CalendarFromTo":"DateA","View":{}}]}""";
    await database.Execute($"INSERT INTO {d.Table("Sites")} ({d.Quote("SiteId")},{d.Quote("ReferenceType")},{d.Quote("SiteSettings")},{d.Quote("Title")}) VALUES (900,'Dashboards','{dashboardJson}','Synthetic dashboard')");
    var dashboardInputs = await database.ReadDashboardSites(default);
    Check(dashboardInputs.Single().SiteId == 900, "Dashboard inventory reads dedicated source on " + dbms);
    var dashboardIndexes = DashboardCalendarPlanner.Analyze(dashboardInputs, [SiteWith("{}", 2)], dbms, 0).Indexes;
    Check(dashboardIndexes.Count == 1 && dashboardIndexes[0].Table == "Results", "Dashboard physical target is Results on " + dbms);
    await database.ValidateColumns(dashboardIndexes, default);
    var dashboardChanges = Reconciler.Plan(dashboardIndexes, await database.ReadIndexes(default), false);
    await database.Apply(dashboardChanges, default);
    Check(Reconciler.Plan(dashboardIndexes, await database.ReadIndexes(default), false).All(c => c.Kind == ChangeKind.Keep), "Dashboard physical candidate roundtrips on " + dbms);
    foreach (var change in dashboardChanges.Where(c => c.Kind == ChangeKind.Create))
    {
        await database.Execute(d.Drop(change.Spec.Table, change.Name));
    }
    await database.Execute($"DELETE FROM {d.Table("Sites")} WHERE {d.Quote("SiteId")}=900");
    await DashboardCalendarIntegrationTests.Run(dbms, cs, database, d, Check);
    await PeriodCalendarTests.Run(dbms, cs, database, d, Check);
    await using (var second = new Database(configuration))
    {
        await second.Open(default);
        try { await second.AcquireLock(default); throw new Exception("Second apply acquired lock"); }
        catch (UserError) { passed++; }
    }
    var sites = await database.ReadSites(default);
    await ScriptExtensionTests.RunDatabase(database, d, dbms, Check);
    var delayLive = new Planner(dbms, 0).AnalyzeQuery(SiteWith("{}", 2) with { SiteId = 2, ReferenceType = "Issues" }, Json.Parse("""{"Delay":true}""")).Indexes;
    foreach (var calendarTable in new[] { "Results", "Issues" })
    {
        var calendarSite = SiteWith("""{"Views":[{"DefaultMode":"Calendar","CalendarFromTo":"DateA"}]}""", 2) with { SiteId = 2, ReferenceType = calendarTable };
        var calendarIndexes = new Planner(dbms, 0).Analyze([calendarSite]).Indexes.Where(i => i.Keys.Last().Column == "DateA").ToArray();
        Check(calendarIndexes.Length == 1, "Live Calendar candidate on " + calendarTable);
        await database.ValidateColumns(calendarIndexes, default);
        await database.Apply(Reconciler.Plan(calendarIndexes, await database.ReadIndexes(default), false), default);
        Check(Reconciler.Plan(calendarIndexes, await database.ReadIndexes(default), false).All(c => c.Kind == ChangeKind.Keep), "Live Calendar index roundtrip on " + calendarTable);
        foreach (var calendarIndex in calendarIndexes)
        {
            await database.Execute(d.Drop(calendarIndex.Table, calendarIndex.Name));
        }
    }
    Check(delayLive.Single().Keys.Select(k => k.Column).SequenceEqual(["SiteId", "Status"]), "Live Delay candidate is the plain Status access path");
    await database.ValidateColumns(delayLive, default);
    await database.Apply(Reconciler.Plan(delayLive, await database.ReadIndexes(default), false), default);
    Check(Reconciler.Plan(delayLive, await database.ReadIndexes(default), false).All(c => c.Kind == ChangeKind.Keep), "Live Delay index roundtrips and is reused");
    foreach (var delayIndex in delayLive)
    {
        await database.Execute(d.Drop(delayIndex.Table, delayIndex.Name));
    }
    var completeLookupPlan = RecordIdLookupPlanner.Complete(new([], []), sites).Indexes;
    Check(Reconciler.Plan(completeLookupPlan, await database.ReadIndexes(default), false).All(c => c.Kind == ChangeKind.Keep), "Live standard ID indexes cover table lookup candidates");
    // 架空の設定から得た候補を3DB共通の専用テストDBで検証する。製品のplan専用制約は変えない。
    var liveScriptSource = SiteWith(System.Text.Json.JsonSerializer.Serialize(new
    {
        ServerScripts = new[] { new { Body = "const query={View:{ColumnFilterHash:{ClassA:'A'}}}; items.Get(1,JSON.stringify(query));" } }
    })) with { SiteId = 99 };
    var liveScriptIndexes = ScriptQueryPlanner.Analyze([liveScriptSource, .. sites], dbms, 0).Indexes;
    var liveJsonSource = liveScriptSource with { SiteSettings = Json.Parse(System.Text.Json.JsonSerializer.Serialize(new
    {
        ServerScripts = new[] { new { Body = "items.Get(1,'{\"View\":{\"ColumnFilterHash\":{\"ClassA\":\"A\"}}}');" } }
    })) };
    Check(ScriptQueryPlanner.Analyze([liveJsonSource, .. sites], dbms, 0).Indexes.Single().Signature == liveScriptIndexes.Single().Signature, "Live literal JSON shares the same physical candidate");
    Check(liveScriptIndexes.Count == 1 && liveScriptIndexes.Single().Table == "Results", "Live script candidate targets Results");
    var liveScriptKey = liveScriptIndexes.Single().Keys.Single(k => k.Column == "ClassA");
    Check(liveScriptKey.Prefix == (dbms == Dbms.MySQL ? 100 : 0), "Live script candidate respects DB text-key rules");
    await database.ValidateColumns(liveScriptIndexes, default);
    await database.Apply(Reconciler.Plan(liveScriptIndexes, await database.ReadIndexes(default), false), default);
    Check(Reconciler.Plan(liveScriptIndexes, await database.ReadIndexes(default), false).All(c => c.Kind == ChangeKind.Keep), "Live script candidate roundtrip is idempotent");
    Check(Reconciler.Plan(ScriptQueryPlanner.Analyze([liveJsonSource, .. sites], dbms, 0).Indexes, await database.ReadIndexes(default), false).All(c => c.Kind == ChangeKind.Keep), "Live literal JSON reuses the existing script index");
    Check((await database.ReadIndexes(default)).Count(i => i.Name.StartsWith("standard_", StringComparison.Ordinal)) == 3, "Live script candidate preserves standard indexes");
    await database.Execute(d.Drop("Results", liveScriptIndexes.Single().Name));
    await database.Execute(d.Drop("Results", "standard_Results"));
    var missingLookupChanges = Reconciler.Plan(completeLookupPlan, await database.ReadIndexes(default), false);
    Check(missingLookupChanges.Count(c => c.Kind == ChangeKind.Create) == 1 && missingLookupChanges.Single(c => c.Kind == ChangeKind.Create).Spec.Table == "Results", "Live missing record lookup creates only the uncovered table index");
    await database.Apply(missingLookupChanges, default);
    Check(Reconciler.Plan(completeLookupPlan, await database.ReadIndexes(default), true).All(c => c.Kind == ChangeKind.Keep), "Live record lookup repeat with prune is a no-op");
    await using (System.Data.Common.DbConnection lookupQuery = dbms switch { Dbms.SQLServer => new Microsoft.Data.SqlClient.SqlConnection(cs), Dbms.PostgreSQL => new Npgsql.NpgsqlConnection(cs), _ => new MySqlConnector.MySqlConnection(cs) })
    {
        await lookupQuery.OpenAsync();
        await using var lookupCommand = lookupQuery.CreateCommand();
        lookupCommand.CommandText = $"SELECT {d.Quote("SiteId")} FROM {d.Table("Results")} WHERE {d.Quote("ResultId")}=1";
        Check(Convert.ToInt64(await lookupCommand.ExecuteScalarAsync()) == 1, "Live ID-only query preserves result on heap without standard lookup");
    }
    await database.Execute($"CREATE INDEX {d.Quote("standard_Results")} ON {d.Table("Results")} ({d.Quote("ResultId")})");
    var restoredLookupChanges = Reconciler.Plan(completeLookupPlan, await database.ReadIndexes(default), true);
    Check(restoredLookupChanges.All(c => c.Kind == ChangeKind.Keep) && (await database.ReadIndexes(default)).Any(i => i.Name == "standard_Results"), "Live restored standard lookup is preserved alongside existing managed candidate");
    await database.Apply(restoredLookupChanges, default);
    var desired = new Planner(dbms, 0).Analyze(sites).Indexes;
    Check(sites.Count == 3 && sites.All(s => s.RecordCount == 1), "Live site counts");
    var liveParents = await database.ReadSiteParents(default);
    Check(liveParents.Count == 3 && liveParents.Values.All(p => p == 0), "Live site hierarchy is readable");
    await database.ValidateColumns(desired, default);
    var first = Reconciler.Plan(desired, await database.ReadIndexes(default), true);
    await database.Apply(first, default);
    Check(Reconciler.Plan(desired, await database.ReadIndexes(default), true).All(c => c.Kind == ChangeKind.Keep), "Live repeat apply no-op");
    await database.Apply(Reconciler.Plan(desired, await database.ReadIndexes(default), false, true), default);
    Check(Reconciler.Plan(desired, await database.ReadIndexes(default), true).All(c => c.Kind == ChangeKind.Keep), "Live force rebuild");
    var coverageSites = new[] {
        SiteWith("""{"Views":[{"Own":true},{"ColumnFilterHash":{"DateA":"range","DateB":"range"}}]}""", 1),
        SiteWith("""{"Views":[{"Own":true,"NearCompletionTime":true,"Overdue":true}]}""", 2) with { SiteId = 2, ReferenceType = "Issues" }
    };
    var coverageIndexes = new Planner(dbms, 0).Analyze(coverageSites).Indexes;
    await database.ValidateColumns(coverageIndexes, default);
    await database.Apply(Reconciler.Plan(coverageIndexes, await database.ReadIndexes(default), true), default);
    Check(Reconciler.Plan(coverageIndexes, await database.ReadIndexes(default), true).All(c => c.Kind == ChangeKind.Keep), "Live Own/deadline/multiple-range indexes roundtrip and repeat");
    Check((await database.ReadIndexes(default)).Count(i => i.Name.StartsWith("standard_", StringComparison.Ordinal)) == 3, "Coverage expansion preserves standard indexes");
    var masterWorkloads = new[] {
        relatingSource with { SiteId = 1, SiteSettings = Json.Parse("""{"Links":[{"ColumnName":"ClassA","SiteId":3},{"ColumnName":"ClassB","SiteId":2,"View":{"ColumnFilterHash":{"Status":"100","DateA":"range"}}}],"RelatingColumns":[{"Columns":["ClassA","ClassB"]}]}""") },
        relatingTarget with { SiteId = 2, SiteSettings = Json.Parse("""{"Links":[{"ColumnName":"ClassA","SiteId":3}]}""") }
    };
    var masterIndexes = new Planner(dbms, 0).Analyze(masterWorkloads).Indexes;
    await database.ValidateColumns(masterIndexes, default);
    await database.Apply(Reconciler.Plan(masterIndexes, await database.ReadIndexes(default), true), default);
    Check(Reconciler.Plan(masterIndexes, await database.ReadIndexes(default), true).All(c => c.Kind == ChangeKind.Keep), "Live relation and linked-choice indexes roundtrip and repeat");
    Check(masterIndexes.Any(i => i.Table == "Issues" && i.Keys.Select(k => k.Column).SequenceEqual(["SiteId", "ClassA", "IssueId"])), "Live relation candidate retains projected ID");
    var converted = dbms switch {
        Dbms.SQLServer => $"TRY_CAST({d.Quote("ClassA")} AS bigint)",
        Dbms.PostgreSQL => $"CASE WHEN {d.Quote("ClassA")} ~ '^[0-9]+$' THEN {d.Quote("ClassA")}::bigint ELSE NULL END",
        _ => $"CAST({d.Quote("ClassA")} AS signed)"
    };
    await using (System.Data.Common.DbConnection relationQuery = dbms switch { Dbms.SQLServer => new Microsoft.Data.SqlClient.SqlConnection(cs), Dbms.PostgreSQL => new Npgsql.NpgsqlConnection(cs), _ => new MySqlConnector.MySqlConnection(cs) })
    {
        await relationQuery.OpenAsync();
        await using var relationCommand = relationQuery.CreateCommand();
        relationCommand.CommandText = $"SELECT {d.Quote("IssueId")} FROM {d.Table("Issues")} WHERE {d.Quote("SiteId")}=2 AND {converted} IN (123)";
        Check(Convert.ToInt64(await relationCommand.ExecuteScalarAsync()) == 1, "Live relation conversion query remains valid with new raw-column index");
    }
    Check((await database.ReadIndexes(default)).Count(i => i.Name.StartsWith("standard_", StringComparison.Ordinal)) == 3, "Master workload expansion preserves standard indexes");
    var snapshotRejected = false;
    try { await database.Apply([], default, [sites[0]]); }
    catch (UserError) { snapshotRejected = true; }
    Check(snapshotRejected, "Changed site snapshot aborts apply");
    if (dbms == Dbms.PostgreSQL)
    {
        var patternSpec = new IndexSpec("Results", [new("SiteId"), new("ClassA", Pattern: true)]);
        await database.Apply(Reconciler.Plan([patternSpec], await database.ReadIndexes(default), true), default);
        Check(Reconciler.Plan([patternSpec], await database.ReadIndexes(default), true).Single().Kind == ChangeKind.Keep, "Live pattern opclass roundtrip");
    }
    var updated = new Planner(dbms, 0).Analyze([SiteWith("""{"Views":[{"Incomplete":true}]}""", 1)]).Indexes;
    await database.Apply(Reconciler.Plan(updated, await database.ReadIndexes(default), true), default);
    var final = await database.ReadIndexes(default);
    Check(final.Count(i => i.Name.StartsWith("standard_", StringComparison.Ordinal)) == 3, "Live standard indexes preserved");
    Check(final.Where(i => i.Managed).All(i => updated.Any(s => s.Name == i.Name)), "Live obsolete indexes removed");
    foreach (var i in final.Where(i => i.Managed))
    {
        await database.Execute(d.Drop(i.Table, i.Name));
    }

    await database.Apply(Reconciler.Plan(updated, await database.ReadIndexes(default), false), default);
    Check(Reconciler.Plan(updated, await database.ReadIndexes(default), false).All(c => c.Kind == ChangeKind.Keep), "Recover after managed indexes disappear");
    var liveView = new ViewPlanner(dbms).Generate([SiteWith(viewSettings) with { Title = "顧客一覧" }]).Single();
    await database.ApplyViews([liveView], false, default);
    await database.ApplyViews([liveView], false, default);
    Check((await database.ReadViewNames(default)).Count(n => n == liveView.Name) == 1, "Live view repeat update");
    await using (System.Data.Common.DbConnection query = dbms switch { Dbms.SQLServer => new Microsoft.Data.SqlClient.SqlConnection(cs), Dbms.PostgreSQL => new Npgsql.NpgsqlConnection(cs), _ => new MySqlConnector.MySqlConnection(cs) })
    {
        await query.OpenAsync();
        await using var command = query.CreateCommand();
        command.CommandText = "SELECT * FROM " + d.Table(liveView.Name);
        await using var rows = await command.ExecuteReaderAsync();
        Check(await rows.ReadAsync() && rows.GetName(0) == "分類見出し" && rows.GetString(0) == "123" && rows.GetString(1) == "Display Title" && Convert.ToInt64(rows.GetValue(2)) == 1, "Live view columns and Items title values");
        Check(!await rows.ReadAsync(), "Site view row isolation");
    }
    if (dbms == Dbms.PostgreSQL)
    {
        var changedView = liveView with { Columns = [new("ClassA", "New label")] };
        var blocked = false;
        try { await database.ApplyViews([changedView], false, default); } catch (UserError) { blocked = true; }
        Check(blocked, "PostgreSQL column migration preserves existing view");
        await database.Execute("GRANT SELECT ON " + d.Table(liveView.Name) + " TO PUBLIC");
        await database.ApplyViews([changedView], false, default, force: true);
        Check((await database.ReadViewNames(default)).Contains(liveView.Name), "PostgreSQL forced shape update");
        await using (var grantQuery = new Npgsql.NpgsqlConnection(cs))
        {
            await grantQuery.OpenAsync();
            await using var grantCommand = grantQuery.CreateCommand();
            grantCommand.CommandText = "SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLE_PRIVILEGES WHERE TABLE_SCHEMA=" + SqlDialect.Literal(schema) + " AND TABLE_NAME=" + SqlDialect.Literal(liveView.Name) + " AND grantee='PUBLIC' AND privilege_type='SELECT'";
            Check(Convert.ToInt64(await grantCommand.ExecuteScalarAsync()) == 1, "PostgreSQL replacement preserves public grant");
        }
        await database.Execute("CREATE VIEW " + d.Table("dependent_site_view") + " AS SELECT * FROM " + d.Table(liveView.Name));
        var dependencyBlocked = false;
        try { await database.ApplyViews([liveView], false, default, force: true); } catch (System.Data.Common.DbException) { dependencyBlocked = true; }
        Check(dependencyBlocked && (await database.ReadViewNames(default)).Contains(liveView.Name), "PostgreSQL dependency prevents destructive replacement");
        await database.Execute("DROP VIEW " + d.Table("dependent_site_view"));
        await database.ApplyViews([liveView], false, default, force: true);
    }
    await database.Execute((dbms == Dbms.SQLServer ? "CREATE VIEW " : "CREATE OR REPLACE VIEW ") + d.Table("standard_site_view") + " AS " + liveView.Select(d));
    var wikiView = new ViewPlanner(dbms).Generate([SiteWith("""{"GridColumns":["WikiId","Title"]}""", table: "Wikis") with { SiteId = 3, Title = "Wiki" }]).Single();
    await database.ApplyViews([wikiView], false, default);
    Check((await database.ReadViewNames(default)).Contains(wikiView.Name), "Live Wiki view creation");
    // 列名モード column: 表示名ではなく物理名（ColumnName）の列名で View を作る。
    var columnNameView = new ViewPlanner(dbms, null, true).Generate([SiteWith("""{"GridColumns":["ResultId","TitleBody","ClassA"],"Columns":[{"ColumnName":"ClassA","LabelText":"分類"}]}""") with { Title = "列名モード" }]).Single();
    await database.ApplyViews([columnNameView], false, default);
    await using (System.Data.Common.DbConnection nameQuery = dbms switch { Dbms.SQLServer => new Microsoft.Data.SqlClient.SqlConnection(cs), Dbms.PostgreSQL => new Npgsql.NpgsqlConnection(cs), _ => new MySqlConnector.MySqlConnection(cs) })
    {
        await nameQuery.OpenAsync();
        await using var nameCommand = nameQuery.CreateCommand();
        nameCommand.CommandText = "SELECT * FROM " + d.Table(columnNameView.Name);
        await using var nameRows = await nameCommand.ExecuteReaderAsync();
        Check(nameRows.GetName(0) == "ResultId" && nameRows.GetName(1) == "TitleBody" && nameRows.GetName(2) == "ClassA" && await nameRows.ReadAsync() && nameRows.GetString(1) == "Display Title", "Live view in column name mode");
    }
    await database.ApplyViews([choiceView], false, default, choices: true);
    await database.ApplyViews([choiceView], false, default, choices: true);
    await database.ApplyViews(multipleChoices, false, default, choices: true);
    var choiceNames = await database.ReadViewNames(default);
    Check(multipleChoices.All(v => choiceNames.Contains(v.Name)), "Live multiple choice columns coexist in one site");
    await using (System.Data.Common.DbConnection query = dbms switch { Dbms.SQLServer => new Microsoft.Data.SqlClient.SqlConnection(cs), Dbms.PostgreSQL => new Npgsql.NpgsqlConnection(cs), _ => new MySqlConnector.MySqlConnection(cs) })
    {
        await query.OpenAsync();
        async Task SaveSite(long siteId, object settings, bool insert)
        {
            await using var save = query.CreateCommand();
            save.CommandText = insert
                ? $"INSERT INTO {d.Table("Sites")} ({d.Quote("SiteId")},{d.Quote("ReferenceType")},{d.Quote("SiteSettings")},{d.Quote("Title")}) VALUES (@id,'Results',@settings,'選択肢')"
                : $"UPDATE {d.Table("Sites")} SET {d.Quote("SiteSettings")}=@settings WHERE {d.Quote("SiteId")}=@id";
            foreach (var (key, value) in new (string, object)[] { ("@id", siteId), ("@settings", System.Text.Json.JsonSerializer.Serialize(settings)) })
            {
                var parameter = save.CreateParameter(); parameter.ParameterName = key; parameter.Value = value; save.Parameters.Add(parameter);
            }
            await save.ExecuteNonQueryAsync();
        }
        async Task<List<ChoiceRow>> ReadChoices(SiteView view)
        {
            await using var read = query.CreateCommand();
            read.CommandText = "SELECT * FROM " + d.Table(view.Name);
            await using var rows = await read.ExecuteReaderAsync();
            var result = new List<ChoiceRow>();
            while (await rows.ReadAsync())
            {
                result.Add(new(rows.GetString(0), rows.GetString(1), rows.GetString(2)));
            }

            return result;
        }
        // 本体の区切り規則を DB の組込関数で再現できるかを、同じ設定の .NET 解析結果と比べる。
        var lines = "100,受付\r\n 200,完了 \n100,duplicate\n300\\,x,引用'名称\n\n　全角　\nb\\\\,c\na,,短\nAbc,upper\nabc,lower\nq\"uote,\"x\",y,css,style\n";
        object Settings(string choices) => new { Columns = new object[] { new { ColumnName = "ClassA", ChoicesText = choices }, new { ColumnName = "ClassB", ChoicesText = "1,表示,短縮" }, new { ColumnName = "ClassC", ControlType = "Spinner", ChoicesText = "9" } } };
        await SaveSite(11, Settings(lines), true);
        var liveSite = new Site(11, "Results", Json.Parse(System.Text.Json.JsonSerializer.Serialize(Settings(lines))), 0, "選択肢");
        var liveChoices = new ChoicePlanner().Generate([liveSite]);
        Check(liveChoices.Select(v => v.ChoiceColumn).SequenceEqual(["ClassA", "ClassB"]), "Live choice views follow ControlType");
        await database.ApplyViews(liveChoices, false, default, choices: true);
        var expected = liveChoices[0].Choices!.OrderBy(c => c.Value, StringComparer.Ordinal).ToArray();
        var actual = (await ReadChoices(liveChoices[0])).OrderBy(c => c.Value, StringComparer.Ordinal).ToArray();
        Check(expected.Length == 9 && actual.SequenceEqual(expected), "Built-in parsing matches Pleasanter choice rules: " + string.Join(" | ", actual.Except(expected)) + " <> " + string.Join(" | ", expected.Except(actual)));
        Check((await ReadChoices(liveChoices[1])).Single() == new ChoiceRow("1", "表示", "短縮"), "Second column of the same site");
        // Wiki をリンク先にした選択肢。本文の行を、自項目の行と同じ規則（\, のエスケープ・前後の空白・重複）で展開する。
        async Task SetWikiBody(string body)
        {
            await using var save = query.CreateCommand();
            save.CommandText = $"UPDATE {d.Table("Wikis")} SET {d.Quote("Body")}=@body WHERE {d.Quote("SiteId")}=3";
            var parameter = save.CreateParameter(); parameter.ParameterName = "@body"; parameter.Value = body; save.Parameters.Add(parameter);
            await save.ExecuteNonQueryAsync();
        }
        var bs2 = "\\";
        await SetWikiBody("a,Alpha\r\nb" + bs2 + ",c,カンマ付き,短\n a,重複\n　z　\nown1,wiki側\n");
        object LinkedSettings() => new { Columns = new object[] { new { ColumnName = "ClassA", ChoicesText = "own1,自項目\n[[3]]\nown2,後続" } }, Links = new object[] { new { ColumnName = "ClassA", SiteId = 3 } } };
        await SaveSite(14, LinkedSettings(), true);
        var linkedSite = new Site(14, "Results", Json.Parse(System.Text.Json.JsonSerializer.Serialize(LinkedSettings())), 0, "選択肢");
        var wikiChoiceSite = new Site(3, "Wikis", Json.Parse("{}"), 1, "Test site");
        var wikiChoiceView = new ChoicePlanner().Generate([linkedSite], [linkedSite, wikiChoiceSite]).Single();
        await database.ApplyViews([wikiChoiceView], false, default, choices: true);
        var expectedLinked = new[] { new ChoiceRow("a", "Alpha", "Alpha"), new ChoiceRow("b,c", "カンマ付き", "短"), new ChoiceRow("own1", "wiki側", "wiki側"), new ChoiceRow("z", "z", "z") };
        var actualLinked = (await ReadChoices(wikiChoiceView)).OrderBy(c => c.Value, StringComparer.Ordinal).ToArray();
        Check(actualLinked.SequenceEqual(expectedLinked), "Wiki link expands with escape, trimming and first-wins, ignoring plain lines: " + string.Join(" | ", actualLinked.Select(c => c.Value + "/" + c.Text)));
        await SetWikiBody("new,追加済み");
        Check((await ReadChoices(wikiChoiceView)).Single().Value == "new", "Wiki body edits appear without recreating the view");
        await using (var join = query.CreateCommand())
        {
            join.CommandText = $"SELECT COUNT(*) FROM {d.Table("Results")} r INNER JOIN {d.Table(liveChoices[0].Name)} v ON v.{d.Quote("Value")} = r.{d.Quote("ClassA")}";
            Check(Convert.ToInt64(await join.ExecuteScalarAsync()) >= 0, "Choice values join with Pleasanter columns without a collation conflict");
        }
        await SaveSite(11, Settings(lines + "999,追加\n[[Users]]\n"), false);
        var edited = await ReadChoices(liveChoices[0]);
        Check(edited.Count == 10 && edited.Contains(new ChoiceRow("999", "追加", "追加")), "Choice edits appear without recreating the view");
        await SaveSite(12, Settings(string.Join("\n", Enumerable.Range(1, 5000).Select(n => $"{n},表示{n},短{n}"))), true);
        var many = new ChoicePlanner().Generate([new Site(12, "Results", Json.Parse(System.Text.Json.JsonSerializer.Serialize(Settings("1"))), 0, "大量")])[0];
        await database.ApplyViews([many], false, default, choices: true);
        Check((await ReadChoices(many)).Count == 5000, "Live view expands thousands of choices");
    }
    // 稼働中の取引がロックを持つ間も、DDL のロック待ちで業務クエリを止めない。
    var lockSpec = new IndexSpec("Results", [new("Status"), new("ClassA", Prefix: dbms == Dbms.MySQL ? 10 : 0), new("UpdatedTime", true)]);
    Check(!(await database.ReadIndexes(default)).Any(i => i.Name == lockSpec.Name), "Lock test index is new");
    System.Data.Common.DbConnection Connect() => dbms switch { Dbms.SQLServer => new Microsoft.Data.SqlClient.SqlConnection(cs), Dbms.PostgreSQL => new Npgsql.NpgsqlConnection(cs), _ => new MySqlConnector.MySqlConnection(cs) };
    await using (var blocker = Connect())
    {
        await blocker.OpenAsync();
        await using var transaction = await blocker.BeginTransactionAsync();
        await using var hold = blocker.CreateCommand();
        hold.Transaction = transaction;
        hold.CommandText = dbms switch
        {
            Dbms.SQLServer => $"SELECT COUNT(*) FROM {d.Table("Results")} WITH (UPDLOCK, HOLDLOCK)",
            Dbms.PostgreSQL => $"LOCK TABLE {d.Table(choiceView.Name)} IN ACCESS SHARE MODE",
            _ => $"SELECT COUNT(*) FROM {d.Table("Results")}"
        };
        await hold.ExecuteNonQueryAsync();
        await using var impatient = new Database(configuration, false, 1);
        await impatient.Open(default);
        if (dbms == Dbms.SQLServer)
        {
            // SQL Server 2022 以降は低優先度で待つため、待機中に後から来た更新を先に通す。
            var pending = impatient.Apply(Reconciler.Plan([lockSpec], await impatient.ReadIndexes(default), false), default);
            await Task.Delay(TimeSpan.FromSeconds(2));
            await using (var worker = Connect())
            {
                await worker.OpenAsync();
                await using var update = worker.CreateCommand();
                update.CommandText = $"UPDATE {d.Table("Results")} SET {d.Quote("Status")}={d.Quote("Status")} WHERE 1=0";
                update.CommandTimeout = 5;
                await update.ExecuteNonQueryAsync();
                Check(!pending.IsCompleted, "Business writes pass a waiting online index build");
            }
            await transaction.RollbackAsync();
            await pending;
            Check((await database.ReadIndexes(default)).Any(i => i.Name == lockSpec.Name), "Online index completes after the blocker ends");
        }
        else
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var gaveUp = false;
            try
            {
                if (dbms == Dbms.PostgreSQL)
                {
                    await impatient.ApplyViews([choiceView], false, default, choices: true);
                }
                else
                {
                    await impatient.Apply(Reconciler.Plan([lockSpec], await impatient.ReadIndexes(default), false), default);
                }
            }
            catch (UserError) { gaveUp = true; }
            Check(gaveUp && watch.Elapsed < TimeSpan.FromSeconds(30), "DDL gives up within the lock wait limit");
            await transaction.RollbackAsync();
            Check(!(await database.ReadIndexes(default)).Any(i => i.Name == lockSpec.Name), "Abandoned DDL leaves no partial index");
        }
    }
    await database.ApplyViews([], true, default);
    Check((await database.ReadViewNames(default)).Contains("standard_site_view") && !(await database.ReadViewNames(default)).Contains(liveView.Name), "Only managed views pruned");
    Check((await database.ReadViewNames(default)).Contains(choiceView.Name), "Grid view prune preserves choice views");
    await database.ApplyViews([], true, default, choices: true);
    Check(!(await database.ReadViewNames(default)).Contains(choiceView.Name), "Choice prune removes only choice views");
    await database.Execute("DROP VIEW " + d.Table("standard_site_view"));
    if (args.Contains("--benchmark"))
    {
        await Benchmark.Run(configuration, database, d);
    }

    foreach (var table in new[] { "Sites", "Items", "Results", "Issues", "Wikis" })
    {
        await database.Execute($"DROP TABLE {d.Table(table)}");
    }

    Console.WriteLine($"Integration checks passed ({dbms}). Total checks: {passed}");
}
return 0;
}
catch (Exception error)
{
    // DB例外の本文や接続情報を表示せず、Windowsの未処理例外ダイアログも避ける。
    Console.Error.WriteLine($"Test run failed ({error.GetType().Name}).");
    return 1;
}
