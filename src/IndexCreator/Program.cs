using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using VehicleVision.PleasanterTools.Core.Cli;
using VehicleVision.PleasanterTools.Core.Contracts;

namespace VehicleVision.PleasanterTools.IndexCreator;

public static class Program
{
    /// <summary>確認の質問に答えられない実行か。試験では差し替える。</summary>
    public static Func<bool> IsInputRedirected { get; set; } = () => Console.IsInputRedirected;

    public static async Task<int> Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        Console.SetOut(new CliWriter(Console.Out));
        Console.SetError(new CliWriter(Console.Error));
        try
        {
            // completion の出力はシェルが読み込むので、実行ログを作らない
            if (!Cli.IsCompletion(args))
            {
                RuntimeLog.Initialize();
            }

            return await CliApplication.RunWithConsoleAsync(Cli.Tool, Handlers(), Cli.Alias(args));
        }
        catch (Exception)
        {
            Console.Error.WriteLine("[ERROR] Operation failed. Check configuration and file access. No exception details are logged.");
            return ExitCodeValues.Failure;
        }
        finally { RuntimeLog.Shutdown(); }
    }

    /// <summary>入出力と環境変数を指定して実行する（試験用。実行ログのファイルは作らない）。</summary>
    public static Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr, TextReader input, Func<string, string?> getEnvironmentVariable, CancellationToken cancellationToken)
    {
        CliWriter.Unalias = true;
        return CliApplication.RunAsync(Cli.Tool, Handlers(), Cli.Alias(args), new CliWriter(stdout), new CliWriter(stderr), input, getEnvironmentVariable, cancellationToken);
    }

    private static Dictionary<string, CommandHandler> Handlers()
    {
        var handlers = Cli.Tool.Commands.ToDictionary(
            c => c.Name, CommandHandler (c) => (context, ct) => Execute(c.Name, context, ct), StringComparer.Ordinal);
        handlers[CompletionCommand.Name] = CompletionCommand.CreateHandler(Cli.Tool);
        return handlers;
    }

    private static async Task<int> Execute(string command, CommandContext context, CancellationToken ct)
    {
        Options options;
        try
        {
            options = Options.From(command, context.Options);
        }
        catch (UserError e)
        {
            throw new UsageException(e.Message);
        }

        CliWriter.Unalias = false;
        RuntimeLog.Output = context.Output;
        var json = context.Options.Flag(StandardOptions.JsonName);
        var report = new Report(context.Output, json);
        int code;
        try
        {
            code = await Run(options, context, report, ct);
        }
        catch (UserError e) { code = report.Fail(ExitCodeValues.UsageError, "OperationRefused", e.Message); }
        catch (OperationCanceledException) { code = report.Fail(ExitCodeValues.Interrupted, "Interrupted", "Operation cancelled. Re-run plan to inspect partial progress."); }
        catch (DbException) { code = report.Fail(ExitCodeValues.Failure, "DatabaseError", "Database operation failed. Check permissions, connectivity, TLS and index limits. Re-run plan to inspect partial progress. Connection details are not logged."); }
        catch (JsonException) { code = report.Fail(ExitCodeValues.UsageError, "InvalidJson", "Invalid JSON. No further operations were applied."); }
        catch (Exception) { code = report.Fail(ExitCodeValues.Failure, ErrorCodes.UnexpectedError, "Operation failed. Check configuration and file access. No exception details are logged."); }
        finally { RuntimeLog.Output = null; }

        if (ct.IsCancellationRequested)
        {
            code = ExitCodeValues.Interrupted;
        }

        report.Complete(Cli.Unalias(command), code);
        return code;
    }

    private static async Task<int> Run(Options options, CommandContext context, Report report, CancellationToken ct)
    {
        var config = Configuration.Load(options, context.GetEnvironmentVariable);
        if (options.SitePermissionOnly && config.Dbms != Dbms.SQLServer)
        {
            throw new UserError("/site-permissions requires SQL Server or Azure SQL.");
        }

        if (options.Action == "query-store")
        {
            return await RunQueryStore(options, config, report, ct);
        }

        if (options.Action.StartsWith("views", StringComparison.Ordinal))
        {
            return await RunViews(options, config, context, report, ct);
        }

        if (!config.DisableIndexChangeDetection)
        {
            report.Warn("IndexChangeDetectionEnabled", "DisableIndexChangeDetection is not true. Set it in Rds.json before applying indexes.");
            if (options.Action == "apply")
            {
                throw new UserError("Apply requires DisableIndexChangeDetection=true in Rds.json.");
            }
        }
        if (config.Dbms == Dbms.SQLServer && !options.Offline)
        {
            report.Info("Indexes are created online. Editions without online index operations stop; use /offline only in a maintenance window.");
        }

        var standaloneIndex = options.BinarySizeOnly || options.SitePermissionOnly;
        IReadOnlyList<Site> sites;
        IReadOnlyList<ExistingIndex> existing = [];
        await using var database = options.SitesFile == null ? new Database(config, options.Offline, options.LockTimeout) : null;
        if (database != null)
        {
            await database.Open(ct);
            if (options.Action == "apply")
            {
                await database.AcquireLock(ct);
            }

            sites = standaloneIndex ? [] : await database.ReadSites(ct);
            existing = await database.ReadIndexes(ct, options.BinarySizeOnly, options.SitePermissionOnly);
        }
        else
        {
            sites = Json.ReadSites(await File.ReadAllTextAsync(options.SitesFile!, ct));
        }

        var analysis = options switch
        {
            { BinarySizeOnly: true } => new Analysis([BinarySizePlanner.Candidate], []),
            { SitePermissionOnly: true } => new Analysis([SitePermissionPlanner.Candidate], []),
            _ => RecordIdLookupPlanner.Complete(
                new Planner(config.Dbms, options.MinRecords, options.IncludeFilters, options.MysqlPrefix, options.IncludePeriodCalendars).Analyze(sites),
                sites)
        };
        var dashboards = options.IncludeDashboardCalendars ? await database!.ReadDashboardSites(ct) : Array.Empty<Site>();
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
                extensions.AddRange(await database!.ReadAnalysisExtensions(ct));
            }
            var inspection = ExtensionInventory.Inspect(sites.Concat(dashboards).ToArray(), extensions);
            uncertainDashboardSites = inspection.UncertainSites;
            var scripts = ScriptQueryPlanner.Analyze(sites, config.Dbms, options.MinRecords, options.MysqlPrefix, inspection.UncertainSites);
            var mutations = ViewMutationPlanner.Analyze(sites, config.Dbms, options.MinRecords, options.MysqlPrefix, inspection.UncertainSites);
            analysis = RecordIdLookupPlanner.Complete(new(
                analysis.Indexes.Concat(scripts.Indexes).Concat(mutations.Indexes).ToArray(),
                analysis.Diagnostics.Concat(scripts.Diagnostics).Concat(mutations.Diagnostics).Concat(inspection.Diagnostics).ToArray()), sites);
            report.Result(ExtensionInventory.DescribeInputs(options.ExtensionPath != null, options.ExtensionsTable, extensions));
        }
        if (options.IncludeDashboardCalendars)
        {
            var dashboardPlan = DashboardCalendarPlanner.Analyze(dashboards, sites, config.Dbms, options.MinRecords, options.MysqlPrefix, options.IncludePeriodCalendars, uncertainDashboardSites);
            analysis = new(analysis.Indexes.Concat(dashboardPlan.Indexes).DistinctBy(i => i.Signature).ToArray(), analysis.Diagnostics.Concat(dashboardPlan.Diagnostics).ToArray());
            report.Result($"Dashboard inputs: {dashboards.Count} saved sites. Only common keys across explicit numeric target bases of saved Calendar parts are reviewed; runtime context is not covered.");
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
                await database.ValidateBinarySizeColumns(ct);
            }
            else if (options.SitePermissionOnly)
            {
                await database.ValidateSitePermissionColumns(ct);
            }
            else
            {
                await database.ValidateColumns(analysis.Indexes, ct);
            }
        }

        foreach (var d in analysis.Diagnostics.Concat(ServerScriptDiagnostics.Analyze(sites)))
        {
            report.Warn("SiteDiagnostic", $"Site {d.SiteId}: {d.Message}");
        }

        var changes = Reconciler.Plan(analysis.Indexes, existing, options.Prune, options.Force);
        var pending = changes.Count(c => c.Kind != ChangeKind.Keep);
        report.ShowListing = options.Action == "apply" && !options.Yes && pending > 0;
        foreach (var change in changes)
        {
            report.Result($"{change.Kind,-7} {change.Spec.Table,-7} {change.Name}");
        }

        report.Result($"Sites: {sites.Count}. Desired indexes: {analysis.Indexes.Count}. Pending operations: {pending}.");
        report.Field("sites", sites.Count);
        report.Field("desiredIndexes", analysis.Indexes.Count);
        report.Field("pendingOperations", pending);
        report.Field("changes", changes.Select(c => new { kind = c.Kind.ToString(), table = c.Spec.Table.ToString(), name = c.Name }).ToArray());
        report.Field("applied", false);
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
            await File.WriteAllTextAsync(options.Output, string.Join(Environment.NewLine, statements), ct);
            report.Ok("SQL plan exported.");
        }
        if (options.Action == "plan" || pending == 0)
        {
            return ExitCodeValues.Success;
        }

        if (!options.Yes && !Confirm(context, "Apply the listed changes? Type yes:", "Non-interactive apply requires --yes (/y)."))
        {
            return report.Fail(ExitCodeValues.Failure, "ConfirmationDeclined", "Cancelled. No changes were applied.");
        }
        await database!.Apply(changes, ct, standaloneIndex ? null : sites, options.BinarySizeOnly, options.SitePermissionOnly);
        report.Field("applied", true);
        report.Ok("Completed. Re-run plan to verify the current index configuration.");
        return ExitCodeValues.Success;
    }

    private static bool Confirm(CommandContext context, string question, string nonInteractive)
    {
        if (IsInputRedirected())
        {
            throw new UserError(nonInteractive);
        }

        context.Output.Progress(question);
        return context.Input.ReadLine() == "yes";
    }

    private static async Task<int> RunQueryStore(Options options, Configuration config, Report report, CancellationToken ct)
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
            report.Result($"Query Store: {cpuState}. Top CPU SELECT queries: {cpuCandidates.Count}.");
            var summaries = cpuCandidates.Select(c => c.Describe()).ToArray();
            foreach (var summary in summaries)
            {
                report.Result(summary);
            }

            report.Field("queryStoreState", cpuState.ToString());
            report.Field("candidateCount", summaries.Length);
            report.Field("candidates", summaries);
            if (options.Output is not null)
            {
                await File.WriteAllLinesAsync(options.Output,
                    new[] { "-- Query Store CPU review. Compare representative results, order, CPU and logical reads before tuning." }
                        .Concat(summaries.Select(summary => "-- " + summary)), ct);
                report.Ok("Query Store CPU review exported.");
            }

            return ExitCodeValues.Success;
        }

        var (state, candidates) = await database.ReadQueryStore(ct);
        report.Result($"Query Store: {state}. Row-goal review candidates: {candidates.Count}.");
        report.Info("Use representative parameters to verify results, reads and CPU before applying any hint.");
        foreach (var candidate in candidates)
        {
            report.Result(candidate.Describe());
        }

        report.Field("queryStoreState", state.ToString());
        report.Field("candidateCount", candidates.Count);
        report.Field("candidates", candidates.Select(c => c.Describe()).ToArray());
        if (options.Output != null)
        {
            var heading = "-- Query Store review. SQL templates are commented out. Validate and review each candidate separately.";
            await File.WriteAllLinesAsync(options.Output, new[] { heading }.Concat(candidates.Select(c => c.ReviewSql())), ct);
            report.Ok("Query Store review exported.");
        }

        return ExitCodeValues.Success;
    }

    private static async Task<int> RunViews(Options options, Configuration config, CommandContext context, Report report, CancellationToken ct)
    {
        await using var database = options.SitesFile == null ? new Database(config, options.Offline, options.LockTimeout) : null;
        var apply = options.Action.EndsWith("-apply", StringComparison.Ordinal);
        IReadOnlyList<Site> sites;
        IReadOnlyList<string> existing = [];
        if (database != null)
        {
            await database.Open(ct);
            if (apply)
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
        report.ShowListing = apply && !options.Yes;
        if (options.Exclusion is { IsEmpty: false } exclusion)
        {
            var parents = database != null ? await database.ReadSiteParents(ct) : Json.ReadSiteParents(await File.ReadAllTextAsync(options.SitesFile!, ct));
            targets = exclusion.Apply(sites, parents);
            report.Result($"Excluded sites: {sites.Count - targets.Count}.");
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
            report.Result($"{(existing.Contains(view.Name) ? "Update" : "Create"),-7} VIEW {view.ConsoleName} Columns: {view.Columns.Count}");
        }

        foreach (var name in drops)
        {
            report.Result("Drop    VIEW " + SiteView.ConsoleIdentifier(name));
        }

        report.Field("sites", sites.Count);
        report.Field("excludedSites", sites.Count - targets.Count);
        report.Field("changes", views.Select(v => new { kind = existing.Contains(v.Name) ? "Update" : "Create", name = v.Name, columns = (int?)v.Columns.Count })
            .Concat(drops.Select(n => new { kind = "Drop", name = n, columns = (int?)null })).ToArray());
        report.Field("applied", false);
        report.Info("SQL views expose database values. UI permissions, formatting, saved-view filters and row ordering are not reproduced.");
        if (choices)
        {
            report.Info("Choice views read SiteSettings at query time. Choice edits need no re-run; new columns and site renames do.");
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
            report.Ok("SQL view plan exported.");
        }
        if (!apply)
        {
            return ExitCodeValues.Success;
        }

        if (!options.Yes && !Confirm(context, "Apply the listed view changes? Type yes:", "Non-interactive view apply requires --yes (/y)."))
        {
            return report.Fail(ExitCodeValues.Failure, "ConfirmationDeclined", "Cancelled. No views were applied.");
        }
        await database!.ApplyViews(views, options.Prune, ct, sites, options.Force, choices);
        report.Field("applied", true);
        report.Ok("Site views completed.");
        return ExitCodeValues.Success;
    }
}
