using System.Text.Json;
using VehicleVision.PleasanterTools.Core.Cli.Testing;
using VehicleVision.PleasanterTools.IndexCreator;
using App = VehicleVision.PleasanterTools.IndexCreator.Program;

internal static class CliTests
{
    private const string Sites = """[{"SiteId":100,"ReferenceType":"Results","RecordCount":20000,"SiteSettings":{"GridColumns":["ResultId","ClassA"],"Views":[{"ColumnFilterHash":{"ClassA":"A"}}]}}]""";
    private const string Secret = "SECRET-password-for-test";
    private static readonly Dictionary<string, string> Unreachable = new()
    {
        ["INDEX_CREATOR_DBMS"] = "SQLServer",
        ["INDEX_CREATOR_CONNECTION_STRING"] = $"Server=127.0.0.1,1;User ID=a;Password={Secret};Connect Timeout=1"
    };

    public static async Task Run(Action<bool, string> check)
    {
        var sites = Path.Combine(Path.GetTempPath(), "IndexCreator-cli-" + Guid.NewGuid().ToString("N") + ".json");
        await File.WriteAllTextAsync(sites, Sites);
        try
        {
            await Parsing(check);
            EnvironmentNames(check);
            await Execution(check, sites);
            await Contract(check, sites);
        }
        finally { File.Delete(sites); }
    }

    private static async Task Parsing(Action<bool, string> check)
    {
        var existing = Options.Parse(["_rds", "/y", "/p", "/opt/pleasanter"]);
        var common = Options.Parse(["_RDS", "--yes", "-P", "/opt/pleasanter"]);
        var assigned = Options.Parse(["_rds", "-y", "--path=/opt/pleasanter"]);
        check(existing.Action == "apply" && existing.Yes && existing.Path == "/opt/pleasanter", "Existing /name syntax");
        check(common.Action == "apply" && common.Yes && common.Path == existing.Path, "Common syntax ignores case");
        check(assigned.Action == "apply" && assigned.Yes && assigned.Path == existing.Path, "Short yes and name=value");
        check(Options.Parse(["apply", "/y"]).Action == "apply" && Options.Parse(["views-apply"]).Action == "views-apply"
            && Options.Parse(["views-choices"]).Action == "views-choices" && Options.Parse(["views-choices-apply"]).Action == "views-choices-apply", "Former action names still work");

        var help = await Invoke(["help", "_rds"]);
        check(help.Code == 0 && help.Output.Contains("index-creator _rds", StringComparison.Ordinal) && help.Output.Contains("--yes", StringComparison.Ordinal), "Help shows the apply command name");
        var plan = await Invoke(["plan", "--help"]);
        check(plan.Code == 0 && !plan.Output.Contains("--yes", StringComparison.Ordinal), "Plan does not declare yes");
        var completion = await Invoke(["completion", "bash"]);
        check(completion.Code == 0 && completion.Output.Contains("_choice-lists", StringComparison.Ordinal)
            && !completion.Output.Contains("xchoice-lists", StringComparison.Ordinal) && !completion.Output.Contains("xrds", StringComparison.Ordinal), "Completion offers the apply command names");
        check((await Invoke(["xrds"])).Code == 2, "Internal command names are not accepted");
    }

    private static void EnvironmentNames(Action<bool, string> check)
    {
        var old = new Dictionary<string, string>
        {
            ["INDEXCREATOR_DBMS"] = "SQLServer",
            ["INDEXCREATOR_CONNECTION_STRING"] = "Server=old",
            ["INDEXCREATOR_SCHEMA"] = "old"
        };
        try
        {
            Configuration.Load(Options.Parse(["plan"]), old.GetValueOrDefault);
            check(false, "Old environment variable names are not read");
        }
        catch (UserError) { check(true, "Old environment variable names are not read"); }
        var both = new Dictionary<string, string>(old)
        {
            ["INDEX_CREATOR_DBMS"] = "PostgreSQL",
            ["INDEX_CREATOR_CONNECTION_STRING"] = "Host=new",
            ["INDEX_CREATOR_SCHEMA"] = "new"
        };
        var config = Configuration.Load(Options.Parse(["plan"]), both.GetValueOrDefault);
        check(config.Dbms == Dbms.PostgreSQL && config.ConnectionString == "Host=new" && config.Schema == "new", "New environment variable names");
    }

