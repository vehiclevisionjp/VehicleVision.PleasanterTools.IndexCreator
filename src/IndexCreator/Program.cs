using System.Data.Common;
using System.Globalization;
using System.Text.Json;

namespace VehicleVision.PleasanterTools.IndexCreator;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        if (CommonSyntax.IsCompletion(args))
        {
            return await CommonSyntax.RunCompletionAsync(args, Console.Out, Console.Error);
        }
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
        try
        {
            RuntimeLog.Initialize();
            args = CommonSyntax.Normalize(args);
            if (args is ["--version"])
            {
                RuntimeLog.WriteLine($"index-creator {typeof(Program).Assembly.GetName().Version!.ToString(3)}");
                return 0;
            }
            var options = Options.Parse(args);
            if (options.Action == "help")
            {
                RuntimeLog.WriteLine($"""
                    IndexCreator {typeof(Program).Assembly.GetName().Version!.ToString(3)} - Pleasanter index management
                    Usage: IndexCreator <action> [/p <Pleasanter folder>] [/y]
                      plan                        Plan indexes (read-only)
                      _rds                        Create or update indexes
                      views                       Plan per-site SQL views; use /output
                      _views                      Create or update per-site SQL views
                      choice-lists                Plan fixed choice master views
                      _choice-lists               Create or update choice master views
                      query-store                 Review SQL Server row-goal candidates (read-only)
                      completion <shell>          Write a completion script (powershell, bash or zsh)
                    Options can also be written as --name or -name, with name=value or name:value. --version shows the version.
                    Options (same style as Implem.CodeDefiner: start with /, a value follows):
                      /p <folder>                 Pleasanter application folder (not Parameters)
                      /y                          Apply without an interactive prompt
                      /c                          Inspect only; never modify the database
                      /f                          Rebuild indexes or changed PostgreSQL view columns
                      /sites <sites.json>         Offline plan only; requires /dbms
                      /dbms <SQLServer|PostgreSQL|MySQL>
                      /schema <name>              Override the database schema
                      /min-records <count>        Minimum records per site (default: 10000)
                      /mysql-prefix <1..191>      TEXT prefix length (default: 100)
                      /include-filter-columns     Include filter controls
                      /include-site-delta         Include the shared Sites(TenantId,UpdatedTime) index
                      /site-permissions           Plan or apply only the Sites inheritance index (SQL Server)
                      /binary-size                Plan or apply only the shared Binaries(TenantId,Size) index
                      /cpu                        Query Store: rank SELECT queries by total CPU time
                      /include-period-calendars   Review interval Calendar branch candidates (plan only)
                      /include-dashboard-calendars Review common keys across saved Dashboard Calendar targets (live plan only)
                      /include-script-queries     Plan resolved script queries for review (plan only; no prune)
                      /extension-path <Parameters> Inspect extension files recursively
                      /extensions-table           Inspect the live Extensions table
                      /offline                    Allow blocking index operations (maintenance window)
                      /lock-timeout <seconds>     Maximum lock wait per DDL before retrying (default: 5)
                      /exclude-tree <id,...>      Views: skip these sites and every site below them
                      /exclude-site <id,...>      Views: skip only these sites
                      /names <label|column>       Views: column names are display names (default) or column names
                      /prune                      Remove obsolete IndexCreator indexes and views
                      /output <plan.sql>          Export the inspected operation plan
                    Default layout: IndexCreator beside Implem.CodeDefiner and Implem.Pleasanter.
                    Only IX_vvplic_<Results|Issues|Wikis>_<id>_<purpose>_<16 hex digits> indexes are managed.
                    With /include-site-delta, IX_vvplic_Sites_0_TenantId_<16 hex digits> is also managed.
                    With /binary-size, only the exact managed Binaries index is in scope.
                    With /site-permissions, only the Sites inheritance index is planned; prune is unavailable.
                    """);
                return 0;
            }
            var config = Configuration.Load(options);
            if (options.SitePermissionOnly && config.Dbms != Dbms.SQLServer)
            {
                throw new UserError("/site-permissions requires SQL Server or Azure SQL.");
            }

            if (options.Action == "query-store")
            {
                return await RunQueryStore(options, config, cancel.Token);
            }

            if (options.Action.StartsWith("views", StringComparison.Ordinal))
            {
                return await RunViews(options, config, cancel.Token);
            }

            if (!config.DisableIndexChangeDetection)
            {
                RuntimeLog.WriteLine("WARNING: DisableIndexChangeDetection is not true. Set it in Rds.json before applying indexes.");
                if (options.Action == "apply")
                {
                    throw new UserError("Apply requires DisableIndexChangeDetection=true in Rds.json.");
                }
            }
            if (config.Dbms == Dbms.SQLServer && !options.Offline)
            {
                RuntimeLog.WriteLine("INFO: Indexes are created online. Editions without online index operations stop; use /offline only in a maintenance window.");
            }

            var standaloneIndex = options.BinarySizeOnly || options.SitePermissionOnly;
            IReadOnlyList<Site> sites;
            IReadOnlyList<ExistingIndex> existing = [];
            await using var database = options.SitesFile == null ? new Database(config, options.Offline, options.LockTimeout) : null;
            if (database != null)
            {
                await database.Open(cancel.Token);
                if (options.Action == "apply")
                {
                    await database.AcquireLock(cancel.Token);
                }

                sites = standaloneIndex ? [] : await database.ReadSites(cancel.Token);
                existing = await database.ReadIndexes(cancel.Token, options.BinarySizeOnly, options.SitePermissionOnly);
            }
            else
            {
                sites = Json.ReadSites(await File.ReadAllTextAsync(options.SitesFile!, cancel.Token));
            }

            var analysis = options switch
            {
                { BinarySizeOnly: true } => new Analysis([BinarySizePlanner.Candidate], []),
                { SitePermissionOnly: true } => new Analysis([SitePermissionPlanner.Candidate], []),
                _ => RecordIdLookupPlanner.Complete(
                    new Planner(config.Dbms, options.MinRecords, options.IncludeFilters, options.MysqlPrefix, options.IncludePeriodCalendars).Analyze(sites),
                    sites)
            };
            var dashboards = options.IncludeDashboardCalendars ? await database!.ReadDashboardSites(cancel.Token) : Array.Empty<Site>();
            IReadOnlySet<long>? uncertainDashboardSites = null;
            if (options.IncludeScriptQueries)
            {
                var extensions = new List<AnalysisExtension>();
                if (options.ExtensionPath != null)
                {
                    extensions.AddRange(ExtensionInventory.ReadFiles(options.ExtensionPath));
                }
                if (options.ExtensionsTable)
                {
                    extensions.AddRange(await database!.ReadAnalysisExtensions(cancel.Token));
                }
                var inspection = ExtensionInventory.Inspect(sites.Concat(dashboards).ToArray(), extensions);
                uncertainDashboardSites = inspection.UncertainSites;
                var scripts = ScriptQueryPlanner.Analyze(sites, config.Dbms, options.MinRecords, options.MysqlPrefix, inspection.UncertainSites);
                var mutations = ViewMutationPlanner.Analyze(sites, config.Dbms, options.MinRecords, options.MysqlPrefix, inspection.UncertainSites);
                analysis = RecordIdLookupPlanner.Complete(new(
                    analysis.Indexes.Concat(scripts.Indexes).Concat(mutations.Indexes).ToArray(),
                    analysis.Diagnostics.Concat(scripts.Diagnostics).Concat(mutations.Diagnostics).Concat(inspection.Diagnostics).ToArray()), sites);
                RuntimeLog.WriteLine(ExtensionInventory.DescribeInputs(options.ExtensionPath != null, options.ExtensionsTable, extensions));
            }
            if (options.IncludeDashboardCalendars)
            {
                var dashboardPlan = DashboardCalendarPlanner.Analyze(dashboards, sites, config.Dbms, options.MinRecords, options.MysqlPrefix, options.IncludePeriodCalendars, uncertainDashboardSites);
                analysis = new(analysis.Indexes.Concat(dashboardPlan.Indexes).DistinctBy(i => i.Signature).ToArray(), analysis.Diagnostics.Concat(dashboardPlan.Diagnostics).ToArray());
                RuntimeLog.WriteLine($"Dashboard inputs: {dashboards.Count} saved sites. Only common keys across explicit numeric target bases of saved Calendar parts are reviewed; runtime context is not covered.");
            }
            if (options.IncludeSiteDelta)
            {
                analysis = new(analysis.Indexes.Append(SiteDeltaPlanner.Candidate).ToArray(), analysis.Diagnostics);
            }
            if (!options.SitePermissionOnly)
            {
                existing = SiteDeltaPlanner.Scope(existing, options.IncludeSiteDelta);
            }
            if (database != null)
            {
                if (options.BinarySizeOnly)
                {
                    await database.ValidateBinarySizeColumns(cancel.Token);
                }
                else if (options.SitePermissionOnly)
                {
                    await database.ValidateSitePermissionColumns(cancel.Token);
                }
                else
                {
                    await database.ValidateColumns(analysis.Indexes, cancel.Token);
                }
            }

            foreach (var d in analysis.Diagnostics.Concat(ServerScriptDiagnostics.Analyze(sites)))
            {
                RuntimeLog.WriteLine($"WARNING: Site {d.SiteId}: {d.Message}");
            }

            var changes = Reconciler.Plan(analysis.Indexes, existing, options.Prune, options.Force);
            foreach (var change in changes)
            {
                RuntimeLog.WriteLine($"{change.Kind,-7} {change.Spec.Table,-7} {change.Name}");
            }

            var pending = changes.Count(c => c.Kind != ChangeKind.Keep);
            RuntimeLog.WriteLine($"Sites: {sites.Count}. Desired indexes: {analysis.Indexes.Count}. Pending operations: {pending}.");
            var dialect = new SqlDialect(config.Dbms, config.Schema, options.Offline);
            if (options.Output != null)
            {
                var statements = new List<string> { "-- IndexCreator inspected plan. Re-run plan before execution; database state may have changed.", "-- PostgreSQL concurrent operations must run outside a transaction.", "-- Run IndexCreator apply again after CodeDefiner rebuilds tables." };
                foreach (var c in changes.Where(c => c.Kind != ChangeKind.Keep))
                {
                    if (c.Kind is ChangeKind.Drop or ChangeKind.Repair)
                    {
                        statements.Add(dialect.Drop(c.Spec.Table, c.Name));
                    }

                    if (c.Kind is ChangeKind.Create or ChangeKind.Repair)
                    {
                        statements.Add(dialect.Create(c.Spec, options.LockTimeout));
                    }
                }
                await File.WriteAllTextAsync(options.Output, string.Join(Environment.NewLine, statements), cancel.Token);
                RuntimeLog.WriteLine("SQL plan exported.");
            }
            if (options.Action == "plan" || pending == 0)
            {
                return 0;
            }

            if (!options.Yes)
            {
                if (Console.IsInputRedirected)
                {
                    throw new UserError("Non-interactive apply requires /y.");
                }

                RuntimeLog.Write("Apply the listed changes? Type yes: ");
                if (Console.ReadLine() != "yes") { RuntimeLog.WriteLine("Cancelled. No changes were applied."); return 2; }
            }
            await database!.Apply(changes, cancel.Token, standaloneIndex ? null : sites, options.BinarySizeOnly, options.SitePermissionOnly);
            RuntimeLog.WriteLine("Completed. Re-run plan to verify the current index configuration.");
            return 0;
        }
        catch (UserError e) { RuntimeLog.Error("ERROR: " + e.Message); return 2; }
        catch (OperationCanceledException) { RuntimeLog.Error("ERROR: Operation cancelled. Re-run plan to inspect partial progress."); return 130; }
        catch (DbException) { RuntimeLog.Error("ERROR: Database operation failed. Check permissions, connectivity, TLS and index limits. Re-run plan to inspect partial progress. Connection details are not logged."); return 3; }
        catch (JsonException) { RuntimeLog.Error("ERROR: Invalid JSON. No further operations were applied."); return 2; }
        catch (Exception) { RuntimeLog.Error("ERROR: Operation failed. Check configuration and file access. No exception details are logged."); return 1; }
        finally { RuntimeLog.Shutdown(); }
    }
    private static async Task<int> RunQueryStore(Options options, Configuration config, CancellationToken ct)
    {
        if (config.Dbms != Dbms.SQLServer)
        {
            throw new UserError("Query Store review requires SQL Server 2022 or later, or Azure SQL.");
        }

        await using var database = new Database(config);
        await database.Open(ct);
        if (options.QueryStoreCpu)
        {
            var (cpuState, cpuCandidates) = await database.ReadQueryStoreCpu(ct);
            RuntimeLog.WriteLine($"Query Store: {cpuState}. Top CPU SELECT queries: {cpuCandidates.Count}.");
            var summaries = cpuCandidates.Select(c => c.Describe()).ToArray();
            foreach (var summary in summaries)
            {
                RuntimeLog.WriteLine(summary);
            }

            if (options.Output is not null)
            {
                await File.WriteAllLinesAsync(options.Output,
                    new[] { "-- Query Store CPU review. Compare representative results, order, CPU and logical reads before tuning." }
                        .Concat(summaries.Select(summary => "-- " + summary)), ct);
                RuntimeLog.WriteLine("Query Store CPU review exported.");
            }

            return 0;
        }

        var (state, candidates) = await database.ReadQueryStore(ct);
        RuntimeLog.WriteLine($"Query Store: {state}. Row-goal review candidates: {candidates.Count}.");
        RuntimeLog.WriteLine("Use representative parameters to verify results, reads and CPU before applying any hint.");
        foreach (var candidate in candidates)
        {
            RuntimeLog.WriteLine(candidate.Describe());
        }

        if (options.Output != null)
        {
            var heading = "-- Query Store review. SQL templates are commented out. Validate and review each candidate separately.";
            await File.WriteAllLinesAsync(options.Output, new[] { heading }.Concat(candidates.Select(c => c.ReviewSql())), ct);
            RuntimeLog.WriteLine("Query Store review exported.");
        }

        return 0;
    }

    private static async Task<int> RunViews(Options options, Configuration config, CancellationToken ct)
    {
        await using var database = options.SitesFile == null ? new Database(config, options.Offline, options.LockTimeout) : null;
        IReadOnlyList<Site> sites;
        IReadOnlyList<string> existing = [];
        if (database != null)
        {
            await database.Open(ct);
            if (options.Action.EndsWith("-apply", StringComparison.Ordinal))
            {
                await database.AcquireLock(ct);
            }

            sites = await database.ReadSites(ct);
            existing = await database.ReadViewNames(ct);
        }
        else
        {
            sites = Json.ReadSites(await File.ReadAllTextAsync(options.SitesFile!, ct));
        }

        var targets = sites;
        if (options.Exclusion is { IsEmpty: false } exclusion)
        {
            var parents = database != null ? await database.ReadSiteParents(ct) : Json.ReadSiteParents(await File.ReadAllTextAsync(options.SitesFile!, ct));
            targets = exclusion.Apply(sites, parents);
            RuntimeLog.WriteLine($"Excluded sites: {sites.Count - targets.Count}.");
        }
        var choices = options.Action.Contains("choices", StringComparison.Ordinal);
        var views = choices ? new ChoicePlanner(options.Path).Generate(targets, sites) : new ViewPlanner(config.Dbms, Configuration.ResolvePath(options.Path), options.ColumnNames == "column").Generate(targets);
        if (database != null)
        {
            await database.ValidateColumns(views.SelectMany(v => v.RequiredColumns()).ToArray(), ct);
        }

        var dialect = new SqlDialect(config.Dbms, config.Schema);
        if (choices && database != null && config.Dbms == Dbms.MySQL)
        {
            dialect.Collation = await database.ReadSchemaCollation(ct);
        }

        var drops = options.Prune ? existing.Where(n => SiteView.IsManaged(n, choices)).Where(n => !views.Any(v => v.Name == n)).ToArray() : [];
        foreach (var view in views)
        {
            RuntimeLog.WriteLine($"{(existing.Contains(view.Name) ? "Update" : "Create"),-7} VIEW {view.ConsoleName} Columns: {view.Columns.Count}");
        }

        foreach (var name in drops)
        {
            RuntimeLog.WriteLine("Drop    VIEW " + SiteView.ConsoleIdentifier(name));
        }

        RuntimeLog.WriteLine("INFO: SQL views expose database values. UI permissions, formatting, saved-view filters and row ordering are not reproduced.");
        if (choices)
        {
            RuntimeLog.WriteLine("INFO: Choice views read SiteSettings at query time. Choice edits need no re-run; new columns and site renames do.");
        }

        if (options.Output != null)
        {
            var prefix = config.Dbms == Dbms.SQLServer ? "CREATE OR ALTER VIEW " : "CREATE OR REPLACE VIEW ";
            var statements = new List<string> { "-- IndexCreator per-site view plan. Review database permissions and dependencies before execution.", "-- SQL Server: execute each CREATE OR ALTER VIEW as a separate batch.", "-- PostgreSQL: changed column names/order require an explicit migration; do not drop dependent views automatically." };
            foreach (var view in views)
            {
                statements.Add(prefix + dialect.Table(view.Name) + " AS " + view.Select(dialect) + ";");
                if (config.Dbms == Dbms.SQLServer)
                {
                    statements.Add("GO");
                }
            }
            statements.AddRange(drops.Select(name => "DROP VIEW " + dialect.Table(name) + ";"));
            await File.WriteAllTextAsync(options.Output, string.Join(Environment.NewLine, statements), ct);
            RuntimeLog.WriteLine("SQL view plan exported.");
        }
        if (!options.Action.EndsWith("-apply", StringComparison.Ordinal))
        {
            return 0;
        }

        if (!options.Yes)
        {
            if (Console.IsInputRedirected)
            {
                throw new UserError("Non-interactive view apply requires /y.");
            }

            RuntimeLog.Write("Apply the listed view changes? Type yes: ");
            if (Console.ReadLine() != "yes") { RuntimeLog.WriteLine("Cancelled. No views were applied."); return 2; }
        }
        await database!.ApplyViews(views, options.Prune, ct, sites, options.Force, choices);
        RuntimeLog.WriteLine("Site views completed.");
        return 0;
    }
}
