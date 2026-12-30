using System.Windows;
using System.Windows.Controls;
using Forms = System.Windows.Forms;

namespace Berry;

public partial class MainWindow
{
    sealed class ReceiveConfig
    {
        internal string Pair = "", Folder = "", LastJob = "";
        internal Guid LastText;
        internal bool Files, Text, Images, Notify = true;
    }

    ReceiveConfig receive = new();
    string receiveFile = "";
    Guid observedText;
    string? observedJob, observedCompletion, failedAutoJob, checkingJob;
    long copyRevision;
    string? manualPriorityJob;

    void ManualCopy()
    {
        ++copyRevision;
        manualPriorityJob = engine.Quick.Incoming?.Id;
        observedText = engine.Clips.LastReceived;
    }

    readonly Dictionary<string,ReceiveConfig> directReceive = new();
    string PairId(string id) => id=="" ? server.PairingId : Devices.Known(id) ? id : "";
    string ConfigPath(string id) => id=="" ? receiveFile : receiveFile+"."+id;

    void LoadReceiveSettings(string folder)
    {
        receiveFile = Path.Combine(folder, "auto-receive.bin");
        receive = ReadReceive("");
    }
    ReceiveConfig ReceiveFor(string id)
    {
        if(id=="") return receive;
        if(!Devices.Known(id)) return new();
        if(!directReceive.TryGetValue(id,out var value)) directReceive[id]=value=ReadReceive(id);
        return value;
    }
    ReceiveConfig ReadReceive(string id)
    {
        var path=ConfigPath(id);
        var pair=PairId(id);
        try
        {
            if (!File.Exists(path) || pair == "") return new();
            using var stream = File.OpenRead(path);
            if (stream.Length > 8192) return new();
            using var r = new BinaryReader(stream);
            if (r.ReadInt32() != 1 || r.ReadString() != pair) return new();
            return new ReceiveConfig { Pair = pair, Folder = r.ReadString(),
                Files = r.ReadBoolean(), Text = r.ReadBoolean(), Images = r.ReadBoolean(), Notify = r.ReadBoolean(),
                LastJob = r.ReadString(), LastText = new Guid(r.ReadBytes(16)) };
        }
        catch (Exception) { return new(); }
    }

