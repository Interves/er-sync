using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Berry;

internal static class ShellMenu
{
    internal const string Switch = "--shell-send";
    const string Key = @"Software\Classes\*\shell\ErSync.QuickSend";
    const string Owner = "ErSync.QuickSend.1";
    internal const string Label = "通过" + App.DisplayName + "快传";
    internal static string Exe => System.Windows.Forms.Application.ExecutablePath;
    static string Command => $"\"{Exe}\" {Switch} \"%1\"";

    [DllImport("shell32.dll")]
    static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    internal static bool Enabled
    {
        get
        {
            using var verb = Registry.CurrentUser.OpenSubKey(Key);
            return verb?.GetValue("Owner") as string == Owner;
        }
    }

    internal static void Install(bool enable)
    {
        using (var existing = Registry.CurrentUser.OpenSubKey(Key))
        {
            if (existing != null && existing.GetValue("Owner") as string != Owner)
                throw new IOException("右键菜单名称已被其他程序占用，未做更改。");
            if (enable && existing != null)
            {
                using var command = existing.OpenSubKey("command");
                if (command?.GetValue("") as string == Command && existing.GetValue("") as string == Label) return;
            }
        }
        if (!enable) Registry.CurrentUser.DeleteSubKeyTree(Key, false);
        else
        {
            using var verb = Registry.CurrentUser.CreateSubKey(Key);
            verb.SetValue("Owner", Owner);
            verb.SetValue("", Label);
            verb.SetValue("Icon", $"\"{Exe}\",0");
            // Explorer can dispatch one launch per selected document.
            verb.SetValue("MultiSelectModel", "Document");
            using var command = verb.CreateSubKey("command");
            command.SetValue("", Command, RegistryValueKind.String);
        }
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); // SHCNE_ASSOCCHANGED
    }

    // Syntax only: never probe the filesystem on behalf of an IPC sender before confirmation.
    internal static bool Valid(string[] paths)
    {
        if (paths.Length is < 1 or > 256) return false;
        foreach (string path in paths)
        {
            if (path.Length is < 4 or >= 260 || path[0] is not (>= 'A' and <= 'Z' or >= 'a' and <= 'z') ||
                path[1] != ':' || path[2] != '\\' || path.Any(c => char.IsControl(c) ||
                c is '\u2028' or '\u2029' || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)) return false;
            try { foreach (var part in path.Substring(3).Split('\\')) Storage.Leaf(part); }
            catch (IOException) { return false; }
        }
        return true;
    }

    internal static bool IsReceivedImage(string data,string path,QuickHistory? history)
    {
        if(history==null || !ImageCache.Image(path)) return false;
        string? batch=Path.GetDirectoryName(path);
        return batch!=null && Guid.TryParseExact(Path.GetFileName(batch),"N",out _) &&
            string.Equals(Path.GetDirectoryName(batch),Path.Combine(data,"ImageCache"),StringComparison.OrdinalIgnoreCase) &&
            history.Items.Any(r=>r.Incoming && r.State==QuickState.Completed &&
                string.Equals(r.LocalPath,path,StringComparison.OrdinalIgnoreCase));
    }

    internal static void CheckLocal(string path,QuickHistory? history=null,bool folder=false)
    {
        const string error = "仅支持普通本地文件，不支持网络位置、链接、应用私有数据或文件夹。";
        if (new DriveInfo(path.Substring(0, 3)).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException(error);
        string full = Path.GetFullPath(path);
        string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlueberrySync");
        if (!string.Equals(full, path, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(full, data, StringComparison.OrdinalIgnoreCase) ||
            full.StartsWith(data + "\\", StringComparison.OrdinalIgnoreCase) && !IsReceivedImage(data,full,history))
            throw new IOException(error);
        for (int i = full.IndexOf('\\', 3); i >= 0; i = full.IndexOf('\\', i + 1))
            if ((File.GetAttributes(full.Substring(0, i)) & FileAttributes.ReparsePoint) != 0) throw new IOException(error);
        var flags=File.GetAttributes(full);
        if ((flags & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 || flags.HasFlag(FileAttributes.Directory)!=folder)
            throw new IOException(error);
    }
}

public partial class MainWindow
{
    readonly HashSet<string> shellSelection = new(StringComparer.OrdinalIgnoreCase);
    DispatcherTimer? shellTimer;
    bool shellBusy, shellOverflow;

    internal void StartShell(string[] paths)
    {
        try
        {
            if (!ShellMenu.Enabled) return;
            ShellMenu.Install(true); // Refresh an opted-in menu if the EXE moved.
            ((App)Application.Current).ListenForFiles(this, true);
            if (paths.Length > 0) QueueShell(paths);
        }
        catch (Exception ex) { Report("无法启用右键快传：" + ex.Message); }
    }

    void ShellSettings()
    {
        try
        {
            bool enabled = ShellMenu.Enabled;
            var sheet = new Sheet(this, "资源管理器右键快传");
            sheet.Card("当前用户", enabled ? "已开启" : "未开启", ShellMenu.Label);
            sheet.Note("在资源管理器中选中文件后右键，Windows 11 请查看「显示更多选项」。可多选普通本地文件，确认预览后才会发送，不建立同步绑定。");
            sheet.Note("仅修改当前用户的文件右键菜单。移动程序后，启动新位置的程序即可更新菜单路径。");
            sheet.Command(enabled ? "关闭右键快传" : "开启右键快传", () =>
            {
                try
                {
                    ShellMenu.Install(!enabled);
                    ((App)Application.Current).ListenForFiles(this, !enabled);
                    if (enabled) { shellTimer?.Stop(); shellSelection.Clear(); shellOverflow = false; }
                    Report(enabled ? "已关闭右键快传。" : "已开启右键快传，请在资源管理器中右键选择文件。");
                }
                catch (Exception ex) { Report("右键菜单设置失败：" + ex.Message); }
            }, primary: !enabled);
            sheet.Command("取消");
            sheet.ShowDialog();
        }
        catch (Exception ex) { Report("无法访问右键菜单设置：" + ex.Message); }
    }

    internal void QueueShell(string[] paths)
    {
        if (closing) return;
        if (shellTimer == null)
        {
            shellTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
            shellTimer.Tick += PreviewShell;
        }
        shellTimer.Stop();
        foreach (var path in paths)
        {
            if (shellSelection.Count == 256 && !shellSelection.Contains(path)) { shellOverflow = true; break; }
            shellSelection.Add(path);
        }
        shellTimer.Start();
    }

    async void PreviewShell(object? sender, EventArgs e)
    {
        if (closing || shellBusy || busy || OwnedWindows.Count > 0) return;
        shellTimer!.Stop();
        string[] paths = shellSelection.ToArray();
        bool tooMany = shellOverflow;
        shellSelection.Clear();
        shellOverflow = false;
        shellBusy = true;
        try
        {
            if (!ShellMenu.Enabled || paths.Length == 0) return;
            RestoreWindow();
            if (tooMany) { Report("一次最多快传 256 个文件，请分批选择。"); return; }
            if (!ReadyToSend()) return;
            string peer = Destination;
            var sheet = new Sheet(this, "确认快传到设备") { Width = 540 };
            sheet.Note($"发送至「{peer}」 · 共 {paths.Length} 个文件。仅发送一次，不建立绑定。");
            var list = new StackPanel();
            foreach (var path in paths)
                list.Children.Add(new TextBlock { Text = path, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 6, 8, 6) });
            sheet.Add(new ScrollViewer { Content = list, MaxHeight = 280, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            sheet.Note("请核对完整路径。如果不是你发起的快传，请取消。");
            bool approved = false;
            sheet.Command("确认发送", () => approved = true, primary: true);
            sheet.Command("取消");
            sheet.ShowDialog();
            if (!approved || closing) return;
            await Task.Run(() => { foreach (var path in paths) ShellMenu.CheckLocal(path); });
            if (closing || !ShellMenu.Enabled) return;
            if (Destination != peer) { Report("配对已变化，请重新选择文件。"); return; }
            await SendQuick(paths);
        }
        catch (Exception ex) { if (!closing) Report("右键快传未完成：" + ex.Message); }
        finally { shellBusy = false; }
    }
}
