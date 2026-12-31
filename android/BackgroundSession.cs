using Android.Content;

namespace Berry;

// Main-looper ownership: the Activity and the optional foreground service use
// the same catalog, connection and timer. Neither owner needs the other's UI.
internal sealed partial class MobileSession
{
    static MobileSession? current;
    internal static MobileSession Open(Context context) => current ??= new MobileSession(context.ApplicationContext!);
    internal static MobileSession? Current => current;
    internal readonly Engine Engine;
    readonly SafStore store;
    internal QuickNotifications? Notices;
    internal readonly QuickReceipts Receipts;
    internal readonly ISharedPreferences Preferences;
    Transport? peer;
    internal Transport? Peer
    {
        get => peer;
        set
        {
            peer=value;
            Engine.Devices.SetSyncPeer(value==null ? "" : "同步电脑");
        }
    }
    internal DateTime? LastCheck;
    internal string Error = "";
    internal string ConnectionStatus => Error switch
    {
        Wire.Incompatible => "协议不兼容 · 请更新较旧的一端",
        "" => "电脑离线 · 自动重连中",
        _ when Error.StartsWith("找不到电脑") => "找不到电脑 · 请检查局域网",
        _ when Error.StartsWith("配对已撤销") => "配对已撤销 · 请重新配对",
        _ when Error.StartsWith("电脑已响应") => "协议无响应 · 点击我的电脑查看",
        _ => "连接异常 · 点击我的电脑查看"
    };
    internal bool Editing, Pairing, Pending, Background;
    internal TaskCompletionSource? Check;
    internal event Action? Updated;
    int owners, visible;
    CancellationTokenSource? timer;
    internal bool Visible => visible > 0;

    MobileSession(Context app)
    {
        application = app;
        var data = Directory.CreateDirectory(Path.Combine(app.FilesDir!.AbsolutePath, "sync")).FullName;
        store = new SafStore(app, data);
        Engine = new Engine(data, store, false);
        Engine.Quick.Compress=MainActivity.CompressPhoto;
        Engine.Quick.UseImageCache(CachedImages.Root(app),CachedImages.Expose);
        Engine.Devices.Updated+=DirectUpdate;
        Engine.Clips.PriorityUpdated+=PriorityUpdate;
        Engine.Ready+=id=>{if(id=="") WakePrimary();};
        Preferences = app.GetSharedPreferences("desktop", FileCreationMode.Private)!;
        Receipts = new QuickReceipts(app,this);
        if (Preferences.GetString("peer", null) is { Length: > 0 } saved)
        {
            try { Peer = new Transport(saved); }
            catch (Exception) { Error = "配对记录不可用，请重新配对"; }
        }
        if (Peer != null) Options = ReceiveOptions.Load(Preferences);
    }

    internal const string Destination = "quick-folder";
    internal string QuickFolder => Preferences.GetString(Destination, "") ?? "";

    // A persisted grant alone does not imply that the selected subdirectory still
    // exists or accepts new documents. Never block the main looper on a provider.
    internal async Task<bool> CanReceive(string folder)
    {
        if (folder.Length == 0) return false;
        try { await Task.Run(() => store.CheckDestination(folder)); return true; }
        catch (Exception) { return false; }
    }

    internal void Attach() => owners++;
    internal void Detach()
    {
        owners--;
        ReleaseIdle();
    }

    internal void ReleaseIdle()
    {
        if (this != current || owners > 0 || Background || Check != null || Editing || Pairing) return;
        Engine.Dispose();
        current = null;
    }

    long hiddenAt;
    internal void Visibility(bool show)
    {
        bool returning = show && !Visible && timer != null;
        visible += show ? 1 : -1;
        if (!Visible) hiddenAt = Android.OS.SystemClock.ElapsedRealtime();
        Reconcile();
        if (returning)
        {
            // A short trip to the photo picker shouldn't reconnect every offline PC.
            if (Android.OS.SystemClock.ElapsedRealtime() - hiddenAt >= 12000)
                Engine.Devices.RetryOffline();
            if (Peer != null && Check == null)
            {
                if (failures != 0 || LastCheck == null || DateTime.Now - LastCheck.Value >= TimeSpan.FromSeconds(5))
                    _ = Poll();
                else ScheduleCheck();
            }
        }
        if (show || Background) Updated?.Invoke();
    }

