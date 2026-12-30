using System.IO;

namespace Berry;

public enum ListSort { Original, NameAsc, NameDesc, Recent, Largest, Group, Manual }
public enum BatchAction { Sync, AutoOn, AutoOff, Unbind }

// Immutable view settings. Only category names and membership are eligible for exchange.
public sealed class Organizer
{
    const int Format = 0x42534f31;
    const int ExtendedFormat = 0x42534f32;
    const int CategorySyncFormat = 0x42534f33;
    readonly Dictionary<string, (bool Pin, string Group)> labels = new();
    readonly HashSet<string> categories = new(StringComparer.Ordinal);
    readonly Dictionary<string, int> ranks = new();
    readonly Dictionary<string, CategoryStamp> stamps = new();
    internal string[] ExplicitCategories => categories.ToArray();
    internal CategoryStamp? Stamp(string id) => stamps.TryGetValue(id, out var stamp) ? stamp : null;
    internal bool HasManualOrder => ranks.Count != 0;
    public ListSort Sort { get; }
    public bool Pinned(string id) => labels.TryGetValue(id, out var value) && value.Pin;
    public string Group(string id) => labels.TryGetValue(id, out var value) ? value.Group : "";
    public string[] Groups(IEnumerable<Row> rows) => categories.Concat(rows.Select(r => Group(r.Id)).Where(g => g != "")).Distinct().OrderBy(g => g).ToArray();
    public static string Label(ListSort sort) => sort switch
    {
        ListSort.NameAsc => "名称 ↑", ListSort.NameDesc => "名称 ↓", ListSort.Recent => "最近修改",
        ListSort.Largest => "大文件优先", ListSort.Group => "按分类", ListSort.Manual => "手动排序", _ => "添加顺序"
    };

