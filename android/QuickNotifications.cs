using Android.App;
using Android.Content;
using Android.OS;

namespace Berry;

// Owned by the running foreground service, on the main looper. An intent carries
// no path, file name, peer or wire id. Its random action identifies this exact
// notification and operation, even when Android retains an older PendingIntent.
internal sealed class QuickNotifications(BackgroundService service, MobileSession session)
{
    const string Prefix = "app.berrysync.mobile.QUICK.";
    const int Incoming = 813, Result = 814;
    internal enum Operation { Review, Choose, Accept, Reject, Open, Locate }
    sealed class Ticket(QuickJob job, object peer)
    {
        readonly string key = Prefix + Guid.NewGuid().ToString("N") + ".";
        internal readonly QuickJob Job = job;
        internal readonly object Peer = peer;
        internal string Folder = "";
        internal bool Busy;
        internal string Action(Operation op) => key + op;
    }

    Ticket? pending, opening, result;
    string? lastFinished;
    NotificationManager Manager => (NotificationManager)service.GetSystemService(Context.NotificationService)!;
    internal static bool IsNotice(string? action) => action?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    internal static bool Unlocked(Context context) =>
        context.GetSystemService(Context.KeyguardService) is KeyguardManager { IsDeviceLocked: false, IsKeyguardLocked: false } &&
        context.GetSystemService(Context.PowerService) is PowerManager { IsInteractive: true };

    bool Current(Ticket ticket) => session.Notices == this && session.Background && session.Link(ticket.Job.Device) == ticket.Peer;
    bool Waiting(Ticket ticket) => Current(ticket) &&
        session.Engine.Quick.Incoming is { State: QuickState.Waiting } job && job.Id == ticket.Job.Id &&
        job.Files == ticket.Job.Files && session.Engine.Quick.LimitFor(ticket.Job.Device) == "";

    internal void Close()
    {
        pending = opening = result = null;
        Manager.Cancel(Incoming);
        Manager.Cancel(Result);
    }

    internal void Refresh(QuickJob? job)
    {
        if(!session.HasDevices){Close();return;}
        if (pending != null && (session.Visible || !Waiting(pending)))
        {
            // Android may restart a stopped singleTask Activity before delivering
            // OnNewIntent. Keep the UI ticket only; revoke Accept/Reject immediately.
            opening = session.Visible ? pending : null;
            pending = null;
            Manager.Cancel(Incoming);
        }
        if (opening != null && (!session.Visible || !Waiting(opening))) opening = null;
        if (job == null || session.Link(job.Device) is not { } peer) return;
        if (job.State == QuickState.Waiting && !session.Visible && pending == null)
        {
            pending = new Ticket(job, peer);
            _ = ShowRequest(pending);
        }
        // Completed batches are posted by MobileSession, including in the foreground.
        if (job.State != QuickState.Failed || job.Id == lastFinished) return;
        lastFinished = job.Id;
        if (session.Visible) return;
        result = new Ticket(job, peer);
        ShowFailure(result);
    }

    PendingIntent IntentFor(Ticket ticket, Operation op)
    {
        bool command = op is Operation.Accept or Operation.Reject;
        using var intent = new Intent(service, command ? typeof(BackgroundService) : typeof(MainActivity));
        intent.SetAction(ticket.Action(op));
        if (command) return PendingIntent.GetService(service, Incoming, intent, PendingIntentFlags.Immutable)!;
        // Activity actions go directly to the Activity (no notification trampolines).
        intent.AddFlags(ActivityFlags.ClearTop | ActivityFlags.SingleTop);
        return PendingIntent.GetActivity(service, Incoming, intent, PendingIntentFlags.Immutable)!;
    }

    void Button(Notification.Builder builder, Ticket ticket, string label, Operation op)
    {
        using var action = new Notification.Action.Builder(0, label, IntentFor(ticket, op));
        if (OperatingSystem.IsAndroidVersionAtLeast(31)) action.SetAuthenticationRequired(true);
        builder.AddAction(action.Build());
    }

