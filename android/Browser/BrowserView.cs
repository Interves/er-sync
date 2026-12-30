using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using LL = Android.Widget.LinearLayout;
using G = Android.Views.GravityFlags;

namespace Berry;

internal sealed partial class BrowserPage
{
    static readonly Color Blue = Color.ParseColor("#365BD9"), Ink = Color.ParseColor("#182541"),
        Muted = Color.ParseColor("#60708D"), Tint = Color.ParseColor("#E8EEFF"), Paper = Color.ParseColor("#F4F6FB");
    Dialog dialog = null!;
    AlertDialog? menu, confirmation;
    HorizontalScrollView path = null!;
    LL crumbs = null!, notice = null!;
    EditText search = null!;
    ListView list = null!;
    FileRows adapter = null!;
    Action fitLayout = null!;
    TextView status = null!, up = null!, favorite = null!, sort = null!, types = null!,
        all = null!, done = null!, retry = null!, help = null!;
    int D(int dp) => dp < 0 ? dp : (int)(activity.Resources!.DisplayMetrics!.Density * dp + .5f);

    GradientDrawable Shape(Color color, int radius = 10)
    {
        var bg = new GradientDrawable();
        bg.SetColor(color);
        bg.SetCornerRadius(D(radius));
        return bg;
    }

    LL Box(bool horizontal = false) => new(activity)
    {
        Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical
    };

    void Put(LL parent, View view, int width = -1, int height = -2, int weight = 0, int left = 0, int top = 0) =>
        parent.AddView(view, new LL.LayoutParams(D(width), D(height), weight) { LeftMargin = D(left), TopMargin = D(top) });

    TextView Text(string text, int size, Color color, bool bold = false)
    {
        var v = new TextView(activity) { Text = text, TextSize = size, Gravity = G.CenterVertical };
        v.SetSingleLine(true);
        v.Ellipsize = TextUtils.TruncateAt.End;
        v.SetTextColor(color);
        if (bold) v.SetTypeface(Typeface.Default, TypefaceStyle.Bold);
        return v;
    }

    TextView Button(string caption, Action action, int size = 14, bool primary = false)
    {
        var v = Text(caption, size, primary ? Color.White : Blue, primary);
        v.Gravity = G.Center;
        v.SetPadding(D(8), 0, D(8), 0);
        v.Background = new RippleDrawable(Android.Content.Res.ColorStateList.ValueOf(Tint),
            Shape(primary ? Blue : Color.White), null);
        v.Click += (_, _) => action();
        v.Focusable = true;
        return v;
    }

    void Build()
    {
        dialog = new PickerDialog(activity, Back);
        var window = dialog.Window!;
        window.SetSoftInputMode(SoftInput.AdjustResize | SoftInput.StateAlwaysHidden);
        var page = Box();
        page.SetBackgroundColor(Paper);
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            window.SetDecorFitsSystemWindows(false);
            page.SetOnApplyWindowInsetsListener(new Insets());
        }
        var body = Box();
        body.SetPadding(D(14), D(6), D(14), D(10));
        Put(page, body, -1, -1);
        var title = Box(true);
        Put(title, Text(purpose, 19, Ink, true), 0, 44, 1);
        Put(title, Button("授权目录", ShowRoots), -2, 40);
        Put(body, title);

        var nav = Box(true);
        up = Button("↑", Back, 20);
        up.ContentDescription = "上一级";
        Put(nav, up, 42, 42);
        path = new HorizontalScrollView(activity) { HorizontalScrollBarEnabled = false };
        crumbs = Box(true);
        path.AddView(crumbs);
        Put(nav, path, 0, 42, 1, 6);
        favorite = Button("☆", Star, 23);
        Put(nav, favorite, 42, 42, 0, 6);
        Put(body, nav, top: 6);

        search = new EditText(activity)
        {
            Hint = "搜索当前目录", TextSize = 15, Background = Shape(Color.White),
            ImeOptions = ImeAction.Search, Gravity = G.CenterVertical
        };
        search.SetSingleLine(true);
        search.SetTextColor(Ink);
        search.SetHintTextColor(Muted);
        search.SetPadding(D(14), 0, D(14), 0);
        search.TextChanged += (_, _) => Refresh();
        search.EditorAction += (_, args) => { HideKeyboard(); args.Handled = true; };
        Put(body, search, -1, 44, top: 8);