    public Row[] Order(IEnumerable<Row> rows)
    {
        var pinned = rows.OrderByDescending(r => Pinned(r.Id));
        return (Sort switch
        {
            ListSort.NameAsc => pinned.ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase),
            ListSort.NameDesc => pinned.ThenByDescending(r => r.Name, StringComparer.CurrentCultureIgnoreCase),
            ListSort.Recent => pinned.ThenByDescending(r => Math.Max(r.PcTime, r.PhoneTime)),
            ListSort.Largest => pinned.ThenByDescending(r => Math.Max(r.PcSize, r.PhoneSize)),
            ListSort.Group => pinned.ThenBy(r => Group(r.Id) == "").ThenBy(r => Group(r.Id)).ThenBy(r => r.Name),
            ListSort.Manual => pinned.ThenBy(r => ranks.TryGetValue(r.Id, out int rank) ? rank : int.MaxValue),
            _ => pinned
        }).ToArray();
    }

    internal Organizer(string path)
    {
        if (!File.Exists(path)) return;
        try
        {
            using var reader = new BinaryReader(File.OpenRead(path));
            int format = reader.ReadInt32();
            if (format != Format && format != ExtendedFormat && format != CategorySyncFormat) return;
            var sort = (ListSort)reader.ReadByte();
            if (!Enum.IsDefined(typeof(ListSort), sort)) return;
            if (format != Format)
            {
                int Count()
                {
                    int n = reader.ReadInt32();
                    if (n < 0 || n > reader.BaseStream.Length - reader.BaseStream.Position) throw new InvalidDataException();
                    return n;
                }
                int count = Count();
                for (int i = 0; i < count; i++)
                {
                    string name = reader.ReadString();
                    if (name.Length == 0 || !ValidGroup(name) || !categories.Add(name)) throw new InvalidDataException();
                }
                count = Count();
                for (int i = 0; i < count; i++)
                {
                    string id = reader.ReadString();
                    if (!Catalog.Hex(id, 32) || ranks.ContainsKey(id)) throw new InvalidDataException();
                    ranks[id] = i;
                }
                if (format == CategorySyncFormat)
                {
                    count = Count();
                    for (int i = 0; i < count; i++)
                    {
                        string id = reader.ReadString();
                        string pair = reader.ReadString();
                        var clock = CategoryClock.Read(reader);
                        if (id.Length != 32 || pair.Length != 64 || !Catalog.Hex(id, 32) || !Catalog.Hex(pair, 64) || stamps.ContainsKey(id)) throw new InvalidDataException();
                        stamps.Add(id, new CategoryStamp(pair, clock));
                    }
                }
            }
            while (reader.BaseStream.Position < reader.BaseStream.Length)
            {
                string id = reader.ReadString();
                bool pin = reader.ReadBoolean();
                string group = reader.ReadString();
                if (!Catalog.Hex(id, 32) || !ValidGroup(group))
                    throw new InvalidDataException();
                labels[id] = (pin, group);
            }
            Sort = sort;
        }
        catch (Exception) { labels.Clear(); categories.Clear(); ranks.Clear(); stamps.Clear(); } // Invalid preferences must not prevent access to the catalog.
    }

    internal static bool ValidGroup(string name) => name.Length <= 32 && !name.Any(char.IsControl);

    internal Organizer(Organizer current, Row[] active, HashSet<string> ids, bool? pin, string? group, ListSort? sort,
        string? category, string[]? order, Func<string, CategoryStamp?, CategoryStamp?>? onEdit = null,
        Dictionary<string, CategoryValue>? adopted = null, string[]? knownCategories = null)
    {
        Sort = sort ?? current.Sort;
        if (!Enum.IsDefined(typeof(ListSort), Sort)) throw new ArgumentOutOfRangeException(nameof(sort));
        group = group?.Trim();
        if (group != null && !ValidGroup(group)) throw new IOException("分类名称请使用不超过 32 个字符的单行文字");
        categories.UnionWith(current.categories);
        if (knownCategories != null) categories.UnionWith(knownCategories);
        if (category != null)
        {
            category = category.Trim();
            if (category.Length == 0 || !ValidGroup(category)) throw new IOException("分类名称请使用 1 至 32 个字符的单行文字");
            categories.Add(category);
        }
        if (order != null)
            for (int i = 0; i < order.Length; i++) ranks[order[i]] = i;
        foreach (var row in active)
        {
            string id = row.Id;
            bool selected = ids.Contains(id);
            bool pinned = selected && pin.HasValue ? pin.Value : current.Pinned(id);
            string name = selected && group != null ? group : current.Group(id);
            var stamp = current.Stamp(id);
            if (adopted != null && adopted.TryGetValue(id, out var value))
            {
                name = value.Group;
                stamp = new CategoryStamp(value.Pair, value.Clock);
            }
            else if (name != current.Group(id) && onEdit != null) stamp = onEdit(id, stamp);
            if (pinned || name != "") labels[id] = (pinned, name);
            if (stamp != null) stamps[id] = stamp;
            if (order == null && current.ranks.TryGetValue(id, out int rank)) ranks[id] = rank;
        }
    }

    internal void Save(string path)
    {
        string temp = path + ".new";
        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var writer = new BinaryWriter(file))
        {
            bool extended = stamps.Count != 0 || categories.Count != 0 || ranks.Count != 0 || Sort == ListSort.Manual;
            writer.Write(stamps.Count != 0 ? CategorySyncFormat : extended ? ExtendedFormat : Format);
            writer.Write((byte)Sort);
            if (extended)
            {
                writer.Write(categories.Count);
                foreach (var category in categories) writer.Write(category);
                writer.Write(ranks.Count);
                foreach (var rank in ranks.OrderBy(x => x.Value)) writer.Write(rank.Key);
                if (stamps.Count != 0)
                {
                    writer.Write(stamps.Count);
                    foreach (var item in stamps)
                    {
                        writer.Write(item.Key); writer.Write(item.Value.Pair); item.Value.Clock.Write(writer);
                    }
                }
            }
            foreach (var item in labels)
            {
                writer.Write(item.Key);
                writer.Write(item.Value.Pin);
                writer.Write(item.Value.Group);
            }
            writer.Flush();
            file.Flush(true);
        }
        if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
    }
}

public sealed partial class Engine
{
    readonly object organizationGate = new();
    volatile Organizer? organization;
    string OrganizationPath => Path.Combine(root, "organization.bin");
    public Organizer Organization
    {
        get
        {
            var value = organization;
            if (value != null) return value;
            lock (organizationGate) return organization ??= new Organizer(OrganizationPath);
        }
    }