    internal void EnableBackground(bool enable)
    {
        Background = enable;
        Reconcile();
        ReleaseIdle();
    }

    void Reconcile()
    {
        Engine.Devices.Enable(Visible || Background);
        if (!Visible && !Background)
        {
            MonitorNetwork(false);
            ClearCheckSchedule();
            timer?.Cancel();
            timer?.Dispose();
            timer = null;
            Pending = fullPending = false;
            Peer?.Cancel();
        }
        else if (timer == null)
        {
            timer = new CancellationTokenSource();
            MonitorNetwork(true);
            _ = Poll();
        }
    }

    int failures;
    CancellationTokenSource? nextCheck;
    internal void ClearCheckSchedule()
    {
        CancelCheck();
        failures = 0;
    }

    void CancelCheck()
    {
        nextCheck?.Cancel();
        nextCheck?.Dispose();
        nextCheck = null;
    }

    void ScheduleCheck()
    {
        CancelCheck();
        if (timer == null || Peer == null) return;
        bool pending = Engine.PendingTransfer("") || Engine.Rows.Any(r => r.Queued);
        int seconds = ConnectionTiming.PrimarySeconds(failures, pending, Peer.Connected, Visible, networkWatch?.Disconnected == true);
        nextCheck = new CancellationTokenSource();
        _ = WaitForCheck(seconds, nextCheck.Token);
    }

    async Task WaitForCheck(int seconds, CancellationToken stop)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds), stop);
            if (!stop.IsCancellationRequested) await Poll();
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    bool fullPending;
    void WakePrimary() => main.Post(()=>{
        if(current==this && timer!=null && Peer!=null) _=Poll(true);
    });

    internal async Task Poll(bool fast=false)
    {
        if (timer == null || Peer == null) return;
        if (Check != null || Editing) { Pending = true; fullPending |= !fast; return; }
        do
        {
            fast &= !fullPending;
            Pending = fullPending = false;
            Check = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var target = Peer;
            if(reconnect) { reconnect=false; target.Cancel(); fast=false; }
            var options = Options;
            var before = Engine.Quick.Incoming;
            var previousText = Engine.Clips.ReceivedFrom("");
            var revision = copyRevision;
            bool quickOnly=fast && target.Connected;
            if(!quickOnly) CancelCheck();
            using var round = CancellationTokenSource.CreateLinkedTokenSource(timer.Token);
            processing = round;
            if (Visible) Updated?.Invoke();
            try
            {
                await Engine.PollConnectedAsync(target,WakePrimary,quickOnly);
                if (timer==null || Peer!=target) target.Cancel();
                Error = "";
                failures = 0;
                if(!quickOnly) LastCheck = DateTime.Now;
            }
            catch (Exception ex)
            {
                if (timer != null && Peer == target)
                {
                    Error = ex.Message;
                    failures = Math.Min(4, failures + 1);
                }
            }
            finally
            {
                // The text phase can have completed even when a later phase failed.
                // Run once per authenticated exchange, never on UI redraw or resume.
                try
                {
                    await HandleIncoming(target, options, before, previousText, revision, round.Token);
                }
                catch (OperationCanceledException) { }
                catch (Exception) { Feedback("自动处理未完成，请查看快传或收件箱", true); }
                processing = null;
                checkedOffer = Engine.Quick.Incoming?.Files;
                Check.SetResult();
                Check = null;
                // Successful quick pushes must not keep postponing the file scan.
                if (!quickOnly || failures != 0 || nextCheck == null) ScheduleCheck();
                ReleaseIdle();
                Updated?.Invoke();
            }
            fast=true;
        } while (Pending && !Editing && timer != null && Peer != null);
    }
}
