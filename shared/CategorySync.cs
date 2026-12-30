using System.IO;
using System.Text;

namespace Berry;

public sealed record CategoryConflict(string Id, string Name, string PcGroup, string PhoneGroup)
{
    internal CategoryValue? Computer { get; init; }
    internal CategoryValue? Mobile { get; init; }
}

// Per-binding two-component revision. Concurrent changes stay visible as a
// conflict, rather than choosing a winner based on either device's clock.
internal readonly record struct CategoryClock(long Pc, long Phone)
{
    const long Limit = long.MaxValue / 2;
    internal static CategoryClock Read(BinaryReader r)
    {
        long pc = r.ReadInt64(), phone = r.ReadInt64();
        if (pc < 0 || pc >= Limit || phone < 0 || phone >= Limit) throw new InvalidDataException("分类版本无效");
        return new(pc, phone);
    }
    internal void Write(BinaryWriter w) { w.Write(Pc); w.Write(Phone); }
    internal bool Follows(CategoryClock other) => this != other && Pc >= other.Pc && Phone >= other.Phone;
    internal CategoryClock Union(CategoryClock other) => new(Math.Max(Pc, other.Pc), Math.Max(Phone, other.Phone));
    internal CategoryClock Edit(bool pc)
    {
        if ((pc ? Pc : Phone) >= Limit - 1) throw new IOException("分类版本过大，无法记录更改");
        return pc ? new(Pc + 1, Phone) : new(Pc, Phone + 1);
    }
}

internal sealed record CategoryStamp(string Pair, CategoryClock Clock);
internal sealed record CategoryValue(string Pair, string Group, CategoryClock Clock);

public sealed partial class Engine
{
    const int MaxCategoriesFrame = 16 * 1024 * 1024;
    volatile int categoryPeer; // 0 not yet seen, 1 paused, 2 enabled, 3 too large
    volatile CategoryConflict[] categoryConflicts = [];
    volatile bool categorySyncEnabled;
    // Older builds used absence of an enabled marker for both untouched and
    // disabled settings. New builds default on and persist explicit pauses.
    string CategorySyncPauseMarker => Path.Combine(root, "category-sync.paused");

    public bool CategorySyncEnabled => categorySyncEnabled;
    public CategoryConflict[] CategoryConflicts => categoryConflicts.ToArray();
    public string CategorySyncStatus => !CategorySyncEnabled ? "分类同步未开启" :
        Incompatible || features != Features.None && (features & Features.Categories) == 0 ? "请先更新另一端以支持分类同步" :
        !Online || categoryPeer == 0 ? "等待连接另一端并刷新" : categoryPeer == 1 ? "等待另一端开启分类同步" :
        categoryPeer == 3 ? "分类数据过大，文件同步仍可使用" : categorySharedCount == 0 ? "双端已开启，但没有两端均已绑定的文件" :
        $"双端分类同步已开启 · 已匹配 {categorySharedCount} 个双端绑定文件";
    volatile int categorySharedCount;

    void ClearCategoryRemoteState() { categoryPeer = 0; categoryConflicts = []; categorySharedCount = 0; }

    void PublishCategoryState(int peer, CategoryConflict[] conflicts, bool updated = false)
    {
        if (!updated && categoryPeer == peer && categoryConflicts.SequenceEqual(conflicts)) return;
        categoryPeer = peer;
        categoryConflicts = conflicts;
        Changed?.Invoke();
    }

