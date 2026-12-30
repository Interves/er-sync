using Android.Content;
using Android.Widget;

namespace Berry;

internal sealed record ReceiveOptions(bool Files = false, string Folder = "", bool Text = false,
    bool Images = false, bool Album = false, bool Notify = true)
{
    internal static ReceiveOptions Load(ISharedPreferences p) => new(
        p.GetBoolean("auto-files", false), p.GetString("auto-folder", "") ?? "",
        p.GetBoolean("auto-text", false), p.GetBoolean("auto-images", false),
        OperatingSystem.IsAndroidVersionAtLeast(29) && p.GetBoolean("auto-album", false),
        p.GetBoolean("receive-notice", true));

    internal ISharedPreferencesEditor Write(ISharedPreferencesEditor e) => e
        .PutBoolean("auto-files", Files)!.PutString("auto-folder", Folder)!
        .PutBoolean("auto-text", Text)!.PutBoolean("auto-images", Images)!
        .PutBoolean("auto-album", Album)!.PutBoolean("receive-notice", Notify)!;
}

internal sealed partial class MobileSession
{
    internal ReceiveOptions Options { get; private set; } = new();

    internal void Configure(ReceiveOptions value,string id="")
    {
        if (id=="" && Options.Album && !value.Album && exportingImage) CancelAutomatic();
        if(id=="") Options=value;
        else directOptions[id]=value;
        var edit = value.Write(SettingsFor(id).Edit()!);
        edit.Apply();
        Updated?.Invoke();
    }

    internal bool ChangePair(string? credential)
    {
        Options = new();
        ResetAutomatic();
        // Never inherit an automatic approval or a destination from another computer.
        var edit = Options.Write(Preferences.Edit()!).Remove(Destination)!.Remove(AutoJobKey)!.Remove("pending-auto-receipt")!.Remove("share-id")!.Remove("last-auto-text")!;
        return (credential == null ? edit.Remove("peer") : edit.PutString("peer", credential))!.Commit();
    }
}

public sealed partial class MainActivity
{
    Action? refreshNotificationSettings;
    void AutoSettings()=>AutoSettingsFor(Book.Selected);
    void AutoSettingsFor(string id)
    {
        var target = session.Link(id);
        if (target == null) { PickDevice(); return; }
        var panel = Description($"仅对「{PeerName(id)}」发来的新内容生效。解除配对会重置这些设置。锁屏或切换应用后使用，请开启后台运行。");
        var dialog = Sheet("自动接收设置", panel);
        bool Active() => !stopped && !IsFinishing && dialog.IsShowing && session.Link(id) == target;
        var rows = Box();
        Put(panel, rows, top: 4);
        void Save(ReceiveOptions options)
        {
            if (!Active()) return;
            session.Configure(options,id);
            Draw();
        }
        async void Verify(string folder, bool enable)
        {
            var original = session.For(id);
            bool valid = await session.CanReceive(folder);
            if (!Active() || !ReferenceEquals(original, session.For(id))) return;
            if (!valid) { Problem("目录不可用", "请选择一个已授权、可写的本地文件夹。"); return; }
            Save(original with { Folder = folder, Files = enable });
        }
        void Pick(bool enable) => browser.Pick("选择自动接收目录", true, false, paths => Verify(paths.Single(), enable));
        void Draw()
        {
            rows.RemoveAllViews();
            var o = session.For(id);
            void Toggle(string label, bool value, Action change)
            {
                var toggle = new Switch(this) { Text = label, TextSize = 15, Checked = value };
                toggle.SetTextColor(Ink);
                toggle.CheckedChange += (_, _) =>
                {
                    if (toggle.Checked == value) return;
                    toggle.Checked = value;
                    if (!Active()) return;
                    if (!ReferenceEquals(o, session.For(id))) { Draw(); return; }
                    change();
                };
                Put(rows, toggle, Fill, 48, top: 4);
            }
            Toggle("自动接收快传", o.Files, () =>
            {
                if (o.Files) Save(o with { Files = false });
                else if (o.Folder == "") Pick(true);
                else Verify(o.Folder, true);
            });
            string path = "首次开启时选择接收目录";
            if (o.Folder != "")
            {
                try { path = HasFolderGrant(o.Folder) ? Location(o.Folder) : "目录授权已失效，请重新选择"; }
                catch (Exception) { path = "目录不可用，请重新选择"; }
            }
            Put(rows, Text(path + "\n图片暂存 7 天。其他文件保存到所选目录，不覆盖同名文件。", 13, Sub));
            Put(rows, ButtonText(o.Folder == "" ? "选择默认目录" : "更改默认目录", () => Pick(o.Files)), Fill, 42, top: 8);
            Toggle("自动复制收到的文字", o.Text, () => Save(o with { Text = !o.Text }));
            Toggle("自动复制收到的图片", o.Images, () => Save(o with { Images = !o.Images }));
            Put(rows, Text("自动复制会替换手机剪贴板，不会读取或回传。多图只复制最后一张，同批有新文字时优先复制文字。", 13, Sub));
            if (OperatingSystem.IsAndroidVersionAtLeast(29))
            {
                Toggle("图片自动保存到相册", o.Album, () => Save(o with { Album = !o.Album }));
                Put(rows, Text("接收后另存原图到 Pictures/蓝莓同步，可能含拍摄位置。图片自动处理上限为每张 32 MiB。", 13, Sub));
            }
            else Put(rows, Text("Android 8/9 可将接收目录选在 Pictures 下，或在预览中手动另存。", 13, Sub), top: 8);
            Toggle("接收完成通知", o.Notify, () => Save(o with { Notify = !o.Notify }));
            if(!o.Notify)
                Put(rows, Text("接收成功后不发通知，可在快传历史查看。待确认和失败提醒仍保留。", 13, Sub));
            else if(!QuickReceipts.Enabled(this))
            {
                Put(rows, Text("系统已关闭快传通知。请允许应用通知和「快传接收完成」类别。", 13, Red));
                Put(rows, ButtonText("去系统开启通知", ()=>NotificationChannelSettings(QuickReceipts.Channel)), Fill,42,top:6);
            }
            else
                Put(rows, Text("每批快传一条通知，点开查看本次详情。隐藏「后台运行」常驻通知不影响快传提醒。", 13, Sub));
        }
        Draw();
        refreshNotificationSettings=()=>{ if (Active()) Draw(); };
        dialog.DismissEvent+=(_,_)=>refreshNotificationSettings=null;
        Option(panel, dialog, session.Background ? "后台运行 · 已开启" : "设置后台运行", BackgroundSettings);
        Option(panel, dialog, "完成", () => { }, true);
    }
}
