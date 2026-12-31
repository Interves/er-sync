using Microsoft.Win32;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Forms = System.Windows.Forms;

namespace Berry;

public partial class MainWindow
{
    static FileView Item(object sender) => (FileView)((FrameworkElement)sender).DataContext;
    void OnPrimary(object sender, RoutedEventArgs e) => Primary(Item(sender));
    void OnAuto(object sender, RoutedEventArgs e)
    {
        var item = Item(sender);
        bool turnOn = ((CheckBox)sender).IsChecked == true;
        item.Change(); // Keep the engine snapshot authoritative even if the write fails.
        _ = Run(() => engine.SetAutoAsync(item.Row.Id, turnOn), turnOn ? "已开启自动同步。双端冲突不会自动覆盖。" : "已关闭自动同步。");
    }
    void OpenFileRow(FileView item)
    {
        if (CanLocate(item.Row)) Open(item.Row, !CanOpen(item.Row));
        else Primary(item);
    }
    void OnContext(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not FileView item) return;
        e.Handled = true;
        if (!picked.Contains(item.Row.Id)) SelectRow(item, ModifierKeys.None);
        var rows = SelectedRows();
        if (rows.Length > 1)
        {
            var menu = ListMenu(sender);
            menu.Placement = PlacementMode.MousePoint;
            AddBatchOptions(menu, rows);
            menu.IsOpen = true;
            return;
        }
        ShowMenu((FrameworkElement)sender, PlacementMode.MousePoint);
    }
    void OnMore(object sender, RoutedEventArgs e) => ShowMenu((FrameworkElement)sender, PlacementMode.Bottom);
    void ShowMenu(FrameworkElement source, PlacementMode placement)
    {
        var item = Item(source);
        var r = item.Row;
        var menu = new ContextMenu { PlacementTarget = source, Placement = placement, FontFamily = FontFamily, FontSize = 14 };
        void Option(string name, Action action, bool enabled = true)
        {
            var button = new MenuItem { Header = name, Padding = new Thickness(9, 6, 16, 6), IsEnabled = enabled };
            button.Click += (_, _) => action();
            menu.Items.Add(button);
        }
        Option("文件详情", () => Details(item));
        if (CanCompare(r)) Option("对比 TXT 内容…", () => ShowComparison(this, r));
        bool pinned = engine.Organization.Pinned(r.Id);
        Option(pinned ? "取消置顶" : "置顶", () => PinFiles(new[] { r }, !pinned));
        AddCategoryOptions(menu, [r]);
        Option("上移", () => MoveBy(item, -1), Adjacent(item, -1) != null);
        Option("下移", () => MoveBy(item, 1), Adjacent(item, 1) != null);
        Option("多选", () => { SetPicking(true); TogglePick(item); });
        if (CanLocate(r))
        {
            Option("快传到当前设备（不改变绑定）", () => _ = SendQuick(new[] { r.LocalPath }));
            if (CanOpen(r)) Option("打开电脑文件", () => Open(r, false));
            Option("打开所在文件夹", () => Open(r, true));
        }
        if (r.Status != Status.Paused && !r.LocalBound && !r.Queued) Option("下载到电脑", () => Download(r));
        if (r.Status != Status.Paused && (!r.LocalBound || r.LocalMissing || r.Status == Status.Error)) Option("绑定已有文件", () => Bind(r));
        if (r.LocalBound) Option("历史备份", () => History(r));
        menu.Items.Add(new Separator());
        Option("解除绑定", () =>
        {
            bool paused = r.Status == Status.Paused;
            string scope = paused ? "本机" : "两端";
            if (Confirm($"将「{item.Name}」移出{scope}同步列表？\n\n原文件保留，移除后无法从该条目查看备份。"))
                _ = Run(() => engine.UnbindAsync(r.Id), paused ? "已从本机列表移除，原文件保留。" : "已移出同步列表，原文件未删除。待手机连接后更新。");
        });
        menu.IsOpen = true;
    }

    static bool CanLocate(Row r) => r.LocalBound && !r.LocalMissing && r.LocalPath.Length > 0;
    static bool CanOpen(Row r) => Path.GetExtension(r.LocalPath).ToLowerInvariant() is
        ".txt" or ".md" or ".pdf" or ".jpg" or ".jpeg" or ".png" or ".bmp" or ".webp" or ".gif";
    void Open(Row r, bool locate)
    {
        try
        {
            if (!File.Exists(r.LocalPath)) { Report("电脑文件不存在，请刷新列表或重新绑定。"); return; }
            if (locate || !CanOpen(r)) Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "/select,\"" + r.LocalPath + "\"");
            else Process.Start(new ProcessStartInfo(r.LocalPath) { UseShellExecute = true, Verb = "open" });
        }
        catch (Exception ex) { Report("无法打开文件：" + ex.Message); }
    }

    void Primary(FileView item)
    {
        var r = item.Row;
        if (!r.Queued && item.Bar != Visibility.Visible && r.LocalBound && r.Status is Status.PcNew or Status.PhoneNew)
            Sync(r, Choice.Sync);
        else Details(item);
    }
    void Sync(Row row, Choice choice)
    {
        if (choice != Choice.Sync && !Confirm(choice switch
        {
            Choice.UsePc => "将用电脑版本覆盖手机文件，覆盖前会备份原文件。继续吗？",
            Choice.UsePhone => "将用手机版本覆盖电脑文件，覆盖前会备份原文件。继续吗？",
            _ => "将在手机上另存手机版本，再将电脑版本同步到手机的原绑定位置。继续吗？"
        })) return;
        _ = Run(() => engine.SyncAsync(row, choice), "已提交请求，手机连接后执行，请查看列表状态。");
    }
    void Details(FileView item)
    {
        var r = item.Row;
        var dialog = new Sheet(this, item.StateText);
        dialog.Note(item.Hint);
        if (r.LastSync.Milliseconds > 0) dialog.Note(r.LastSync.SyncSummary(FileView.Size));
        dialog.Card("电脑", !r.LocalBound ? "尚未绑定" : r.DisplayPath, !r.LocalBound ? "请选择电脑文件" :
            r.LocalMissing ? "原文件不存在" : FileView.Meta(r.PcSize, r.PcTime));
        dialog.Card("手机", !r.RemoteBound ? "尚未绑定" : r.PhoneName, !r.RemoteBound ? "请在手机上下载或绑定已有文件" :
            r.RemoteMissing ? "原文件不存在" : FileView.Meta(r.PhoneSize, r.PhoneTime));
        if (CanCompare(r)) dialog.Command("对比 TXT 内容", () => ShowComparison(dialog, r), stay: true);
        if (r.Status == Status.Paused)
        {
            if (r.LocalBound) dialog.Command("恢复同步…", () => ResumeFiles(r), true);
            if (CanLocate(r)) dialog.Command("打开所在文件夹", () => Open(r,true));
        }
        else if (r.Queued || item.Bar == Visibility.Visible) dialog.Note("请保持两端在同一局域网，打开手机端等待传输。完成后会自动刷新列表。");
        else if (!r.LocalBound)
        {
            if (!r.RemoteMissing) dialog.Command("下载到电脑并绑定", () => Download(r), true);
            dialog.Command("绑定电脑已有文件", () => Bind(r));
        }
        else if (r.Status == Status.Conflict)
        {
            dialog.Note("两端内容不同，请选择要保留的版本。选择保留两份会在手机另存手机版本，再同步电脑版本。");
            dialog.Command("保留电脑版本", () => Sync(r, Choice.UsePc));
            dialog.Command("保留手机版本", () => Sync(r, Choice.UsePhone));
            dialog.Command("保留两个版本", () => Sync(r, Choice.Both), true);
        }
        else if (r.Status == Status.Missing)
        {
            if (r.LocalMissing != r.RemoteMissing && r.RemoteBound) dialog.Command(r.LocalMissing ? "从手机恢复电脑文件" : "从电脑恢复手机文件", () => Sync(r, Choice.Sync), true);
            if (r.LocalMissing) dialog.Command("重新绑定电脑文件", () => Bind(r));
        }
        else if (r.Status == Status.Waiting)
        {
            dialog.Note("在手机同步列表中找到这个项目，点击「下载 / 绑定」。两端的文件名和路径可以不同。");
            if (server.Peer.Length == 0) dialog.Command("连接手机", () => OnDevice(this, new RoutedEventArgs()), true);
        }
        else if (r.Status == Status.Error)
        {
            dialog.Command("重新检查本地文件", () => OnRefresh(this, new RoutedEventArgs()), true);
            dialog.Command("重新绑定电脑文件", () => Bind(r));
        }
        else if (r.Status is Status.PcNew or Status.PhoneNew) dialog.Command(item.Caption, () => Sync(r, Choice.Sync), true);
        else if (CanLocate(r)) dialog.Command(CanOpen(r) ? "打开电脑文件" : "打开所在文件夹", () => Open(r, !CanOpen(r)), true);
        if (r.LocalBound && !r.Queued) dialog.Command("查看电脑历史备份", () => History(r));
        dialog.Command(r.Status == Status.Conflict ? "稍后处理" : "关闭");
        dialog.ShowDialog();
    }
    void Bind(Row r)
    {
        var picker = new OpenFileDialog { Title = "选择要绑定的电脑文件", DereferenceLinks = false };
        if (picker.ShowDialog(this) == true) _ = Run(() => engine.BindAsync(r.Id, picker.FileName), "已绑定，内容不同的文件需要确认保留版本。");
    }
    void Download(Row r)
    {
        using var picker = new Forms.FolderBrowserDialog { Description = "选择电脑上的保存文件夹", ShowNewFolderButton = true };
        if (picker.ShowDialog(new OwnerHandle(this)) != Forms.DialogResult.OK) return;
        string folder = picker.SelectedPath;
        _ = Run(() => engine.DownloadAsync(r.Id, folder), "已选择保存位置，等待手机传输文件。");
    }
    sealed class OwnerHandle(Window window) : Forms.IWin32Window
    {
        public IntPtr Handle { get; } = new System.Windows.Interop.WindowInteropHelper(window).Handle;
    }
    void History(Row r)
    {
        try
        {
            string[] backups = engine.Backups(r.Id);
            var dialog = new Sheet(this, "电脑历史备份");
            dialog.Note(r.DisplayPath);
            dialog.Note(backups.Length == 0 ? "暂无备份。文件被覆盖前会自动创建备份。" : "选择要恢复的版本。恢复会改变当前电脑文件，启用自动同步时也可能更新手机文件。");
            foreach (var backup in backups)
            {
                var file = new FileInfo(backup);
                string label = $"{file.LastWriteTime:yyyy-MM-dd  HH:mm:ss}   ·   {FileView.Size(file.Length)}    恢复";
                dialog.Command(label, () =>
                {
                    if (Confirm("确认恢复该备份到电脑原文件位置？\n\n" + r.DisplayPath))
                        _ = Run(() => engine.RestoreAsync(r.Id, backup), "已恢复电脑备份，请确认同步状态。");
                });
            }
            dialog.Command("关闭");
            dialog.ShowDialog();
        }
        catch (Exception ex) { Report("无法读取历史备份：" + ex.Message); }
    }
}