    private static async Task Execution(Action<bool, string> check, string sites)
    {
        var json = await Invoke(["plan", "/sites", sites, "/dbms", "SQLServer", "--json"]);
        using (var document = JsonDocument.Parse(json.Output))
        {
            var root = document.RootElement;
            check(json.Code == 0 && root.GetProperty("command").GetString() == "plan" && root.GetProperty("pendingOperations").GetInt32() > 0
                && root.GetProperty("changes")[0].GetProperty("kind").GetString() == "Create" && !root.GetProperty("applied").GetBoolean(), "Pending plan succeeds with JSON fields");
            check(root.GetProperty("warnings").GetArrayLength() > 0 && json.Error.Contains("[WARN] ", StringComparison.Ordinal), "Warnings go to stderr and JSON");
        }

        var text = await Invoke(["plan", "--sites", sites, "--dbms", "SQLServer"]);
        check(text.Code == 0 && !text.Output.Contains("WARN", StringComparison.Ordinal) && text.Output.Contains("Pending operations:", StringComparison.Ordinal), "Results on stdout, warnings on stderr");
        check((await Invoke(["plan", "/y"])).Code == 2, "Yes is a usage error for plan");

        var failed = await Invoke(["_views", "--yes", "--json"], Unreachable);
        using (var document = JsonDocument.Parse(failed.Output))
        {
            var root = document.RootElement;
            check(failed.Code == 1 && root.GetProperty("command").GetString() == "_views"
                && root.GetProperty("errors")[0].GetProperty("code").GetString() == "DatabaseError", "Database failure is exit code 1");
        }

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        check((await Invoke(["views"], Unreachable, token: cancelled.Token)).Code == 130, "Interrupted is exit code 130");
    }

    private static async Task Contract(Action<bool, string> check, string sites)
    {
        string[] plan = ["plan", "--sites", sites, "--dbms", "SQLServer"];
        var contract = new CliContract
        {
            Name = Cli.ToolName,
            Tool = Cli.Tool,
            // 契約の検査は解析上の操作名でコマンドを指すので、利用者の入力する名前へ戻して渡す
            Run = (args, stdout, stderr, input, env, ct) => App.RunAsync(args.Select(Cli.Unalias).ToArray(), stdout, stderr, input, env, ct),
            Scenarios =
            [
                new() { Name = "plan", Args = plan, Outcome = CliOutcome.Success, Command = "plan" },
                new() { Name = "plan json", Args = [.. plan, "--json"], Outcome = CliOutcome.Success, Json = CliJsonKind.Result, Command = "plan" },
                new() { Name = "usage", Args = ["plan", "/y"], Outcome = CliOutcome.UsageError, RequiresErrorLine = true },
                new() { Name = "database failure", Args = ["views"], Outcome = CliOutcome.Failed, Environment = Unreachable, RequiresErrorLine = true, Secrets = [Secret] },
                new() { Name = "database failure json", Args = ["views", "--json"], Outcome = CliOutcome.Failed, Environment = Unreachable, Json = CliJsonKind.Result, Command = "views", Secrets = [Secret] }
            ],
            ArgumentForms =
            [
                new() { Name = "plan", Forms = [plan, ["PLAN", "/sites", sites, "/dbms", "SQLServer"], ["plan", "-sites=" + sites, "/dbms:SQLServer"]] }
            ]
        };
        foreach (var rule in CliContractRules.All)
        {
            var violations = (await CliContractChecker.EvaluateAsync(contract, rule)).Unexpected;
            foreach (var violation in violations)
            {
                Console.Error.WriteLine(violation.ToString());
            }

            check(violations.Count == 0, "CLI contract " + rule);
        }
    }

    /// <summary>専用検証 DB で、確認の拒否と適用を確かめる。固定項目だけの選択肢 View を使う。</summary>
    public static async Task RunIntegration(Dbms dbms, string connectionString, string schema, Database database, Action<bool, string> check)
    {
        var environment = new Dictionary<string, string>
        {
            ["INDEX_CREATOR_DBMS"] = dbms.ToString(),
            ["INDEX_CREATOR_CONNECTION_STRING"] = connectionString,
            ["INDEX_CREATOR_SCHEMA"] = schema
        };
        var redirected = App.IsInputRedirected;
        App.IsInputRedirected = () => false;
        try
        {
            var before = (await database.ReadViewNames(default)).Count;
            var declined = await Invoke(["_choice-lists"], environment, "no");
            check(declined.Code == 1 && declined.Error.Contains("[ERROR] Cancelled.", StringComparison.Ordinal)
                && declined.Error.Contains("Type yes:", StringComparison.Ordinal) && !declined.Output.Contains("Type yes:", StringComparison.Ordinal)
                && (await database.ReadViewNames(default)).Count == before, "Declined confirmation is exit code 1 and applies nothing");
            var applied = await Invoke(["_choice-lists", "--json"], environment, "yes");
            using var document = JsonDocument.Parse(applied.Output);
            check(applied.Code == 0 && document.RootElement.GetProperty("applied").GetBoolean()
                && applied.Error.Contains("Updated view ", StringComparison.Ordinal) && applied.Error.Contains("VIEW ", StringComparison.Ordinal)
                && (await database.ReadViewNames(default)).Count > before, "Confirmed apply lists targets and reports progress on stderr");
        }
        finally
        {
            App.IsInputRedirected = redirected;
            await database.ApplyViews([], true, default, choices: true);
        }
    }

    private static async Task<(int Code, string Output, string Error)> Invoke(string[] args, Dictionary<string, string>? environment = null, string input = "", CancellationToken token = default)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = await App.RunAsync(args, stdout, stderr, new StringReader(input), name => environment?.GetValueOrDefault(name), token);
        return (code, stdout.ToString(), stderr.ToString());
    }
}