    public Task SortAsync(ListSort sort) => SaveOrganization(Array.Empty<Row>(), null, null, sort);
    public Task OrganizeAsync(Row[] rows, bool? pinned = null, string? group = null, bool keepCategory = false) =>
        SaveOrganization(rows, pinned, group, null, category: keepCategory && !string.IsNullOrWhiteSpace(group) ? group : null);
    public Task CreateCategoryAsync(string name) => SaveOrganization(Array.Empty<Row>(), null, null, null, category: name);
    public Task MoveInListAsync(string[] scope, string source, string target, bool after) => MoveInListAsync(scope, [source], target, after);

    public Task MoveInListAsync(string[] scope, string[] sources, string target, bool after)
    {
        var slots = new HashSet<string>(scope);
        var moving = new HashSet<string>(sources);
        return SaveOrganization(Array.Empty<Row>(), null, null, ListSort.Manual, reorder: (settings, active) =>
        {
            var order = settings.Order(active).Select(r => r.Id).ToArray();
            bool pin = settings.Pinned(target);
            var selected = order.Where(id => slots.Contains(id) && settings.Pinned(id) == pin).ToList();
            var block = selected.Where(moving.Contains).ToArray();
            if (block.Length == 0 || block.Length != moving.Count || moving.Contains(target) || !selected.Contains(target))
                throw new IOException("列表已变化，或无法跨越置顶区域");
            selected.RemoveAll(moving.Contains);
            selected.InsertRange(selected.IndexOf(target) + (after ? 1 : 0), block);
            // Replace only the visible slots; items in other categories/filters keep their positions.
            for (int i = 0, next = 0; i < order.Length; i++)
                if (slots.Contains(order[i]) && settings.Pinned(order[i]) == pin) order[i] = selected[next++];
            return order;
        });
    }

    Task SaveOrganization(Row[] rows, bool? pin, string? group, ListSort? sort, string? category = null,
        Func<Organizer, Row[], string[]>? reorder = null)
    {
        var ids = new HashSet<string>(rows.Select(r => r.Id));
        return Task.Run(() =>
        {
            lock (gate)
            lock (organizationGate)
            {
                if (disposed) throw new ObjectDisposedException(nameof(Engine));
                var active = Rows;
                if (ids.Count != 0 && !active.Any(r => ids.Contains(r.Id))) throw new IOException("所选文件已解除绑定");
                var current = Organization;
                var order = reorder?.Invoke(current, active);
                if (order == null && sort == ListSort.Manual && !current.HasManualOrder) order = current.Order(active).Select(r => r.Id).ToArray();
                var next = new Organizer(current, active, ids, pin, group, sort, category, order, StampCategoryEdit);
                next.Save(OrganizationPath);
                organization = next;
                if (group != null) RemoveCategoryConflicts(ids);
            }
            Changed?.Invoke();
        });
    }

    // Validate exactly the versions shown in the confirmation, enqueue once and save once.
    public async Task<int> BatchAsync(Row[] rows, BatchAction action)
    {
        var selected = rows.GroupBy(r => r.Id).Select(g => g.First()).ToArray();
        int count = 0;
        await Change(() =>
        {
            foreach (var row in selected)
            {
                if (!db.Items.TryGetValue(row.Id, out var e) || e.Info.Deleted || Snapshot(e) != row.Version) continue;
                switch (action)
                {
                    case BatchAction.Sync:
                        if (row.Queued || e.Info.Request != "" || row.Status is not (Status.PcNew or Status.PhoneNew) || State(e) != row.Status) continue;
                        Queue(e, Choice.Sync);
                        break;
                    case BatchAction.AutoOn:
                    case BatchAction.AutoOff:
                        if(e.Paused) continue;
                        e.Info.Revision++;
                        e.Info.Auto = action == BatchAction.AutoOn;
                        e.FailedAt = e.Message = "";
                        break;
                    case BatchAction.Unbind:
                        RemoveBinding(e);
                        break;
                    default: throw new ArgumentOutOfRangeException(nameof(action));
                }
                count++;
            }
        }).ConfigureAwait(false);
        return count;
    }
}
