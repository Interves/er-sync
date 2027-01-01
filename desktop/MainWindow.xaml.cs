using Microsoft.Win32;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Berry;

public partial class MainWindow : Window
{
    readonly Engine engine;
    readonly Server server;
    readonly List<FileView> visible = new();
    readonly Dictionary<string, FileView> entries = new();
    readonly ConcurrentDictionary<string, (long done, long total, long ms)> transfers = new();
    readonly DispatcherTimer pulse = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly Forms.NotifyIcon tray;
    readonly System.Drawing.Icon icon;
    HashSet<string> alerts = new();
    readonly HashSet<string> activeTransfers = new();
    bool closing, explained, busy, scanning;
    int dirty = 1;
    readonly System.Diagnostics.Stopwatch pulseClock = System.Diagnostics.Stopwatch.StartNew();
    long nextPeer, nextScan = 6000;
    string? lastPeer, lastCompatibility;
    bool? lastOnline;
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "BlueberrySync";

    public MainWindow(string folder)
    {
        InitializeComponent();
        using (var stream = Application.GetResourceStream(new Uri("/berry.ico", UriKind.Relative)).Stream)
        {
            var frames = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames;
            Brand.Source = frames.OrderByDescending(f => f.PixelWidth).First();
        }
        Files.ItemsSource = shelfRows;
        LoadFoldedCategories(folder);
        quickFolderFile = Path.Combine(folder, "quick-folder.txt");
        engine = new Engine(folder, new WindowsStore(folder), true);
        engine.Quick.Sent+=OnSent;
        engine.Quick.Compress=CompressPhoto;
        engine.Quick.UseImageCache(Path.Combine(folder,"ImageCache"));
        engine.Changed += OnChanged;
        engine.TransferUpdated += OnTransferUpdate;
        engine.Clips.PriorityUpdated += OnPriority;
        engine.Devices.Updated += OnPeerTransfer;
        engine.SyncProgress += OnProgress;
        server = new Server(folder, engine);
        Devices.SetSyncPeer(server.Peer);
        LoadReceiveSettings(folder);
        server.Start();
        Devices.Enable(true);
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged+=NetworkChanged;
        QuickButton.MouseRightButtonUp += (_,e) =>
        {
            e.Handled=true;
            if (Devices.HasPeers) PickDevice(ChooseQuickFiles,"本次快传到");
            else ChooseQuickFiles(Devices.Selected);
        };
        SendClipButton.MouseRightButtonUp += (_,e) =>
        {
            e.Handled=true;
            if(submitClips!=null) {DismissClips();return;}
            if(Devices.HasPeers) PickDevice(PickClips); else OpenClips();
        };
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开" + App.DisplayName, null, (_, _) => RestoreWindow());
        var sendText = menu.Items.Add("发送剪贴板到手机", null, (_, _) => SendClip());
        Guid? menuClip = null;
        var copyText = menu.Items.Add("复制最新文字", null, (_, _) => CopyClip(engine.Clips.Messages.FirstOrDefault(m => m.Id == menuClip)));
        var sendFiles = menu.Items.Add("快传到手机…", null, (_, _) => { RestoreWindow(); if (IsActive) ChooseQuickFiles(Devices.Selected); });
        menu.Items.Add("最近图片",null,(_,_)=>ShowRecentPictures());
        var switchTarget = new Forms.ToolStripMenuItem("切换设备");
        menu.Items.Add(switchTarget);
        menu.Items.Add("全部同步", null, (_, _) => OnSyncAll(this, new RoutedEventArgs()));
        var startup = new Forms.ToolStripMenuItem("开机启动（最小化）");
        menu.Items.Add(startup);
        menu.Opening += (_, _) =>
        {
            menuClip = engine.Clips.Incoming?.Id;
            copyText.Enabled = menuClip != null;
            sendText.Text="发送剪贴板到 "+Destination;
            sendFiles.Text="快传到 "+Destination+"…";
            sendText.Enabled = !busy && Destination.Length != 0 && engine.Clips.Pending == null && (engine.Clips.Restriction == "" || engine.Quick.Restriction == "");
            sendFiles.Enabled = engine.Quick.Restriction == "";
            var targets=Targets();
            switchTarget.Visible=targets.Length>1;
            switchTarget.Enabled=!busy;
            foreach(var old in switchTarget.DropDownItems.Cast<Forms.ToolStripItem>().ToArray())
            {
                switchTarget.DropDownItems.Remove(old);
                old.Dispose();
            }
            foreach(var device in targets)
            {
                var item=new Forms.ToolStripMenuItem(device.Caption.Replace("&","&&")) {Checked=device.Current};
                item.Click+=(_,_)=>ChooseDevice(device.Id);
                switchTarget.DropDownItems.Add(item);
            }
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                startup.Checked = key?.GetValue(RunName) is string;
            }
            catch { startup.Enabled = false; }
        };
        startup.Click += (_, _) =>
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey);
                if (startup.Checked) key.DeleteValue(RunName, false);
                else key.SetValue(RunName, "\"" + Forms.Application.ExecutablePath + "\" --tray");
            }
            catch (Exception e) { Report(e.Message); }
        };
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出" + App.DisplayName, null, (_, _) =>
        {
            if (busy || QuickActive || transfers.Count > 0 || entries.Values.Any(i => i.Bar == Visibility.Visible))
            {
                RestoreWindow();
                if (!Confirm("有操作尚未完成，仍要退出吗？")) return;
            }
            closing = true;
            Application.Current.Shutdown();
        });
        icon = System.Drawing.Icon.ExtractAssociatedIcon(Forms.Application.ExecutablePath) ?? (System.Drawing.Icon)System.Drawing.SystemIcons.Application.Clone();
        tray = new Forms.NotifyIcon { Icon = icon, Text = App.DisplayName, ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) RestoreWindow(); };
        Application.Current.SessionEnding += (_, _) => closing = true;
        InitCorner(folder);
        InitIconDrop(folder);
        pulse.Tick += (_, _) => Tick();
        pulse.Start();
        Tick();
        Notice.Text = "关闭窗口后仍在托盘运行，右键托盘图标可退出。";
        if (entries.Count != 0) _ = ScanLocal();
    }

    async Task ScanLocal()
    {
        if (!engine.Rows.Any(r => r.LocalBound && r.Status != Status.Paused)) return;
        scanning = true;
        try { await engine.ScanAsync(); }
        catch (Exception ex) { if (!closing) Report("检查本地文件失败：" + ex.Message); }
        finally { scanning = false; }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        DismissClips();
        if (!closing)
        {
            e.Cancel = true;
            Hide();
            if (!explained)
            {
                explained = true;
                Brief("蓝莓同步已收至托盘");
            }
        }
        base.OnClosing(e);
    }

    int networkRevision;
    async void NetworkChanged(object? sender,EventArgs e)
    {
        var revision=Interlocked.Increment(ref networkRevision);
        await Task.Delay(450).ConfigureAwait(false);
        if(!closing && revision==Volatile.Read(ref networkRevision)) Devices.NetworkChanged();
    }

    protected override void OnClosed(EventArgs e)
    {
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged-=NetworkChanged;
        pulse.Stop();
        receiptTip?.Close();
        photos?.Close();
        iconDrop?.Dispose();
        StopCorner();
        tray.Visible = false;
        tray.ContextMenuStrip?.Dispose();
        tray.Dispose();
        icon.Dispose();
        engine.Quick.Sent-=OnSent;
        engine.Changed -= OnChanged;
        engine.TransferUpdated -= OnTransferUpdate;
        engine.Clips.PriorityUpdated -= OnPriority;
        engine.Devices.Updated -= OnPeerTransfer;
        engine.SyncProgress -= OnProgress;
        server.Dispose();
        engine.Dispose();
        base.OnClosed(e);
    }

    internal void RestoreWindow()
    {
        if (closing) return;
        receiptTip?.Close();
        Show();
        Tick();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    int transferUpdateQueued;
    void OnPriority(string id,Guid received) => OnTransferUpdate();
    void OnPeerTransfer(string id) => OnTransferUpdate();
    void OnTransferUpdate()
    {
        if (closing || Interlocked.Exchange(ref transferUpdateQueued,1)!=0) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            Interlocked.Exchange(ref transferUpdateQueued,0);
            if (closing) return;
            RefreshClipboard();
            UpdateQuick();
            UpdateCornerJob();
            AdjustPulse();
        }));
    }

    void OnChanged() => Interlocked.Exchange(ref dirty, 1);
    void OnProgress(string id, long done, long total, long ms) => transfers[id] = (done, total, ms);

    void AdjustPulse()
    {
        // Incoming messages bypass this timer through OnTransferUpdate.
        int ms = engine.Quick.Active || busy || !transfers.IsEmpty ||
            quickDialog || refreshQueue != null || refreshClipPanel != null ? 250 :
            IsVisible && WindowState != WindowState.Minimized ? 1000 : 2000;
        if (pulse.Interval.TotalMilliseconds != ms) pulse.Interval = TimeSpan.FromMilliseconds(ms);
    }

    void Tick()
    {
        if (closing) return;
        long now = pulseClock.ElapsedMilliseconds;
        AdjustPulse();
        bool updatePeer = now >= nextPeer;
        if (updatePeer) { nextPeer = now + 1000; UpdatePeer(); corner?.PlaceByTaskbar(); }
        RefreshClipboard();
        UpdateQuick();
        UpdateCornerJob();
        if (now >= nextScan)
        {
            nextScan = now + 6000;
            if (!scanning && !busy && !engine.Online && entries.Count > 0) _ = ScanLocal();
        }
        if (!transfers.IsEmpty) foreach (var id in transfers.Keys)
            if (transfers.TryRemove(id, out var p))
            {
                activeTransfers.Add(id);
                if (entries.TryGetValue(id, out var entry)) entry.Progress(p.done, p.total, p.ms);
            }
        if (Interlocked.Exchange(ref dirty, 0) != 0) UpdateRows();
        if (updatePeer)
            foreach (var item in entries.Values)
                if (item.Bar == Visibility.Visible && DateTime.UtcNow - item.LastProgress > TimeSpan.FromSeconds(8)) item.Refresh(item.Row);
    }

    string lastDeviceInfo="";
    void UpdatePeer()
    {
        Devices.SetSyncPeer(server.Peer);
        var peer = Destination;
        bool paired = peer.Length != 0, online = paired && IsOnline(Devices.Selected);
        string mode = Devices.Selected=="" ? engine.Compatibility : "";
        var targets=Targets();
        var suggested=targets.FirstOrDefault(p=>p.Recommended);
        int count=targets.Count(p=>p.Online);
        string details=server.Peer+"|"+Devices.Selected+"|"+count+"|"+targets.Length+"|"+suggested?.Id+"|"+suggested?.Name;
        if (lastPeer == peer && lastOnline == online && lastCompatibility == mode && lastDeviceInfo==details) return;
        lastDeviceInfo=details;
        ShowWelcome();
        lastCompatibility = mode;
        if (lastPeer == "" && paired) Report("已成功配对「" + peer + "」。");
        lastPeer = peer;
        lastOnline = online;
        PeerText.Text = !paired ? "手机尚未配对" : peer + (engine.Incompatible ? " · 协议不兼容" : online ? " · 已连接" : " · 离线");
        PeerText.ToolTip = PeerText.Text + (mode == "" ? "" : "\n" + mode);
        PeerHint.Text = !paired ? "同一局域网内扫码连接" : engine.Incompatible ? "请更新较旧的一端" :
            !online ? "请在同一局域网打开手机端" : mode == "" ? "局域网加密连接" : mode;
        DropDestination.Text = "松开鼠标，快传到"+(peer==""?"当前设备":peer);
        SuggestedTarget.Visibility=suggested==null ? Visibility.Collapsed : Visibility.Visible;
        PeerHint.Visibility=suggested==null ? Visibility.Visible : Visibility.Collapsed;
        SuggestedTarget.Tag=suggested?.Id;
        SuggestionLabel.Text=suggested==null ? "" : "切换到 "+suggested.Name+" ›";
        SuggestedTarget.ToolTip=SuggestionLabel.Text;
        if (Devices.HasPeers)
        {
            PeerText.Text=paired ? Devices.Glyph(Devices.Selected,peer)+" "+peer+" · "+(online?"在线":"离线") : "请选择快传设备";
            PeerHint.Text=count+" 台在线 · "+(Devices.Selected=="" && paired ? "同步与快传" : "仅互传");
            PeerText.ToolTip=PeerText.Text+"  "+PeerHint.Text+(server.Peer!="" ? " · 同步设备 "+PeerName("") : "");
        }
        if(!Devices.HasPeers && paired) PeerText.Text=Devices.Glyph("",peer)+" "+PeerText.Text;
        // History is local and remains available even when the peer cannot receive files.
        QuickButton.ToolTip = "打开快传和收发历史。拖到这一行直接快传，右键" +
            (Devices.HasPeers ? "临时选择设备" : "直接选择文件");
        PairButton.Content = Devices.HasPeers ? "切换设备 ▾" : paired ? "设备管理" : "连接设备";
        OnlineDot.Fill = new SolidColorBrush(online ? Color.FromRgb(19, 168, 127) : Color.FromRgb(144, 158, 184));
    }

    void OnShelfScroll(object sender, ScrollChangedEventArgs args)
    {
        if (args.OriginalSource is ScrollViewer scroll)
            ShelfHeader.Padding = new Thickness(20,10,scroll.ComputedVerticalScrollBarVisibility == Visibility.Visible
                ? SystemParameters.VerticalScrollBarWidth : 0,10);
    }

    void UpdateRows()
    {
        var rows = engine.Rows;
        var ids = new HashSet<string>(rows.Select(r => r.Id));
        foreach (var key in entries.Keys.Where(k => !ids.Contains(k)).ToArray()) entries.Remove(key);
        var next = new HashSet<string>();
        int completed = 0;
        foreach (var row in rows)
        {
            if (!entries.TryGetValue(row.Id, out var item)) entries[row.Id] = new FileView(row);
            else item.Refresh(row);
            if (!row.Queued && row.Status is Status.Conflict or Status.Error or Status.Missing) next.Add(row.Id);
            if (!row.Queued && row.Status == Status.Synced && activeTransfers.Remove(row.Id)) completed++;
        }
        activeTransfers.IntersectWith(ids);
        if (!IsActive && next.Except(alerts).Any()) Attention($"{next.Count} 个文件需要处理 · 点击查看");
        else if (completed > 0) Report($"已同步 {completed} 个文件");
        alerts = next;
        ApplyFilter();
    }

    static bool IsPending(Row r) => r.Queued || r.Status is Status.PcNew or Status.PhoneNew;
    static bool IsProblem(Row r) => r.Status is Status.Missing or Status.Error;
    void ApplyFilter()
    {
        string q = Query.Text.Trim();
        bool Match(string s) => s.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
        var settings = engine.Organization;
        var rows = engine.Rows;
        UpdateCategories(rows, settings);
        SortButton.Content = settings.Sort == ListSort.Original ? "排序 ▾" : Organizer.Label(settings.Sort) + " ▾";
        var results = settings.Order(rows).Where(r => entries.ContainsKey(r.Id) && (groupFilter == null || settings.Group(r.Id) == groupFilter))
            .Select(r => entries[r.Id]).Where(item => q.Length == 0 || Match(item.Name) || Match(item.Row.DisplayPath) || Match(item.Row.PhoneName)).ToArray();
        Every.Content = $"全部状态  {results.Length}";
        Pending.Content = $"待同步  {results.Count(i => IsPending(i.Row))}";
        // Keep the selected tab available when its last match disappears.
        static void ShowStatus(RadioButton button, string label, int count)
        {
            button.Content = $"{label}  {count}";
            button.Visibility = count > 0 || button.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }
        ShowStatus(Conflicts, "冲突", results.Count(i => i.Row.Status == Status.Conflict));
        ShowStatus(Unbound, "未绑定", results.Count(i => i.Row.Status == Status.Waiting));
        ShowStatus(Problems, "异常", results.Count(i => IsProblem(i.Row)));
        var matches = results.Where(item =>
        {
            var row = item.Row;
            return (Pending.IsChecked != true || IsPending(row)) && (Conflicts.IsChecked != true || row.Status == Status.Conflict) &&
                (Unbound.IsChecked != true || row.Status == Status.Waiting) && (Problems.IsChecked != true || IsProblem(row));
        }).ToArray();
        BuildShelf(matches, rows, settings, q.Length != 0);
        int index = visible.Count;
        UpdatePicking();
        ShowWelcome();
        bool emptyCategory = groupFilter != null && !rows.Any(r => settings.Group(r.Id) == groupFilter);
        EmptyTitle.Text = emptyCategory ? "此分类还没有文件" : entries.Count == 0 ? "把要同步的文件拖到这里" : "没有符合条件的文件";
        EmptyHint.Text = emptyCategory ? "在「全部分类」中用文件的 ⋯ 菜单或多选，将文件移到此分类。" : entries.Count == 0 ? "也可以点击「添加文件」，再到手机端下载或绑定已有文件。" : "切换分类或清除搜索条件后再试。";
        CountText.Text = index == entries.Count ? $"共 {index} 个文件" : $"显示 {index} / {entries.Count} 个文件";
    }

    bool pairingCodeVisible;
    void ShowWelcome()
    {
        if (engine == null || server == null) return;
        bool show = !pairingCodeVisible && entries.Count == 0 && groupFilter == null && Query.Text.Length == 0 &&
            server.Peer.Length == 0 && !Devices.HasPeers;
        Empty.Visibility = !show && shelfRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Welcome.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show && DownloadCode.Source == null)
            DownloadCode.Source = MakeQr(Updates.Download(new Version(2,8,0), true));
    }

    void OnFilter(object sender, RoutedEventArgs e) { if (IsInitialized) ApplyFilter(); }
    void OnQuery(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        Placeholder.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearSearch.Visibility = Query.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ApplyFilter();
    }
    void OnClearSearch(object sender, RoutedEventArgs e) { Query.Clear(); Query.Focus(); }
    void OnKey(object sender, KeyEventArgs e)
    {
        if(submitClips!=null)
        {
            if(e.Key==Key.Escape) {e.Handled=true;DismissClips();}
            return;
        }
        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key is Key.S or Key.C)
        {
            if (!e.IsRepeat)
            {
                if (e.Key == Key.S) SendClip();
                else CopyClip(homeClip);
            }
        }
        else if (e.Key == Key.F5) OnRefresh(sender, e);
        else if (NavigateSelection(e.Key, Keyboard.Modifiers)) { }
        else if (e.Key == Key.Escape && (picking || picked.Count > 0) && !Query.IsKeyboardFocusWithin) SetPicking(false);
        else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control && !Query.IsKeyboardFocusWithin) SelectAllVisible(true);
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { Query.Focus(); Query.SelectAll(); }
        else if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control) OnAdd(sender, e);
        else if (e.Key == Key.Escape && Query.Text.Length > 0) Query.Clear();
        else if (e.Key == Key.Enter && Keyboard.FocusedElement is ListBoxItem { DataContext: FileView item }) { if (picking) TogglePick(item); else Primary(item); }
        else return;
        e.Handled = true;
    }

    void Report(string message)
    {
        Notice.Text = message;
        if (!IsVisible || WindowState == WindowState.Minimized) Brief(message);
    }
    bool Confirm(string prompt) => MessageBox.Show(this, prompt, App.DisplayName, MessageBoxButton.YesNo,
        MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    async Task Run(Func<Task> operation, string success, Func<string>? reportResult = null)
    {
        if (busy) { Report("正在处理其他操作，请稍后再试。"); return; }
        busy = true;
        AddButton.IsEnabled = RefreshButton.IsEnabled = AllButton.IsEnabled = PairButton.IsEnabled = false;
        Notice.Text = "正在处理，请稍候…";
        try
        {
            await operation();
            if (!closing) Report(reportResult?.Invoke() ?? success);
        }
        catch (Exception e)
        {
            if (closing) return;
            Report("操作未完成：" + e.Message);
            if (IsVisible && IsActive) MessageBox.Show(this, e.Message, "操作未完成", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            busy = false;
            AddButton.IsEnabled = RefreshButton.IsEnabled = AllButton.IsEnabled = PairButton.IsEnabled = true;
            OnChanged();
        }
    }

    void OnRefresh(object sender, RoutedEventArgs e) => _ = Run(engine.RefreshAsync, "已重新检查电脑文件 · " + DateTime.Now.ToString("HH:mm:ss"));
    void OnSyncAll(object sender, RoutedEventArgs e) => _ = Run(engine.SyncAllAsync, "已提交同步请求，手机连接后执行。冲突文件需单独处理。");
    void OnAdd(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        var picker = new OpenFileDialog { Multiselect = true, Title = "添加同步文件", DereferenceLinks = false };
        if (picker.ShowDialog(this) == true) AddFiles(picker.FileNames);
    }
    void AddFiles(string[] paths)
    {
        if (paths.Length == 0 || paths.Any(Directory.Exists)) { Report("仅支持文件，请不要拖入文件夹。"); return; }
        groupFilter = null;
        if (picking) SetPicking(false);
        Every.IsChecked = true;
        if (Query.Text.Length != 0) Query.Clear();
        _ = Run(() => engine.AddAsync(paths), "已添加到同步列表，请在手机上下载或绑定已有文件。");
    }
    // Hidden (not collapsed) keeps the full toolbar bounds identical before and during a drag.
    bool OverQuick(DragEventArgs e) => new Rect(QuickTarget.RenderSize).Contains(e.GetPosition(QuickTarget));
    DispatcherOperation? pendingLeave;
    void ShowDropTarget(bool files, bool quick, bool allowed)
    {
        pendingLeave?.Abort();
        pendingLeave = null;
        string prompt = !files ? "" : quick && engine.Quick.Restriction != "" ? engine.Quick.Restriction :
            !allowed ? "正在处理，请稍后再试" : quick ? "松开鼠标，快传到当前设备，不建立绑定" :
            engine.Quick.Restriction != "" ? "松开鼠标，添加到同步列表" : "只想发送一次？拖到上方「快传」所在行即可，不建立同步绑定。";
        if (DropPrompt.Text == prompt) return;
        DropPrompt.Text = prompt;
        Notice.Visibility = files ? Visibility.Hidden : Visibility.Visible;
        DropPrompt.Visibility = files ? Visibility.Visible : Visibility.Hidden;
        DropArea.Visibility = files && allowed && !quick ? Visibility.Visible : Visibility.Hidden;
        QuickTarget.Visibility = files && allowed && quick ? Visibility.Visible : Visibility.Hidden;
        // Keep the row's layout and drag targets stable while hiding its controls.
        QuickToolbar.Opacity = QuickTarget.Visibility == Visibility.Visible ? 0 : 1;
    }
    void OnDragOver(object sender, DragEventArgs e)
    {
        DismissClips();
        if (HandleSortDrag(e, false)) return;
        bool quick = OverQuick(e);
        bool files = e.Data.GetDataPresent(DataFormats.FileDrop);
        bool allowed = files && (quick ? !preparingQuick && engine.Quick.Restriction == "" : !busy);
        ShowDropTarget(files, quick, allowed);
        e.Effects = allowed ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }
    void OnDragLeave(object sender, DragEventArgs e)
    {
        // Crossing a child raises Leave then Enter in the same WPF drag dispatch.
        // Only clear the highlight if no new target claimed the drag.
        if (pendingLeave == null && DropPrompt.Visibility == Visibility.Visible)
            pendingLeave = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                pendingLeave = null;
                ShowDropTarget(false, false, false);
            }));
        if (sortDrag != null) ScheduleClearInsertion();
    }
    void OnDrop(object sender, DragEventArgs e)
    {
        ShowDropTarget(false, false, false);
        if (HandleSortDrag(e, true)) return;
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        if (OverQuick(e))
        {
            if (preparingQuick || engine.Quick.Restriction != "") return;
            _ = SendQuick(files);
        }
        else if (!busy) AddFiles(files);
        else return;
        e.Effects = DragDropEffects.Copy;
    }
}
