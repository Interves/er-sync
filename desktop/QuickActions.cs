using Microsoft.Win32;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace Berry;

public partial class MainWindow
{
    readonly string quickFolderFile;
    bool preparingQuick, quickDialog;
    Action? refreshQueue;
    Sheet? receivePrompt;
    string? requestedQuick, promptedQuick;
    bool QuickSending => preparingQuick || engine.Quick.QueueCount>0;
    bool QuickActive => QuickSending || engine.Quick.Incoming is { Finished: false };

    bool ReadyToSend(string? once=null)
    {
        var id=once??Devices.Selected;
        if (engine.Quick.LimitFor(id) != "") { Report(engine.Quick.LimitFor(id)); return false; }
        if (preparingQuick) { Report("正在准备文件，请稍候。"); return false; }
        if (PeerName(id).Length != 0) return true;
        Report("请先连接设备，再选择快传文件。");
        PickDevice();
        return false;
    }

    void ChooseQuickFiles(string id)
    {
        if (!ReadyToSend(id)) return;
        var picker = new OpenFileDialog { Title = "快传到 "+PeerName(id)+"（可多选，不建立绑定）", Multiselect = true, DereferenceLinks = false };
        if (picker.ShowDialog(this) == true) _ = SendQuick(picker.FileNames,id);
    }

    async Task SendQuick(string[] paths,string? once=null)
    {
        var id=once ?? Devices.Selected;
        if (!ReadyToSend(id)) return;
        if (paths.Length is 0 or > 256) { Report("快传每次支持 1 至 256 项。"); return; }
        preparingQuick = true;
        Notice.Text = $"正在检查 {paths.Length} 个快传文件…";
        try
        {
            await QueuePaths(paths,id);
            if (!closing) Notice.Text="快传 · 等待 "+PeerName(id)+" 接收";
        }
        catch (Exception ex) { if (!closing) Report("无法快传：" + ex.Message); }
        finally { preparingQuick = false; }
    }

    sealed class QuickCard(QuickJob job, bool incoming, bool online)
    {
        public QuickJob Job => job;
        public bool Incoming => incoming;
        public bool Online => online;
        public bool NeedsChoice => incoming && job.State == QuickState.Waiting;
        public string Icon => incoming ? "\uE896" : "\uE724";
        public int Count { get; init; }
        public string Action => Count>1 ? $"发送队列 · {Count}" : NeedsChoice ? "查看并接收" : "查看详情";
        public string Secondary => job.Finished ? "关闭" : NeedsChoice ? "拒绝" : "取消快传";
        public string Heading => (job.DeviceName=="" ? (incoming ? "快传接收 · " : "快传发送 · ") : (incoming?"来自 ":"发往 ")+job.DeviceName+" · ") + (job.State switch
        {
            _ when job.Interrupted => "等待续传",
            QuickState.Waiting => incoming ? "待确认" : online ? "等待对方接收" : "等待对方上线",
            QuickState.Accepted => "等待传输",
            QuickState.Transferring => $"{Percent:0.#}%",
            QuickState.Completed => "已完成",
            QuickState.Cancelled => "已取消",
            QuickState.Rejected => "已拒绝",
            _ => "未完成"
        });
        public double Percent => job.Total > 0 ? Math.Min(100, 100d * job.Bytes / job.Total) : 0;
        public Visibility Track => job.State == QuickState.Transferring ? Visibility.Visible : Visibility.Collapsed;
        public string Summary => job.State switch
        {
            _ when job.Interrupted => $"{FileView.Size(job.Bytes)} / {FileView.Size(job.Total)} · 重连后继续",
            QuickState.Transferring => $"{FileView.Size(job.Bytes)} / {FileView.Size(job.Total)}   ·   {FileView.Size((long)job.Speed)}/s   ·   {TransferStats.Duration(job.ElapsedMs)}",
            QuickState.Completed => job.Message + "   ·   " + FileView.Size(job.Total) +
                (job.ElapsedMs > 0 ? "   ·   " + job.Stats.Timing(FileView.Size) : "") + (incoming ? job.CacheOnly ? "   ·   临时图片缓存" : "   ·   " + job.Folder : ""),
            _ when job.Finished => job.Message,
            _ => $"{job.Files.Length} 个文件   ·   {FileView.Size(job.Total)}   ·   {job.Files[0].Name}"
        };
    }

