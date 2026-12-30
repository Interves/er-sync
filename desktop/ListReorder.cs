using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Berry;

public partial class MainWindow
{
    const string SortFormat = "ErSync.Internal.ListReorder";
    sealed class SortDrag(FileView source)
    {
        internal FileView[] Items = [source];
        internal readonly string Token = Guid.NewGuid().ToString("N");
    }
    SortDrag? sortDrag;
    FrameworkElement? armedGrip;
    FileView? armedRow;
    bool collapseSelectionOnUp;
    Point gripStart;
    FileView? markedRow;
    bool markAfter;
    DispatcherOperation? pendingInsertionClear;
    long nextSortScroll;
    FrameworkElement? markedCategory;
    static readonly DependencyProperty CategoryTargetProperty = DependencyProperty.RegisterAttached(
        "CategoryTarget", typeof(bool), typeof(MainWindow), new PropertyMetadata(false));
    public static bool GetCategoryTarget(DependencyObject element) => (bool)element.GetValue(CategoryTargetProperty);
    public static void SetCategoryTarget(DependencyObject element, bool value) => element.SetValue(CategoryTargetProperty, value);

    bool SameTier(FileView a, FileView b)
    {
        var settings = engine.Organization;
        return settings.Pinned(a.Row.Id) == settings.Pinned(b.Row.Id) &&
            (!groupedShelf || settings.Group(a.Row.Id) == settings.Group(b.Row.Id));
    }

    FileView? Adjacent(FileView source, int step)
    {
        if (busy || picking) return null;
        int i = visible.IndexOf(source);
        int j = i + step;
        return i >= 0 && j >= 0 && j < visible.Count && SameTier(source, visible[j]) ? visible[j] : null;
    }

    void MoveBy(FileView item, int step)
    {
        if (Adjacent(item, step) is { } target) MoveItem(item, target, step > 0);
    }

    bool CanMove(FileView source, FileView target, bool after)
    {
        if (busy || picking || source == target || !SameTier(source, target)) return false;
        int from = visible.IndexOf(source), to = visible.IndexOf(target);
        return from >= 0 && to >= 0 && from != to + (after ? 1 : -1);
    }

    void MoveItem(FileView source, FileView target, bool after)
    {
        if (!CanMove(source, target, after)) return;
        MoveBlock([source], target, after);
    }

    void MoveBlock(FileView[] items, FileView target, bool after)
    {
        var scope = visible.Where(item => SameTier(target, item)).Select(item => item.Row.Id).ToArray();
        _ = Run(async () =>
        {
            await engine.MoveInListAsync(scope, items.Select(item => item.Row.Id).ToArray(), target.Row.Id, after);
            if (closing) return;
            ApplyFilter();
            if (visible.Contains(items[0])) Files.ScrollIntoView(items[0]);
        }, "已更新本机手动排序。");
    }

