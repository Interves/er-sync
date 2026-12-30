using Android.App;
using Android.Content;
using Android.Content.PM;
using Settings = Android.Provider.Settings;

namespace Berry;

public sealed partial class MainActivity
{
    const int NotificationPermission = 732;
    bool permissionRequested;
    Action? refreshBackgroundPanel;

    void BackgroundSettings()
    {
        var panel = Box();
        var dialog = Sheet("后台运行", panel);
        void Draw()
        {
            if (stopped || !dialog.IsShowing) return;
            panel.RemoveAllViews();
            bool enabled = session.Background;
            Put(panel, Text(enabled ? "后台运行已开启" : "后台运行已关闭", 16, enabled ? Green : Ink, true));
            Put(panel, Text("切换应用或锁屏后继续同步和接收快传。省电设置可能影响连接。", 13, Sub), top: 5);
            if (!enabled)
            {
                if (!session.HasDevices) Option(panel, dialog, "先连接设备", () => PickDevice(), true);
                else Option(panel, dialog, "开启后台运行", RequestBackground, true);
            }
            if (BackgroundService.Allowed(this))
            {
                var manager = (NotificationManager)GetSystemService(NotificationService)!;
                bool receipts = QuickReceipts.Enabled(this);
                using var running = manager.GetNotificationChannel(BackgroundService.Channel);
                using var received = manager.GetNotificationChannel(QuickReceipts.Channel);
                bool hidden = running?.Importance == NotificationImportance.None;
                Put(panel, Text("状态栏提醒", 15, Ink, true), top: 18);
                Put(panel, Text(hidden ? "已关闭常驻通知。快传完成和待处理请求可单独提醒。" :
                    "想平时不留图标，只需在系统中关闭「后台运行」通知。保留总通知和「待处理请求」。", 13, Sub), top: 5);
                Put(panel, ButtonText(hidden ? "显示常驻通知" : "隐藏常驻图标",
                    () => NotificationChannelSettings(BackgroundService.Channel)), Fill, 46, top: 9);
                bool low = received?.Importance is NotificationImportance.Min or NotificationImportance.Low;
                bool quiet = low || received?.Sound == null && received?.ShouldVibrate() != true;
                string state = !receipts ? "已关闭" : quiet ? "静音" : "已开启";
                Put(panel, ButtonText("快传接收完成 · " + state, () => NotificationChannelSettings(QuickReceipts.Channel)), Fill, 46, top: 8);
                // The global "hide silent icons" preference is private to notification listeners.
                bool iconHidden = received?.Importance == NotificationImportance.Min;
                Put(panel, Text(!receipts ? "请开启「快传接收完成」，才能收到文件提醒。" :
                    iconHidden ? "此类别已最小化，请允许快传通知在状态栏显示。" :
                    quiet ? "如看不到快传图标，请检查系统是否隐藏了静默通知图标。" :
                    "想安静收件，可关闭该类别的声音和振动，保留状态栏图标。", 13, !receipts || iconHidden ? Red : Sub), top: 6);
            }
            Put(panel, ButtonText("系统通知设置", NotificationSettings), Fill, 46, top: 10);
            if (enabled)
                Option(panel, dialog, "停止后台运行", () => { DisableBackground(); Notice("已关闭后台运行"); }, danger: true);
        }
        refreshBackgroundPanel = Draw;
        dialog.DismissEvent += (_, _) => refreshBackgroundPanel = null;
        Draw();
    }

    void NotificationChannelSettings(string channel)
    {
        try
        {
            if (!BackgroundService.Allowed(this)) { NotificationSettings(); return; }
            if (channel==QuickReceipts.Channel) QuickReceipts.Enabled(this);
            using var intent = new Intent(Settings.ActionChannelNotificationSettings);
            intent.PutExtra(Settings.ExtraAppPackage, PackageName);
            intent.PutExtra(Settings.ExtraChannelId, channel);
            StartActivity(intent);
        }
        catch (Exception) { NotificationSettings(); }
    }

    void NotificationSettings()
    {
        try
        {
            using var intent = new Intent(Settings.ActionAppNotificationSettings);
            intent.PutExtra(Settings.ExtraAppPackage, PackageName);
            StartActivity(intent);
        }
        catch (Exception) { Notice("请到系统设置中为蓝莓同步开启通知"); }
    }

    void RequestBackground()
    {
        if (!session.HasDevices || stopped || loop == null) return;
        if (OperatingSystem.IsAndroidVersionAtLeast(33) &&
            CheckSelfPermission(Android.Manifest.Permission.PostNotifications) != Permission.Granted)
        {
            permissionRequested = true;
            RequestPermissions([Android.Manifest.Permission.PostNotifications], NotificationPermission);
            return;
        }
        EnableBackground();
    }

    bool HandleBackgroundPermission(int code, Permission[] results)
    {
        if (code != NotificationPermission) return false;
        bool requested=permissionRequested;
        permissionRequested=false;
        if (stopped || IsFinishing || IsDestroyed || !requested || !session.HasDevices) return true;
        if (results.Length == 1 && results[0] == Permission.Granted && loop != null) EnableBackground();
        else Notice("后台运行未开启，可在系统通知设置中允许通知后重试");
        return true;
    }

    void EnableBackground()
    {
        try
        {
            if (!BackgroundService.Allowed(this))
            {
                DisableBackground();
                Confirm("需要通知权限", "请允许蓝莓同步发送通知，再返回开启后台运行。可单独隐藏常驻通知。", "系统通知设置", NotificationSettings);
                return;
            }
            BackgroundService.Start(this, session);
        }
        catch (Exception) { DisableBackground(); Notice("后台运行未开启，请检查系统权限或后台限制"); }
    }

    void DisableBackground()
    {
        permissionRequested=false;
        BackgroundService.Stop(this, session);
    }

    void ResumeBackground()
    {
        if (!session.HasDevices || !preferences.GetBoolean(BackgroundService.EnabledKey, false)) return;
        try
        {
            // Never ask for permission on resume or silently restore a denied switch.
            if (!BackgroundService.Allowed(this)) { DisableBackground(); return; }
            if (session.Background || Intent?.Action is Intent.ActionSend or Intent.ActionSendMultiple) return;
            BackgroundService.Start(this, session);
        }
        catch (Exception) { DisableBackground(); }
    }
}