        var tools = Box(true);
        Put(tools, Button("收藏", () => Places("收藏的目录", memory.Favorites)), 0, 40, 1);
        Put(tools, Button("最近", () => Places("最近访问", memory.Recent)), 0, 40, 1, 5);
        types = Button(Filters[filter], () => Options("文件类型", Filters, SetFilter), 13);
        if (!folder) Put(tools, types, 0, 40, 2, 5);
        sort = Button(Orders[order], () => Options("排序方式", Orders, SetOrder), 13);
        Put(tools, sort, 0, 40, 2, 5);
        Put(body, tools, top: 8);

        var summary = Box(true);
        status = Text("", 12, Muted);
        Put(summary, status, 0, 38, 1);
        all = Button("全选", ToggleAll, 13);
        if (multiple) Put(summary, all, -2, 34, 0, 6);
        Put(body, summary, top: 4);

        notice = Box();
        notice.SetPadding(D(16), D(14), D(16), D(16));
        notice.Background = Shape(Color.White);
        help = Text("", 14, Muted);
        help.SetSingleLine(false);
        Put(notice, help);
        retry = Button("", () => authorize(current), primary: true);
        Put(notice, retry, -1, 46, top: 12);
        Put(body, notice);

        adapter = new FileRows(this);
        list = new ListView(activity)
        {
            Divider = new ColorDrawable(Color.Transparent), DividerHeight = D(5), Adapter = adapter
        };
        list.SetClipToPadding(false);
        list.ItemClick += (_, args) => ItemClick(args.Position);
        list.ScrollStateChanged += (_, args) =>
        {
            if (args.ScrollState == ScrollState.Idle) SavePosition();
            if (args.ScrollState == ScrollState.TouchScroll) HideKeyboard();
        };
        Put(body, list, -1, 0, 1);

