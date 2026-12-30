using Android.App;
using Android.Content;
using Android.Widget;
using Docs = Android.Provider.DocumentsContract;
using Uri = Android.Net.Uri;

namespace Berry;

/// <summary>In-app local document picker. Keep one instance per Activity and forward OnActivityResult.</summary>
public sealed class FileBrowser(Activity activity)
{
    const int Request = 812;
    const ActivityFlags Access = ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission;
    readonly BrowserMemory memory = BrowserMemory.Load(activity);
    BrowserPage? page;
    BrowserPlace? initial;
    public bool IsOpen => page != null;
    public Func<string, bool> IsInUse { get; set; } = _ => false;

    public void Pick(string purpose, bool folder, bool multiple, Action<string[]> selected)
    {
        if (page != null || activity.IsFinishing || activity.IsDestroyed) return;
        page = new BrowserPage(activity, memory, purpose, folder, multiple && !folder, selected,
            Roots, Authorize, tree => IsInUse(tree), Release, () => page = null);
        page.Open();
    }

    public void Dismiss() => page?.Dismiss();

    BrowserPlace[] Roots() => memory.Reconcile(activity, activity.ContentResolver!.PersistedUriPermissions
        .Where(p => p.IsReadPermission && p.IsWritePermission && p.Uri is { } uri && BrowserPlace.Local(uri))
        .Select(p => BrowserPlace.Root(p.Uri!)).Distinct().ToArray());

    BrowserPlace[] Release(string tree)
    {
        using var uri = Uri.Parse(tree)!;
        activity.ContentResolver!.ReleasePersistableUriPermission(uri, Access);
        var remaining = Roots();
        if (remaining.Any(p => p.Tree == tree)) throw new IOException("目录授权仍然有效");
        return remaining;
    }

    void Authorize(BrowserPlace? start)
    {
        initial = start;
        using var pick = new Intent(Intent.ActionOpenDocumentTree);
        pick.PutExtra(Intent.ExtraLocalOnly, true);
        pick.AddFlags(Access | ActivityFlags.GrantPersistableUriPermission | ActivityFlags.GrantPrefixUriPermission);
        if (start != null) pick.PutExtra("android.provider.extra.INITIAL_URI", start.Document());
        try { activity.StartActivityForResult(pick, Request); }
        catch (ActivityNotFoundException) { Toast.MakeText(activity, "设备缺少系统目录授权界面", ToastLength.Long)!.Show(); }
    }

    public bool HandleResult(int requestCode, Result result, Intent? data)
    {
        if (requestCode != Request) return false;
        var previous = initial;
        initial = null;
        if (result != Result.Ok || data?.Data is not { } tree) return true;
        BrowserPlace root;
        try
        {
            if (!BrowserPlace.Local(tree)) throw new IOException();
            activity.ContentResolver!.TakePersistableUriPermission(tree, Access);
            root = BrowserPlace.Root(tree);
            if (!Roots().Contains(root)) throw new IOException();
        }
        catch (Exception)
        {
            Toast.MakeText(activity, "未能保留读写权限，请选择内部存储或 SD 卡上的可写文件夹", ToastLength.Long)!.Show();
            return true;
        }
        // Adding a directory never releases another tree: a bound file may still need it.
        page?.Navigate(previous?.Tree == root.Tree ? previous : root);
        return true;
    }
}

