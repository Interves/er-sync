using Android.App;
using Android.Content;
using Android.Views;
using Android.Widget;
using Docs = Android.Provider.DocumentsContract;
using Uri = Android.Net.Uri;
using LL = Android.Widget.LinearLayout;

namespace Berry;

public sealed partial class MainActivity
{
    TextView quickButton = null!;
    Dialog? quickDialog;
    Action<QuickJob?, QuickJob?>? refreshJobs;
    string lastOffer = "", lastReceived = "";
    Action? refreshQueue;
    (QuickNotifications.Operation Op, QuickJob Job, object Peer)? quickNotice;
    (QuickNotifications.Operation Op, QuickRecord[] Files)? receiptNotice;
    Dialog? autoPictures;
    Action? chooseDestination;
    bool quickResumed;

    internal static string NoticeSize(long bytes) => Size(bytes);

    bool ReceiveQuickNotice(Intent? intent)
    {
        if (QuickReceipts.Matches(intent?.Action))
        {
            if ((intent!.Flags & ActivityFlags.LaunchedFromHistory) != 0) return true;
            quickNotice = null;
            receiptNotice = session.Receipts.Take(intent.Action!);
            if (receiptNotice==null) Notice("本次快传记录已清理，请查看快传历史");
            else if (quickResumed) OpenReceipt();
            return true;
        }
        if (!QuickNotifications.IsNotice(intent?.Action)) return false;
        receiptNotice=null;
        if (session.Notices?.Take(intent?.Action) is { } notice && session.Link(notice.Job.Device) is { } source)
            quickNotice = (notice.Op, notice.Job, source);
        else Notice("这条快传通知已失效，请查看当前请求或快传历史");
        return true;
    }

    void OpenReceipt()
    {
        if (receiptNotice is not { } receipt || stopped || loop == null || IsFinishing || !quickResumed ||
            !QuickNotifications.Unlocked(this)) return;
        receiptNotice = null;
        autoPictures?.Dismiss();
        var path = receipt.Files[0].LocalPath;
        if (receipt.Op == QuickNotifications.Operation.Locate) LocateFile(path,false);
        else if (receipt.Op == QuickNotifications.Operation.Open && receipt.Files.Length==1)
        {
            if (HasFolderGrant(path)) OpenFile(new Row { LocalPath=path, LocalBound=true });
            else Notice("文件已清理或目录授权已失效");
        }
        else ShowReceipt(receipt.Files);
    }

    // Both a fresh launch and singleTask OnNewIntent pass through onPostResume.
    // Do not open a picker, file or folder while the screen is locked.
    protected override void OnPostResume()
    {
        base.OnPostResume();
        quickResumed = true;
        if (stopped || loop == null || IsFinishing) return;
        if (pendingApk is { } apk)
        {
            pendingApk = null;
            clipReturnPending = false;
            OpenApk(apk, afterSettings: true);
            return;
        }
        CheckClipReturn();
        refreshNotificationSettings?.Invoke();
        refreshBackgroundPanel?.Invoke();
        if (receiptNotice != null) { OpenReceipt(); return; }
        if (quickNotice is not { } notice) return;
        quickNotice = null;
        if (session.Link(notice.Job.Device) != notice.Peer || !session.Background || !QuickNotifications.Unlocked(this)) return;
        if (browser.IsOpen || editing || pairing || dialogs.Any(d => d != quickDialog))
        {
            Notice("请先完成当前操作，再从快传或快传历史查看");
            return;
        }
        var job = notice.Job;
        if (!job.Finished)
        {
            if (engine.Quick.Incoming is not { State: QuickState.Waiting } offer || offer.Id != job.Id || offer.Files != job.Files)
            {
                Notice("快传请求已失效");
                return;
            }
            OpenQuick();
            refreshJobs?.Invoke(offer, engine.Quick.Outgoing);
            if (notice.Op == QuickNotifications.Operation.Choose) chooseDestination?.Invoke();
            return;
        }
        var panel = Box();
        Sheet("快传接收详情", panel);
        JobView(panel, true)(job);
    }

