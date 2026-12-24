using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VehicleVision.PleasanterTools.IndexCreator;

public enum Dbms { SQLServer, PostgreSQL, MySQL }
public sealed record Site(long SiteId, string ReferenceType, JsonElement SiteSettings, long RecordCount, string Title = "");
public sealed record Key(string Column, bool Desc = false, int Prefix = 0, bool Pattern = false)
{
    public string Signature => $"{Column}:{(Desc ? "D" : "A")}:{Prefix}:{Pattern}";
}
public sealed record IndexSpec(string Table, IReadOnlyList<Key> Keys, long SiteId = 1)
{
    public const string Prefix = "IX_vvplic_";
    internal string? ManagementPurpose { get; init; }
    public string Signature => Table + "|" + string.Join("|", Keys.Select(k => k.Signature));
    public string Name
    {
        get
        {
            var prefix = Prefix + Table + "_" + SiteId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "_";
            var purpose = ManagementPurpose ?? Keys.FirstOrDefault(k => k.Column != "SiteId")?.Column ?? "SiteId";
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Signature)))[..16];
            return prefix + purpose[..Math.Min(purpose.Length, 63 - prefix.Length - 17)] + "_" + hash;
        }
    }
    public bool Covers(IndexSpec other) => Table == other.Table && Keys.Count >= other.Keys.Count && Keys.Take(other.Keys.Count).SequenceEqual(other.Keys);
    public static bool IsManaged(string table, string name) => name.Length <= 63 &&
        (table switch
        {
            "Binaries" => name == BinarySizePlanner.Candidate.Name,
            "Sites" => name == SitePermissionPlanner.Candidate.Name || Regex.IsMatch(name, "^" + Prefix + "Sites_0_TenantId_[0-9a-f]{16}$", RegexOptions.CultureInvariant),
            "Results" or "Issues" or "Wikis" => Regex.IsMatch(name, "^" + Prefix + Regex.Escape(table) + "_[1-9][0-9]{0,18}_[A-Za-z0-9]+_[0-9a-f]{16}$", RegexOptions.CultureInvariant),
            _ => false
        });
}
public sealed record ExistingIndex(string Table, string Name, IReadOnlyList<Key> Keys, bool Valid = true, bool Plain = true)
{
    public IndexSpec Spec => new(Table, Keys);
    public IReadOnlyList<string> IncludedColumns { get; init; } = [];
    public bool Managed => IndexSpec.IsManaged(Table, Name);
    public bool Covers(IndexSpec desired) => desired.Table == "Binaries"
        ? BinarySizePlanner.Covers(this, desired)
        : Spec.Covers(desired);
}
public sealed record Diagnostic(long SiteId, string Message);
public sealed record Analysis(IReadOnlyList<IndexSpec> Indexes, IReadOnlyList<Diagnostic> Diagnostics);
public enum ChangeKind { Create, Keep, Repair, Drop }
public sealed record Change(ChangeKind Kind, IndexSpec Spec, string Name);
public static class Reconciler
{
    public static IReadOnlyList<Change> Plan(IReadOnlyList<IndexSpec> desired, IReadOnlyList<ExistingIndex> existing, bool prune, bool force = false)
    {
        var changes = new List<Change>();
        var retained = new HashSet<string>(StringComparer.Ordinal);
        foreach (var spec in desired)
        {
            var same = existing.FirstOrDefault(e => e.Table == spec.Table && e.Name == spec.Name);
            if (same != null)
            {
                if (!same.Plain || same.Spec.Signature != spec.Signature ||
                    ((spec.Table == "Binaries" || spec.Name == SitePermissionPlanner.Candidate.Name) && same.IncludedColumns.Count != 0))
                {
                    throw new UserError("A managed index name has a conflicting definition. No changes were applied.");
                }

                retained.Add(same.Name);
                changes.Add(new(same.Valid && !force ? ChangeKind.Keep : ChangeKind.Repair, spec, same.Name));
                continue;
            }
            // prune しない場合は既存の管理索引も代替にできる。prune 時は削除される古い索引に依存しない。
            var cover = existing.FirstOrDefault(e => (!e.Managed || !prune && !force) && e.Plain && e.Valid && e.Covers(spec));
            changes.Add(new(cover == null ? ChangeKind.Create : ChangeKind.Keep, spec, cover?.Name ?? spec.Name));
        }
        if (prune)
        {
            foreach (var old in existing.Where(e => e.Managed && !retained.Contains(e.Name)))
            {
                changes.Add(new(ChangeKind.Drop, old.Spec, old.Name));
            }
        }

        return changes;
    }
}
public sealed class UserError(string message) : Exception(message);
public static class Json
{
    public static JsonElement Parse(string text) => JsonDocument.Parse(text).RootElement.Clone();
    public static JsonElement Get(this JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;
    public static string Text(this JsonElement e) => e.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? "" : e.ToString();
    public static bool TryInteger(this JsonElement e, out long value)
    {
        value = 0;
        return e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out value);
    }
    public static bool Bool(this JsonElement e) => e.ValueKind == JsonValueKind.True;
    public static IEnumerable<JsonElement> Array(this JsonElement e) => e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : [];
    public static IEnumerable<JsonProperty> Props(this JsonElement e) => e.ValueKind == JsonValueKind.Object ? e.EnumerateObject() : [];
    public static JsonElement Object(this JsonElement e) => e.ValueKind == JsonValueKind.String ? Parse(e.GetString()!) : e;
    public static void ValidateSettings(JsonElement settings)
    {
        if (settings.ValueKind != JsonValueKind.Object)
        {
            throw new UserError("SiteSettings must be a JSON object.");
        }

        foreach (var name in new[] { "Views", "Columns", "Links", "Summaries", "GridColumns", "FilterColumns", "RelatingColumns", "DashboardParts", "ServerScripts" })
        {
            var value = settings.Get(name);
            if (value.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Array))
            {
                throw new UserError("A SiteSettings collection has an invalid shape. No changes were applied.");
            }
        }
        foreach (var v in settings.Get("Views").Array())
        {
            ValidateView(v);
        }

