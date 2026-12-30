using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Views;
using Android.Widget;
using Orientation = Android.Widget.Orientation;
using G = Android.Views.GravityFlags;
using LL = Android.Widget.LinearLayout;

namespace Berry;

public sealed partial class MainActivity
{
    const int Fill = -1, Wrap = -2;
    static readonly Color Paper = Color.ParseColor("#F4F6FB"), Ink = Color.ParseColor("#182541"),
        Sub = Color.ParseColor("#62708B"), Blue = Color.ParseColor("#365BD9"), Ice = Color.ParseColor("#EAF0FF"),
        Green = Color.ParseColor("#097858"), Red = Color.ParseColor("#BD334F"), Orange = Color.ParseColor("#AE540E"),
        Violet = Color.ParseColor("#7650B9"), White = Color.White;
    int D(float dp) => (int)Math.Round(dp * Resources!.DisplayMetrics!.Density);
    LL Box(bool row = false) => new(this) { Orientation = row ? Orientation.Horizontal : Orientation.Vertical };
    GradientDrawable Round(Color color, int radius = 14)
    {
        var shape = new GradientDrawable();
        shape.SetColor(color);
        shape.SetCornerRadius(D(radius));
        return shape;
    }
    TextView Text(string text, int size, Color color, bool bold = false, G gravity = G.CenterVertical | G.Start)
    {
        var label = new TextView(this) { Text = text, TextSize = size, Gravity = gravity };
        label.SetTextColor(color);
        if (bold) label.SetTypeface(Typeface.Default, TypefaceStyle.Bold);
        return label;
    }
    void Put(LL box, View child, int width = Fill, int height = Wrap, float weight = 0, int top = 0, int left = 0)
    {
        var p = new LL.LayoutParams(width > 0 ? D(width) : width, height > 0 ? D(height) : height, weight)
        { TopMargin = D(top), LeftMargin = D(left) };
        box.AddView(child, p);
    }
    void ButtonStyle(TextView label, Color background, Color text)
    {
        label.SetTextColor(text);
        label.Background = new RippleDrawable(ColorStateList.ValueOf(Color.Argb(45, 50, 80, 170)), Round(background, 12), null);
    }
    TextView ButtonText(string title, Action action, bool primary = false)
    {
        var label = Text(title, 14, Blue, true, G.Center);
        label.SetPadding(D(8), 0, D(8), 0);
        ButtonStyle(label, primary ? Blue : Ice, primary ? White : Blue);
        label.Click += (_, _) => action();
        label.Focusable = true;
        return label;
    }
    static void Ellipsis(TextView text, int lines = 1)
    {
        text.SetMaxLines(lines);
        text.Ellipsize = TextUtils.TruncateAt.End;
    }