    protected override void OnPause()
    {
        quickResumed = false;
        clipReturnPending = true;
        homeRead?.Cancel();
        base.OnPause();
    }

    string briefStatus="";
    int briefRevision;
    async void BriefSuccess(string text)
    {
        if(stopped || loop==null) return;
        var revision=++briefRevision;
        briefStatus=text;
        ShowConnection();
        await Task.Delay(1100);
        if(revision!=briefRevision || stopped) return;
        briefStatus="";
        if(loop!=null) ShowConnection();
    }

    async Task WatchQuick(CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                UpdateQuick();
                if(quickResumed) refreshReceived?.Invoke();
                // New jobs also arrive through session.Updated, even during the idle delay.
                await Task.Delay(engine.Quick.Active || refreshJobs != null || refreshReceived != null ? 350 : 1500, stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    void UpdateQuick()
    {
        if (stopped || loop == null || IsFinishing) return;
        var input = engine.Quick.Incoming;
        var output = engine.Quick.Outgoing;
        bool offer = input?.State == QuickState.Waiting && !session.CheckingOffer(input);
        bool active = input is { Finished: false } || output is { Finished: false };
        string title = offer ? "快传 · 待收" : active ? "快传中" : "快传";
        if (quickButton.Text != title)
        {
            quickButton.Text = title;
            ButtonStyle(quickButton, offer ? Blue : Ice, offer ? White : Blue);
        }
        if (input is { Finished: true } && lastReceived != input.Id)
        {
            lastReceived = input.Id;
            if(input.State!=QuickState.Completed) Notice(PeerName(input.Device)+" · "+input.Message);
            else if(session.For(input.Device).Notify)
            {
                var images=input.Files.Where(f=>f.Delivered && ImageCache.Image(f.Name)).Select(f=>f.LocalPath).ToArray();
                if(images.Length>1 && quickResumed && dialogs.All(d => d == quickDialog) && !browser.IsOpen && albumTarget==null &&
                   !editing && !pairing && !readingShare && QuickNotifications.Unlocked(this)) RecentPictures(images,automatic:true);
                else BriefSuccess(input.CacheOnly ? "图片已接收" : "已接收");
            }
        }
        refreshQueue?.Invoke();
        refreshJobs?.Invoke(input, output);
        // Don't interrupt a file picker, scanner or an unrelated confirmation.
        if (offer && quickResumed && quickNotice == null && receiptNotice == null && albumTarget == null && !readingShare && lastOffer != input!.Id &&
            dialogs.Count == 0 && !browser.IsOpen && !editing && !pairing)
            OpenQuick();
    }

    void QuickAction(Action apply)
    {
        try { apply(); UpdateQuick(); }
        catch (Exception ex) { Problem("快传未完成", ex.Message); }
    }

    static string Location(string path)
    {
        using var uri = Uri.Parse(path)!;
        if(CachedImages.Is(path)) return "临时图片缓存/"+uri.LastPathSegment;
        return Docs.GetDocumentId(uri)!.Replace("primary:", "内部存储/");
    }

    bool HasFolderGrant(string path)
    {
        if(CachedImages.Is(path))
        {
            try {using var uri=Uri.Parse(path)!; CachedImages.Resolve(this,uri);return true;}
            catch(Exception){return false;}
        }
        return path != "" && ContentResolver!.PersistedUriPermissions.Any(g =>
        g.IsReadPermission && g.IsWritePermission && g.Uri != null && path.StartsWith(g.Uri.ToString() + "/", StringComparison.Ordinal));

    }

    void OnSent(QuickJob job)
    {
        quickButton.Post(()=>{
            if(stopped || loop==null) return;
            if(job.State==QuickState.Completed) BriefSuccess("已发送");
            else Notice(PeerName(job.Device)+" · "+job.Message);
            UpdateQuick();
        });
    }

    void OpenQueue()
    {
        var panel=Description("按设备分别排队，切换默认设备不会改变已排队任务。");
        var sheet=Sheet("发送队列",panel);
        var refresh=new List<Action>();
        foreach(var job in engine.Quick.PendingJobs)
        {
            var row=Box(true);
            var label=Text(PeerName(job.Device)+" · "+(job.State==QuickState.Transferring ? "传输中" : "等待中")+
                "\n"+job.Files[0].Name+(job.Files.Length>1 ? $" 等 {job.Files.Length} 个文件" : ""),14,Ink);
            Ellipsis(label,2);
            Put(row,label,0,52,1);
            var cancel=ButtonText("取消",()=>{engine.Quick.Cancel(job.Id);UpdateQuick();});
            refresh.Add(()=>{
                var current=engine.Quick.FindOutgoing(job.Id);
                if(current==null || current.Finished) {row.Visibility=ViewStates.Gone;return;}
                var state=current.State==QuickState.Transferring ? "传输中" :
                    Book.Online(job.Device,Connected) ? "等待中" : "等待上线";
                label.Text=PeerName(job.Device)+" · "+state+"\n"+job.Files[0].Name+
                    (job.Files.Length>1 ? $" 等 {job.Files.Length} 个文件" : "");
            });
            Put(row,cancel,68,44,left:6);
            Put(panel,row,top:8);
        }
        refreshQueue=()=>{
            foreach(var update in refresh) update();
            if(engine.Quick.QueueCount==0 && sheet.IsShowing) sheet.Dismiss();
        };
        sheet.DismissEvent+=(_,_)=>refreshQueue=null;
        Option(panel,sheet,"关闭",()=>{});
        refreshQueue();
    }

    void OpenQuick()
    {
        if (stopped || quickDialog != null) return;
        bool paired = SendTarget != null;
        var panel = Description(paired ? $"发往 {PeerName(Book.Selected)}  ·  仅发送一次" : "配对后可快传文件和图片。");
        var dialog = quickDialog = Sheet("文件快传", panel);
        dialog.DismissEvent += (_, _) =>
        {
            if (dialog != quickDialog) return;
            quickDialog = null;
            refreshJobs = null;
            chooseDestination = null;
        };
        var receive = Box();
        Put(panel, receive);
        var send = Box();
        Put(panel, send);
        var queue=ButtonText("发送队列",OpenQueue);
        Put(panel,queue,Fill,44,top:8);
        if(!paired) Option(panel,dialog,"连接设备",()=>PickDevice(),true);
        var actions=Box(true);
        var shortcuts=Box(true);
        Put(panel,actions,top:12);
        Put(panel,shortcuts,top:8);
        var choose = ButtonText("选择文件", () =>
        {
            dialog.Dismiss();
            browser.Pick("选择快传文件", false, true, paths =>
                ConfirmQuick(paths.Select(path => Path.GetFileName(Location(path))).ToArray(), () => engine.Quick.SendAsync(paths)));
        }, true);
        Put(actions, choose, 0, 46, 1);
        var album = ButtonText("相册快传", () => { dialog.Dismiss(); PickQuickPhotos(); });
        Put(actions, album, 0, 46, 1, left:8);
        var folder=ButtonText("打包文件夹",()=>{ dialog.Dismiss(); ChooseFolder(); });
        Put(shortcuts,folder,0,46,1);
        Put(shortcuts,ButtonText("快传历史",()=>{dialog.Dismiss();OpenHistory();}),0,46,1,left:8);
        Option(panel,dialog,"快传设置 · "+QuickTools.Modes[(int)engine.Quick.Quality],TransferSettings);
        if(engine.Quick.Restriction!="") Put(panel,Text(engine.Quick.Restriction,13,Sub),top:10);
        Put(panel, Text("关闭窗口后仍可传输。锁屏接收需开启后台运行。", 12, Sub), top: 10);
        var incoming = JobView(receive, true);
        var outgoing = JobView(send, false);
        refreshJobs = (input, output) =>
        {
            incoming(input);
            outgoing(output);
            bool allowed = paired && SendTarget!=null && engine.Quick.Restriction == "";
            if(choose.Enabled!=allowed)
            {
                choose.Enabled=album.Enabled=folder.Enabled=allowed;
                choose.Alpha=album.Alpha=folder.Alpha=allowed ? 1f : .45f;
            }
            int count=engine.Quick.QueueCount;
            queue.Visibility=count>1 ? ViewStates.Visible : ViewStates.Gone;
            queue.Text=$"发送队列 · {count} 批";
        };
        refreshJobs(engine.Quick.Incoming, engine.Quick.Outgoing);
    }

    // Build controls on state transitions only; in-flight progress never steals a tap.
    Action<QuickJob?> JobView(LL area, bool receive)
    {
        QuickJob? previous = null;
        TextView? meter = null;
        ProgressBar? bar = null;
        return job =>
        {
            if (job?.Id != previous?.Id || job?.State != previous?.State)
            {
                area.RemoveAllViews();
                previous = job;
                meter = null;
                bar = null;
                if (job == null) return;
                var card = Box();
                card.Background = Round(Paper, 12);
                card.SetPadding(D(12), D(10), D(12), D(12));
                Put(area, card, top: 12);
                string direction = receive ? PeerName(job.Device)+" 发来" : "发往 "+PeerName(job.Device);
                Put(card, Text($"{direction} {job.Files.Length} 个文件  ·  {Size(job.Total)}", 15, Ink, true));
                string DisplayName(QuickFile f) => receive && job.Finished && f.Delivered && f.LocalPath != ""
                    ? Path.GetFileName(Location(f.LocalPath)) : f.Name;
                string files = string.Join("\n", job.Files.Select(f => $"{DisplayName(f)}  ·  {Size(f.Size)}"));
                Put(card, Text(job.Files.Length > 3 ? DisplayName(job.Files[0]) + " 等" : files, 14, Sub), top: 6);
                if (job.Files.Length > 3)
                    Put(card, ButtonText("查看全部文件", () => Problem("快传文件", files)), Fill, 42, top: 6);
                if (receive && job.State == QuickState.Waiting)
                {
                    lastOffer = job.Id;
                    if (job.Id == session.FailedOffer) Put(card, Text("自动接收目录失效，请手动接收，并到「更多」重新设置。", 13, Red), top: 8);
                    ReceiveOptions(card, job);
                    return;
                }
                if(receive && job.HasCachedImages) Put(card,Text("图片暂存 7 天，可在预览中另存到相册。",13,Sub),top:6);
                if (receive && !job.CacheOnly && job.Folder != "") Put(card, Text("保存至：" + Location(job.Folder), 13, Sub), top: 6);
                if (job.Finished)
                {
                    Put(card, Text(job.Message, 14, job.State == QuickState.Completed ? Green : Red, true), top: 8);
                    if (job.Stats.Milliseconds > 0) Put(card, Text(job.Stats.Timing(Size), 13, Sub), top: 4);
                    if (receive)
                    {
                        if (job.Id == session.ImageJob && session.ImageIssue is string issue) Put(card, Text(issue, 13, Red), top: 8);
                        string[] saved = job.Files.Where(f => f.Delivered && f.LocalPath != "").Select(f => f.LocalPath).ToArray();
                        ReceivedImageButtons(card, saved);
                        InstallButton(card, saved);
                        LocateButtons(card, saved);
                    }
                    return;
                }
                meter = Text("", 13, Blue, true);
                Put(card, meter, top: 8);
                if (job.State == QuickState.Transferring)
                {
                    bar = new ProgressBar(this, null, Android.Resource.Attribute.ProgressBarStyleHorizontal) { Max = 1000 };
                    Put(card, bar, Fill, 12, top: 4);
                }
                var cancel = ButtonText("取消快传", () => QuickAction(() => engine.Quick.Cancel(job.Id)));
                ButtonStyle(cancel, White, Red);
                Put(card, cancel, Fill, 44, top: 8);
            }
            if (job == null || meter == null) return;
            if (bar != null)
            {
                bar.Progress = job.Total > 0 ? (int)(1000d * job.Bytes / job.Total) : 0;
                meter.Text = $"{Size(job.Bytes)} / {Size(job.Total)}  ·  {Size((long)job.Speed)}/s  ·  {TransferStats.Duration(job.ElapsedMs)}";
            }
            else meter.Text = job.Interrupted ? $"等待续传 · {Size(job.Bytes)} / {Size(job.Total)}" : receive ? "等待对方发送…" : Book.Online(job.Device,Connected) ? "等待对方接收…" : "等待设备上线…";
        };
    }

    void ReceiveOptions(LL panel, QuickJob job)
    {
        string folder = session.QuickFolder;
        if (!HasFolderGrant(folder)) folder = "";
        var location = Text("", 14, Blue);
        void Refresh() => location.Text = folder == "" ? "请选择保存目录" : "保存至：" + Location(folder);
        Refresh();
        if(job.HasCachedImages) Put(panel,Text("图片存入临时缓存，保留 7 天。",13,Sub),top:8);
        if(!job.CacheOnly && engine.Quick.SortDevices && Book.HasPeers)
            Put(panel,Text("接收子目录 · "+QuickTools.DeviceFolder(job.DeviceName,job.Device),13,Sub),top:8);
        if(!job.CacheOnly) Put(panel, location, top: 12);
        var dialog = quickDialog;
        bool Waiting() => !stopped && !IsFinishing && dialog == quickDialog &&
            engine.Quick.Incoming is { State: QuickState.Waiting } current && current.Id == job.Id && current.Files == job.Files;
        void Pick() => browser.Pick("选择快传接收目录", true, false, paths =>
        {
            if (!Waiting()) { Notice("原快传请求已失效"); return; }
            folder = paths.Single(); Refresh();
        });
        chooseDestination = () => { if (Waiting()) Pick(); };
        if(!job.CacheOnly) Put(panel, ButtonText("更改保存目录", Pick), Fill, 44, top: 6);
        Put(panel, Text("相同内容优先复用，重名但内容不同会另存。", 13, Sub), top: 8);
        var controls = Box(true);
        Put(panel, controls, top: 10);
        Put(controls, ButtonText("拒绝", () => QuickAction(() => engine.Quick.Reject(job.Id))), 0, 46, 1);
        Put(controls, ButtonText(job.CacheOnly ? "接收图片" : "接收文件", async () =>
        {
            string selected = folder;
            bool valid = job.CacheOnly || await session.CanReceive(selected);
            if (!Waiting() || loop == null || folder != selected || browser.IsOpen || !QuickNotifications.Unlocked(this)) return;
            if (!valid)
            {
                if (folder != "") Notice("保存目录不可用，请重新选择");
                folder = "";
                Refresh();
                Pick();
                return;
            }
            QuickAction(() =>
            {
                engine.Quick.Accept(job.Id, folder);
                if(!job.CacheOnly) preferences.Edit()!.PutString(MobileSession.Destination, folder)!.Apply();
            });
        }, true), 0, 46, 1.5f, left: 8);
    }

    void ConfirmQuick(string[] names, Func<Task> prepare, bool fromAlbum = false,string? once=null)
    {
        var target = once ?? SendTarget;
        if (target == null) { PickDevice(); return; }
        if (engine.Quick.LimitFor(target) != "") { Notice(engine.Quick.LimitFor(target)); return; }
        if (names.Length is < 1 or > 256) { Notice("每次请选择 1 至 256 个文件"); return; }
        string message = $"发送至 {PeerName(target)}\n仅快传一次，不建立绑定。\n\n" + string.Join("\n", names);
        void Send()
        {
            if (session.Link(target)==null || once==null && SendTarget!=target) { Notice("配对已变化，请重新选择"); return; }
            if (engine.Quick.LimitFor(target) != "") { Notice(engine.Quick.LimitFor(target)); return; }
            _ = Run("正在准备快传文件…", async () =>
            {
                await prepare();
                if (!stopped && loop != null) { UpdateQuick(); if (!fromAlbum) OpenQuick(); }
            },false);
        }
        if (fromAlbum) Send();
        else Confirm($"发送 {names.Length} 个文件？", message, "确认发送", Send);
    }
}