    void ConfigureCategorySync(bool enabled)
    {
        if (!enabled)
        {
            using var marker = new FileStream(CategorySyncPauseMarker, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
            marker.Flush(true);
        }
        else File.Delete(CategorySyncPauseMarker);
        categorySyncEnabled = enabled;
        ClearCategoryRemoteState();
    }

    public Task SetCategorySyncAsync(bool enabled) => Task.Run(() =>
    {
        lock (gate)
        {
            if (disposed) throw new ObjectDisposedException(nameof(Engine));
            if (enabled != categorySyncEnabled) ConfigureCategorySync(enabled);
        }
        Changed?.Invoke();
    });

    void RemoveCategoryConflicts(HashSet<string> ids)
    {
        if (categoryConflicts.Length != 0) categoryConflicts = categoryConflicts.Where(c => !ids.Contains(c.Id)).ToArray();
    }

    CategoryStamp? StampCategoryEdit(string id, CategoryStamp? stamp)
    {
        // Legacy/unpaired assignments have no revision. Preserve them for an
        // explicit first comparison; do not infer that a pre-upgrade edit wins.
        if (stamp == null || !db.Items.TryGetValue(id, out var entry) || !entry.Here.Bound || !entry.There.Bound || stamp.Pair != Pair(entry)) return null;
        return stamp with { Clock = stamp.Clock.Edit(pc) };
    }

    static CategoryValue CategoryFor(Organizer organizer, string id, string pair) =>
        new(pair, organizer.Group(id), organizer.Stamp(id) is { } stamp && stamp.Pair == pair ? stamp.Clock : default);

    public Task ResolveCategoryAsync(CategoryConflict conflict, bool usePc) => Task.Run(() =>
    {
        lock (gate)
        lock (organizationGate)
        {
            if (disposed) throw new ObjectDisposedException(nameof(Engine));
            if (!categorySyncEnabled || !categoryConflicts.Contains(conflict) || conflict.Computer is not { } computer || conflict.Mobile is not { } mobile ||
                !db.Items.TryGetValue(conflict.Id, out var entry) || entry.Info.Deleted || !entry.Here.Bound || !entry.There.Bound ||
                CategoryFor(Organization, conflict.Id, Pair(entry)) != (pc ? computer : mobile))
                throw new IOException("分类已变化，请刷新后重新选择");
            var chosen = usePc ? computer : mobile;
            var value = chosen with { Clock = computer.Clock.Union(mobile.Clock).Edit(pc) };
            SaveCategoryMerge(new() { [entry.Id] = value }, value.Group == "" ? [] : [value.Group]);
            RemoveCategoryConflicts(new() { entry.Id });
        }
        Changed?.Invoke();
    });

    void SaveCategoryMerge(Dictionary<string, CategoryValue> assignments, string[] categories)
    {
        var next = new Organizer(Organization, Rows, new(), null, null, null, null, null, adopted: assignments, knownCategories: categories);
        next.Save(OrganizationPath);
        organization = next;
    }

    MemoryStream BuildCategoryFrame(Organizer settings, Dictionary<string, string> shared)
    {
        // Only actual categories and memberships travel: no path, sort, pin,
        // fold state, or entry that isn't currently bound on both endpoints.
        var names = settings.ExplicitCategories;
        var frame = new MemoryStream();
        using var b = new BinaryWriter(frame, Encoding.UTF8, true);
        b.Write(names.Length);
        foreach (string name in names) { b.Write(name); if (frame.Length > MaxCategoriesFrame) return frame; }
        b.Write(shared.Count);
        foreach (var item in shared)
        {
            var value = CategoryFor(settings, item.Key, item.Value);
            b.Write(db.Items[item.Key].WireId); b.Write(value.Pair); b.Write(value.Group); value.Clock.Write(b);
            if (frame.Length > MaxCategoriesFrame) break;
        }
        return frame;
    }

    static (string[] Names, Dictionary<string, CategoryValue> Items) ReadCategoryFrame(BinaryReader r)
    {
        int length = r.ReadInt32();
        if (length < 8 || length > MaxCategoriesFrame) throw new InvalidDataException("分类列表大小无效");
        var bytes = r.ReadBytes(length);
        if (bytes.Length != length) throw new EndOfStreamException();
        using var b = new BinaryReader(new MemoryStream(bytes), new UTF8Encoding(false, true));
        int Count(int minimumBytes)
        {
            int n = b.ReadInt32();
            if (n < 0 || n > (length - b.BaseStream.Position) / minimumBytes) throw new InvalidDataException("分类数量无效");
            return n;
        }
        var names = new HashSet<string>(StringComparer.Ordinal);
        int nameCount = Count(2);
        for (int i = 0; i < nameCount; i++)
        {
            var name = b.ReadString();
            if (name == "" || !Organizer.ValidGroup(name) || !names.Add(name)) throw new InvalidDataException("分类名称无效");
        }
        var values = new Dictionary<string, CategoryValue>(StringComparer.Ordinal);
        int valueCount = Count(115);
        for (int i = 0; i < valueCount; i++)
        {
            var id = b.ReadString(); var pair = b.ReadString(); var group = b.ReadString(); var clock = CategoryClock.Read(b);
            if (id.Length != 32 || pair.Length != 64 || !Catalog.Hex(id, 32) || !Catalog.Hex(pair, 64) || !Organizer.ValidGroup(group) || values.ContainsKey(id))
                throw new InvalidDataException("文件分类无效");
            values.Add(id, new(pair, group, clock));
        }
        if (b.BaseStream.Position != length) throw new InvalidDataException("分类列表有多余数据");
        return (names.ToArray(), values);
    }

    void ExchangeCategories(BinaryReader r, BinaryWriter w, Dictionary<string, Ticket> remote)
    {
        lock (organizationGate)
        {
            // Gate is already held by Exchange. Use the manifest's current
            // binding IDs, not previous UI rows or file names as identities.
            var current = Organization;
            var shared = categorySyncEnabled ? Active.Where(e => !e.Paused && e.Here.Bound && remote.TryGetValue(e.WireId, out var ticket) &&
                !ticket.Deleted && ticket.Here.Bound && ticket.Here.Binding == e.There.Binding).ToDictionary(e => e.Id, Pair) : new();
            w.Write(categorySyncEnabled ? (byte)1 : (byte)0); w.Flush();
            byte peerEnabled = r.ReadByte();
            if (peerEnabled > 1) throw new InvalidDataException("分类同步设置无效");
            int peerState = peerEnabled == 1 ? 2 : 1;
            if (!categorySyncEnabled || peerEnabled == 0)
            {
                categorySharedCount = 0;
                PublishCategoryState(peerState, []);
                return;
            }
            using var frame = BuildCategoryFrame(current, shared);
            w.Write(frame.Length <= MaxCategoriesFrame); w.Flush();
            var fits = r.ReadByte();
            if (fits > 1) throw new InvalidDataException("分类同步状态无效");
            if (fits == 0 || frame.Length > MaxCategoriesFrame)
            {
                categorySharedCount = 0;
                PublishCategoryState(3, []);
                return;
            }
            void SendFrame() { w.Write((int)frame.Length); w.Write(frame.GetBuffer(), 0, (int)frame.Length); w.Flush(); }
            if (!pc) SendFrame();
            var (names, incoming) = ReadCategoryFrame(r);
            if (pc) SendFrame();
            var conflicts = new List<CategoryConflict>();
            var adopted = new Dictionary<string, CategoryValue>();
            var localRows = Rows.ToDictionary(row => row.WireId);
            var syncedGroups = new HashSet<string>();
            int matched = 0;
            foreach (var item in incoming)
            {
                if (!localRows.TryGetValue(item.Key, out var row)) continue;
                string id = row.Id;
                var other = item.Value;
                if (!shared.TryGetValue(id, out var pair) || other.Pair != pair) continue;
                if (other.Group != "") syncedGroups.Add(other.Group);
                matched++;
                var local = CategoryFor(current, id, pair);
                CategoryValue? next = null;
                if (local.Group == other.Group) next = local with { Clock = local.Clock.Union(other.Clock) };
                else if (other.Clock.Follows(local.Clock)) next = other;
                else if (!local.Clock.Follows(other.Clock))
                {
                    // With no previous shared edit, an empty assignment is not a
                    // competing category. Stamp the adopted value so an older peer
                    // also receives it on its next poll. Versioned clears still win.
                    if (local.Clock == default && other.Clock == default && (local.Group == "" || other.Group == ""))
                        next = (local.Group == "" ? other : local) with { Clock = default(CategoryClock).Edit(pc) };
                    else
                    {
                        var computer = pc ? local : other;
                        var mobile = pc ? other : local;
                        conflicts.Add(new(id, row.Name, computer.Group, mobile.Group) { Computer = computer, Mobile = mobile });
                    }
                }
                if (next != null && (next != local || current.Stamp(id)?.Pair != pair)) adopted[id] = next;
            }
            // Legacy organizers may have implicit names from memberships but
            // no explicit definition; keep such names once a shared file uses them.
            var syncedNames = names.Concat(syncedGroups).Distinct().ToArray();
            bool updated = adopted.Count != 0 || syncedNames.Except(current.ExplicitCategories).Any();
            if (updated) SaveCategoryMerge(adopted, syncedNames);
            bool countChanged = categorySharedCount != matched;
            categorySharedCount = matched;
            PublishCategoryState(peerState, conflicts.OrderBy(c => c.Name).ThenBy(c => c.Id).ToArray(), updated || countChanged);
        }
    }
}
