using Android.Content;
using Android.Widget;
using LL = Android.Widget.LinearLayout;

namespace Berry;

public sealed partial class MainActivity
{
    void Current(string id, Action<Row> execute)
    {
        if (engine.Rows.FirstOrDefault(r => r.Id == id) is { } row) execute(row);
        else Notice("该文件已解除绑定");
    }

    void AddFiles() => browser.Pick("添加同步文件", false, true, paths =>
    {
        tab = 0;
        query = "";
        groupFilter = null;
        ClearPicked();
        _ = Run("正在添加文件…", () => engine.AddAsync(paths));
    });

    void Bind(Row row) => browser.Pick("绑定已有文件", false, false, paths =>
    {
        _ = Run("正在比较文件…", () => engine.BindAsync(row.Id, paths.Single()));
    });

    void Download(Row row) => browser.Pick("选择保存目录", true, false, paths =>
    {
        _ = Run("准备接收文件…", () => engine.DownloadAsync(row.Id, paths.Single()));
    });

    void SyncAll()
    {
        if (peer == null) { Devices(); return; }
        var rows = engine.Rows;
        int count = rows.Count(r => r.Status is Status.PcNew or Status.PhoneNew);
        if (count == 0)
        {
            Notice("正在检查更新，冲突和缺失文件需要单独处理");
            _ = Run("正在检查文件…", engine.RefreshAsync);
            return;
        }
        Confirm("同步全部更新？", $"将同步 {count} 个单端更新的文件，跳过冲突、缺失和未绑定的项目。覆盖前会自动备份。",
            "全部同步", () => _ = Run("正在安排同步…", engine.SyncAllAsync));
    }

    void Sync(Row item, Choice choice = Choice.Sync) => Current(item.Id, latest =>
    {
        if (latest.Status != item.Status || latest.LocalPath != item.LocalPath || latest.PcName != item.PcName ||
            latest.PhoneTime != item.PhoneTime || latest.PcTime != item.PcTime || latest.PhoneSize != item.PhoneSize ||
            latest.PcSize != item.PcSize || item.LocalMissing != latest.LocalMissing || item.RemoteMissing != latest.RemoteMissing)
        {
            Notice("文件状态已变化，请重新确认");
            Details(latest);
            return;
        }
        _ = Run("正在安排同步…", () => engine.SyncAsync(item, choice));
    });

    void Primary(Row row)
    {
        if (row.Status == Status.Paused) { if (row.LocalBound) ResumeFiles(row); else Details(row); return; }
        if (row.Queued) { Details(row); return; }
        switch (row.Status)
        {
            case Status.PcNew:
            case Status.PhoneNew: Sync(row); break;
            case Status.Conflict: Conflict(row); break;
            case Status.Waiting when !row.LocalBound:
                var panel = Description("电脑文件  ·  " + Metadata(row.PcSize, row.PcTime) +
                    "\n\n可以下载新文件，也可以选择手机上的已有文件。文件名可以不同，内容不一致时由你选择保留的版本。");
                var dialog = Sheet(row.Name, panel);
                if (!row.RemoteMissing) Option(panel, dialog, "下载并建立绑定", () => Download(row), true);
                Option(panel, dialog, "绑定手机已有文件", () => Bind(row));
                break;
            case Status.Waiting when peer == null: Devices(); break;
            case Status.Waiting:
                Problem("在电脑上完成绑定", "保持手机端打开，在电脑同步列表中找到「" + row.Name + "」，选择下载或绑定已有文件。");
                break;
            case Status.Offline: Devices(); break;
            case Status.Missing when row.LocalMissing && row.RemoteMissing: Bind(row); break;
            case Status.Missing:
                string target = row.LocalMissing ? "手机" : "电脑";
                Confirm("恢复到" + target + "？", $"将使用另一端的版本重新创建{target}上缺失的「{row.Name}」。", "恢复文件", () => Sync(row));
                break;
            default: Details(row); break;
        }
    }

    LL Versions(Row row)
    {
        var panel = Box();
        void Version(string label, string name, long size, long time, bool missing, bool bound)
        {
            var section = Box();
            section.Background = Round(Paper, 12);
            section.SetPadding(D(12), D(10), D(12), D(10));
            Put(section, Text(label, 12, Blue, true));
            Put(section, Text(bound ? name : "未绑定", 15, Ink, true), top: 4);
            if (bound) Put(section, Text(missing ? "文件缺失" : Metadata(size, time), 13, missing ? Red : Sub), top: 4);
            Put(panel, section, top: 6);
        }
        Version("电脑", row.PcName, row.PcSize, row.PcTime, row.RemoteMissing, row.RemoteBound);
        Version("手机", row.PhoneName, row.PhoneSize, row.PhoneTime, row.LocalMissing, row.LocalBound);
        return panel;
    }

