using VehicleVision.PleasanterTools.Core.Cli;

namespace VehicleVision.PleasanterTools.IndexCreator;

/// <summary>
/// 製品群で共通の書式（<c>--名前</c>・<c>-名前</c>・<c>名前=値</c> など）と補完を、<see cref="Options"/> の前段に足す。
/// 今の書式（<c>/名前 値</c>）で受け付ける引数は、そのまま渡る。
/// </summary>
public static class CommonSyntax
{
    private const string ToolName = "index-creator";

    // 1 文字のオプション（/c・/f・/p）は長い名前が未定なので、解析の中だけの名前を置く（利用者の指定と補完には出さない）
    private const string HiddenPrefix = "opt-";

    // Core.Cli のコマンド名は _ で始められないので、解析の中だけ置き換える
    private const char ApplyMark = '_';
    private const string ApplyPrefix = "x-apply-";

    /// <summary>引数を、<see cref="Options.Parse"/> が受け付ける形にする。</summary>
    public static string[] Normalize(string[] args)
    {
        // 解析の中だけの名前を利用者が指定したときは、何もしない（今の誤りにする）
        if (args.Any(a => a.Contains(HiddenPrefix, StringComparison.OrdinalIgnoreCase)
            || a.StartsWith(ApplyPrefix, StringComparison.OrdinalIgnoreCase)))
        {
            return args;
        }

        var input = args.Length > 0 && args[0].StartsWith(ApplyMark)
            ? [ApplyPrefix + args[0][1..], .. args[1..]]
            : args;
        var output = CliCompat.Normalize(
            Tool("0", completion: false),
            input,
            a => Accepts(Restore(a)),
            option => "/" + (option.ShortName ?? option.Name),
            ["help"],
            ["--version"]);
        return Restore(output);
    }

    /// <summary><c>completion</c> コマンドの指定か。</summary>
    public static bool IsCompletion(string[] args) => CliCompat.IsCompletion(args);

    /// <summary>
    /// シェル補完のスクリプトを出し、終了コードを返す。
    /// 適用の操作（<c>_rds</c>・<c>_views</c>・<c>_choice-lists</c>）は、候補に出さない。
    /// </summary>
    public static Task<int> RunCompletionAsync(string[] args, TextWriter stdout, TextWriter stderr) =>
        CliCompat.RunCompletionAsync(Tool("0", completion: true), args, stdout, stderr);

    private static string[] Restore(string[] args) =>
        args.Length > 0 && args[0].StartsWith(ApplyPrefix, StringComparison.Ordinal)
            ? [ApplyMark + args[0][ApplyPrefix.Length..], .. args[1..]]
            : args;

    private static bool Accepts(string[] args)
    {
        try
        {
            Options.Parse(args);
            return true;
        }
        catch (UserError)
        {
            return false;
        }
    }

    private static ToolSpec Tool(string version, bool completion)
    {
        OptionSpec[] options =
        [
            Flag("yes", "Apply without an interactive prompt.") with { ShortName = "y" },
            Flag(HiddenPrefix + "c", "Inspect only.") with { ShortName = "c" },
            Flag(HiddenPrefix + "f", "Rebuild indexes or changed view columns.") with { ShortName = "f" },
            Directory(HiddenPrefix + "p", "Pleasanter application folder.") with { ShortName = "p" },
            Flag("cpu", "Query Store: rank SELECT queries by total CPU time."),
            Flag("prune", "Remove obsolete IndexCreator indexes and views."),
            Flag("offline", "Allow blocking index operations."),
            Flag("include-filter-columns", "Include filter controls."),
            Flag("include-script-queries", "Plan resolved script queries for review."),
            Flag("extensions-table", "Inspect the live Extensions table."),
            Flag("include-site-delta", "Include the shared Sites index."),
            Flag("site-permissions", "Only the Sites inheritance index."),
            Flag("binary-size", "Only the shared Binaries index."),
            Flag("include-period-calendars", "Review interval Calendar candidates."),
            Flag("include-dashboard-calendars", "Review saved Dashboard Calendar targets."),
            Directory("sites", "Offline plan from a sites.json file."),
            Directory("output", "Export the inspected operation plan."),
            Directory("extension-path", "Inspect extension files recursively."),
            Value("dbms", "Database type.") with { Values = ["SQLServer", "PostgreSQL", "MySQL"] },
            Value("schema", "Override the database schema."),
            Value("min-records", "Minimum records per site."),
            Value("mysql-prefix", "TEXT prefix length."),
            Value("lock-timeout", "Maximum lock wait per DDL."),
            Value("exclude-tree", "Views: skip these sites and their descendants."),
            Value("exclude-site", "Views: skip only these sites."),
            Value("names", "Views: column names.") with { Values = ["label", "column"] },
        ];
        if (completion)
        {
            options = [.. options.Where(o => !o.Name.StartsWith(HiddenPrefix, StringComparison.Ordinal))];
        }

        List<CommandSpec> commands =
        [
            new("plan", "Plan indexes (read-only).", options),
            new("views", "Plan per-site SQL views.", options),
            new("choice-lists", "Plan fixed choice master views.", options),
            new("query-store", "Review SQL Server row-goal candidates.", options),
        ];
        if (!completion)
        {
            commands.Add(new(ApplyPrefix + "rds", "Apply indexes.", options));
            commands.Add(new(ApplyPrefix + "views", "Apply per-site SQL views.", options));
            commands.Add(new(ApplyPrefix + "choice-lists", "Apply choice master views.", options));
        }

        return new(ToolName, "Pleasanter index management.", version, commands);
    }

    private static OptionSpec Flag(string name, string description) => new() { Name = name, Description = description };

    private static OptionSpec Value(string name, string description) =>
        new() { Name = name, Description = description, Kind = OptionKind.Value };

    private static OptionSpec Directory(string name, string description) =>
        Value(name, description) with { ValueCompletion = OptionValueCompletion.File };
}
