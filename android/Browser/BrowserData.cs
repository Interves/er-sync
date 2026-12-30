using System.Text.Json;
using System.Text.Json.Serialization;
using Android.Content;
using Android.Provider;
using Docs = Android.Provider.DocumentsContract;
using Uri = Android.Net.Uri;

namespace Berry;

// SAF document IDs in general are opaque. Only Android's local ExternalStorage
// provider, also used by SafStore, has the volume:path format used here.
internal sealed record BrowserPlace(string Tree, string Id)
{
    public static bool Local(Uri uri) => uri.Scheme == "content" &&
        uri.Authority == "com.android.externalstorage.documents" && Docs.IsTreeUri(uri);

    public static BrowserPlace Root(Uri tree) => new(tree.ToString()!, Docs.GetTreeDocumentId(tree)!);
    public Uri Document() => Docs.BuildDocumentUriUsingTree(Uri.Parse(Tree)!, Id)!;
    public string Label() => Id.Replace("primary:", "内部存储 / ").Replace(":", " / ").TrimEnd(' ', '/');

    public IEnumerable<BrowserPlace> Trail()
    {
        var root = Root(Uri.Parse(Tree)!);
        yield return root;
        if (Id == root.Id) yield break;
        var prefix = root.Id.EndsWith(':') ? root.Id : root.Id + "/";
        if (!Id.StartsWith(prefix, StringComparison.Ordinal)) yield break;
        for (int i = prefix.Length; i < Id.Length; i++)
            if (Id[i] == '/') yield return new BrowserPlace(Tree, Id[..i]);
        yield return this;
    }
}

internal sealed record BrowserAnchor(string Key, string Id, int Index, int Top, string? Tree = null);

internal sealed class BrowserMemory
{
    public List<string> RootOrder { get; set; } = [];
    public List<BrowserPlace> Favorites { get; set; } = [];
    public List<BrowserPlace> Recent { get; set; } = [];
    public Dictionary<string, BrowserPlace> Last { get; set; } = [];
    public Dictionary<string, int> Order { get; set; } = [];
    public Dictionary<string, int> Filter { get; set; } = [];
    public List<BrowserAnchor> Positions { get; set; } = [];

    // SAF is the source of truth. It does not guarantee the order of grants.
    public BrowserPlace[] Reconcile(Context context, BrowserPlace[] grants)
    {
        var available = grants.ToDictionary(p => p.Tree, StringComparer.Ordinal);
        var order = RootOrder.Where(available.ContainsKey).Concat(available.Keys).Distinct().ToList();
        bool changed = !RootOrder.SequenceEqual(order);
        RootOrder = order;
        changed |= Favorites.RemoveAll(p => !available.ContainsKey(p.Tree)) > 0;
        changed |= Recent.RemoveAll(p => !available.ContainsKey(p.Tree)) > 0;
        foreach (var entry in Last.Where(p => !available.ContainsKey(p.Value.Tree)).ToArray())
            changed |= Last.Remove(entry.Key);
        // Legacy anchors carry only the child document id. Keep them only when
        // the child is still within an authorized local storage tree.
        changed |= Positions.RemoveAll(p => p.Tree != null ? !available.ContainsKey(p.Tree) :
            !grants.Any(g => p.Id.StartsWith(g.Id.EndsWith(':') ? g.Id : g.Id + "/", StringComparison.Ordinal))) > 0;
        if (changed) Save(context);
        return order.Select(tree => available[tree]).ToArray();
    }

    public void Visit(string purpose, BrowserPlace place)
    {
        Last[purpose] = place;
        Recent.Remove(place);
        Recent.Insert(0, place);
        if (Recent.Count > 12) Recent.RemoveAt(12);
    }

    public void Remember(BrowserAnchor anchor)
    {
        Positions.RemoveAll(x => x.Key == anchor.Key);
        Positions.Insert(0, anchor);
        if (Positions.Count > 96) Positions.RemoveAt(96);
    }

    static ISharedPreferences Preferences(Context context) =>
        context.GetSharedPreferences("browser", FileCreationMode.Private)!;

    public static BrowserMemory Load(Context context)
    {
        try
        {
            var text = Preferences(context).GetString("state", null);
            if (text != null) return JsonSerializer.Deserialize(text, BrowserJson.Default.BrowserMemory) ?? new();
        }
        catch (JsonException) { /* Losing UI history must not affect document permissions. */ }
        return new();
    }

