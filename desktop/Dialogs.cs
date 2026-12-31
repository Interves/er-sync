using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Berry;

public partial class MainWindow
{
    sealed class Sheet : Window
    {
        readonly StackPanel body = new() { Margin = new Thickness(24, 18, 24, 24) };
        public Sheet(Window parent, string title)
        {
            Owner = parent;
            Title = App.DisplayName + " · " + title;
            Style = (Style)parent.FindResource("Shell");
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Width = 452;
            MaxHeight = Math.Min(SystemParameters.WorkArea.Height - 32, 740);
            SizeToContent = SizeToContent.Height;
            Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            Add(new TextBlock { Text = title, FontSize = 19, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 6) });
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        }
        public T Add<T>(T element) where T : UIElement { body.Children.Add(element); return element; }
        public TextBlock Note(string text) => Add(new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13, LineHeight = 21,
            Foreground = (Brush)FindResource("Sub"), Margin = new Thickness(0, 3, 0, 5)
        });
        public void Card(string label, string name, string meta)
        {
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = label, Foreground = (Brush)FindResource("Blue"), FontSize = 12 });
            stack.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 5, 0, 3), TextWrapping = TextWrapping.Wrap });
            stack.Children.Add(new TextBlock { Text = meta, Foreground = (Brush)FindResource("Sub"), FontSize = 12, TextWrapping = TextWrapping.Wrap });
            Add(new Border { Background = Brushes.White, CornerRadius = new CornerRadius(9), Child = stack,
                Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 6, 0, 6) });
        }
        public Button Command(string label, Action? action = null, bool primary = false, bool stay = false)
        {
            var button = Add(new Button { Content = label, Margin = new Thickness(0, 8, 0, 0), MinHeight = 39 });
            if (primary) button.Style = (Style)FindResource("Primary");
            button.Click += (_, _) =>
            {
                if (!stay) Close();
                action?.Invoke();
            };
            return button;
        }
    }

    void OnDevice(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        try
        {
            var peer = server.Peer;
            if (peer.Length == 0) { PairDialog(); return; }
            var dialog = new Sheet(this, "设备管理");
            dialog.Card("已配对手机", peer, engine.Incompatible ? "协议不兼容" : engine.Online ? "已连接 · 局域网加密通信" : "离线 · 手机打开应用后自动重连");
            if (engine.Compatibility != "") dialog.Note(engine.Compatibility);
            var ips = server.Addresses();
            dialog.Card("本机局域网地址", ips.Length > 0 ? string.Join("、", ips) : "未连接局域网", "端口 38769 · TCP / UDP");
            dialog.Note("文件同步只与这部手机进行。其他设备可用「添加互传设备」单独配对，不用解除当前配对。");
            if (engine.Rows.Any(r => r.Status == Status.Paused && r.LocalBound))
                dialog.Command("恢复同步列表…", () => ResumeFiles());
            dialog.Command("解除配对", () =>
            {
                if (QuickActive) { Report("有快传任务尚未完成，请先处理或取消，再解除配对。"); return; }
                var confirm = new Sheet(this, "解除与「" + peer + "」的配对？");
                confirm.Note("保留本机列表、分类、历史备份和快传记录。自动同步、分类同步和自动接收将关闭。两端原文件都不会删除。");
                var clear = confirm.Add(new CheckBox { Content = "同时清空本机同步列表（将失去备份入口）", Margin = new Thickness(0,12,0,8) });
                confirm.Command("解除配对", () =>
                {
                    bool remove = clear.IsChecked == true;
                    ResetReceiveSettings();
                    _ = Run(() => Task.Run(() => { engine.Reset(remove); server.Forget(); Devices.ClearPrimary(); }),
                        remove ? "已解除配对并清空本机列表，原文件已保留。" : "已解除配对，列表和原文件已保留。");
                }).Foreground = Brushes.Firebrick;
                confirm.Command("取消");
                confirm.ShowDialog();
            }).Foreground = Brushes.Firebrick;
            dialog.Command("完成", primary: true);
            dialog.ShowDialog();
        }
        catch (Exception ex) { Report(ex.Message); }
    }

    void ResumeFiles(Row? single = null)
    {
        var pair = server.PairingId;
        if (pair == "") { PairDialog(); return; }
        var rows = engine.Rows.Where(r => r.Status == Status.Paused && r.LocalBound && (single == null || single.Id == r.Id)).ToArray();
        if (rows.Length == 0) return;
        var sheet = new Sheet(this, "恢复同步列表");
        sheet.Note($"只向「{server.Peer}」共享勾选的文件信息。手机上可恢复原条目或绑定已有文件。双方确认后比对内容，自动同步保持关闭。");
        var list = new StackPanel();
        var boxes = rows.Select(r => new CheckBox { Content = new TextBlock { Text = r.DisplayPath, TextWrapping = TextWrapping.Wrap },
            Margin = new Thickness(0,6,0,6), IsChecked = single != null }).ToArray();
        foreach (var box in boxes) list.Children.Add(box);
        if (rows.Length > 1) sheet.Command("全选 / 取消全选", () =>
        {
            bool select = boxes.Any(b => b.IsChecked != true);
            foreach (var box in boxes) box.IsChecked = select;
        }, stay:true);
        sheet.Add(new ScrollViewer { Content=list, MaxHeight=300, VerticalScrollBarVisibility=ScrollBarVisibility.Auto });
        var apply = sheet.Command("恢复所选", () =>
        {
            if (pair != server.PairingId) return;
            var selected = rows.Where((_,i) => boxes[i].IsChecked == true).ToArray();
            _ = Run(() => engine.ResumeFilesAsync(selected), $"已恢复 {selected.Length} 个文件，等待手机核对。");
        }, true);
        void Update() => apply.IsEnabled = boxes.Any(b=>b.IsChecked == true);
        foreach(var box in boxes) { box.Checked += (_,_) => Update(); box.Unchecked += (_,_) => Update(); }
        Update();
        sheet.Command("暂不恢复");
        sheet.ShowDialog();
    }

    void PairDialog(bool direct = false)
    {
        var old=Devices.Peers.Select(p=>p.Id).ToArray();
        var dialog = new Sheet(this, direct?"互传配对 · "+Devices.DeviceName:"扫描二维码连接手机");
        dialog.Note(direct?"另一台设备打开「添加互传设备」扫码或粘贴配对码。请勿公开配对码。":"让手机和电脑接入同一局域网，打开手机端「蓝莓同步」扫码。只向自己的手机展示此二维码。");
        var image = new Image { Width = 252, Height = 252, SnapsToDevicePixels = true };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        var panel = dialog.Add(new Border { Background = Brushes.White, Child = image, CornerRadius = new CornerRadius(12),
            Padding = new Thickness(7), Margin = new Thickness(0, 10, 0, 8) });
        var hint = dialog.Note("");
        var ips = dialog.Add(new ComboBox { Padding = new Thickness(9, 6, 9, 6), MinHeight = 34 });
        dialog.Note($"多网卡时请选择与对方同网段的地址。若连接失败，请检查专用网络防火墙是否允许{App.DisplayName}（ErSync.exe）。");
        DateTime expires = DateTime.MinValue;
        string invitation = "";
        bool updating = false;
        void Draw()
        {
            if (updating) return;
            expires = DateTime.MinValue;
            invitation = "";
            if(direct) Devices.CancelInvite(); else server.CancelInvite();
            image.Source = null;
            panel.Visibility = Visibility.Collapsed;
            if (ips.SelectedItem is not string ip)
            {
                hint.Text = "未找到局域网地址，请检查网络连接后刷新。";
                return;
            }
            try
            {
                invitation = direct ? Devices.Invite(ip) : server.Invite(ip);
                image.Source = MakeQr(invitation);
                panel.Visibility = Visibility.Visible;
                expires = DateTime.UtcNow.AddMinutes(5);
                hint.Text = "一次性配对码 · 5 分钟内有效";
            }
            catch (Exception ex) { hint.Text = ex.Message; }
        }
        void Update()
        {
            try
            {
                updating = true;
                string? previous = ips.SelectedItem as string;
                var addresses = server.Addresses();
                ips.ItemsSource = addresses;
                ips.SelectedIndex = addresses.Length == 0 ? -1 : Math.Max(0, Array.IndexOf(addresses, previous));
                updating = false;
                Draw();
            }
            catch (Exception ex) { updating = false; hint.Text = ex.Message; }
        }
        ips.SelectionChanged += (_, _) => Draw();
        dialog.Command("刷新二维码", Update, primary: true, stay: true);
        dialog.Command("复制一次性配对码", () =>
        {
            if (invitation == "" || DateTime.UtcNow >= expires) { hint.Text = "请先刷新二维码。"; return; }
            try { Clipboard.SetText(invitation); hint.Text = "已复制，请勿分享给他人。请保持此窗口打开。"; }
            catch (Exception) { hint.Text = "无法写入剪贴板，请稍后再试。"; }
        }, stay: true);
        dialog.Command("取消");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) =>
        {
            if (direct ? Devices.Peers.Any(p=>!old.Contains(p.Id)) : server.Peer.Length > 0) { UpdatePeer(); dialog.Close(); }
            else if (expires != DateTime.MinValue && DateTime.UtcNow >= expires)
            {
                panel.Visibility = Visibility.Collapsed;
                hint.Text = "二维码已过期，请点击刷新。";
            }
        };
        pairingCodeVisible = true;
        ShowWelcome();
        try { Update(); timer.Start(); dialog.ShowDialog(); }
        finally
        {
            timer.Stop();
            if(direct) Devices.CancelInvite(); else server.CancelInvite();
            pairingCodeVisible = false;
            ShowWelcome();
        }
        if (direct)
        {
            if(Devices.Peers.FirstOrDefault(p=>!old.Contains(p.Id)) is { } added) ChooseDevice(added.Id);
            return;
        }
        if (server.Peer.Length > 0) ResumeFiles();
    }

    internal static BitmapSource MakeQr(string payload)
    {
        var matrix = new ZXing.QrCode.QRCodeWriter().encode(payload, ZXing.BarcodeFormat.QR_CODE, 252, 252);
        int w = matrix.Width, h = matrix.Height;
        var data = new byte[w * h];
        for (int y = 0; y < h; ++y)
            for (int x = 0; x < w; ++x) data[y * w + x] = matrix[x, y] ? (byte)16 : (byte)255;
        var source = BitmapSource.Create(w, h, 96, 96, PixelFormats.Gray8, null, data, w);
        source.Freeze();
        return source;
    }
}
