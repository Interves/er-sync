using Android.Content;
using Android.Provider;
using Android.Widget;
using Uri = Android.Net.Uri;

namespace Berry;

public sealed partial class MainActivity
{
    // Only an explicit install tap may set this. Never resume from a receipt or a saved preference.
    string? pendingApk;

    internal static bool IsApk(string path) => path.EndsWith(".apk", StringComparison.OrdinalIgnoreCase);

    void InstallButton(LinearLayout panel, string[] saved)
    {
        var apks = saved.Where(IsApk).ToArray();
        if (apks.Length == 0) return;
        string title = saved.Length == 1 ? "安装应用" : "选择安装包";
        Put(panel, ButtonText(title, () =>
        {
            if (saved.Length == 1) { OpenApk(apks[0]); return; }
            var list = Box();
            var dialog = Sheet("选择要安装的应用", list);
            foreach (var path in apks)
                Option(list, dialog, Path.GetFileName(Location(path)), () => OpenApk(path));
        }), Fill, 46, top: 10);
    }

    void OpenApk(string path, bool afterSettings = false)
    {
        if (stopped || !quickResumed || IsFinishing || !QuickNotifications.Unlocked(this)) return;
        try
        {
            using var document = SafStore.Parse(path);
            if (!IsApk(path) || !HasFolderGrant(path) || ContentResolver!.GetType(document) == null)
            {
                Problem("安装包不可用", "请确认文件仍在接收目录中，并检查文件夹授权。");
                return;
            }
            if (!PackageManager!.CanRequestPackageInstalls())
            {
                if (afterSettings)
                {
                    Notice("未允许安装，安装包已保留。");
                    return;
                }
                Confirm("允许安装应用？",
                    $"安装「{Path.GetFileName(Location(path))}」需要在系统设置中允许来自蓝莓同步的应用。\n\n只安装你信任的文件。返回后由系统提示你确认安装。",
                    "去授权", () => RequestInstallAccess(path));
                return;
            }
            using var install = new Intent(Intent.ActionView);
            install.SetDataAndType(document, "application/vnd.android.package-archive");
            install.AddFlags(ActivityFlags.GrantReadUriPermission);
            StartActivity(install);
        }
        catch (ActivityNotFoundException) { Problem("无法启动安装程序", "请在文件管理器中打开安装包。"); }
        catch (Exception) { Problem("无法打开安装包", "请检查接收目录授权和系统安装限制，或用文件管理器打开。"); }
    }

    void RequestInstallAccess(string path)
    {
        if (stopped || !quickResumed || IsFinishing) return;
        try
        {
            using var settings = new Intent(Settings.ActionManageUnknownAppSources, Uri.Parse("package:" + PackageName));
            pendingApk = path;
            StartActivity(settings);
        }
        catch (Exception)
        {
            pendingApk = null;
            Problem("无法打开授权页", "请在系统设置中搜索「安装未知应用」，选择蓝莓同步并允许，再重新点「安装应用」。");
        }
    }
}
