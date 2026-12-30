using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Berry;

public partial class MainWindow
{
    string? groupFilter;
    (string? Group, string Text)[] categoryLabels = [];
    bool picking;
    readonly HashSet<string> picked = new();
    FileView? selectionAnchor;

    void OnTools(object sender, RoutedEventArgs args) => OpenTools();

    void UpdatePicking()
    {
        picked.IntersectWith(visible.Select(v => v.Row.Id));
        if (selectionAnchor != null && !visible.Contains(selectionAnchor)) selectionAnchor = null;
        var settings = engine.Organization;
        foreach (var item in visible) item.UpdateLabels(settings, picking, picked.Contains(item.Row.Id));
        BrowseBar.Visibility = picking ? Visibility.Collapsed : Visibility.Visible;
        SelectionBar.Visibility = picking ? Visibility.Visible : Visibility.Collapsed;
        PickAllButton.Content = picked.Count > 0 && picked.Count == visible.Count ? "取消全选" : "全选";
        PickedCount.Text = $"已选择 {picked.Count} / {visible.Count} 个文件";
        BatchButton.IsEnabled = picked.Count > 0;
        BrowseBatch.Content = picked.Count > 1 ? $"已选 {picked.Count}" : "多选";
    }

    void OnPicking(object sender, RoutedEventArgs e) => SetPicking(!picking);
    void OnBrowseBatch(object sender, RoutedEventArgs e)
    {
        if (picked.Count > 1) OnBatch(sender, e);
        else SetPicking(true);
    }
    void SetPicking(bool value)
    {
        picking = value;
        if (!value) { picked.Clear(); selectionAnchor = null; }
        UpdatePicking();
    }

    void OnPickAll(object sender, RoutedEventArgs e) => SelectAllVisible(picked.Count < visible.Count);
    void SelectAllVisible(bool select)
    {
        picked.Clear();
        selectionAnchor = select ? visible.FirstOrDefault() : null;
        if (select) picked.UnionWith(visible.Select(v => v.Row.Id));
        UpdatePicking();
    }

    void TogglePick(FileView item)
    {
        if (!picked.Add(item.Row.Id)) picked.Remove(item.Row.Id);
        selectionAnchor = item;
        UpdatePicking();
    }

    void OnCheckRow(object sender, RoutedEventArgs e) => TogglePick(Item(sender));
    void SelectRow(FileView item, ModifierKeys mods)
    {
        bool add = (mods & ModifierKeys.Control) != 0;
        if ((mods & ModifierKeys.Shift) != 0)
        {
            int end = visible.IndexOf(item);
            int start = selectionAnchor == null ? end : visible.IndexOf(selectionAnchor);
            if (end < 0) return;
            if (start < 0) start = end;
            selectionAnchor ??= item;
            if (!add) picked.Clear();
            for (int i = Math.Min(start, end); i <= Math.Max(start, end); i++) picked.Add(visible[i].Row.Id);
        }
        else if (add) { TogglePick(item); return; }
        else { picked.Clear(); picked.Add(item.Row.Id); selectionAnchor = item; }
        UpdatePicking();
    }

    bool NavigateSelection(Key key, ModifierKeys mods)
    {
        if (!Files.IsKeyboardFocusWithin || Keyboard.FocusedElement is not ListBoxItem { DataContext: FileView current }) return false;
        int i = visible.IndexOf(current);
        if (i < 0) return false;
        int target = key switch { Key.Up => Math.Max(0, i - 1), Key.Down => Math.Min(visible.Count - 1, i + 1),
            Key.Home => 0, Key.End => visible.Count - 1, _ => -1 };
        if (target < 0) return false;
        var item = visible[target];
        if ((mods & ModifierKeys.Shift) != 0) selectionAnchor ??= current;
        if (mods != ModifierKeys.Control) SelectRow(item, mods);
        Files.ScrollIntoView(item);
        Files.UpdateLayout();
        (Files.ItemContainerGenerator.ContainerFromItem(item) as ListBoxItem)?.Focus();
        return true;
    }

    Row[] SelectedRows() => visible.Where(v => picked.Contains(v.Row.Id)).Select(v => v.Row).ToArray();

