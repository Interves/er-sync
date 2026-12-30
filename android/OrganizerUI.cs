using Android.Views;
using Android.Widget;
using LL = Android.Widget.LinearLayout;

namespace Berry;

public sealed partial class MainActivity
{
    string? groupFilter;
    readonly HashSet<string> foldedGroups = new(StringComparer.Ordinal);
    const string FoldedGroupsKey = "folded-list-groups";
    bool picking;
    readonly HashSet<string> picked = [];
    Row[] visibleRows = [];
    LL pickBar = null!;
    TextView groupButton = null!, selectAll = null!, batchButton = null!;

    void AddOrganizer(LL bar)
    {
        if (preferences.GetString(FoldedGroupsKey, null) is { } saved)
            foldedGroups.UnionWith(saved.Split('\n').Where(line => line.StartsWith(">", StringComparison.Ordinal))
                .Select(line => line[1..]).Where(Organizer.ValidGroup));
        groupButton = ButtonText("筛选", ShowGroups);
        Ellipsis(groupButton);
        Put(bar, groupButton, 0, 40, 1);

        pickBar = Box(true);
        pickBar.SetPadding(D(12), D(3), D(12), 0);
        selectAll = ButtonText("全选", () =>
        {
            if (picked.Count == visibleRows.Length) picked.Clear();
            else picked.UnionWith(visibleRows.Select(r => r.Id));
            RefreshPicking();
        });
        Put(pickBar, selectAll, Wrap, 42);
        batchButton = ButtonText("批量操作", ShowBatch, true);
        Put(pickBar, batchButton, 0, 42, 1, left: 8);
        Put(pickBar, ButtonText("取消", ClearPicked), 64, 42, left: 8);
        Put(root, pickBar);
    }

    void ToggleGroup(string group)
    {
        if (query.Length != 0) return; // Search always reveals matching files.
        if (!foldedGroups.Add(group)) foldedGroups.Remove(group);
        foldRevision++;
        // Prefix each line so a folded "未分组" is distinct from no saved sections.
        preferences.Edit()!.PutString(FoldedGroupsKey, string.Join("\n", foldedGroups.Select(name => ">" + name)))!.Apply();
        Render();
    }

    void UpdateOrganizer(Row[] rows, Organizer settings)
    {
        visibleRows = rows;
        if (picking) picked.IntersectWith(rows.Select(r => r.Id));
        groupButton.Visibility = picking || engine.Rows.Length == 0 ? ViewStates.Gone : ViewStates.Visible;
        pickBar.Visibility = picking ? ViewStates.Visible : ViewStates.Gone;
        groupButton.Text = groupFilter == null ? "筛选" : groupFilter == "" ? "未分组" : groupFilter;
        ButtonStyle(groupButton, groupFilter == null && settings.Sort == ListSort.Original ? Paper : Ice, Blue);
        selectAll.Text = picked.Count > 0 && picked.Count == rows.Length ? "取消全选" : "全选";
        batchButton.Text = $"批量操作 ({picked.Count})";
        batchButton.Enabled = picked.Count > 0;
        batchButton.Alpha = batchButton.Enabled ? 1 : .5f;
    }

    void RefreshPicking()
    {
        if (stopped) return;
        UpdateOrganizer(visibleRows, engine.Organization);
        adapter.NotifyDataSetChanged();
    }

    void TogglePick(string id)
    {
        if (!picked.Add(id)) picked.Remove(id);
        RefreshPicking();
    }

    void ClearPicked()
    {
        picking = false;
        picked.Clear();
        RefreshPicking();
    }

    void ShowSort()
    {
        var panel = Description("置顶文件始终在前。排序方式仅保存在本机。");
        var dialog = Sheet("列表排序", panel);
        foreach (var sort in Enum.GetValues<ListSort>().Where(s => s != ListSort.Manual))
            Option(panel, dialog, Organizer.Label(sort), () => _ = Run("正在排序…", async () =>
            {
                await engine.SortAsync(sort);
                if (!stopped) files.SetSelection(0);
            }, false), engine.Organization.Sort == sort);
    }

