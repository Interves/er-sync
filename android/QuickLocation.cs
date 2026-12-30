using Android.Content;
using Android.Widget;
using Docs = Android.Provider.DocumentsContract;

namespace Berry;

public sealed partial class MainActivity
{
    void LocateButtons(LinearLayout panel, string[] saved)
    {
        saved=saved.Where(p=>!CachedImages.Is(p)).ToArray();
        if (saved.Length == 0) return;
        Put(panel, Text("定位文件", 13, Sub, true), top: 12);
        var row = Box(true);
        Put(panel, row, top: 6);
        Put(row, ButtonText("默认管理器", () => Choose(false)), 0, 46, 1);
        Put(row, ButtonText("MT 管理器", () => Choose(true)), 0, 46, 1, left: 8);

        void Choose(bool mt)
        {
            if (saved.Length == 1) { LocateFile(saved[0], mt); return; }
            var list = Box();
            var select = Sheet("选择要定位的文件", list);
            foreach (var path in saved)
            {
                var name = Path.GetFileName(Location(path));
                var file = ButtonText(name, () => { select.Dismiss(); LocateFile(path, mt); });
                file.SetSingleLine(true);
                file.Ellipsize = Android.Text.TextUtils.TruncateAt.Middle;
                Put(list, file, Fill, 48, top: 8);
            }
        }
    }

    async void LocateFile(string path, bool mt)
    {
        try
        {
            using var file = SafStore.Parse(path);
            if (!HasFolderGrant(path)) { Problem("目录授权已失效", "请在文件选择器中重新授权接收目录。\n\n" + Location(path)); return; }
            string id = Docs.GetDocumentId(file)!;
            int start = Math.Max(id.LastIndexOf('/'), id.IndexOf(':')) + 1;
            string name = id[start..];
            if (name.Length == 0 || id == Docs.GetTreeDocumentId(file)) throw new IOException();
            var resolver = ContentResolver!;
            bool exists = await Task.Run(() =>
            {
                using var cursor = resolver.Query(file, ["mime_type"], null, null, null);
                return cursor?.MoveToFirst() == true && cursor.GetString(0) != "vnd.android.document/directory";
            });
            if (stopped || IsFinishing || IsDestroyed) return;
            if (!exists) throw new FileNotFoundException();
            if (mt)
            {
                // MT's main window highlights the file; OpenFileActivity would open its contents instead.
                using var locate = new Intent(Intent.ActionView);
                locate.SetClassName("bin.mt.plus", "bin.mt.plus.Main");
                locate.SetDataAndType(file, "application/octet-stream");
                locate.AddFlags(ActivityFlags.GrantReadUriPermission);
                try { StartActivity(locate); return; }
                catch (ActivityNotFoundException)
                {
                    var panel = Description("未找到可用的 MT 管理器。\n\n" + Location(path));
                    var dialog = Sheet("无法启动 MT 管理器", panel);
                    Option(panel, dialog, "改用默认管理器", () => LocateFile(path, false), true);
                    return;
                }
            }

            // All received files in a batch share one directory. Android has no portable file highlight action.
            string parent = id[..start].TrimEnd('/');
            using var folder = Docs.BuildDocumentUriUsingTree(file, parent)!;
            using var view = new Intent(Intent.ActionView);
            view.SetDataAndType(folder, "vnd.android.document/directory");
            view.AddFlags(ActivityFlags.GrantReadUriPermission);
            try { StartActivity(view); }
            catch (ActivityNotFoundException)
            {
                using var browse = new Intent(Intent.ActionOpenDocument);
                browse.AddCategory(Intent.CategoryOpenable);
                browse.SetType("*/*");
                browse.PutExtra("android.provider.extra.INITIAL_URI", folder);
                StartActivity(browse);
            }
            Notice("文件名：" + name);
        }
        catch (Exception)
        {
            if (!stopped && !IsFinishing && !IsDestroyed)
                Problem("无法定位文件", "文件可能已被移动或删除，请确认原目录仍可访问。");
        }
    }
}