    void UpdateQuick()
    {
        refreshQueue?.Invoke();
        var incoming = engine.Quick.Incoming;
        bool checking = AutoQuick(incoming);
        UpdateQuickCard(QuickOut, engine.Quick.Outgoing, false);
        if (checking) return;
        UpdateQuickCard(QuickIn, incoming, true);
        if (receivePrompt is { IsActive: true } && (incoming?.Id != promptedQuick || incoming?.State != QuickState.Waiting))
            receivePrompt.Close();
        if (incoming is not { State: QuickState.Waiting }) return;
        if (requestedQuick != incoming.Id)
        {
            requestedQuick = incoming.Id;
            if (!IsActive) Attention($"{Sender(incoming.Device)} · {incoming.Files.Length} 个文件 · 点击接收");
        }
        // A hidden window only gets a tray alert. Escape defers the decision to the task strip.
        if (!quickDialog && IsActive && IsVisible && promptedQuick != incoming.Id)
        {
            // Let the pulse return before ShowDialog: progress and peer cancellation
            // must keep updating while the receive sheet is on screen.
            promptedQuick = incoming.Id;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (closing || QuickIn.Content is not QuickCard current || current.Job.Id != incoming.Id || !current.NeedsChoice) return;
                if (!IsActive || !IsVisible || quickDialog) { promptedQuick = null; return; }
                QuickDetails(current);
            }));
        }
    }

    void UpdateQuickCard(ContentControl strip, QuickJob? job, bool incoming)
    {
        if (job == null) { strip.Visibility = Visibility.Collapsed; strip.Content = null; return; }
        var old = strip.Content as QuickCard;
        int count=incoming ? 0 : engine.Quick.QueueCount;
        if (old?.Job.Id == job.Id && old.Job.State == job.State && old.Count==count &&
            (job.Finished || old.Job.Bytes == job.Bytes && old.Job.Speed == job.Speed && old.Job.ElapsedMs / 1000 == job.ElapsedMs / 1000 && old.Online == IsOnline(job.Device))) return;
        var card = new QuickCard(job, incoming, IsOnline(job.Device)) {Count=count};
        if(incoming)
        {
            var image=job.Files.LastOrDefault(f=>f.Delivered && ImageCache.Image(f.Name));
            strip.ContextMenu=image==null ? null : FileLocationMenu(image.LocalPath);
        }
        strip.Content = card;
        strip.Visibility = Visibility.Visible;
        if (job.Finished)
        {
            Notice.Text = card.Summary;
            if (incoming && job.State == QuickState.Completed)
            {
                var pictures=job.Files.Where(f=>f.Delivered && PicturePath(f.LocalPath)).Select(f=>f.LocalPath).ToArray();
                if(pictures.Length>1 && ReceiveFor(job.Device).Notify) ShowRecentPictures(pictures);
                else if (imageReceiptJob != job.Id) ShowReceiptTip(job.CacheOnly ? "图片已接收" : $"已收 {job.Files.Length} 个文件",job.Device,
                    job.Files.LastOrDefault(f=>f.Delivered && ImageCache.Image(f.Name))?.LocalPath);
            }
            else if (incoming && !IsActive) Attention(card.Heading + " · 点击查看");
            if(job.State==QuickState.Completed) HideFinished(strip,card);
        }
    }

    async void HideFinished(ContentControl strip,QuickCard card)
    {
        await Task.Delay(2300);
        if(!closing && strip.Content==card && !strip.IsMouseOver && strip.ContextMenu?.IsOpen!=true)
            strip.Visibility=Visibility.Collapsed;
    }

    void OnSent(QuickJob job)
    {
        if(closing) return;
        Dispatcher.BeginInvoke(new Action(()=>{
            if(closing) return;
            commandResults.Enqueue((job.Id,DescribeJob(job)));
            while (commandResults.Count > 128) commandResults.Dequeue();
            if(job.State==QuickState.Completed)
            {
                if(!IsActive) Brief("已发送");
            }
            else
            {
                string message=Sender(job.Device)+" · "+job.Message;
                Notice.Text=message;
                if(!IsActive && job.State!=QuickState.Cancelled) Attention(message);
            }
        }));
    }

    void OnQuickSecondary(object sender, RoutedEventArgs e)
    {
        var card = (QuickCard)((Button)sender).DataContext;
        try
        {
            if (card.Job.Finished) (card.Incoming ? QuickIn : QuickOut).Visibility = Visibility.Collapsed;
            else if (card.NeedsChoice) engine.Quick.Reject(card.Job.Id);
            else engine.Quick.Cancel(card.Job.Id);
        }
        catch (Exception ex) { Report(ex.Message); }
    }

    string LastQuickFolder()
    {
        try
        {
            if (File.Exists(quickFolderFile))
            {
                var last = File.ReadAllText(quickFolderFile);
                if (Directory.Exists(last)) return last;
            }
        }
        catch (Exception) { /* The preference is optional. */ }
        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        return Directory.Exists(downloads) ? downloads : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }

    ContextMenu FileLocationMenu(string path)
    {
        var menu=new ContextMenu();
        var locate=new MenuItem {Header="打开所在文件夹"};
        locate.Click+=(_,_)=>LocateQuick(path);
        menu.Items.Add(locate);
        if(engine.Quick.Cache?.Owns(path)==true)
        {
            var keep=new MenuItem {Header="永久保留"};
            keep.Click+=(_,_)=>KeepPicture(path);
            menu.Items.Add(keep);
        }
        return menu;
    }

    void LocateQuick(string path)
    {
        if(!File.Exists(path)) { Report("文件已移动或缓存已清理。"); return; }
        Open(new Row {LocalBound=true,LocalPath=path,Name=Path.GetFileName(path)},true);
    }

    void OnQuickDetails(object sender, RoutedEventArgs e) => OpenQuickCard((QuickCard)((Button)sender).DataContext);

    void OpenQuickCard(QuickCard card)
    {
        if(card.Count<=1) { QuickDetails(card); return; }
        var sheet=new Sheet(this,"发送队列");
        sheet.Note("每台设备按顺序发送，切换默认设备不影响已排队的任务。");
        var refresh=new List<Action>();
        foreach(var job in engine.Quick.PendingJobs)
        {
            var row=sheet.Add(new DockPanel {Margin=new Thickness(0,8,0,0)});
            var cancel=new Button {Content="取消",Margin=new Thickness(6,0,0,0)};
            DockPanel.SetDock(cancel,Dock.Right);
            row.Children.Add(cancel);
            cancel.Click+=(_,_)=>{engine.Quick.Cancel(job.Id);cancel.IsEnabled=false;cancel.Content="已取消";};
            var item=new Button {Content=new TextBlock {Text=PeerName(job.Device)+" · "+job.Files[0].Name+
                (job.Files.Length>1 ? $" 等 {job.Files.Length} 个文件" : ""), TextTrimming=TextTrimming.CharacterEllipsis}};
            item.Click+=(_,_)=>{
                sheet.Close();
                if(engine.Quick.FindOutgoing(job.Id) is { } current) QuickDetails(new QuickCard(current,false,IsOnline(current.Device)));
                else Report("任务已结束，请查看快传历史。");
            };
            refresh.Add(()=>{
                var current=engine.Quick.FindOutgoing(job.Id);
                if(current==null || current.Finished) row.Visibility=Visibility.Collapsed;
                else ((TextBlock)item.Content).Text=PeerName(job.Device)+" · "+
                    (current.State==QuickState.Transferring ? "传输中" : IsOnline(job.Device) ? "等待中" : "等待上线")+
                    " · "+job.Files[0].Name+(job.Files.Length>1 ? $" 等 {job.Files.Length} 个文件" : "");
            });
            row.Children.Add(item);
        }
        sheet.Command("关闭");
        refreshQueue=()=>{
            foreach(var update in refresh) update();
            if(engine.Quick.QueueCount==0 && sheet.IsVisible) sheet.Close();
        };
        try {refreshQueue(); sheet.ShowDialog();}
        finally {refreshQueue=null;}
    }

    void QuickDetails(QuickCard card)
    {
        if (quickDialog) return;
        var job = card.Job;
        if (card.NeedsChoice) promptedQuick = job.Id;
        quickDialog = true;
        try
        {
            var sheet = new Sheet(this, card.NeedsChoice ? "收到快传请求" : card.Heading);
            sheet.Note($"{(card.Incoming ? "来自" : "发往")}：{Sender(job.Device)}   ·   {job.Files.Length} 个文件   ·   {FileView.Size(job.Total)}");
            var list = new StackPanel();
            foreach (var file in job.Files)
            {
                var line = new DockPanel { Margin = new Thickness(12, 6, 12, 6) };
                var size = new TextBlock { Text = FileView.Size(file.Size), Foreground = (Brush)FindResource("Sub"), Margin = new Thickness(10, 0, 0, 0) };
                DockPanel.SetDock(size, Dock.Right);
                line.Children.Add(size);
                line.Children.Add(new TextBlock { Text = file.Name, TextWrapping = TextWrapping.Wrap });
                if(file.Delivered && file.LocalPath!="") line.ContextMenu=FileLocationMenu(file.LocalPath);
                list.Children.Add(line);
            }
            sheet.Add(new ScrollViewer { Content = list, Background = Brushes.White, MaxHeight = 200, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            if (card.NeedsChoice)
            {
                receivePrompt = sheet;
                if (failedAutoJob == job.Id) sheet.Note("自动接收目录不可用，已切换为手动接收。请在「更多 → 自动接收设置」重新选择目录。");
                if(job.HasCachedImages) sheet.Note("图片存入临时缓存，保留 7 天。需要长期保留请另存。");
                if(!job.CacheOnly && engine.Quick.SortDevices && Devices.HasPeers)
                    sheet.Note("接收子目录 · "+QuickTools.DeviceFolder(job.DeviceName,job.Device));
                string folder = job.CacheOnly ? "" : LastQuickFolder();
                if(!job.CacheOnly)
                {
                var location = sheet.Note("保存到：" + folder);
                sheet.Command("更改保存位置…", () =>
                {
                    try
                    {
                        using var picker = new Forms.FolderBrowserDialog { Description = "选择快传接收文件夹", SelectedPath = folder };
                        if (picker.ShowDialog(new OwnerHandle(sheet)) == Forms.DialogResult.OK)
                            location.Text = "保存到：" + (folder = picker.SelectedPath);
                    }
                    catch (Exception ex) { MessageBox.Show(sheet, ex.Message, App.DisplayName + " · 无法选择文件夹"); }
                }, stay: true);
                sheet.Note("同名文件会自动重命名，不覆盖原文件。只接收一次，不建立同步绑定。");
                }
                sheet.Command(job.CacheOnly ? "接收图片" : "接收文件", () =>
                {
                    try
                    {
                        if (!job.CacheOnly && !Directory.Exists(folder)) throw new IOException("此文件夹不可用，请更改保存位置。");
                        engine.Quick.Accept(job.Id, folder);
                    }
                    catch (Exception ex) { MessageBox.Show(sheet, ex.Message, App.DisplayName + " · 无法接收"); return; }
                    sheet.Close();
                    if(job.CacheOnly) return;
                    try { File.WriteAllText(quickFolderFile, folder); }
                    catch (Exception) { Report("已接受快传，但无法记住本次保存位置。"); }
                }, primary: true, stay: true);
                sheet.Command("拒绝", () =>
                {
                    try { engine.Quick.Reject(job.Id); }
                    catch (Exception ex) { Report(ex.Message); }
                });
                sheet.Command("稍后处理");
            }
            else
            {
                if(job.HasCachedImages) sheet.Note("图片在临时缓存中保留 7 天，右键图片可定位文件。");
                if (card.Incoming && !job.CacheOnly && job.Folder != "") sheet.Note("保存到：" + job.Folder + "\n同名文件自动重命名。");
                if (job.Finished) sheet.Note(job.Message);
                if (job.Stats.Milliseconds > 0) sheet.Note(job.Stats.Summary(FileView.Size));
                else sheet.Note("本次快传不会建立绑定，传输进度和取消操作请查看主窗口的快传任务条。");
                if (card.Incoming && job.State == QuickState.Completed)
                {
                    if(job.Files.Count(f=>PicturePath(f.LocalPath))>1)
                        sheet.Command("缩略图选取复制",()=>ShowRecentPictures(job.Files.Where(f=>PicturePath(f.LocalPath)).Select(f=>f.LocalPath).ToArray()));
                    foreach (var file in job.Files.Where(f => f.Delivered && PicturePath(f.LocalPath)).Take(5))
                        sheet.Command("预览 / 复制图片 · " + Path.GetFileName(file.LocalPath), () => PreviewSavedPicture(sheet, file.LocalPath), stay: true);
                    if (job.Files.Count(f => PicturePath(f.LocalPath)) > 5) sheet.Note("更多图片可在「快传历史」中逐张查看。");
                    if(job.Files.LastOrDefault(f=>f.Delivered && ImageCache.Image(f.Name)) is { } cached)
                        sheet.Command("定位图片",()=>LocateQuick(cached.LocalPath));
                    if(!job.CacheOnly) sheet.Command("打开保存文件夹", () =>
                    {
                        try
                        {
                            if (Directory.Exists(job.Folder)) Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "\"" + job.Folder + "\"");
                            else Report("保存文件夹不存在。");
                        }
                        catch (Exception ex) { Report("无法打开保存文件夹：" + ex.Message); }
                    }, primary: true);
                }
                sheet.Command("关闭");
            }
            sheet.ShowDialog();
        }
        catch (Exception ex) { Report("快传操作未完成：" + ex.Message); }
        finally { quickDialog = false; receivePrompt = null; }
    }
}
