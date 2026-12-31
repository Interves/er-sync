using Android.Content;
using Android.Widget;

namespace Berry;

public sealed partial class MainActivity
{
    Version CurrentVersion => new(PackageManager!.GetPackageInfo(PackageName!,0)!.VersionName!);

    void Diagnose()
    {
        string id = Book.Selected;
        var panel = Description(session.Link(id) == null ? "当前未配对" : "当前设备 · " + PeerName(id));
        var dialog = Sheet("连接诊断", panel);
        var heading = Text("", 16, Ink, true);
        var info = Text("", 14, Sub);
        Put(panel, heading, top: 12);
        Put(panel, info, top: 8);
        TextView retry = null!;
        retry = ButtonText("重新检测", () => _ = Refresh(), true);
        Put(panel, retry, Fill, 48, top: 14);
        Option(panel, dialog, "设备管理", () => { if (session.HasDevices) PickDevice(); else Devices(); });
        _ = Refresh();

        async Task Refresh()
        {
            retry.Enabled = false;
            heading.Text = "检测中…";
            info.Text = "";
            var target = session.Link(id);
            if (id == "" && target != null && !Connected && !polling && !editing && !pairing) await Poll();
            if (target is DirectPeer { Client: not null, Online: false })
            {
                Book.RetryOffline();
                await Task.Delay(800);
            }
            if (stopped || !dialogs.Contains(dialog)) return;
            string? host = target is DirectPeer direct ? direct.Client?.Host : peer?.Host;
            var result = await ConnectionCheck.Inspect(engine,id,target != null,() => Book.Online(id,Connected),
                () => connectionError,host);
            if (stopped || !dialogs.Contains(dialog)) return;
            heading.Text = result.Title;
            info.Text = result.Advice + (session.Background || target == null ? "" : "\n\n后台运行已关闭，锁屏后可能无法接收。");
            retry.Enabled = true;
        }
    }

    async void CheckUpdates()
    {
        var current = CurrentVersion;
        var panel = Description($"Android · 当前版本 {current}");
        var status = Text("正在检查 GitHub 正式版…", 15, Ink, true);
        Put(panel,status,top:12);
        var sheet = Sheet("检查更新", panel);
        var cancel = new CancellationTokenSource();
        void Closed(object? sender, EventArgs e) => cancel.Cancel();
        sheet.DismissEvent += Closed;
        string url = Updates.Releases;
        string button = "打开 GitHub 发布页";
        try
        {
            var available = await Updates.Check(true, cancel.Token);
            if (stopped || cancel.IsCancellationRequested) return;
            status.Text = Updates.Message(current, available);
            if (available > current)
            {
                url = Updates.Download(available,true);
                button = "下载 Android " + available;
                Put(panel,Text("用浏览器下载 ARM64 安装包，再按系统提示确认安装。",14,Sub),top:8);
            }
        }
        catch (Exception)
        {
            if (stopped || cancel.IsCancellationRequested) return;
            status.Text = "无法从 GitHub 获取 Android 版本。请检查网络，或在发布页手动查看。";
        }
        finally
        {
            sheet.DismissEvent -= Closed;
            cancel.Dispose();
        }
        Option(panel,sheet,button,() =>
        {
            try
            {
                using var view = new Intent(Intent.ActionView, Android.Net.Uri.Parse(url));
                view.AddCategory(Intent.CategoryBrowsable!);
                StartActivity(view);
            }
            catch (Exception) { Notice("无法打开浏览器"); }
        },true);
        Option(panel,sheet,"关闭",() => { });
    }
}
