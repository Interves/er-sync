using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Berry;

public partial class MainWindow
{
    Guid? seenClip;
    bool clipBadge;
    ClipMessage? homeClip;
    Guid? copiedClip;
    bool clipWaiting;

    void OnSendClip(object sender, RoutedEventArgs e)
    {
        if (clipWaiting || engine.Clips.Pending != null) OpenClips();
        else if (Destination.Length == 0) PickDevice();
        else PickClips(Devices.Selected);
    }

    void OnCopyClip(object sender, RoutedEventArgs e) => CopyClip(homeClip);

    void SendClip(string? once = null)
    {
        var id=once ?? Devices.Selected;
        var peer = PeerName(id);
        if (peer.Length == 0) { Report("请先连接设备。"); return; }
        if (engine.Clips.LimitFor(id) != "" && engine.Quick.LimitFor(id) != "") { Report(engine.Clips.LimitFor(id)); return; }
        if (busy || closing || !IsEnabled) { Report("请先完成当前操作。"); return; }
        if (engine.Clips.PendingFor(id) != null) { Report("上一条文字仍在等待送达，可在剪贴板互传中取消。"); return; }
        try
        {
            // Spreadsheets and rich text editors often put an extra bitmap on the
            // clipboard. Keep sending the selected text unless the user chose image preview.
            if (Clipboard.ContainsImage() && (!Clipboard.ContainsText() || engine.Clips.LimitFor(id) != ""))
            {
                if (ReadyToSend(id)) _ = SendPicture(ReadClipboardPicture(), peer, id);
                return;
            }
            if (engine.Clips.LimitFor(id) != "") { Report(engine.Clips.LimitFor(id)); return; }
            var item = ClipboardRelay.Prepare(Clipboard.GetText());
            if (PeerName(id) != peer) throw new IOException("配对已变化，请重新发送");
            engine.Clips.Send(item,id);
            if(IsOnline(id)) Notice.Text=$"正在发往 {peer}…";
            else Report($"{peer} 离线，文字等待 5 分钟。");
            RefreshClipboard();
        }
        catch (IOException ex) { Report(ex.Message); }
        catch (Exception) { Report("无法读取剪贴板，请重新复制文字或图片后再试。"); }
    }

    bool CopyClip(ClipMessage? msg)
    {
        if (msg == null || msg.Expired || !engine.Clips.Messages.Contains(msg))
        {
            Report("没有可复制的文字，消息可能已过期。");
            RefreshClipboard();
            return false;
        }
        try { Clipboard.SetText(msg.Text); ManualCopy(); }
        catch (Exception) { Report("无法写入剪贴板，请稍后重试。"); return false; }
        copiedClip = msg.Id;
        if (msg == engine.Clips.Incoming) clipBadge = false;
        RefreshClipboard();
        Report("已复制文字，可以直接粘贴。");
        return true;
    }

