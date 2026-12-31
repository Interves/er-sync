using System.Windows;
using System.Threading;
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
        if (submitClips != null) submitClips();
        else if (clipWaiting || engine.Clips.Pending != null) OpenClips();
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
        if (submitClips==null && (clipWaiting != waiting || SendClipButton.IsEnabled != enabled || !Equals(SendClipButton.Content, caption)))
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
        refreshClipPanel?.Invoke();
        ToolsButton.Content = clipBadge ? "更多 •" : "更多";
    }

    void OpenTools()
    {
        var sheet = new Sheet(this, "更多");
        sheet.Command(clipBadge ? "剪贴板收件箱  ·  有新文字" : "剪贴板收件箱", OpenClips, primary: true);
        sheet.Command("设备互传 · 切换或添加", () => PickDevice());
        sheet.Command("快传历史", OpenHistory);
        sheet.Command("快传设置 · 图片质量与文件夹", TransferSettings);
        sheet.Command("自动接收设置", ReceiveSettings);
        sheet.Command("分类同步", OpenCategorySync);
        sheet.Command("快传浮标与图标拖放", CornerSettings);
        sheet.Command("资源管理器右键快传", ShellSettings);
        var footer = sheet.Add(new Grid { Margin = new Thickness(0,14,0,0) });
        footer.ColumnDefinitions.Add(new ColumnDefinition());
        footer.ColumnDefinitions.Add(new ColumnDefinition());
        var diagnose = new Button { Content = "连接诊断", Margin = new Thickness(0,0,4,0), Style = (Style)FindResource("Action") };
        var update = new Button { Content = "检查更新 · " + CurrentVersion, Margin = new Thickness(4,0,0,0), Style = diagnose.Style,
            ToolTip = "点击后连接 GitHub，检查 Windows 正式版" };
        diagnose.Click += (_,_) => { sheet.Close(); Diagnose(); };
        update.Click += (_,_) => { sheet.Close(); CheckUpdates(); };
        Grid.SetColumn(update,1);
        footer.Children.Add(diagnose);
        footer.Children.Add(update);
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

    void OpenClips() => PickClips(Devices.Selected,true);

    Action BuildClipInbox(string id,CancellationToken token)
    {
        var clips=engine.Clips;
        var panel=new StackPanel();
        ClipInbox.Content=panel;
        var cancel=new Button {Content="取消待发送文字",Style=(Style)FindResource("Action")};
        panel.Children.Add(cancel);
        Guid? waiting=null;
        cancel.Click+=(_,_)=>{if(waiting is Guid key) clips.Cancel(key); RefreshClipboard();};
        var pictures=new StackPanel();
        panel.Children.Add(pictures);
        var entries=new StackPanel();
        panel.Children.Add(entries);
        int revision=-1;
        string? signature=null;
        void Refresh()
        {
            waiting=clips.PendingFor(id)?.Id;
            cancel.Visibility=waiting==null?Visibility.Collapsed:Visibility.Visible;
            var records=engine.Quick.History.Changes(ref revision);
            if(records!=null) DrawInboxPhotos(pictures,records,token);
            var messages=clips.Messages;
            string next=string.Join(",",messages.Select(m=>m.Id));
            if(signature==next) return;
            signature=next;
            entries.Children.Clear();
            seenClip=messages.FirstOrDefault()?.Id;
            clipBadge=false;
            entries.Children.Add(new TextBlock {Text=messages.Length==0?"暂无收到的文字":"最近文字",Margin=new Thickness(0,12,0,4),FontWeight=FontWeights.SemiBold});
            foreach (var msg in messages)
            {
                var card = new StackPanel();
                var bar = new DockPanel();
                var copy = new Button { Content = "复制", Style = (Style)FindResource("Action"), Margin = new Thickness(6,0,0,0) };
                var remove = new Button { Content = "移除", Style = (Style)FindResource("Plain") };
                copy.Click += (_, _) =>
                {
                    if (CopyClip(msg)) copy.Content = "已复制";
                    else { Refresh(); MessageBox.Show(this, "消息已失效或剪贴板不可用，请稍后重试。"); }
                };
                remove.Click += (_, _) => { clips.Remove(msg.Id); Refresh(); };
                DockPanel.SetDock(copy, Dock.Right); DockPanel.SetDock(remove, Dock.Right);
                bar.Children.Add(copy); bar.Children.Add(remove);
                bar.Children.Add(new TextBlock { Text = $"{Sender(msg.Device)} · {msg.Created.ToLocalTime():HH:mm:ss}  ·  {msg.Text.Length} 字符", VerticalAlignment = VerticalAlignment.Center, Style = (Style)FindResource("Small") });
                card.Children.Add(bar);
                if(QuickTools.WebAddress(msg.Text)!=null)
                {
                    var open=new Button{Content="打开链接",Style=(Style)FindResource("Action"),Margin=new Thickness(0,6,0,0)};
                    open.Click+=(_,_)=>ReviewLink(this,msg);
                    card.Children.Add(open);
                }
                card.Children.Add(new TextBox { Text = msg.Text, IsReadOnly = true, IsUndoEnabled = false, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 152, Margin = new Thickness(0,8,0,0), BorderThickness = new Thickness(0) });
                entries.Children.Add(new Border { Child = card, Background = Brushes.White, CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Margin = new Thickness(0,6,0,0) });
            }
        }
        return Refresh;
    }

    async void DrawInboxPhotos(StackPanel area,QuickRecord[] records,CancellationToken token)
    {
        area.Children.Clear();
        var paths=records.Where(i=>i.Incoming && i.State==QuickState.Completed && PicturePath(i.LocalPath))
            .Select(i=>i.LocalPath).Distinct().Where(File.Exists).Take(4).ToArray();
        if(paths.Length==0) return;
        var head=new DockPanel();
        var more=new Button {Content="全部图片",Style=(Style)FindResource("Plain")};
        more.Click+=(_,_)=>ShowRecentPictures();
        DockPanel.SetDock(more,Dock.Right);
        head.Children.Add(more);
        head.Children.Add(new TextBlock {Text="最近图片",VerticalAlignment=VerticalAlignment.Center,FontWeight=FontWeights.SemiBold});
        area.Children.Add(head);
        var row=new StackPanel {Orientation=Orientation.Horizontal};
        area.Children.Add(row);
        foreach(var path in paths)
        {
            var cell=new StackPanel {Margin=new Thickness(0,3,7,0)};
            var image=new Image {Stretch=Stretch.Uniform};
            var preview=new Button {Content=image,Width=98,Height=74,Padding=new Thickness(3),ToolTip=Path.GetFileName(path),
                ContextMenu=FileLocationMenu(path),Background=(Brush)FindResource("Pale")};
            preview.Click+=(_,_)=>PreviewSavedPicture(this,path);
            cell.Children.Add(preview);
            var copy=new Button {Content="复制",Style=(Style)FindResource("Plain")};
            copy.Click+=async (_,_)=>{
                try
                {
                    var bitmap=await Task.Run(()=>ReadPicture(path));
                    if(token.IsCancellationRequested || !row.IsVisible) return;
                    Clipboard.SetImage(bitmap); ManualCopy();copiedClip=null;
                    copy.Content="已复制";
                }
                catch(Exception) {copy.Content="复制失败";}
            };
            cell.Children.Add(copy);
            row.Children.Add(cell);
            try
            {
                var thumb=await Task.Run(()=>Thumbnail(path),token);
                if(token.IsCancellationRequested || row.Parent!=area) return;
                image.Source=thumb;
            }
            catch(OperationCanceledException) {return;}
            catch(Exception) {preview.Content="查看原图";}
        }
    }
}
