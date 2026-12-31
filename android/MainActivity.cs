using Android.App;
using Android.Content;
using Android.OS;
using Android.Views;
using Android.Widget;

namespace Berry;

[Activity(Name = "app.berrysync.mobile.MainActivity")]
public sealed partial class MainActivity : Activity
{
    MobileSession session = null!;
    Engine engine => session.Engine;
    FileBrowser browser = null!;
    ISharedPreferences preferences => session.Preferences;
    Transport? peer { get => session.Peer; set => session.Peer = value; }
    CancellationTokenSource? loop;
    bool stopped, disposed;
    bool polling => session.Check != null;
    bool editing { get => session.Editing; set => session.Editing = value; }
    bool pairing { get => session.Pairing; set => session.Pairing = value; }
    string connectionError { get => session.Error; set => session.Error = value; }
    string action = "";
    DateTime? lastCheck { get => session.LastCheck; set => session.LastCheck = value; }
    int refreshPending;
    long progressStamp;
    string progressLabel = "";

    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        try
        {
            session = MobileSession.Open(this);
            session.Attach();
            browser = new FileBrowser(this);
            browser.IsInUse = tree => engine.Rows.Any(r => r.LocalPath.StartsWith(tree + "/", StringComparison.Ordinal))
                || engine.Quick.UsesTree(tree) || session.AnyAutoFolder(tree);
            BuildScreen();
            Render();
            ClearAbandonedShares();
            PublishTargets();
            if (state == null && !ReceiveQuickNotice(Intent)) ReceiveShare(Intent, initial: true);
        }
        catch (Exception ex)
        {
            stopped = true;
            new AlertDialog.Builder(this)!.SetTitle("无法打开蓝莓同步")!.SetMessage(ex.Message)!
                .SetCancelable(false)!.SetPositiveButton("关闭", (_, _) => Finish())!.Show();
        }
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        pendingApk = null;
        if (!stopped && !ReceiveQuickNotice(intent)) ReceiveShare(intent, initial: false);
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == QuickPhotoRequest) { ReceiveQuickPhotos(resultCode, data); return; }
        browser?.HandleResult(requestCode, resultCode, data);
    }

    protected override void OnStart()
    {
        base.OnStart();
        if (stopped) return;
        // A normal launch is not a new transfer. A notification has its own batch.
        if (engine.Quick.Incoming is {Finished:true} previous)
        {
            lastReceived=previous.Id;
            if (engine.Quick.Outgoing is not {Finished:false}) quickDialog?.Dismiss();
        }
        loop = new CancellationTokenSource();
        session.Updated += OnCheck;
        engine.Quick.Sent += OnSent;
        engine.Changed += RefreshSoon;
        engine.SyncProgress += Progress;
        session.Visibility(true);
        _ = WatchQuick(loop.Token);
        if (peer == null && engine.Rows.Any(r => r.LocalBound && r.Status != Status.Paused))
            _ = Run("检查手机文件", engine.RefreshAsync, false);
        ResumeBackground();
    }

    protected override void OnStop()
    {
        if (loop != null)
        {
            loop.Cancel();
            loop.Dispose();
            loop = null;
            session.Updated -= OnCheck;
            engine.Quick.Sent -= OnSent;
            engine.Changed -= RefreshSoon;
            engine.SyncProgress -= Progress;
            session.Visibility(false);
        }
        receiptDialog?.Dismiss();
        autoPictures?.Dismiss();
        scannerDialog?.Dismiss();
        base.OnStop();
    }

    protected override void OnDestroy()
    {
        stopped = true;
        shareCopy?.Cancel();
        clipRecents.Clear();
        browser?.Dismiss();
        foreach (var dialog in dialogs.ToArray()) dialog.Dismiss();
        if (session != null) DisposeWhenIdle();
        base.OnDestroy();
    }

    void DisposeWhenIdle()
    {
        if (stopped && !disposed && !editing && !pairing)
        {
            disposed = true;
            session.Detach();
        }
    }

    void OnCheck()
    {
        if (stopped || loop == null) return;
        if (polling) { ShowConnection(); RefreshClipboard(); }
        else { progressLabel = ""; Render(); }
        if (quickResumed) UpdateQuick();
    }

    Task Poll() => stopped ? Task.CompletedTask : session.Poll();

    async Task Run(string description, Func<Task> work, bool poll = true)
    {
        if (stopped) return;
        if (editing || pairing) { Notice("请等待当前操作完成"); return; }
        editing = true;
        try
        {
            var operation = work();
            if (description.Length != 0 && !operation.IsCompleted)
            {
                await Task.WhenAny(operation, Task.Delay(220));
                if (!stopped && !operation.IsCompleted) { action = description; ShowConnection(); }
            }
            await operation;
        }
        catch (Exception ex) { if (!stopped) Problem("操作未完成", ex.Message); }
        finally
        {
            editing = false;
            action = "";
            if (stopped) DisposeWhenIdle();
            else Render();
        }
        if (!stopped && (poll || session.Pending)) await session.Poll(!poll);
    }

    void RefreshSoon()
    {
        if (stopped || Interlocked.Exchange(ref refreshPending, 1) != 0) return;
        RunOnUiThread(() =>
        {
            Interlocked.Exchange(ref refreshPending, 0);
            if (!stopped) Render();
        });
    }

    void Progress(string id, long bytes, long total, long ms)
    {
        long now = SystemClock.ElapsedRealtime();
        if (stopped || (bytes != total && now - Interlocked.Read(ref progressStamp) < 150)) return;
        Interlocked.Exchange(ref progressStamp, now);
        RunOnUiThread(() =>
        {
            if (stopped || (!polling && !editing)) return;
            string? name = engine.Rows.FirstOrDefault(r => r.Id == id)?.Name;
            string percent = total <= 0 ? "" : $"{100d * bytes / total:0}%  ·  ";
            var rate = new TransferStats(1, bytes, ms).LiveRate(Size);
            progressLabel = $"{percent}{rate}  {Size(bytes)} / {Size(total)}   {name}";
            ShowConnection();
        });
    }
}