    void OnBlankContext(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled || Ancestor<ListBoxItem>(e.OriginalSource) != null ||
            Ancestor<ScrollBar>(e.OriginalSource) != null || Ancestor<ButtonBase>(e.OriginalSource) != null) return;
        e.Handled = true;
        var menu = BlankMenu((UIElement)sender);
        menu.IsOpen = true;
    }

    void OnBlankLeft(object sender, MouseButtonEventArgs e)
    {
        if (picked.Count == 0 || Keyboard.Modifiers != ModifierKeys.None || Ancestor<ListBoxItem>(e.OriginalSource) != null ||
            Ancestor<ScrollBar>(e.OriginalSource) != null || Ancestor<ButtonBase>(e.OriginalSource) != null) return;
        picked.Clear(); selectionAnchor = null; UpdatePicking();
    }

    ContextMenu BlankMenu(UIElement target)
    {
        var rows = SelectedRows();
        var menu = ListMenu(target);
        menu.Placement = PlacementMode.MousePoint;
        ListOption(menu, "新建分类…", () => CreateCategory([]));
        if (rows.Length != 0) ListOption(menu, $"新建分类并移入所选文件（{rows.Length}）…", () => CreateCategory(rows));
        return menu;
    }

    static T? Ancestor<T>(object? origin) where T : DependencyObject
    {
        for (var node = origin as DependencyObject; node != null;
             node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node is T found) return found;
        return null;
    }

    ContextMenu ListMenu(object sender) => new()
    {
        PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom,
        FontFamily = FontFamily, FontSize = 14
    };

    static MenuItem ListItem(string name) => new()
    {
        Header = new TextBlock { Text = name, MaxWidth = 320, TextTrimming = TextTrimming.CharacterEllipsis },
        Padding = new Thickness(8, 6, 14, 6)
    };

    static void ListOption(ItemsControl menu, string name, Action apply, bool selected = false)
    {
        var item = ListItem(name);
        item.IsChecked = selected;
        item.Click += (_, _) => apply();
        menu.Items.Add(item);
    }

    void OnSort(object sender, RoutedEventArgs e)
    {
        var menu = ListMenu(sender);
        foreach (ListSort sort in Enum.GetValues(typeof(ListSort)))
            ListOption(menu, Organizer.Label(sort), () => _ = Run(() => engine.SortAsync(sort), "本机排序：" + Organizer.Label(sort)), engine.Organization.Sort == sort);
        menu.IsOpen = true;
    }

    void UpdateCategories(Row[] rows, Organizer settings)
    {
        var groups = settings.Groups(rows);
        CategoriesBar.Visibility = groups.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        FirstCategory.Visibility = groups.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (groups.Length == 0) groupFilter = null;
        if (groupFilter is { Length: > 0 } && !groups.Contains(groupFilter)) groupFilter = null;
        var counts = rows.GroupBy(r => settings.Group(r.Id)).ToDictionary(g => g.Key, g => g.Count());
        int Count(string key) => counts.TryGetValue(key, out int n) ? n : 0;
        var labels = new List<(string? Group, string Text)> { (null, $"全部分类 {rows.Length}") };
        labels.AddRange(groups.Select(name => ((string?)name, $"{name} {Count(name)}")));
        labels.Add(("", $"未分类 {Count("")}"));
        if (!categoryLabels.SequenceEqual(labels))
        {
            categoryLabels = labels.ToArray();
            CategoryTabs.Children.Clear();
            foreach (var (group, title) in labels)
            {
                var tab = new RadioButton { GroupName = "FileCategories", Tag = group, ToolTip = title,
                    Style = (Style)FindResource("FilterTab"), Content = new TextBlock { Text = title, MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis },
                    Margin = new Thickness(0, 0, 4, 0) };
                System.Windows.Automation.AutomationProperties.SetName(tab, title);
                tab.Click += (_, _) => { if (groupFilter != group) { groupFilter = group; ApplyFilter(); ScrollToCategory(); } };
                CategoryTabs.Children.Add(tab);
            }
        }
        foreach (RadioButton tab in CategoryTabs.Children) tab.IsChecked = (string?)tab.Tag == groupFilter;
    }

    void ScrollToCategory() => CategoryTabs.Children.OfType<RadioButton>().FirstOrDefault(t => t.IsChecked == true)?.BringIntoView();

    void OnCreateCategory(object sender, RoutedEventArgs e) => CreateCategory([]);

    void CreateCategory(Row[] rows)
    {
        if (busy) return;
        var dialog = new Sheet(this, rows.Length == 0 ? "新建分类" : $"新建分类并移入 · {rows.Length} 个文件");
        dialog.Note("不会移动原文件或改变同步绑定。两端都开启「分类同步」后会共享分类。");
        var field = dialog.Add(new TextBox { MaxLength = 32, Padding = new Thickness(8), MinHeight = 36 });
        System.Windows.Automation.AutomationProperties.SetName(field, "分类名称");
        void Create()
        {
            string name = field.Text.Trim();
            if (name.Length == 0 || name.Any(char.IsControl)) { MessageBox.Show(dialog, "请输入 1 至 32 个字符的单行分类名称。", App.DisplayName); return; }
            dialog.Close();
            _ = Run(async () =>
            {
                if (rows.Length == 0) await engine.CreateCategoryAsync(name);
                else await engine.OrganizeAsync(rows, group: name, keepCategory: true);
                if (closing) return;
                SetPicking(false);
                groupFilter = name;
                Every.IsChecked = true;
                Query.Clear();
                ApplyFilter();
                ScrollToCategory();
            }, rows.Length == 0 ? "已新建或打开分类：" + name : CategoryMoveMessage(rows.Length, name));
        }
        field.KeyDown += (_, args) => { if (args.Key == Key.Enter) { args.Handled = true; Create(); } };
        dialog.Loaded += (_, _) => field.Focus();
        dialog.Command("创建", Create, primary: true, stay: true);
        dialog.Command("取消");
        dialog.ShowDialog();
    }

    void PinFiles(Row[] rows, bool pin) => _ = Run(async () =>
    {
        await engine.OrganizeAsync(rows, pinned: pin);
        if (!closing) SetPicking(false);
    }, pin ? "已在本机置顶。" : "已在本机取消置顶。");

    void AddCategoryOptions(ContextMenu menu, Row[] rows)
    {
        var submenu = ListItem("移到分类");
        var groups = engine.Organization.Groups(engine.Rows);
        foreach (var group in groups) ListOption(submenu, group, () => GroupFiles(rows, group));
        if (groups.Length > 0) submenu.Items.Add(new Separator());
        ListOption(submenu, "移到未分类", () => GroupFiles(rows, ""));
        ListOption(submenu, "新建分类并移入…", () => CreateCategory(rows));
        menu.Items.Add(submenu);
    }

    static string CategoryMoveMessage(int count, string group) =>
        $"已将 {count} 个文件移到「{(group == "" ? "未分类" : group)}」。";

    void GroupFiles(Row[] rows, string group) => _ = Run(async () =>
    {
        await engine.OrganizeAsync(rows, group: group, keepCategory: true);
        if (!closing) SetPicking(false);
    }, CategoryMoveMessage(rows.Length, group));

    void OnBatch(object sender, RoutedEventArgs e)
    {
        var rows = SelectedRows();
        if (rows.Length == 0) return;
        var menu = ListMenu(sender);
        AddBatchOptions(menu, rows);
        menu.IsOpen = true;
    }

    void AddBatchOptions(ContextMenu menu, Row[] rows)
    {
        ListOption(menu, "同步所选（仅单端更新）", () => Batch(rows, BatchAction.Sync));
        ListOption(menu, "开启自动同步", () => Batch(rows, BatchAction.AutoOn));
        ListOption(menu, "关闭自动同步", () => Batch(rows, BatchAction.AutoOff));
        menu.Items.Add(new Separator());
        AddCategoryOptions(menu, rows);
        ListOption(menu, "置顶", () => PinFiles(rows, true));
        ListOption(menu, "取消置顶", () => PinFiles(rows, false));
        menu.Items.Add(new Separator());
        ListOption(menu, "解除绑定…", () => Batch(rows, BatchAction.Unbind));
    }

    void Batch(Row[] rows, BatchAction action)
    {
        if (action == BatchAction.Unbind && !Confirm($"确认移除所选的 {rows.Length} 个文件？已暂停的条目只从本机移除，其余从两端移除。\n\n" +
            string.Join("\n", rows.Take(6).Select(r => r.Name)) + (rows.Length > 6 ? "\n…" : "") + "\n\n仅解除绑定，不删除两端原文件。")) return;
        int applied = 0;
        _ = Run(async () =>
        {
            applied = await engine.BatchAsync(rows, action);
            if (!closing) SetPicking(false);
        }, "", () => $"{(action == BatchAction.Sync ? "已提交同步" : "已处理")} {applied} 个文件，跳过 {rows.Length - applied} 个。");
    }
}
