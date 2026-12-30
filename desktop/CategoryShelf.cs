using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text;
using System.Windows;

namespace Berry;

internal sealed class CategoryHeading(string key) : INotifyPropertyChanged
{
    internal string Key { get; } = key;
    public bool IsHeading => true;
    public string Title => Key.Length == 0 ? "未分类" : Key;
    public string Count { get; private set; } = "";
    public string Arrow { get; private set; } = "▾";
    public string Description => Title + " · " + Count + (Arrow == "▸" ? " · 展开" : " · 收起");
    public bool CanFold { get; private set; } = true;
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Update(int count, bool folded, bool canFold)
    {
        string text = $"{count} 个文件";
        string arrow = folded ? "▸" : "▾";
        if (Count == text && Arrow == arrow && CanFold == canFold) return;
        Count = text; Arrow = arrow; CanFold = canFold;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}

public partial class MainWindow
{
    readonly ObservableCollection<object> shelfRows = new();
    readonly Dictionary<string, CategoryHeading> headings = new();
    readonly HashSet<string> foldedCategories = new();
    string? foldedPath;
    bool groupedShelf;

    void LoadFoldedCategories(string folder)
    {
        foldedPath = Path.Combine(folder, "category-folds.txt");
        try { foldedCategories.UnionWith(File.ReadAllLines(foldedPath).Where(x => x.Length <= 32)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    void OnFoldCategory(object sender, RoutedEventArgs args)
    {
        if (sortDrag != null || ((FrameworkElement)sender).DataContext is not CategoryHeading { CanFold: true } section) return;
        if (!foldedCategories.Add(section.Key)) foldedCategories.Remove(section.Key);
        if (foldedPath is { } path)
        {
            try
            {
                string temp = path + ".new";
                File.WriteAllLines(temp, foldedCategories, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Report("无法保存分类展开状态：" + ex.Message); }
        }
        ApplyFilter();
    }

    void BuildShelf(FileView[] matches, Row[] rows, Organizer settings, bool searching)
    {
        var groups = groupFilter == null ? settings.Groups(rows) : Array.Empty<string>();
        groupedShelf = groups.Length != 0;
        List<object> next = new();
        if (!groupedShelf) next.AddRange(matches);
        else
        {
            var found = matches.ToLookup(item => settings.Group(item.Row.Id));
            bool narrowed = searching || Every.IsChecked != true;
            foreach (string group in groups.Concat(new[] { "" }))
            {
                var items = found[group];
                int count = items.Count();
                if (count == 0 && (narrowed || group.Length == 0)) continue;
                if (!headings.TryGetValue(group, out var section)) headings[group] = section = new CategoryHeading(group);
                bool folded = foldedCategories.Contains(group) && !searching;
                section.Update(count, folded, !searching);
                next.Add(section);
                if (!folded) next.AddRange(items);
            }
        }
        var used = new HashSet<object>(next);
        for (int i = shelfRows.Count - 1; i >= 0; i--) if (!used.Contains(shelfRows[i])) shelfRows.RemoveAt(i);
        for (int i = 0; i < next.Count; i++)
        {
            if (i < shelfRows.Count && ReferenceEquals(shelfRows[i], next[i])) continue;
            int old = shelfRows.IndexOf(next[i]);
            if (old >= 0) shelfRows.Move(old, i); else shelfRows.Insert(i, next[i]);
        }
        visible.Clear();
        foreach (var item in next.OfType<FileView>()) visible.Add(item);
    }
}
