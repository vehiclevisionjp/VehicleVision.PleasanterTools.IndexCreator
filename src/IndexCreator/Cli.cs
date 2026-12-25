using System.Text.RegularExpressions;
using VehicleVision.PleasanterTools.Core.Cli;

namespace VehicleVision.PleasanterTools.IndexCreator;

/// <summary>Core.Cli へ渡すコマンドとオプションの定義。</summary>
public static partial class Cli
{
    public const string ToolName = "index-creator";

    // Core.Cli のコマンド名は _ で始められないので、解析の中だけ同じ長さの名前に置き換える（ヘルプの桁がずれない）
    private static readonly (string Name, string Alias)[] ApplyCommands =
        [("_rds", "xrds"), ("_views", "xviews"), ("_choice-lists", "xchoice-lists")];

    // これまでも受け付けていた操作の別名（ヘルプと補完には出さない）
    private static readonly (string Name, string Command)[] OtherNames =
        [("apply", "xrds"), ("views-apply", "xviews"), ("views-choices", "choice-lists"), ("views-choices-apply", "xchoice-lists")];

    public static ToolSpec Tool { get; } = Create(typeof(Cli).Assembly.GetName().Version!.ToString(3));

    /// <summary>解析の中だけの名前を、利用者が使う操作名へ戻す。</summary>
    public static string Unalias(string text) =>
        AliasPattern().Replace(text, m => ApplyCommands.First(c => c.Alias == m.Value).Name);

    /// <summary>先頭の操作名を、解析の中だけの名前へ置き換える。</summary>
    public static string[] Alias(string[] args)
    {
        var result = args.ToArray();
        var index = CommandIndex(result, 0);
        if (index >= 0 && result[index].Equals("help", StringComparison.OrdinalIgnoreCase))
        {
            index = CommandIndex(result, index + 1);
        }

        if (index >= 0)
        {
            foreach (var (name, other) in OtherNames)
            {
                if (result[index].Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    result[index] = other;
                    return result;
                }
            }

            foreach (var (name, alias) in ApplyCommands)
            {
                if (result[index].Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    result[index] = alias;
                    break;
                }

                // 解析の中だけの名前は、利用者の指定としては受け付けない（未知のコマンドにする）
                if (result[index].Equals(alias, StringComparison.OrdinalIgnoreCase))
                {
                    result[index] = "_" + result[index];
                    break;
                }
            }
        }

        return result;
    }

    /// <summary>ログを作らない <c>completion</c> の指定か。</summary>
    public static bool IsCompletion(string[] args)
    {
        var index = CommandIndex(args, 0);
        return index >= 0 && args[index].Equals(CompletionCommand.Name, StringComparison.OrdinalIgnoreCase);
    }

    // コマンドより前に置けるのは、値を取らない共通のオプションだけ
    private static int CommandIndex(string[] args, int start)
    {
        for (var i = start; i < args.Length; i++)
        {
            if (args[i].Length == 0 || args[i][0] is not ('-' or '/'))
            {
                return i;
            }
        }

        return -1;
    }

    private static ToolSpec Create(string version)
    {
        var path = Directory("path", "Pleasanter application folder (not Parameters).", "DIR") with { ShortName = "p" };
        var check = Flag("check", "Inspect only; never modify the database.") with { ShortName = "c" };
        var dbms = Value("dbms", "Database type. Environment: INDEX_CREATOR_DBMS.", "DBMS") with { Values = ["SQLServer", "PostgreSQL", "MySQL"] };
        var output = Directory("output", "Export the inspected operation plan.", "FILE");
        OptionSpec[] shared =
        [
            path,
            check,
            Flag("force", "Rebuild indexes or changed PostgreSQL view columns.") with { ShortName = "f" },
            dbms,
            Value("schema", "Override the database schema. Environment: INDEX_CREATOR_SCHEMA.", "NAME"),
            Directory("sites", "Offline plan only; requires --dbms.", "FILE"),
            output,
            Value("min-records", "Minimum records per site (default: 10000).", "COUNT"),
            Value("mysql-prefix", "TEXT prefix length, 1-191 (default: 100).", "N"),
            Value("lock-timeout", "Maximum lock wait seconds per DDL (default: 5).", "SECONDS"),
            Flag("prune", "Remove obsolete IndexCreator indexes and views."),
            Flag("offline", "Allow blocking index operations (maintenance window)."),
            Flag("include-filter-columns", "Include filter controls."),
        ];
        OptionSpec[] indexes =
        [
            .. shared,
            Flag("include-site-delta", "Include the shared Sites(TenantId,UpdatedTime) index."),
            Flag("site-permissions", "Only the Sites inheritance index (SQL Server)."),
            Flag("binary-size", "Only the shared Binaries(TenantId,Size) index."),
            Flag("include-period-calendars", "Review interval Calendar branch candidates (plan only)."),
            Flag("include-dashboard-calendars", "Review saved Dashboard Calendar targets (live plan only)."),
            Flag("include-script-queries", "Plan resolved script queries for review (plan only; no prune)."),
            Directory("extension-path", "Inspect extension files recursively.", "DIR"),
            Flag("extensions-table", "Inspect the live Extensions table."),
        ];
        OptionSpec[] choices =
        [
            .. shared,
            Value("exclude-tree", "Skip these sites and every site below them.", "IDS"),
            Value("exclude-site", "Skip only these sites.", "IDS"),
        ];
        OptionSpec[] views =
        [
            .. choices,
            Value("names", "View column names (default: label).", "MODE") with { Values = ["label", "column"] },
        ];
        List<CommandSpec> commands =
        [
            new("plan", "Plan indexes (read-only).", indexes),
            new("xrds", "Create or update indexes.", [.. indexes, StandardOptions.Yes]),
            new("views", "Plan per-site SQL views.", views),
            new("xviews", "Create or update per-site SQL views.", [.. views, StandardOptions.Yes]),
            new("choice-lists", "Plan fixed choice master views.", choices),
            new("xchoice-lists", "Create or update choice master views.", [.. choices, StandardOptions.Yes]),
            new("query-store", "Review SQL Server row-goal candidates (read-only).",
                [path, dbms, output, check, Flag("cpu", "Rank SELECT queries by total CPU time.")]),
            CompletionCommand.Spec,
        ];
        return new(ToolName,
            "Pleasanter index management. The connection string is read from INDEX_CREATOR_CONNECTION_STRING or Rds.json.",
            version, commands, [StandardOptions.Json]);
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9_-])(xrds|xviews|xchoice-lists)(?![A-Za-z0-9_-])")]
    private static partial Regex AliasPattern();

    private static OptionSpec Flag(string name, string description) => new() { Name = name, Description = description };

    private static OptionSpec Value(string name, string description, string valueName) =>
        new() { Name = name, Description = description, Kind = OptionKind.Value, ValueName = valueName };

    private static OptionSpec Directory(string name, string description, string valueName) =>
        Value(name, description, valueName) with { ValueCompletion = OptionValueCompletion.File };
}