    void SaveReceiveSettings(ReceiveConfig value)
    {
        string id=value.Pair==server.PairingId ? "" : value.Pair;
        string receiveFile=ConfigPath(id);
        if (value.Pair == "" || value.Pair != PairId(id)) throw new IOException("配对已变化，请重新设置。");
        string temp = receiveFile + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var w = new BinaryWriter(new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)))
            {
                w.Write(1); w.Write(value.Pair); w.Write(value.Folder);
                w.Write(value.Files); w.Write(value.Text); w.Write(value.Images); w.Write(value.Notify);
                w.Write(value.LastJob); w.Write(value.LastText.ToByteArray());
            }
            if (File.Exists(receiveFile)) File.Replace(temp, receiveFile, null);
            else File.Move(temp, receiveFile);
            if(id=="") receive = value; else directReceive[id]=value;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    void ResetReceiveSettings()
    {
        receive = new();
        ++copyRevision;
        try { File.Delete(receiveFile); } catch (Exception) { /* PairingId also invalidates the file. */ }
    }

    static void CheckAutoFolder(string folder)
    {
        const string error = "请选择本机可写的普通文件夹，不支持网络位置、链接、启动目录或程序目录。";
        if (folder.Length < 4 || folder[1] != ':' || folder[2] != '\\' || folder.IndexOf(':', 2) >= 0 ||
            !string.Equals(Path.GetFullPath(folder), folder, StringComparison.OrdinalIgnoreCase) ||
            new DriveInfo(folder.Substring(0, 3)).DriveType is not (DriveType.Fixed or DriveType.Removable)) throw new IOException(error);
        foreach (var blocked in new[] { Environment.SpecialFolder.Startup, Environment.SpecialFolder.CommonStartup,
            Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            string path = Environment.GetFolderPath(blocked);
            if (path.Length != 0 && (folder + "\\").StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase)) throw new IOException(error);
        }
        string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlueberrySync");
        if ((folder + "\\").StartsWith(data + "\\", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(folder.TrimEnd('\\'), AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) throw new IOException(error);
        for (var dir = new DirectoryInfo(folder); dir != null; dir = dir.Parent)
            if (!dir.Exists || (dir.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException(error);
    }

    static void ProbeAutoFolder(string folder)
    {
        CheckAutoFolder(folder);
        // Verify creation rights without touching any existing file.
        string probe = Path.Combine(folder, ".berry-" + Guid.NewGuid().ToString("N") + ".tmp");
        using var test = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
    }

    void ReceiveSettings() => ReceiveSettingsFor(Devices.Selected);
    void ReceiveSettingsFor(string id)
    {
        var receive=ReceiveFor(id);
        string pair = PairId(id);
        if (pair == "") { OnDevice(this, new RoutedEventArgs()); return; }
        var sheet = new Sheet(this, "自动接收设置");
        sheet.Card("接收来自", PeerName(id), "托盘运行时也生效 · 解除配对后重置");
        CheckBox Toggle(string title, bool enabled) => sheet.Add(new CheckBox { Content = title, IsChecked = enabled,
            FontSize = 15, Margin = new Thickness(0, 12, 0, 6), VerticalContentAlignment = VerticalAlignment.Center });
        string folder = receive.Folder;
        var files = Toggle("自动接收快传", receive.Files);
        var destination = sheet.Note(folder == "" ? "请选择接收目录，建议使用专用文件夹。" : folder);
        void Choose()
        {
            try
            {
                using var picker = new Forms.FolderBrowserDialog { Description = "自动接收此设备的快传到此文件夹", SelectedPath = folder == "" ? LastQuickFolder() : folder };
                if (picker.ShowDialog(new OwnerHandle(sheet)) != Forms.DialogResult.OK) return;
                CheckAutoFolder(picker.SelectedPath);
                destination.Text = folder = picker.SelectedPath;
            }
            catch (Exception ex) { MessageBox.Show(sheet, ex.Message, "无法使用此目录"); }
        }
        files.Checked += (_, _) => { if (folder == "") Choose(); if (folder == "") files.IsChecked = false; };
        sheet.Command("选择接收目录…", Choose, stay: true);
        sheet.Note("图片存入临时缓存，保留 7 天。其他文件保存到所选目录，同名自动重命名。");
        var text = Toggle("自动复制收到的文字", receive.Text);
        var images = Toggle("自动复制收到的图片", receive.Images);
        sheet.Note("自动复制会替换电脑剪贴板，不会读取或回传。图片需先接收快传；多图只复制最后一张支持的图片，同批文字优先。");
        var notify = Toggle("接收完成通知", receive.Notify);
        sheet.Command("保存设置", () =>
        {
            try
            {
                if (files.IsChecked == true) ProbeAutoFolder(folder);
                var value = new ReceiveConfig { Pair = pair, Folder = folder, Files = files.IsChecked == true,
                    Text = text.IsChecked == true, Images = images.IsChecked == true, Notify = notify.IsChecked == true,
                    LastJob = receive.LastJob, LastText = receive.LastText };
                SaveReceiveSettings(value);
                if (engine.Clips.Incoming?.Device==id) observedText = engine.Clips.LastReceived;
                if (engine.Quick.Incoming is { } existing && existing.Device==id)
                {
                    observedJob = existing.Id;
                    if (existing.Finished) observedCompletion = existing.Id;
                }
                sheet.Close();
                Report("已保存自动接收设置，仅对新收到的内容生效。");
            }
            catch (Exception ex) { MessageBox.Show(sheet, ex.Message, "自动接收设置未保存"); }
        }, primary: true, stay: true);
        sheet.Command("取消");
        sheet.ShowDialog();
    }

    void ReceiveStatus(string message, bool error = false, string device = "")
    {
        if(Devices.HasPeers) message = Sender(device)+" · "+message;
        Notice.Text = message;
        if (error)
        {
            if (!IsActive) Attention(message);
        }
        else ShowReceiptTip(message,device);
    }

    // LastReceived is the relay's delivery watermark, not simply the newest
    // visible row. Deleting the top row must never copy an older message.
    bool AutoText(ClipMessage? message)
    {
        if (message == null || message.Id == observedText || message.Id != engine.Clips.LastReceived) return false;
        var receive=ReceiveFor(message.Device);
        observedText = message.Id;
        if (!receive.Text || receive.Pair != PairId(message.Device) || message.Expired || message.Id == copiedClip || message.Id == receive.LastText) return false;
        seenClip = message.Id;
        ++copyRevision;
        try
        {
            receive.LastText = message.Id;
            SaveReceiveSettings(receive);
            Clipboard.SetText(message.Text);
            copiedClip = message.Id;
            clipBadge = false;
            ReceiveStatus("文字已复制",false,message.Device);
        }
        catch (Exception)
        {
            clipBadge = true;
            ReceiveStatus("自动复制失败，请在 5 分钟内点「复制文字」。", true,message.Device);
        }
        return true;
    }

    string? imageReceiptJob;
    bool AutoQuick(QuickJob? job)
    {
        if (job == null) return false;
        var receive=ReceiveFor(job.Device);
        if (job.State == QuickState.Waiting && job.Id != observedJob)
        {
            observedJob = job.Id;
            if (receive.Files && receive.Pair == PairId(job.Device) && receive.LastJob != job.Id && engine.Quick.LimitFor(job.Device) == "")
            {
                checkingJob = job.Id;
                _ = AcceptAutomatically(job, receive);
            }
        }
        if (job.State == QuickState.Completed && job.Id != observedCompletion)
        {
            observedCompletion = job.Id;
            if (receive.Images && receive.Pair == PairId(job.Device) && job.Id != manualPriorityJob && !(receive.Text && job.AccompanyingText != Guid.Empty) &&
                job.Files.LastOrDefault(f => f.Delivered && PicturePath(f.LocalPath)) is { } picture)
            {
                imageReceiptJob = job.Id;
                _ = CopyAutomatically(job, picture, receive, ++copyRevision);
            }
        }
        return job.State == QuickState.Waiting && checkingJob == job.Id;
    }

    async Task AcceptAutomatically(QuickJob job, ReceiveConfig settings)
    {
        string folder = settings.Folder;
        bool Current() => !closing && ReceiveFor(job.Device) == settings && settings.Pair == PairId(job.Device) &&
            engine.Quick.Incoming is { State: QuickState.Waiting } current && current.Id == job.Id && current.Files == job.Files;
        try
        {
            if(!job.CacheOnly) await Task.Run(() => ProbeAutoFolder(folder));
            if (!Current()) return;
            settings.LastJob = job.Id;
            SaveReceiveSettings(settings);
            engine.Quick.Accept(job.Id, folder, job.Files, () => CheckAutoFolder(folder));
        }
        catch (Exception)
        {
            if (!Current()) return;
            failedAutoJob = job.Id;
            settings.Files = false;
            try { SaveReceiveSettings(settings); } catch (Exception) { }
            requestedQuick = job.Id;
            ReceiveStatus("无法自动接收，请手动选择保存目录并检查自动接收设置。", true,job.Device);
        }
        finally { if (checkingJob == job.Id) checkingJob = null; }
    }

    async Task CopyAutomatically(QuickJob job, QuickFile picture, ReceiveConfig settings, long revision)
    {
        bool Current() => !closing && ReceiveFor(job.Device) == settings && settings.Pair == PairId(job.Device) && revision == copyRevision;
        try
        {
            var image = await Task.Run(() =>
            {
                ShellMenu.CheckLocal(picture.LocalPath,engine.Quick.History);
                return ReadPicture(picture.LocalPath, picture.Hash);
            });
            if (!Current()) return;
            Clipboard.SetImage(image);
            copiedClip = null;
            Notice.Text="图片已复制";
            if(job.Files.Count(f=>PicturePath(f.LocalPath))<=1) ShowReceiptTip("图片已复制",job.Device,picture.LocalPath);
        }
        catch (Exception) { if (Current()) ReceiveStatus("图片已接收，自动复制失败。请从「快传历史」查看。", true,job.Device); }
    }
}