    void RefreshClipboard()
    {
        var clips = engine.Clips;
        var latest = clips.Incoming;
        bool automatic = AutoText(latest);
        bool waiting = clips.Pending != null;
        bool picturesOnly = clips.Restriction != "" && engine.Quick.Restriction == "";
        bool enabled = clips.Restriction == "" || picturesOnly;
        string caption = waiting ? "待发送 · 管理" : picturesOnly ? "发送截图" : "发送剪贴板";
        if (clipWaiting != waiting || SendClipButton.IsEnabled != enabled || !Equals(SendClipButton.Content, caption))
        {
            bool finished = clipWaiting && !waiting;
            clipWaiting = waiting;
            SendClipButton.IsEnabled = enabled;
            ToolTipService.SetShowOnDisabled(SendClipButton, true);
            SendClipButton.Content = caption;
            SendClipButton.ToolTip = !enabled ? clips.Restriction : clipWaiting ? "查看消息或取消待发送文字" : picturesOnly ? "快传剪贴板图片；对方暂不支持文字" : "预览并多选，右键临时选设备。Ctrl+Shift+S 直发当前内容";
            if (finished && clips.Status != "") Report(clips.Status.StartsWith("文字已送达") ? "已送达" : clips.Status);
        }
        homeClip = latest;
        OpenLinkButton.Visibility=latest!=null && QuickTools.WebAddress(latest.Text)!=null
            ? Visibility.Visible : Visibility.Collapsed;
        CopyClipButton.ToolTip=latest==null ? "复制最新文字" : "复制来自 "+Sender(latest.Device)+" 的文字（Ctrl+Shift+C）";
        CopyClipButton.Visibility = latest == null ? Visibility.Collapsed : Visibility.Visible;
        CopyClipButton.Content = latest != null && copiedClip == latest.Id ? "再次复制" : "复制最新文字";
        if (latest == null) { seenClip = null; clipBadge = false; }
        else if (!automatic && latest.Id != seenClip)
        {
            seenClip = latest.Id;
            clipBadge = true;
            string hint = Sender(latest.Device)+" 发来了文字，点击复制即可粘贴。";
            Notice.Text = hint;
            if (!IsActive) Attention(Sender(latest.Device)+" · 收到文字");
        }
        ToolsButton.Content = clipBadge ? "更多 •" : "更多";
    }

    void OpenTools()
    {
        var sheet = new Sheet(this, "更多");
        sheet.Command(clipBadge ? "剪贴板互传  ·  有新文字" : "剪贴板互传", OpenClips, primary: true);
        sheet.Command("设备互传 · 切换或添加", () => PickDevice());
        sheet.Command("快传历史", OpenHistory);
        sheet.Command("快传设置 · 图片质量与文件夹", TransferSettings);
        sheet.Command("自动接收设置", ReceiveSettings);
        sheet.Command("分类同步", OpenCategorySync);
        sheet.Command("快传浮标与图标拖放", CornerSettings);
        sheet.Command("资源管理器右键快传", ShellSettings);
        sheet.Note(App.DisplayName + " 2.6.0  ·  仅与已配对的设备通信");
        sheet.ShowDialog();
    }

    void OnOpenLink(object sender,RoutedEventArgs e) => ReviewLink(this,homeClip);