    void Conflict(Row row)
    {
        var panel = Versions(row);
        Put(panel, Text("两端内容不同，已暂停自动同步。若保留两个版本，手机原文件将另存为同目录副本，绑定文件更新为电脑版本。", 14, Sub), top: 12);
        var dialog = Sheet("解决冲突", panel);
        AddComparison(panel, row);
        Option(panel, dialog, "保留两个版本", () => Sync(row, Choice.Both), true);
        void Choose(string source, string destination, Choice choice) => Confirm($"保留{source}版本？",
            $"{destination}上的原文件会先备份，再由{source}版本覆盖。", "确认覆盖", () => Sync(row, choice), true);
        Option(panel, dialog, "保留电脑版本", () => Choose("电脑", "手机", Choice.UsePc));
        Option(panel, dialog, "保留手机版本", () => Choose("手机", "电脑", Choice.UsePhone));
        Option(panel, dialog, "稍后处理", () => { });
    }

    void Details(Row row)
    {
        var panel = Versions(row);
        if (row.DisplayPath != "")
        {
            var path = Text(row.DisplayPath, 13, Sub);
            path.SetTextIsSelectable(true);
            Put(panel, path, top: 10);
        }
        if (row.Message.Length > 0) Put(panel, Text(row.Message, 14, Red), top: 10);
        if (row.LastSync.Milliseconds > 0) Put(panel, Text(row.LastSync.SyncSummary(Size), 13, Blue), top: 10);
        if (row.Queued) Put(panel, Text("已排队，待连接并核对版本后执行。", 14, Blue), top: 10);
        var dialog = Sheet(Presentation(row).Title, panel);
        AddComparison(panel, row);
        if (row.Status == Status.Paused && !row.LocalBound)
            Put(panel, Text("等待原电脑恢复该文件。", 14, Sub), top:10);
        else if (!row.Queued && row.Status is not (Status.Synced or Status.Error))
            Option(panel, dialog, Presentation(row).Action, () => Current(row.Id, Primary), true);
        var pinned = engine.Organization.Pinned(row.Id);
        Option(panel, dialog, pinned ? "取消置顶" : "置顶", () => PinRows([row], !pinned));
        Option(panel, dialog, "移到分组", () => GroupRows([row]));
        if (row.LocalBound)
        {
            if (!row.LocalMissing) Option(panel, dialog, IsApk(row.LocalPath) ? "安装应用" : "打开手机文件", () => OpenFile(row));
            Option(panel, dialog, "手机备份与恢复", () => Backups(row));
            if ((row.LocalMissing || row.Status == Status.Error) && !(row.LocalMissing && row.RemoteMissing))
                Option(panel, dialog, "重新绑定手机文件", () => Bind(row));
        }
        Option(panel, dialog, "重新检查", () => _ = Run("正在检查文件…", engine.RefreshAsync));
        string scope = row.Status == Status.Paused ? "本机" : "两端";
        Option(panel, dialog, "解除绑定", () => Confirm("解除绑定？", $"将从{scope}同步列表移除「{row.Name}」。原文件保留，移除后无法从该条目查看备份。",
            "解除绑定", () => _ = Run("正在解除绑定…", () => engine.UnbindAsync(row.Id)), true), danger: true);
    }

    void OpenFile(Row row)
    {
        if (IsApk(row.LocalPath)) { OpenApk(row.LocalPath); return; }
        try
        {
            using var document = Android.Net.Uri.Parse(row.LocalPath)!;
            using var open = new Intent(Intent.ActionView);
            open.SetDataAndType(document, ContentResolver!.GetType(document) ?? "*/*");
            open.AddFlags(ActivityFlags.GrantReadUriPermission);
            StartActivity(open);
        }
        catch (ActivityNotFoundException) { Notice("没有可打开此文件的应用"); }
        catch (Exception ex) { Problem("无法打开文件", ex.Message); }
    }

    void Backups(Row row)
    {
        try
        {
            var list = engine.Backups(row.Id).Select(path => new FileInfo(path)).Where(f => f.Exists).ToArray();
            var panel = Description(list.Length == 0 ? "暂无手机备份。覆盖手机文件前，蓝莓同步会先保存原版本。" :
                "选择要恢复的手机版本。恢复后若开启自动同步，文件可能更新到电脑。每份文件最多保留 3 个版本。");
            var dialog = Sheet("手机备份与恢复", panel);
            foreach (var backup in list)
            {
                string label = $"{backup.LastWriteTime:yyyy/MM/dd HH:mm:ss}  ·  {Size(backup.Length)}";
                Option(panel, dialog, label, () => Confirm("恢复此版本？", row.Name + "\n" + label +
                    "\n\n恢复会替换当前手机文件，覆盖前会先备份。", "恢复", () =>
                    _ = Run("正在恢复备份…", () => engine.RestoreAsync(row.Id, backup.FullName))));
            }
        }
        catch (Exception ex) { Problem("读取备份失败", ex.Message); }
    }
}
