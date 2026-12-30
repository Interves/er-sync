using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Widget;

namespace Berry;

[Service(Name = "app.berrysync.mobile.BackgroundService", Exported = false, ForegroundServiceType = ForegroundService.TypeConnectedDevice)]
public sealed class BackgroundService : Service
{
    internal const string EnabledKey = "background-device";
    internal const string Channel = "device-link", Requests = "pending-requests", StopAction = "app.berrysync.mobile.STOP_LINK";
    const int Running = 810, Alert = 811;
    MobileSession? owner;
    string status = "", request = "";
    Guid? seenText;
    NotificationManager Manager => (NotificationManager)GetSystemService(NotificationService)!;

    internal static bool Allowed(Context context)
    {
        var manager = (NotificationManager)context.GetSystemService(NotificationService)!;
        if (!manager.AreNotificationsEnabled()) return false;
        using var channel = new NotificationChannel(Channel, "后台运行", NotificationImportance.Low);
        channel.Description = "仅显示后台连接状态。关闭此类别仍可后台接收快传。";
        using var requests = new NotificationChannel(Requests, "待处理请求", NotificationImportance.Default);
        channel.SetShowBadge(false);
        channel.EnableVibration(false);
        channel.SetSound(null, null);
        manager.CreateNotificationChannel(channel);
        manager.CreateNotificationChannel(requests);
        // The user can hide just the service channel and still receive pending requests.
        return true;
    }

    static Intent ServiceIntent(Context context) => new(context, typeof(BackgroundService));

    // Called only by the visible Activity, never by a boot receiver or job.
    internal static void Start(Context activity, MobileSession session)
    {
        if (session.Background || !session.Visible || !session.HasDevices) return;
        session.Preferences.Edit()!.PutBoolean(EnabledKey, true)!.Apply();
        try
        {
            if (activity.StartForegroundService(ServiceIntent(activity)) == null) throw new IOException();
            session.EnableBackground(true);
        }
        catch
        {
            session.Preferences.Edit()!.PutBoolean(EnabledKey, false)!.Apply();
            throw;
        }
    }

