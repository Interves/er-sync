using System.Threading;
using System.Windows;

namespace Berry;

public partial class App : Application
{
    public const string DisplayName = "蓝莓同步";
    EventWaitHandle? show;
    RegisteredWaitHandle? listener;
    internal const string Instance = @"Local\BlueberrySync.Show.1";
    ShellBridge? shell, commands;

    internal void ListenForFiles(MainWindow window, bool enabled)
    {
        if (enabled) shell ??= new ShellBridge(window);
        else { shell?.Dispose(); shell = null; }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool host = e.Args.FirstOrDefault() == "--command-host";
        if (e.Args.Length > 0 && e.Args[0] is not (ShellMenu.Switch or "--tray" or "--command-host"))
        {
            Shutdown(QuickCommand.Run(e.Args));
            return;
        }
        try
        {
            bool send = e.Args.FirstOrDefault() == ShellMenu.Switch;
            string[] files = send ? e.Args.Skip(1).ToArray() : Array.Empty<string>();
            if (send && (!ShellMenu.Enabled || !ShellMenu.Valid(files)))
            {
                MessageBox.Show($"请先在{DisplayName}的「更多」中开启右键快传，再选择普通本地文件。", DisplayName);
                Shutdown();
                return;
            }
            show = new EventWaitHandle(false, EventResetMode.AutoReset, Instance, out bool first);
            bool silent = host || !send && e.Args.Contains("--tray");
            if (!first)
            {
                if (send)
                {
                    if (!ShellBridge.Forward(files))
                        MessageBox.Show($"未能交给正在运行的{DisplayName}。请从托盘退出旧版，再启动当前版本重试。", DisplayName + " · 右键快传");
                }
                else if (!silent) show.Set();
                Shutdown();
                return;
            }
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlueberrySync");
            Directory.CreateDirectory(folder);
            var window = new MainWindow(folder);
            MainWindow = window;
            listener = ThreadPool.RegisterWaitForSingleObject(show, (_, _) =>
                Dispatcher.BeginInvoke(new Action(window.RestoreWindow)), null, Timeout.Infinite, false);
            if (!silent) window.Show();
            window.StartShell(files);
            try { commands = new ShellBridge(window, commands: true); }
            catch (IOException) { window.Notice.Text = "命令行快传不可用，请检查是否有其他版本在运行。"; }
        }
        catch (Exception ex)
        {
            if (!host) MessageBox.Show("启动失败，请确认数据目录可写，且局域网端口 38769 未被占用。\n\n" + ex.Message,
                DisplayName, MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        commands?.Dispose();
        shell?.Dispose();
        listener?.Unregister(null);
        show?.Dispose();
        base.OnExit(e);
    }
}
