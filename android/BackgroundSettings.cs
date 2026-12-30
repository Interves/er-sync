using Android.App;
using Android.Content;
using Android.Content.PM;
using Settings = Android.Provider.Settings;

namespace Berry;

public sealed partial class MainActivity
{
    const int NotificationPermission = 732;
    bool permissionRequested;

    void BackgroundSettings()
    {
        bool enabled = session.Background;
        var panel = Description((enabled ? "已开启" : "已关闭") + " · 仅连接已配对设备\n\n" +
            "切换应用或锁屏时继续检查同步。「自动接收设置」也会在后台生效。手动接收时，解锁后可在通知中接收、另存为或拒绝。后台运行会增加耗电，系统休眠或限制联网时可能延迟。\n\n" +
            "不想看到常驻提示，可在下方关闭「后台运行」通知类别。请保留「快传接收完成」「待处理请求」和应用总通知开关。隐藏后可在这里停止后台运行。");
        var dialog = Sheet("后台运行", panel);
        if (enabled)
            Option(panel, dialog, "关闭后台运行", () => { DisableBackground(); Notice("已关闭后台运行"); }, danger: true);
        else if (!session.HasDevices) Option(panel, dialog, "先连接设备", () => PickDevice(), true);
        else Option(panel, dialog, "开启后台运行", RequestBackground, true);
        Option(panel, dialog, "隐藏或显示常驻通知", ()=>NotificationChannelSettings(BackgroundService.Channel));
        Option(panel, dialog, "快传完成通知设置", ()=>NotificationChannelSettings(QuickReceipts.Channel));
        Option(panel, dialog, "系统通知设置", NotificationSettings);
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