    void ReviewLink(Window owner,ClipMessage? message)
    {
        if(message==null || message.Expired || !engine.Clips.Messages.Contains(message) ||
            QuickTools.WebAddress(message.Text) is not { } url) {Report("网址已过期或无效");return;}
        var review=new Sheet(owner,"核对网址");
        review.Note("来自 "+Sender(message.Device));
        review.Card("目标域名",url.IdnHost,url.AbsoluteUri);
        review.Command("用浏览器打开",()=>{
            if(message.Expired || !engine.Clips.Messages.Contains(message)) {Report("网址已过期");return;}
            try {System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url.AbsoluteUri){UseShellExecute=true});}
            catch(Exception ex){Report("无法打开链接："+ex.Message);}
        },true);
        review.Command("取消");
        review.ShowDialog();
    }

    void OpenClips()
    {
        var peer = Destination;
        if (peer.Length == 0) { PickDevice(); return; }
        var clips = engine.Clips;
        var sheet = new Sheet(this, "剪贴板互传");
        sheet.Note($"已配对：{peer}。仅在主动发送或预览时读取剪贴板。文字最多保留 10 条，5 分钟后过期。图片通过快传发送。两端均可在「更多 → 自动接收设置」开启自动接收和复制。");
        var picture = sheet.Command("预览并快传剪贴板图片", () => PreviewClipboardPicture(sheet, peer), stay: true);
        var status = sheet.Note("");
        var send = sheet.Command("预览并发送文字", () =>
        {
            if (clips.Restriction != "") { status.Text = clips.Restriction; return; }
            try
            {
                var item = ClipboardRelay.Prepare(Clipboard.GetText());
                var preview = new Sheet(sheet, "确认发送到「" + peer + "」？");
                preview.Card("纯文本  ·  请勿发送密码或验证码", item.Preview, $"共 {item.Text.Length} 个字符" + (item.Preview != item.Text ? "，仅预览开头" : ""));
                preview.Command("确认发送", () =>
                {
                    try
                    {
                        if (busy || Destination != peer) throw new IOException("设备正在变更，请稍后重新发送");
                        clips.Send(item);
                    }
                    catch (Exception ex) { MessageBox.Show(sheet, ex.Message, "发送失败"); }
                }, primary: true);
                preview.Command("取消");
                preview.ShowDialog();
            }
            catch (IOException ex) { MessageBox.Show(sheet, ex.Message, "剪贴板互传"); }
            catch (Exception) { MessageBox.Show(sheet, "无法读取剪贴板，请重新复制文字后再试。", "剪贴板互传"); }
        }, primary: true, stay: true);
        Guid? waiting = null;
        var cancel = sheet.Command("取消待发送文字", () => { if (waiting is Guid id) clips.Cancel(id); }, stay: true);
        var entries = sheet.Add(new StackPanel());
        string? signature = null;
        void Refresh()
        {
            waiting = clips.Pending?.Id;
            status.Text = clips.Restriction == "" ? clips.Status : clips.Restriction;
            send.IsEnabled = clips.Restriction == "";
            picture.IsEnabled = engine.Quick.Restriction == "" && !preparingQuick;
            send.Visibility = waiting == null ? Visibility.Visible : Visibility.Collapsed;
            cancel.Visibility = waiting == null ? Visibility.Collapsed : Visibility.Visible;
            var messages = clips.Messages;
            string next = string.Join(",", messages.Select(m => m.Id));
            if (signature == next) return;
            signature = next;
            entries.Children.Clear();
            seenClip = messages.FirstOrDefault()?.Id;
            clipBadge = false;
            entries.Children.Add(new TextBlock { Text = messages.Length == 0 ? "暂无文字" : "收件箱", Margin = new Thickness(0,18,0,6), FontWeight = FontWeights.Bold });
            foreach (var msg in messages)
            {
                var card = new StackPanel();
                var bar = new DockPanel();
                var copy = new Button { Content = "复制", Style = (Style)FindResource("Action"), Margin = new Thickness(6,0,0,0) };
                var remove = new Button { Content = "移除", Style = (Style)FindResource("Plain") };
                copy.Click += (_, _) =>
                {
                    if (CopyClip(msg)) copy.Content = "已复制";
                    else { Refresh(); MessageBox.Show(sheet, "消息已失效或剪贴板不可用，请稍后重试。"); }
                };
                remove.Click += (_, _) => { clips.Remove(msg.Id); Refresh(); };
                DockPanel.SetDock(copy, Dock.Right); DockPanel.SetDock(remove, Dock.Right);
                bar.Children.Add(copy); bar.Children.Add(remove);
                bar.Children.Add(new TextBlock { Text = $"{Sender(msg.Device)} · {msg.Created.ToLocalTime():HH:mm:ss}  ·  {msg.Text.Length} 字符", VerticalAlignment = VerticalAlignment.Center, Style = (Style)FindResource("Small") });
                card.Children.Add(bar);
                if(QuickTools.WebAddress(msg.Text)!=null)
                {
                    var open=new Button{Content="打开链接",Style=(Style)FindResource("Action"),Margin=new Thickness(0,6,0,0)};
                    open.Click+=(_,_)=>ReviewLink(sheet,msg);
                    card.Children.Add(open);
                }
                card.Children.Add(new TextBox { Text = msg.Text, IsReadOnly = true, IsUndoEnabled = false, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 152, Margin = new Thickness(0,8,0,0), BorderThickness = new Thickness(0) });
                entries.Children.Add(new Border { Child = card, Background = Brushes.White, CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Margin = new Thickness(0,6,0,0) });
            }
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) => Refresh();
        try { Refresh(); timer.Start(); sheet.ShowDialog(); }
        finally { timer.Stop(); }
    }
}