    sealed class Insets : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        public WindowInsets OnApplyWindowInsets(View? view, WindowInsets? insets)
        {
            if (view != null && insets != null && OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                var b = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout() | WindowInsets.Type.Ime());
                view.SetPadding(b.Left, b.Top, b.Right, b.Bottom);
            }
            return insets!;
        }
    }

    LL root = null!, empty = null!;
    TextView connection = null!, linkAction = null!, moreButton = null!, emptyTitle = null!, emptyText = null!, emptyAction = null!;
    readonly TextView[] filters = new TextView[3];
    ListView files = null!;
    RowsAdapter adapter = null!;
    int tab;
    string query = "";

    void BuildScreen()
    {
        root = Box();
        root.SetBackgroundColor(Paper);
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            Window!.SetDecorFitsSystemWindows(false);
            root.SetOnApplyWindowInsetsListener(new Insets());
        }
        var header = Box(true);
        header.SetGravity(G.CenterVertical);
        header.SetPadding(D(18), 0, D(16), 0);
        var icon = new ImageView(this);
        icon.SetImageResource(Resource.Drawable.berry);
        Put(header, icon, 36, 36);
        var brand = Box();
        var title = Text("蓝莓同步", 21, Ink, true);
        Ellipsis(title);
        Put(brand, title);
        connection = Text("", 12, Sub);
        connection.Click+=(_,_)=>UseSuggestion();
        Ellipsis(connection);
        Put(brand, connection);
        Put(header, brand, 0, Wrap, 1, left: 10);
        linkAction = ButtonText("配对电脑", () => PickDevice());
        Put(header, linkAction, Wrap, 40, left: 4);
        moreButton = ButtonText("更多", OpenTools);
        Put(header, moreButton, Wrap, 40, left: 6);
        Put(root, header, Fill, 64);
        AddClipboardBar();

        var bar = Box(true);
        bar.SetPadding(D(12), 0, D(12), 0);
        for (int i = 0; i < filters.Length; i++)
        {
            int index = i;
            filters[i] = ButtonText("", () => { tab = index; Render(); files.SetSelection(0); });
            filters[i].SetSingleLine(true);
            filters[i].SetAutoSizeTextTypeUniformWithConfiguration(10, 13, 1, (int)Android.Util.ComplexUnitType.Sp);
            filters[i].SetPadding(0, 0, 0, 0);
            Put(bar, filters[i], 0, 40, 1);
        }
        search = ButtonText("搜索", Search);
        ButtonStyle(search, Paper, Blue);
        Put(bar, search, Wrap, 40);
        Put(root, bar);
        AddOrganizer(bar);

        empty = Box();
        empty.SetGravity(G.Center);
        empty.SetPadding(D(30), 0, D(30), 0);
        emptyTitle = Text("", 19, Ink, true, G.Center);
        emptyText = Text("", 14, Sub, false, G.Center);
        emptyText.SetLineSpacing(D(4), 1);
        emptyAction = ButtonText("", () =>
        {
            if (query.Length > 0 || tab != 0 || groupFilter != null) { tab = 0; query = ""; groupFilter = null; Render(); }
            else if (peer == null) ScanPair();
            else AddFiles();
        });
        var art = new ImageView(this);
        art.SetImageResource(Resource.Drawable.berry);
        Put(empty, art, 78, 78);
        Put(empty, emptyTitle, top: 20);
        Put(empty, emptyText, top: 10);
        Put(empty, emptyAction, 164, 46, top: 20);
        var emptyScroll = new ScrollView(this) { FillViewport = true };
        emptyScroll.AddView(empty);
        adapter = new RowsAdapter(this);
        files = new ListView(this) { Divider = null, Adapter = adapter, VerticalScrollBarEnabled = false };
        files.Selector = new ColorDrawable(Color.Transparent);
        files.SetPadding(D(14), D(4), D(14), D(10));
        files.SetClipToPadding(false);
        files.EmptyView = emptyScroll;
        Put(root, new RefreshPanel(this, emptyScroll), Fill, 0, 1);

        var footer = Box(true);
        footer.SetBackgroundColor(White);
        footer.SetPadding(D(12), D(12), D(12), D(12));
        Put(footer, ButtonText("全部同步", SyncAll), 0, 48, 1);
        quickButton = ButtonText("快传", OpenQuick);
        Put(footer, quickButton, 0, 48, 1, left: 8);
        Put(footer, ButtonText("＋ 添加文件", AddFiles, true), 0, 48, 1.15f, left: 8);
        Put(root, footer);
        SetContentView(root);
    }

    TextView search = null!;
    bool Connected => lastCheck != null && connectionError == "" && engine.Online;

    void ShowConnection()
    {
        // Reuse the single-line subtitle; inserting a status row shifts the list on every operation.
        string detail = progressLabel != "" ? progressLabel : action;
        if(detail=="") detail=briefStatus;
        connection.Text = detail != "" ? detail : peer == null ? (pairing ? "正在配对…" : "尚未连接电脑") :
            Connected ? (engine.Compatibility == "" ? $"已连接  ·  {lastCheck:HH:mm} 检查" : engine.Compatibility) :
            polling && lastCheck == null && connectionError == "" ? "正在连接…" : session.ConnectionStatus;
        connection.SetTextColor(detail != "" ? Blue : Connected ? Green : Sub);
        linkAction.Text = Book.HasPeers ? "切换设备 ▾" : peer == null ? "连接设备" : "设备管理";
        suggestedTarget=null;
        if(Book.HasPeers && detail == "")
        {
            var targets=Targets();
            var current=targets.FirstOrDefault(d=>d.Current);
            var suggested=targets.FirstOrDefault(d=>d.Recommended);
            if(suggested!=null)
            {
                suggestedTarget=suggested.Id;
                connection.Text=(current==null ? "" : current.Name+"离线 · ")+"切到"+suggested.Name+" ›";
                connection.SetTextColor(Blue);
            }
            else
            {
                connection.Text=current==null ? "请选择快传目标" : "发往 "+current.Display+
                    (current.Online ? " · "+targets.Count(d=>d.Online)+" 台在线" : " · 离线");
                connection.SetTextColor(current?.Online==true?Green:Sub);
            }
        }
        connection.Clickable=suggestedTarget!=null;
    }

    (Row[] Rows, Organizer Settings, string Query, int Tab, string? Group, bool Paired, bool Multi, int Folds)? lastShelf;
    int foldRevision;
    void Render()
    {
        ShowConnection();
        RefreshClipboard();
        var all = engine.Rows;
        var settings = engine.Organization;
        var state=(all,settings,query,tab,groupFilter,peer!=null,Book.HasPeers,foldRevision);
        if (lastShelf == state) return;
        lastShelf=state;
        search.Text = query == "" ? "搜索" : "已筛选";
        ButtonStyle(search, query == "" ? Paper : Ice, Blue);
        if (groupFilter is { Length: > 0 } && !settings.Groups(all).Contains(groupFilter)) groupFilter = null;
        var shown = settings.Order(all.Where(r => (groupFilter == null || settings.Group(r.Id) == groupFilter) &&
            (query.Length == 0 || r.Name.Contains(query,StringComparison.OrdinalIgnoreCase) || r.PhoneName.Contains(query,StringComparison.OrdinalIgnoreCase) || r.PcName.Contains(query,StringComparison.OrdinalIgnoreCase))));
        var pending = shown.Where(r => r.Status is not (Status.Synced or Status.Conflict or Status.Paused)).ToArray();
        var conflicts = shown.Where(r => r.Status == Status.Conflict).ToArray();
        filters[0].Text = $"全部 {shown.Length}";
        filters[1].Text = $"待同步 {pending.Length}";
        filters[2].Visibility = conflicts.Length > 0 || tab == 2 ? ViewStates.Visible : ViewStates.Gone;
        filters[2].Text = $"冲突 {conflicts.Length}";
        for (int i = 0; i < filters.Length; i++)
            ButtonStyle(filters[i], tab == i ? Blue : Paper, tab == i ? White : i == 2 && conflicts.Length > 0 ? Red : Sub);
        var filtered = tab != 0 || query != "" || groupFilter != null;
        emptyTitle.Text = filtered ? "没有符合条件的文件" : peer == null ? "把电脑和手机连起来" : "添加第一份文件";
        emptyText.Text = filtered ? "更换筛选条件，或查看全部文件。" : peer == null ?
            "将两台设备连接到同一局域网，\n扫描电脑上的二维码即可配对。" : "可以绑定电脑上已有的文件，\n也可以把手机文件发送到电脑。";
        emptyAction.Text = filtered ? "查看全部" : peer == null ? "扫码配对" : "从手机添加";
        if(!filtered && peer==null && Book.HasPeers)
        {
            emptyTitle.Text="可以开始互传了";
            emptyText.Text="点击发送剪贴板、相册快传或下方快传。\n需要同步文件时，可另行连接同步电脑。";
            emptyAction.Text="扫码连接同步电脑";
        }
        var matches = tab == 1 ? pending : tab == 2 ? conflicts : shown;
        var entries = GroupSections.Build(matches, all, settings, groupFilter == null, tab != 0 || query != "", query != "", foldedGroups);
        UpdateOrganizer(entries.Select(entry => entry.File).OfType<Row>().ToArray(), settings);
        adapter.Update(entries, settings, query != "");
    }

    void Search()
    {
        var field = new EditText(this) { Text = query, Hint = "输入电脑或手机文件名" };
        field.SetSingleLine(true);
        field.SetSelection(query.Length);
        var panel = Box();
        Put(panel, field);
        var dialog = Sheet("搜索文件", panel);
        Option(panel, dialog, "搜索", () => { query = field.Text?.Trim() ?? ""; Render(); }, true);
        if (query.Length != 0) Option(panel, dialog, "清除搜索", () => { query = ""; Render(); });
    }
}