        foreach (var link in settings.Get("Links").Array())
        {
            if (link.ValueKind != JsonValueKind.Object)
            {
                throw new UserError("A link must be a JSON object. No changes were applied.");
            }

            if (link.Get("View").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            {
                ValidateView(link.Get("View"));
            }
        }
        var editor = settings.Get("EditorColumnHash");
        if (editor.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Object)
            || editor.Props().Any(p => p.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Array) || p.Value.Array().Any(c => c.ValueKind != JsonValueKind.String)))
        {
            throw new UserError("EditorColumnHash has an invalid shape. No changes were applied.");
        }

        foreach (var relation in settings.Get("RelatingColumns").Array())
        {
            if (relation.ValueKind != JsonValueKind.Object || relation.Get("Columns").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Array)
                || relation.Get("Columns").Array().Any(c => c.ValueKind != JsonValueKind.String))
            {
                throw new UserError("RelatingColumns has an invalid shape. No changes were applied.");
            }
        }
    }
    public static void ValidateView(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.Object)
        {
            throw new UserError("A view must be a JSON object.");
        }

        foreach (var name in new[] { "DefaultMode", "CalendarFromTo" })
        {
            if (v.Get(name).ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.String))
            {
                throw new UserError("Calendar view metadata has an invalid shape. No changes were applied.");
            }
        }

        foreach (var name in new[] { "ColumnFilterHash", "ColumnSorterHash", "ColumnFilterSearchTypes", "ColumnFilterExpressions" })
        {
            if (v.Get(name).ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Object))
            {
                throw new UserError("A view dictionary has an invalid shape. No changes were applied.");
            }
        }

        foreach (var name in new[] { "ColumnFilterNegatives" })
        {
            if (v.Get(name).ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Array))
            {
                throw new UserError("A view collection has an invalid shape. No changes were applied.");
            }
        }
    }
    public static IReadOnlyList<Site> ReadSites(string text)
    {
        var root = Parse(text);
        if (root.ValueKind != JsonValueKind.Array)
        {
            throw new UserError("The sites input must be a JSON array.");
        }

        var sites = new List<Site>();
        foreach (var row in root.EnumerateArray())
        {
            var table = row.Get("ReferenceType").Text();
            if (table is not ("Results" or "Issues" or "Wikis"))
            {
                continue;
            }

            if (!row.Get("SiteId").TryGetInt64(out var id) || id <= 0 || !row.Get("RecordCount").TryGetInt64(out var count) || count < 0)
            {
                throw new UserError("Each site requires a positive SiteId and a non-negative RecordCount.");
            }

            var settings = row.Get("SiteSettings").Object();
            ValidateSettings(settings);
            sites.Add(new(id, table, settings, count, row.Get("Title").Text()));
        }
        if (sites.Select(s => s.SiteId).Distinct().Count() != sites.Count)
        {
            throw new UserError("Duplicate SiteId in input.");
        }

        return sites;
    }
    // フォルダを含む全サイトの親子関係。ParentId が省略された行は最上位として扱う。
    public static IReadOnlyDictionary<long, long> ReadSiteParents(string text)
    {
        var parents = new Dictionary<long, long>();
        foreach (var row in Parse(text).EnumerateArray())
        {
            if (row.Get("SiteId") is { ValueKind: JsonValueKind.Number } site && site.TryGetInt64(out var id)
                && !parents.TryAdd(id, row.Get("ParentId") is { ValueKind: JsonValueKind.Number } p && p.TryGetInt64(out var parent) ? parent : 0))
            {
                throw new UserError("Duplicate SiteId in input.");
            }
        }

        return parents;
    }
}
// View の対象から外すサイト。Trees は指定したサイト（通常はフォルダ）とその配下すべて、Sites は指定したサイトだけ。
public sealed record SiteExclusion(IReadOnlySet<long> Trees, IReadOnlySet<long> Sites)
{
    public static readonly SiteExclusion None = new(new HashSet<long>(), new HashSet<long>());
    public bool IsEmpty => Trees.Count == 0 && Sites.Count == 0;
    public IReadOnlyList<Site> Apply(IReadOnlyList<Site> sites, IReadOnlyDictionary<long, long> parents)
    {
        if (Trees.Concat(Sites).Any(id => !parents.ContainsKey(id)))
        {
            throw new UserError("An excluded SiteId does not exist. No views were applied.");
        }

        bool InTree(long id)
        {
            var visited = new HashSet<long>();
            for (var current = id; current > 0 && visited.Add(current); current = parents.GetValueOrDefault(current))
            {
                if (Trees.Contains(current))
                {
                    return true;
                }
            }

            return false;
        }
        return sites.Where(s => !Sites.Contains(s.SiteId) && !InTree(s.SiteId)).ToArray();
    }
}