    async Task ShowRequest(Ticket ticket, bool invalidated = false)
    {
        try
        {
            string folder = session.QuickFolder;
            if (!ticket.Job.CacheOnly && !invalidated && await session.CanReceive(folder)) ticket.Folder = folder;
            if (pending != ticket || !Waiting(ticket) || session.Visible) return;
            bool direct = ticket.Job.CacheOnly || ticket.Folder != "";
            string prompt = ticket.Job.CacheOnly ? "图片暂存 7 天" : session.FailedOffer == ticket.Job.Id ? "自动接收目录失效，请手动接收" : direct ? "接收至上次目录，或另存为" : "请选择保存目录";
            using var builder = service.Request($"{session.DeviceLabel(ticket.Job.Device)} 发来 {ticket.Job.Files.Length} 个文件 · {MainActivity.NoticeSize(ticket.Job.Total)}");
            builder.SetContentTitle("文件快传 · " + prompt);
            builder.SetContentIntent(IntentFor(ticket, Operation.Review));
            if (direct) Button(builder, ticket, "接收", Operation.Accept);
            if(!ticket.Job.CacheOnly) Button(builder, ticket, direct ? "另存为" : "选择目录接收", Operation.Choose);
            Button(builder, ticket, "拒绝", Operation.Reject);
            using var notification = builder.Build();
            Manager.Notify(Incoming, notification);
        }
        catch (Exception) { /* The running notification and in-app approval remain available. */ }
    }

    internal async void Decide(string action)
    {
        var ticket = pending;
        if (ticket == null || ticket.Busy || !Waiting(ticket) || !Unlocked(service)) return;
        bool accept = action == ticket.Action(Operation.Accept) && (ticket.Job.CacheOnly || ticket.Folder != "");
        if (!accept && action != ticket.Action(Operation.Reject)) return;
        ticket.Busy = true;
        try
        {
            if (accept)
            {
                bool valid = ticket.Job.CacheOnly || await session.CanReceive(ticket.Folder);
                if (pending != ticket || !Waiting(ticket) || !Unlocked(service)) return;
                if (!valid || !ticket.Job.CacheOnly && session.QuickFolder != ticket.Folder)
                {
                    // A previously valid folder disappeared while the alert was up.
                    // Android 12+ requires a fresh tap to launch the chooser.
                    pending = new Ticket(ticket.Job, ticket.Peer);
                    await ShowRequest(pending, invalidated: true);
                    return;
                }
                session.Engine.Quick.Accept(ticket.Job.Id, ticket.Folder);
            }
            else session.Engine.Quick.Reject(ticket.Job.Id);
            pending = null;
            Manager.Cancel(Incoming);
        }
        catch (Exception) { /* A simultaneous cancellation must not decide a newer request. */ }
        finally { ticket.Busy = false; }
    }

    void ShowFailure(Ticket ticket)
    {
        using var builder = service.Request("接收未完成，点此查看详情");
        builder.SetContentTitle("快传未完成");
        builder.SetContentIntent(IntentFor(ticket, Operation.Review));
        builder.SetAutoCancel(true);
        using var notification = builder.Build();
        Manager.Notify(Result, notification);
    }

    // MainActivity is exported. It may consume only UI actions; decisions are
    // handled by the non-exported service and never by an external Intent.
    internal (Operation Op, QuickJob Job)? Take(string? action)
    {
        if ((pending ?? opening) is { } offer && Waiting(offer))
        {
            foreach (var op in new[] { Operation.Choose, Operation.Review })
            {
                if (offer.Action(op) != action) continue;
                pending = opening = null;
                Manager.Cancel(Incoming);
                return (op, offer.Job);
            }
        }
        if (result is not { } receipt || !Current(receipt) || receipt.Action(Operation.Review) != action) return null;
        result = null;
        Manager.Cancel(Result);
        return (Operation.Review, receipt.Job);
    }
}