        var actions = Box(true);
        Put(actions, Button("取消", dialog.Dismiss, 15), 0, 48, 1);
        done = Button("确认", Submit, 15, true);
        Put(actions, done, 0, 48, 2, 8);
        Put(body, actions, top: 10);
        // Reserve space for results on small displays, especially while typing.
        void Fit()
        {
            bool shortScreen = body.Height > 0 && body.Height < D(435);
            bool typing = shortScreen && search.HasFocus;
            title.Visibility = typing ? ViewStates.Gone : ViewStates.Visible;
            nav.Visibility = typing ? ViewStates.Gone : ViewStates.Visible;
            tools.Visibility = typing || shortScreen && !search.Enabled ? ViewStates.Gone : ViewStates.Visible;
            summary.Visibility = shortScreen ? ViewStates.Gone : ViewStates.Visible;
            search.Visibility = shortScreen && !search.Enabled ? ViewStates.Gone : ViewStates.Visible;
        }
        fitLayout = Fit;
        body.LayoutChange += (_, _) => Fit();
        search.FocusChange += (_, _) => Fit();
        dialog.SetContentView(page);
        dialog.DismissEvent += (_, _) => Close();
        dialog.Show();
        window.SetLayout(-1, -1);
    }

    void HideKeyboard()
    {
        if (search.HasFocus && activity.GetSystemService(Context.InputMethodService) is InputMethodManager manager)
        {
            manager.HideSoftInputFromWindow(search.WindowToken, HideSoftInputFlags.None);
            search.ClearFocus();
        }
    }

    void Retry(string caption, string explanation)
    {
        notice.Visibility = caption.Length == 0 ? ViewStates.Gone : ViewStates.Visible;
        help.Text = explanation;
        retry.Text = caption;
    }

    void Breadcrumbs(BrowserPlace place)
    {
        crumbs.RemoveAllViews();
        foreach (var step in place.Trail())
        {
            bool first = crumbs.ChildCount == 0;
            if (!first) Put(crumbs, Text("  ›  ", 16, Muted), -2, 42);
            string name = first ? step.Label() : step.Id[(step.Id.LastIndexOf('/') + 1)..];
            var crumb = Button(name, () => Navigate(step));
            crumb.SetMaxWidth(D(225));
            crumb.Ellipsize = TextUtils.TruncateAt.Start;
            crumb.TooltipText = step.Label();
            Put(crumbs, crumb, -2, 42);
        }
        path.Post(() => path.FullScroll(FocusSearchDirection.Right));
    }

    void Buttons()
    {
        static void Toggle(View v, bool on) { v.Enabled = on; v.Alpha = on ? 1 : .42f; }
        Toggle(up, current != null && current.Trail().Skip(1).Any());
        bool star = current != null && memory.Favorites.Contains(current);
        favorite.Text = star ? "★" : "☆";
        favorite.ContentDescription = star ? "取消收藏目录" : "收藏当前目录";
        Toggle(favorite, listing != null || star);
        Toggle(search, listing != null);
        Toggle(types, listing != null);
        Toggle(sort, listing != null);
        if (multiple)
        {
            bool hasFiles = shown.Any(f => !f.Directory);
            all.Visibility = hasFiles ? ViewStates.Visible : ViewStates.Gone;
            all.Text = shown.All(f => f.Directory || chosen.ContainsKey(f.Id)) ? "取消全选" : "全选";
        }
        done.Text = folder ? "选择当前目录" : chosen.Count == 0 ? "请选择文件" : $"确认选择 ({chosen.Count})";
        Toggle(done, listing != null && (folder ? listing.CanCreate : chosen.Count > 0));
        fitLayout();
    }

    void Star()
    {
        if (current == null) return;
        if (!memory.Favorites.Remove(current)) memory.Favorites.Insert(0, current);
        memory.Save(activity);
        Buttons();
    }

    void Options(string title, string[] choices, Action<int> choose)
    {
        HideKeyboard();
        menu = new AlertDialog.Builder(activity).SetTitle(title)!.SetItems(choices, (_, args) => choose(args.Which))!
            .SetNegativeButton("取消", (_, _) => { })!.Show();
    }

    void Places(string title, List<BrowserPlace> entries)
    {
        if (entries.Count == 0)
        {
            Toast.MakeText(activity, title == "最近访问" ? "暂无访问记录" : "点路径旁的 ☆ 收藏目录", ToastLength.Short)!.Show();
            return;
        }
        var snapshot = entries.ToArray();
        Options(title, snapshot.Select(p => p.Label()).ToArray(), i => Navigate(snapshot[i]));
    }

    void ShowRoots()
    {
        HideKeyboard();
        var scroll = new ScrollView(activity);
        var inner = Box();
        inner.SetPadding(D(16), D(8), D(16), D(4));
        scroll.AddView(inner);

        void Render(BrowserPlace[] entries, string? moved = null)
        {
            inner.RemoveAllViews();
            if (entries.Length == 0) Put(inner, Text("暂无授权目录", 14, Muted), -1, 48);
            foreach (var entry in entries)
            {
                int index = inner.ChildCount;
                var row = Box();
                row.SetPadding(D(8), D(4), D(8), D(8));
                bool active = current?.Tree == entry.Tree;
                row.Background = Shape(active ? Tint : Paper);
                var open = Button(entry.Label(), () => { menu?.Dismiss(); Navigate(entry); }, 14, active);
                open.Gravity = G.Start | G.CenterVertical;
                open.SetSingleLine(false);
                open.SetMinHeight(D(46));
                open.SetPadding(D(10), D(8), D(10), D(8));
                open.ContentDescription = (active ? "当前授权目录，" : "打开目录，") + entry.Label();
                Put(row, open);

                void Move(int delta)
                {
                    int next = index + delta;
                    if (next < 0 || next >= entries.Length) return;
                    (entries[next], entries[index]) = (entries[index], entries[next]);
                    memory.RootOrder = entries.Select(e => e.Tree).ToList();
                    memory.Save(activity);
                    Render(entries, entry.Tree);
                }

                var actions = Box(true);
                var before = Button("上移", () => Move(-1), 13);
                var after = Button("下移", () => Move(1), 13);
                var remove = Button("删除授权", () => ConfirmRelease(entry, remaining => Render(remaining)), 13);
                remove.SetTextColor(Color.ParseColor("#BB3050"));
                if (index == 0) { before.Enabled = false; before.Alpha = .4f; }
                if (index + 1 == entries.Length) { after.Enabled = false; after.Alpha = .4f; }
                Put(actions, before, 0, 44, 2);
                Put(actions, after, 0, 44, 2, 5);
                Put(actions, remove, 0, 44, 3, 5);
                Put(row, actions, top: 5);
                Put(inner, row, top: 8);
                if (moved == entry.Tree) row.Post(() =>
                {
                    if (row.Top < scroll.ScrollY) scroll.ScrollTo(0, row.Top);
                    else if (row.Bottom > scroll.ScrollY + scroll.Height) scroll.ScrollTo(0, row.Bottom - scroll.Height);
                });
            }
        }

        var grants = roots();
        UpdateGrants(grants);
        Render(grants);
        menu = new AlertDialog.Builder(activity).SetTitle("授权目录")!.SetView(scroll)!
            .SetNegativeButton("关闭", (_, _) => { })!
            .SetPositiveButton("＋ 授权其他文件夹", (_, _) => authorize(null))!.Show();
    }

    void ConfirmRelease(BrowserPlace entry, Action<BrowserPlace[]> redraw)
    {
        bool Blocked()
        {
            string reason;
            try
            {
                if (!inUse(entry.Tree)) return false;
                reason = "该目录正用于同步或快传。请先解除该目录下文件的同步绑定，并等待相关快传完成或取消快传，再删除授权。";
            }
            catch (Exception) { reason = "暂时无法确认目录的使用状态，为保护文件访问权限，请稍后重试。"; }
            confirmation = new AlertDialog.Builder(activity).SetTitle("暂不能删除授权")!.SetMessage(reason)!
                .SetPositiveButton("知道了", (_, _) => { })!.Show();
            return true;
        }

        if (Blocked()) return;
        confirmation = new AlertDialog.Builder(activity).SetTitle("删除目录授权？")!
            .SetMessage(entry.Label() + "\n\n只撤销此目录的访问权限，不会删除文件。此授权下的收藏、访问记录和当前选择也会清除。")!
            .SetNegativeButton("取消", (_, _) => { })!
            .SetPositiveButton("删除授权", (_, _) =>
            {
                if (Blocked()) return; // A new transfer may have started while the dialog was open.
                BrowserPlace[] remaining;
                try { remaining = release(entry.Tree); }
                catch (Exception)
                {
                    Toast.MakeText(activity, "未能确认撤销授权，请重新打开授权目录检查", ToastLength.Long)!.Show();
                    return;
                }
                UpdateGrants(remaining);
                redraw(remaining);
            })!.Show();
    }

    void SetFilter(int i)
    {
        SavePosition();
        memory.Filter[scope] = filter = i;
        memory.Save(activity);
        types.Text = Filters[i];
        Refresh();
    }

    void SetOrder(int i)
    {
        if (listing == null) return;
        SavePosition();
        memory.Order[scope] = order = i;
        memory.Save(activity);
        sort.Text = Orders[i];
        contents = listing.Sorted(order);
        Refresh();
    }

    View Row(int index, View? recycled)
    {
        if (recycled is not LL row)
        {
            row = Box(true);
            row.SetPadding(D(12), D(10), D(10), D(10));
            var icon = Text("", 11, Blue, true);
            icon.Gravity = G.Center;
            icon.Background = Shape(Tint);
            Put(row, icon, 44, 44);
            var labels = Box();
            var name = Text("", 15, Ink, true);
            name.Ellipsize = TextUtils.TruncateAt.Middle;
            Put(labels, name, -1, 24);
            Put(labels, Text("", 11, Muted), -1, 20);
            Put(row, labels, 0, 44, 1, 10);
            var state = Text("", 21, Blue);
            state.Gravity = G.Center;
            Put(row, state, 28, 44, 0, 4);
        }
        var f = shown[index];
        bool marked = chosen.ContainsKey(f.Id);
        row.Background = Shape(marked ? Tint : Color.White, 12);
        string ext = f.Extension.ToUpperInvariant();
        ((TextView)row.GetChildAt(0)!).Text = f.Directory ? "目录" : ext == "" ? "文件" : ext;
        var fields = (LL)row.GetChildAt(1)!;
        ((TextView)fields.GetChildAt(0)!).Text = f.Name;
        ((TextView)fields.GetChildAt(1)!).Text = f.Details();
        ((TextView)row.GetChildAt(2)!).Text = f.Directory ? "›" : marked ? "✓" : multiple ? "□" : "○";
        row.ContentDescription = f.Name + "，" + f.Details() + (marked ? "，已选中" : "");
        return row;
    }

    sealed class FileRows(BrowserPage owner) : BaseAdapter<BrowserItem>
    {
        public override int Count => owner.shown.Count;
        public override BrowserItem this[int position] => owner.shown[position];
        public override long GetItemId(int position) => position;
        public override View GetView(int position, View? convertView, ViewGroup? parent) => owner.Row(position, convertView);
    }

    sealed class PickerDialog(Activity context, Action back) : Dialog(context, Android.Resource.Style.ThemeMaterialLightNoActionBar)
    {
        public override void OnBackPressed() => back();
    }

    sealed class Insets : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        public WindowInsets OnApplyWindowInsets(View? view, WindowInsets? insets)
        {
            if (view != null && insets != null && OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                var safe = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout() | WindowInsets.Type.Ime());
                view.SetPadding(safe.Left, safe.Top, safe.Right, safe.Bottom);
            }
            return insets!;
        }
    }
}