    public void Save(Context context) => Preferences(context).Edit()!
        .PutString("state", JsonSerializer.Serialize(this, BrowserJson.Default.BrowserMemory))!.Apply();
}

[JsonSerializable(typeof(BrowserMemory))]
internal partial class BrowserJson : JsonSerializerContext { }

internal sealed record BrowserItem(string Id, string Name, bool Directory, long Size, long Modified)
{
    public string Extension => Path.GetExtension(Name).TrimStart('.').ToLowerInvariant();

    public int Category => Extension switch
    {
        "txt" or "md" or "log" or "json" or "csv" or "xml" or "ini" or "yaml" or "html" => 1,
        "epub" or "pdf" or "doc" or "docx" or "ppt" or "pptx" or "xls" or "xlsx" or "mobi" => 2,
        "jpg" or "jpeg" or "gif" or "png" or "heic" or "webp" or "bmp" or "svg" => 3,
        "mp3" or "mp4" or "wav" or "flac" or "ogg" or "m4a" or "mkv" or "mov" or "avi" => 4,
        "zip" or "7z" or "rar" or "tar" or "gz" or "xz" => 5,
        _ => 6
    };

    public string Details()
    {
        var type = Directory ? "文件夹" : Extension.Length > 0 ? Extension.ToUpperInvariant() : "文件";
        if (!Directory && Size >= 0)
        {
            string[] units = ["B", "KB", "MB", "GB", "TB"];
            double n = Size;
            int i = 0;
            while (n >= 1024 && i < units.Length - 1) { n /= 1024; i++; }
            type += $"  ·  {n:0.##} {units[i]}";
        }
        if (Modified is > 0 and < 253402300800000)
            type += "  ·  " + DateTimeOffset.FromUnixTimeMilliseconds(Modified).LocalDateTime.ToString("yyyy/MM/dd HH:mm");
        return type;
    }
}

internal sealed record BrowserListing(List<BrowserItem> Items, bool CanCreate, int Skipped)
{
    public static BrowserListing Read(ContentResolver resolver, BrowserPlace place, bool foldersOnly, CancellationToken stop)
    {
        const string directory = "vnd.android.document/directory";
        using var here = place.Document();
        using var info = resolver.Query(here, ["mime_type", "flags"], null, null, null);
        if (info?.MoveToFirst() != true || info.GetString(0) != directory) throw new IOException();
        var create = ((DocumentContractFlags)info.GetInt(1) & DocumentContractFlags.DirSupportsCreate) != 0;
        stop.ThrowIfCancellationRequested();

        using var children = Docs.BuildChildDocumentsUriUsingTree(Uri.Parse(place.Tree)!, place.Id);
        using var rows = resolver.Query(children!, ["document_id", "_display_name", "mime_type", "flags", "_size", "last_modified"], null, null, null)
            ?? throw new IOException();
        var result = new List<BrowserItem>();
        int skipped = 0;
        while (rows.MoveToNext())
        {
            stop.ThrowIfCancellationRequested();
            if (rows.GetString(0) is not { Length: > 0 } id || rows.GetString(1) is not { Length: > 0 } name) continue;
            bool folder = rows.GetString(2) == directory;
            if (foldersOnly && !folder) continue;
            var flags = (DocumentContractFlags)rows.GetInt(3);
            if (!folder && ((flags & DocumentContractFlags.SupportsWrite) == 0 ||
                (flags & DocumentContractFlags.VirtualDocument) != 0 ||
                OperatingSystem.IsAndroidVersionAtLeast(29) && (flags & DocumentContractFlags.Partial) != 0))
            {
                skipped++;
                continue;
            }
            result.Add(new(id, name, folder, rows.IsNull(4) ? -1 : rows.GetLong(4), rows.IsNull(5) ? 0 : rows.GetLong(5)));
        }
        return new(result, create, skipped);
    }

    public List<BrowserItem> Sorted(int order)
    {
        var groups = Items.OrderByDescending(f => f.Directory);
        var names = StringComparer.CurrentCultureIgnoreCase;
        var sorted = order switch
        {
            1 => groups.ThenByDescending(f => f.Name, names),
            2 => groups.ThenByDescending(f => f.Modified),
            3 => groups.ThenBy(f => f.Modified),
            4 => groups.ThenByDescending(f => f.Size),
            5 => groups.ThenBy(f => f.Size),
            _ => groups
        };
        return sorted.ThenBy(f => f.Name, names).ToList();
    }
}