internal sealed partial class BrowserPage(Activity activity, BrowserMemory memory, string purpose,
    bool folder, bool multiple, Action<string[]> selected, Func<BrowserPlace[]> roots,
    Action<BrowserPlace?> authorize, Func<string, bool> inUse, Func<string, BrowserPlace[]> release, Action closed)
{
    static readonly string[] Orders = ["名称 ↑", "名称 ↓", "最新修改", "最早修改", "大文件优先", "小文件优先"];
    static readonly string[] Filters = ["所有类型", "文本", "文档与书籍", "图片", "音视频", "压缩包", "其他"];
    readonly string scope = (folder ? "folder:" : "file:") + purpose;
    readonly Dictionary<string, BrowserPlace> chosen = new(StringComparer.Ordinal);
    BrowserPlace? current;
    BrowserListing? listing;
    CancellationTokenSource? reading;
    List<BrowserItem> contents = [];
    readonly List<BrowserItem> shown = [];
    int order, filter;
    string Key => $"{scope}\n{current?.Id}\n{order}:{filter}";

    public void Open()
    {
        order = Math.Clamp(memory.Order.GetValueOrDefault(scope), 0, Orders.Length - 1);
        filter = folder ? 0 : Math.Clamp(memory.Filter.GetValueOrDefault(scope), 0, Filters.Length - 1);
        Build();
        var grants = roots();
        var saved = memory.Last.GetValueOrDefault(scope);
        var start = saved ?? memory.Recent.FirstOrDefault(r => grants.Any(g => g.Tree == r.Tree)) ?? grants.FirstOrDefault();
        if (start != null) Navigate(start);
        else NoRoots();
    }

    void NoRoots()
    {
        current = null;
        listing = null;
        contents = [];
        shown.Clear();
        chosen.Clear();
        adapter.NotifyDataSetChanged();
        crumbs.RemoveAllViews();
        search.Text = "";
        status.Text = "尚未授权本机文件夹";
        Retry("选择并授权文件夹", "仅浏览你授权的文件夹及其子目录。授权后即可在这里选取文件，无需逐个授权。");
        Buttons();
    }

    void UpdateGrants(BrowserPlace[] grants)
    {
        bool Valid(BrowserPlace p) => grants.Any(g => g.Tree == p.Tree);
        foreach (var item in chosen.Values.Where(p => !Valid(p)).ToArray()) chosen.Remove(item.Id);
        if (current == null || !Valid(current))
        {
            reading?.Cancel();
            listing = null; // Don't re-save the revoked directory's scroll position.
            if (grants.Length == 0) NoRoots();
            else Navigate(grants[0]);
            return;
        }
        adapter.NotifyDataSetChanged();
        Buttons();
    }

    void SavePosition()
    {
        int index = list.FirstVisiblePosition;
        if (listing == null || index < 0 || index >= shown.Count || list.GetChildAt(0) is not { } row ||
            !string.IsNullOrWhiteSpace(search.Text)) return;
        var anchor = new BrowserAnchor(Key, shown[index].Id, index, row.Top, current?.Tree);
        if (anchor == memory.Positions.FirstOrDefault()) return;
        memory.Remember(anchor);
        memory.Save(activity);
    }

    void Close()
    {
        confirmation?.Dismiss();
        menu?.Dismiss();
        SavePosition();
        reading?.Cancel();
        closed();
    }

    public void Dismiss() => dialog.Dismiss();

    public async void Navigate(BrowserPlace place)
    {
        SavePosition();
        reading?.Cancel();
        using var job = reading = new CancellationTokenSource();
        if (!multiple) chosen.Clear();
        current = place;
        listing = null;
        contents = [];
        shown.Clear();
        adapter.NotifyDataSetChanged();
        search.Text = "";
        HideKeyboard();
        Breadcrumbs(place);
        status.Text = "正在读取…";
        Retry("", "");
        Buttons();
        int sort = order;
        try
        {
            if (!roots().Any(g => g.Tree == place.Tree)) throw new IOException();
            var resolver = activity.ContentResolver!;
            var (data, sorted) = await Task.Run(() =>
            {
                var result = BrowserListing.Read(resolver, place, folder, job.Token);
                return (result, result.Sorted(sort));
            }, job.Token);
            if (job.IsCancellationRequested || activity.IsFinishing || activity.IsDestroyed) return;
            listing = data;
            contents = sorted;
            memory.Visit(scope, place);
            memory.Save(activity);
            Refresh();
        }
        catch (Exception) when (job.IsCancellationRequested || activity.IsDestroyed || activity.IsFinishing) { }
        catch (Exception)
        {
            listing = null;
            status.Text = "无法访问当前目录";
            Retry("重新授权", "目录可能已移动、存储卡已移除或授权已失效。可返回上级，或切换其他授权目录。");
            Buttons();
        }
        finally { if (reading == job) reading = null; }
    }

    void Refresh()
    {
        if (listing == null) return;
        string text = search.Text?.Trim() ?? "";
        shown.Clear();
        shown.AddRange(contents.Where(f => (filter == 0 || f.Directory || f.Category == filter) &&
            f.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)));
        int dirs = shown.Count(f => f.Directory);
        status.Text = folder && !listing.CanCreate ? "当前目录不可写，请进入可写子目录" :
            shown.Count == 0 ? (text != "" || filter != 0 ? "没有匹配项" : folder ? "无子目录，可直接保存到这里" : "暂无可选文件") :
            folder ? $"{dirs} 个子目录" : $"{dirs} 个目录 · {shown.Count - dirs} 个文件";
        if (listing.Skipped > 0) status.Text += $" · 已略过 {listing.Skipped} 个不可写文件";
        adapter.NotifyDataSetChanged();
        int index = 0, top = 0;
        if (text == "" && shown.Count > 0 && memory.Positions.Find(p => p.Key == Key) is { } pos)
        {
            index = shown.FindIndex(f => f.Id == pos.Id);
            if (index < 0) index = Math.Clamp(pos.Index, 0, shown.Count - 1);
            top = pos.Top;
        }
        list.SetSelectionFromTop(index, top);
        Buttons();
    }

    void Back()
    {
        if (current?.Trail().Reverse().Skip(1).FirstOrDefault() is { } parent) Navigate(parent);
        else dialog.Dismiss();
    }

    void ItemClick(int index)
    {
        if (current == null || index < 0 || index >= shown.Count) return;
        var item = shown[index];
        var place = current with { Id = item.Id };
        if (item.Directory) { Navigate(place); return; }
        if (!chosen.Remove(item.Id))
        {
            if (!multiple) chosen.Clear();
            chosen.Add(item.Id, place);
        }
        adapter.NotifyDataSetChanged();
        Buttons();
    }

    void ToggleAll()
    {
        if (current == null || !multiple) return;
        var files = shown.Where(f => !f.Directory).ToArray();
        bool clear = files.All(f => chosen.ContainsKey(f.Id));
        foreach (var f in files)
            if (clear) chosen.Remove(f.Id);
            else chosen[f.Id] = current with { Id = f.Id };
        adapter.NotifyDataSetChanged();
        Buttons();
    }

    void Submit()
    {
        if (listing == null || current == null || (folder ? !listing.CanCreate : chosen.Count == 0)) return;
        BrowserPlace[] places = folder ? [current] : chosen.Values.ToArray();
        var grants = roots();
        var revoked = places.FirstOrDefault(p => !grants.Any(g => g.Tree == p.Tree));
        if (revoked != null)
        {
            Toast.MakeText(activity, "目录权限已失效，请重新授权", ToastLength.Long)!.Show();
            authorize(BrowserPlace.Root(Uri.Parse(revoked.Tree)!));
            return;
        }
        string[] result = places.Select(p => p.Document().ToString()!).ToArray();
        dialog.Dismiss();
        selected(result);
    }
}