    internal static void Stop(Context context, MobileSession session)
    {
        session.Preferences.Edit()!.PutBoolean(EnabledKey, false)!.Apply();
        if (!session.Background) return;
        session.EnableBackground(false);
        context.StopService(ServiceIntent(context));
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent?.Action is { } action && QuickNotifications.IsNotice(action))
        {
            // A stale PendingIntent must not start a new session or revive pairing.
            if (owner?.Notices is { } notices) notices.Decide(action);
            else StopSelf(startId);
            return StartCommandResult.NotSticky;
        }
        if (intent?.Action == StopAction)
        {
            if (MobileSession.Current is { } session) Stop(this, session);
            else GetSharedPreferences("desktop", FileCreationMode.Private)!.Edit()!.PutBoolean(EnabledKey, false)!.Apply();
            StopSelf();
            return StartCommandResult.NotSticky;
        }
        var link = MobileSession.Current;
        try
        {
            if (link is not { Background: true, HasDevices: true } || !Allowed(this)) throw new IOException();
            using var notification = Ongoing("正在连接已配对设备");
            if (OperatingSystem.IsAndroidVersionAtLeast(29)) StartForeground(Running, notification, ForegroundService.TypeConnectedDevice);
            else StartForeground(Running, notification);
            if (owner == null)
            {
                owner = link;
                owner.Notices = new QuickNotifications(this, link);
                owner.Updated += Refresh;
            }
            Refresh();
        }
        catch (Exception)
        {
            if (link != null) Stop(this, link);
            StopSelf();
            Toast.MakeText(this, "后台运行未开启，请检查系统通知与后台限制", ToastLength.Long)!.Show();
        }
        return StartCommandResult.NotSticky;
    }

    Notification.Builder Builder(string channel, string message)
    {
        var open = new Intent(this, typeof(MainActivity)).SetAction(Intent.ActionMain);
        open.AddFlags(ActivityFlags.ClearTop | ActivityFlags.SingleTop);
        var content = PendingIntent.GetActivity(this, Running, open, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        var builder = new Notification.Builder(this, channel);
        builder.SetSmallIcon(Android.Resource.Drawable.IcPopupSync);
        builder.SetVisibility(NotificationVisibility.Secret);
        builder.SetContentTitle("蓝莓同步");
        builder.SetContentText(message);
        builder.SetContentIntent(content);
        return builder;
    }

    internal Notification.Builder Request(string text) => Builder(Requests, text);

    Notification Ongoing(string text)
    {
        using var builder = Builder(Channel, text);
        // Keep the ongoing service out of Android's automatic group for incoming
        // transfers. Otherwise the service icon can mask a newly arrived receipt.
        builder.SetGroup("app.berrysync.mobile.background");
        builder.SetCategory(Notification.CategoryService);
        builder.SetShowWhen(false);
        builder.SetOngoing(true);
        builder.SetLocalOnly(true);
        builder.SetOnlyAlertOnce(true);
        if (OperatingSystem.IsAndroidVersionAtLeast(31)) builder.SetForegroundServiceBehavior((int)NotificationForegroundService.Immediate);
        var stop = ServiceIntent(this).SetAction(StopAction);
        builder.AddAction(0, "停止后台运行", PendingIntent.GetService(this, Running, stop, PendingIntentFlags.Immutable));
        return builder.Build();
    }

    void Refresh()
    {
        if (owner is not { Background: true } link) return;
        try
        {
            if (!Manager.AreNotificationsEnabled())
            {
                Stop(this, link);
                return;
            }
            var engine = link.Engine;
            var offer = engine.Quick.Incoming;
            if (offer==null || !link.CheckingOffer(offer) && !link.Processing(offer.Device) &&
                (offer.Device!="" || link.Check==null || offer.State!=QuickState.Completed)) link.Notices?.Refresh(offer);
            bool waiting = offer?.State == QuickState.Waiting;
            var latest=engine.Clips.Incoming;
            var textId = latest?.Id;
            if (latest?.Device is { Length: >0 } source ? link.Processing(source) : link.Check != null) return; // Wait for the automatic decision before prompting.
            if (link.Visible) seenText = textId;
            bool copied = textId != null && textId == link.AutoText;
            bool text = textId != null && textId != seenText && (!copied || link.For(latest!.Device).Notify);
            string prompt = copied ? "已自动复制文字，可直接粘贴" : textId == link.FailedText ? "自动复制失败，请在收件箱手动复制" : "收到新文字，打开应用后点「复制文字」";
            string next = waiting ? "有快传请求等待确认" : offer is { Finished: false } ? "正在接收快传文件" : text && !copied ? prompt :
                link.Peer==null ? "后台互传中" : !engine.Online ? link.ConnectionStatus : engine.Compatibility != "" ? engine.Compatibility : "后台运行中";
            if (status != next)
            {
                using var notice = Ongoing(next);
                Manager.Notify(Running, notice);
                status = next;
            }
            // A dismissed request stays dismissed until the request actually changes.
            string current = !link.Visible && text ? textId.ToString()! : "";
            if (current == request) return;
            request = current;
            if (request == "") Manager.Cancel(Alert);
            else
            {
                using var builder = Request(link.DeviceLabel(latest!.Device)+" · "+prompt);
                builder.SetAutoCancel(true);
                if(copied) { builder.SetOnlyAlertOnce(true); builder.SetTimeoutAfter(2500); }
                using var notification = builder.Build();
                Manager.Notify(Alert, notification);
            }
        }
        catch (Exception) { Stop(this, link); }
    }

    public override void OnDestroy()
    {
        if (owner != null)
        {
            owner.Updated -= Refresh;
            owner.Notices?.Close();
            owner.Notices = null;
            owner.EnableBackground(false);
            owner = null;
        }
        Manager.Cancel(Alert);
        StopForeground(StopForegroundFlags.Remove);
        base.OnDestroy();
    }
}