    void OnRowDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBoxItem { DataContext: FileView item } row || Ancestor<ButtonBase>(e.OriginalSource) != null) return;
        e.Handled = true;
        if (sortDrag != null) return;
        if (e.ClickCount == 2)
        {
            if (!picking && Keyboard.Modifiers == ModifierKeys.None) OpenFileRow(item);
            return;
        }
        if (e.ClickCount != 1) return;
        var mods = Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift);
        bool keep = mods == ModifierKeys.None && picked.Count > 1 && picked.Contains(item.Row.Id);
        if (picking && mods == ModifierKeys.None && !keep) TogglePick(item);
        else if (!keep) SelectRow(item, mods);
        row.Focus();
        if (busy || mods != ModifierKeys.None) return;
        gripStart = e.GetPosition(this);
        if (row.CaptureMouse())
        {
            armedGrip = row;
            armedRow = item;
            collapseSelectionOnUp = keep && !picking;
        }
    }

    void ReleaseGrip()
    {
        var grip = armedGrip;
        armedGrip = null;
        armedRow = null;
        collapseSelectionOnUp = false;
        if (grip?.IsMouseCaptured == true) grip.ReleaseMouseCapture();
    }

    void OnRowUp(object sender, MouseButtonEventArgs e)
    {
        if (!ReferenceEquals(sender, armedGrip)) return;
        var item = collapseSelectionOnUp ? armedRow : null;
        ReleaseGrip();
        if (item != null && visible.Contains(item)) SelectRow(item, ModifierKeys.None);
        e.Handled = true;
    }
    void OnRowCaptureLost(object sender, MouseEventArgs e) { if (ReferenceEquals(sender, armedGrip)) ReleaseGrip(); }

    void OnRowMove(object sender, MouseEventArgs e)
    {
        if (!ReferenceEquals(armedGrip, sender)) return;
        if (e.LeftButton != MouseButtonState.Pressed || busy) { ReleaseGrip(); return; }
        Point now = e.GetPosition(this);
        if (Math.Abs(now.X - gripStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(now.Y - gripStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var grip = (FrameworkElement)sender;
        var source = armedRow;
        ReleaseGrip();
        if (source == null || !visible.Contains(source) || !ReferenceEquals(grip.DataContext, source)) return;
        var drag = new SortDrag(source);
        if (picked.Contains(source.Row.Id)) drag.Items = visible.Where(item => picked.Contains(item.Row.Id)).ToArray();
        var data = new DataObject();
        data.SetData(SortFormat, drag.Token, false);
        sortDrag = drag;
        nextSortScroll = 0;
        try { DragDrop.DoDragDrop(grip, data, DragDropEffects.Move); }
        finally { sortDrag = null; ClearDragMark(); }
    }

    void SetInsertion(FileView? item, bool after)
    {
        pendingInsertionClear?.Abort();
        pendingInsertionClear = null;
        if (markedRow == item && markAfter == after) return;
        markedRow?.MarkInsertion(null);
        markedRow = item;
        markAfter = after;
        item?.MarkInsertion(after);
    }

    void ScheduleClearInsertion()
    {
        if (pendingInsertionClear == null && (markedRow != null || markedCategory != null))
            pendingInsertionClear = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                pendingInsertionClear = null;
                ClearDragMark();
            }));
    }

    ListBoxItem? SortTarget(Point point)
    {
        for (var node = VisualTreeHelper.HitTest(Files, point)?.VisualHit as DependencyObject; node is Visual && node != Files; node = VisualTreeHelper.GetParent(node))
        {
            if (node is System.Windows.Controls.Primitives.ScrollBar) return null;
            if (node is ListBoxItem row) return row;
        }
        return FindArrangedRow(Files);

        // A blank part of a row can hit the presenter instead of its container.
        // Walk only realized list visuals, never the full set of file entries.
        ListBoxItem? FindArrangedRow(Visual parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                if (VisualTreeHelper.GetChild(parent, i) is not Visual child) continue;
                if (child is ListBoxItem item)
                {
                    var p = item.TranslatePoint(new Point(), Files);
                    if (new Rect(p, item.RenderSize).Contains(point)) return item;
                }
                else if (FindArrangedRow(child) is { } found) return found;
            }
            return null;
        }
    }

    void ScrollDuringSort(Point point)
    {
        if (point.Y >= 30 && point.Y <= Files.ActualHeight - 30) return;
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (now < nextSortScroll) return;
        ScrollViewer? FindScroll(DependencyObject node, int depth)
        {
            if (node is ScrollViewer found) return found;
            if (depth == 0) return null;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                if (FindScroll(VisualTreeHelper.GetChild(node, i), depth - 1) is { } child) return child;
            return null;
        }
        if (FindScroll(Files, 3) is not { } scroll) return;
        nextSortScroll = now + System.Diagnostics.Stopwatch.Frequency / 9;
        if (point.Y < 30) scroll.LineUp(); else scroll.LineDown();
    }

    bool HandleSortDrag(DragEventArgs e, bool drop)
    {
        if (sortDrag is not { } drag) return false;
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        ShowDropTarget(false, false, false);
        var point = e.GetPosition(Files);
        if ((e.AllowedEffects & DragDropEffects.Move) != 0 && Equals(e.Data.GetData(SortFormat, false), drag.Token))
        {
            var tab = Ancestor<RadioButton>(e.OriginalSource);
            if (tab?.GroupName == "FileCategories" && CategoryTabs.Children.Contains(tab))
            {
                if (tab.Tag is string group && ApplyCategoryDrop(drag, tab, group, drop)) e.Effects = DragDropEffects.Move;
                else ClearDragMark();
                return true;
            }
            if (new Rect(Files.RenderSize).Contains(point) && SortTarget(point) is { DataContext: CategoryHeading section } heading)
            {
                if (!drop) ScrollDuringSort(point);
                if (ApplyCategoryDrop(drag, heading, section.Key, drop)) e.Effects = DragDropEffects.Move;
                else ClearDragMark();
                return true;
            }
            MarkCategory(null);
            if (ApplySortPoint(drag.Items, point, drop)) { e.Effects = DragDropEffects.Move; return true; }
        }
        ClearDragMark();
        return true;
    }

    void MarkCategory(FrameworkElement? target)
    {
        if (ReferenceEquals(markedCategory, target)) return;
        if (markedCategory != null) SetCategoryTarget(markedCategory, false);
        markedCategory = target;
        if (target != null) SetCategoryTarget(target, true);
    }

    void ClearDragMark() { SetInsertion(null, false); MarkCategory(null); }

    bool ApplyCategoryDrop(SortDrag drag, FrameworkElement target, string group, bool drop)
    {
        if (busy || closing) return false;
        var settings = engine.Organization;
        if (group.Length != 0 && !settings.Groups(engine.Rows).Contains(group)) return false;
        var active = new HashSet<string>(engine.Rows.Select(r => r.Id));
        var rows = drag.Items.Where(item => active.Contains(item.Row.Id) && settings.Group(item.Row.Id) != group).Select(item => item.Row).ToArray();
        if (rows.Length == 0) return false;
        SetInsertion(null, false);
        if (!drop) { MarkCategory(target); return true; }
        MarkCategory(null);
        _ = Run(async () =>
        {
            await engine.OrganizeAsync(rows, group: group, keepCategory: true);
            if (!closing) ApplyFilter();
        }, $"已将 {rows.Length} 个文件移到「{(group == "" ? "未分类" : group)}」。");
        return true;
    }

    bool ApplySortPoint(FileView source, Point point, bool drop) => ApplySortPoint([source], point, drop);

    bool ApplySortPoint(FileView[] items, Point point, bool drop)
    {
        if (!new Rect(Files.RenderSize).Contains(point)) return false;
        if (!drop) ScrollDuringSort(point);
        var row = SortTarget(point);
        if (row?.DataContext is not FileView target) return false;
        bool after = point.Y - row.TranslatePoint(new Point(), Files).Y >= row.ActualHeight / 2;
        if (busy || items.Contains(target) || items.Any(item => !visible.Contains(item) || !SameTier(item, target))) return false;
        var before = visible.Where(item => SameTier(item, target)).ToArray();
        var remaining = before.Except(items).ToList();
        remaining.InsertRange(remaining.IndexOf(target) + (after ? 1 : 0), before.Intersect(items));
        if (before.SequenceEqual(remaining)) return false;
        if (drop) { SetInsertion(null, false); MoveBlock(items, target, after); }
        else SetInsertion(target, after);
        return true;
    }
}