    void ShowGroups()
    {
        var panel = Box();
        var dialog = Sheet("筛选与排序", panel);
        Option(panel, dialog, "排序 · " + Organizer.Label(engine.Organization.Sort), ShowSort);
        Option(panel, dialog, "多选", () => { picking = true; RefreshPicking(); });
        void Filter(string label, string? group) => Option(panel, dialog, label, () =>
        {
            groupFilter = group;
            Render();
            files.SetSelection(0);
        }, groupFilter == group);
        Filter("全部分组", null);
        Filter("未分组", "");
        foreach (var group in engine.Organization.Groups(engine.Rows)) Filter("分组 · " + group, group);
        Option(panel, dialog, "分类同步设置", OpenCategorySync);
    }

    void PinRows(Row[] rows, bool pin) => _ = Run("正在更新置顶…", async () =>
    {
        await engine.OrganizeAsync(rows, pinned: pin);
        ClearPicked();
        if (!stopped && pin) files.SetSelection(0);
    }, false);

    void GroupRows(Row[] rows)
    {
        var panel = Description("选择已有分组或输入新名称。不会移动原文件。" +
            (!engine.CategorySyncEnabled ? "\n分类同步未开启，改动仅在本机生效。" :
             rows.Any(r => !r.LocalBound || !r.RemoteBound) ? "\n所选文件中有尚未在两端都绑定的文件；这些文件的分组暂不同步。" : ""));
        var field = new EditText(this) { Hint = "新分组名称（最多 32 个字符）", TextSize = 15 };
        field.SetSingleLine(true);
        Put(panel, field, top: 10);
        var dialog = Sheet($"移到分组 · {rows.Length} 个文件", panel);
        void Move(string group) => _ = Run("正在更新分组…", async () =>
        {
            await engine.OrganizeAsync(rows, group: group, keepCategory: true);
            ClearPicked();
            if (!stopped) Notice(group.Length == 0 ? "已移出分组" : "已移至分组：" + group);
        });
        Put(panel, ButtonText("新建并移入", () =>
        {
            string group = field.Text?.Trim() ?? "";
            if (group.Length is < 1 or > 32 || group.Any(char.IsControl)) { Notice("请输入 1 至 32 个字符的单行分组名称"); return; }
            dialog.Dismiss();
            Move(group);
        }, true), Fill, 48, top: 10);
        Option(panel, dialog, "移出分组", () => Move(""));
        foreach (var group in engine.Organization.Groups(engine.Rows)) Option(panel, dialog, "移至 · " + group, () => Move(group));
    }

    void ShowBatch()
    {
        var rows = visibleRows.Where(r => picked.Contains(r.Id)).ToArray();
        if (rows.Length == 0) return;
        var panel = Description("仅同步单端更新，跳过冲突、缺失、未绑定等项目。");
        var dialog = Sheet($"已选择 {rows.Length} 个文件", panel);
        void Apply(BatchAction kind) => _ = Run("正在批量处理…", async () =>
        {
            int count = await engine.BatchAsync(rows, kind);
            ClearPicked();
            if (!stopped) Notice($"{(kind == BatchAction.Sync ? "已提交同步" : "已处理")} {count} 个文件，跳过 {rows.Length - count} 个");
        });
        Option(panel, dialog, "同步所选", () => Apply(BatchAction.Sync), true);
        Option(panel, dialog, "开启自动同步", () => Apply(BatchAction.AutoOn));
        Option(panel, dialog, "关闭自动同步", () => Apply(BatchAction.AutoOff));
        Option(panel, dialog, "移到分组", () => GroupRows(rows));
        Option(panel, dialog, "置顶", () => PinRows(rows, true));
        Option(panel, dialog, "取消置顶", () => PinRows(rows, false));
        Option(panel, dialog, "解除绑定", () => Confirm($"解除 {rows.Length} 个绑定？",
            "已暂停的条目只从本机移除，其余从两端移除。原文件保留。\n\n" + string.Join("\n", rows.Take(6).Select(r => r.Name)) +
            (rows.Length > 6 ? "\n…" : ""), "确认解除", () => Apply(BatchAction.Unbind), true), danger: true);
    }
}
