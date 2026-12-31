using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace Berry;

public partial class MainWindow
{
    static Version CurrentVersion => new(typeof(MainWindow).Assembly.GetName().Version.ToString(3));

    void Diagnose()
    {
        var id = Devices.Selected;
        string name = PeerName(id);
        var sheet = new Sheet(this, "连接诊断");
        sheet.Note(name == "" ? "当前未配对" : "当前设备 · " + name);
        var heading = sheet.Add(new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,8,0,6) });
        var info = sheet.Note("");
        var retry = sheet.Command("重新检测", primary:true, stay:true);
        sheet.Command("设备管理", () => PickDevice());
        sheet.Command("关闭");
        async Task Refresh()
        {
            retry.IsEnabled = false;
            heading.Text = "检测中…";
            info.Text = "";
            bool paired = id == "" ? server.Peer != "" : Devices.Known(id);
            var client = Devices.Peers.FirstOrDefault(p => p.Id == id)?.Client;
            if (client != null && !IsOnline(id))
            {
                Devices.RetryOffline();
                await Task.Delay(800);
            }
            if (!sheet.IsVisible) return;
            var result = await ConnectionCheck.Inspect(engine,id,paired,() => IsOnline(id),() => "",client?.Host);
            if (!sheet.IsVisible) return;
            heading.Text = result.Title;
            info.Text = result.Advice;
            retry.IsEnabled = true;
        }
        retry.Click += async (_,_) => await Refresh();
        sheet.Loaded += async (_,_) => await Refresh();
        sheet.ShowDialog();
    }

    void CheckUpdates()
    {
        var sheet = new Sheet(this, "检查更新");
        var current = CurrentVersion;
        sheet.Note($"Windows · 当前版本 {current}");
        var status = sheet.Note("正在检查 GitHub 正式版…");
        var action = sheet.Command("打开 GitHub 发布页", primary:true);
        action.Visibility = Visibility.Collapsed;
        string url = Updates.Releases;
        action.Click += (_,_) =>
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception) { Report("无法打开浏览器，请稍后重试。"); }
        };
        sheet.Command("关闭");
        using var cancel = new CancellationTokenSource();
        sheet.Closed += (_,_) => cancel.Cancel();
        sheet.Loaded += async (_,_) =>
        {
            try
            {
                var available = await Updates.Check(false, cancel.Token);
                if (cancel.IsCancellationRequested) return;
                status.Text = Updates.Message(current,available);
                if (available > current)
                {
                    url = Updates.Download(available,false);
                    action.Content = "下载 Windows " + available;
                    status.Text += "\n下载后从托盘退出蓝莓同步，再完整解压并替换程序文件。";
                }
            }
            catch (Exception)
            {
                if (cancel.IsCancellationRequested) return;
                status.Text = "无法从 GitHub 获取 Windows 版本。请检查网络，或在发布页手动查看。";
            }
            action.Visibility = Visibility.Visible;
        };
        sheet.ShowDialog();
    }
}
