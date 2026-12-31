using Android.Content;
using Android.Widget;

namespace Berry;

// One owner for both UI and foreground service. Only a new item observed across
// a poll can trigger an action. Removing a message never promotes an older one.
internal sealed partial class MobileSession
{
    readonly Context application;
    CancellationTokenSource? processing;
    QuickFile[]? checkedOffer;
    string? textPriorityJob;
    bool exportingImage;
    long copyRevision;
    internal Guid? CopiedClip { get; private set; }
    internal Guid? AutoText { get; private set; }
    internal Guid? FailedText { get; private set; }
    internal string? FailedOffer { get; private set; }
    internal string? ImageIssue { get; private set; }
    internal string? ImageJob { get; private set; }
    const string AutoJobKey = "last-auto-job";

    internal bool CheckingOffer(QuickJob job) => job.Device=="" ? Options.Files && Check != null && job.Files != checkedOffer :
        For(job.Device).Files && (Processing(job.Device) || !seenJob.TryGetValue(job.Device,out var seen) || seen?.Files!=job.Files);
    internal void CancelAutomatic() => processing?.Cancel();
    void ResetAutomatic()
    {
        CancelAutomatic();
        checkedOffer = null;
        textPriorityJob = null;
        CopiedClip = AutoText = FailedText = null;
        FailedOffer = ImageIssue = ImageJob = null;
    }

    ClipboardManager Clipboard => (ClipboardManager)application.GetSystemService(Context.ClipboardService)!;
    internal void ManualCopy()
    {
        copyRevision++;
        CopiedClip = null;
        if (Engine.Quick.Incoming is { Finished: false } pending) textPriorityJob = pending.Id;
    }
    internal void CopyText(ClipMessage msg)
    {
        Clipboard.PrimaryClip = ClipData.NewPlainText("蓝莓同步", msg.Text);
        ManualCopy();
        CopiedClip = msg.Id;
        FailedText = null;
    }

    void Feedback(string message, bool error = false,string id="")
    {
        if (Visible && (error || For(id).Notify)) Toast.MakeText(application, message, ToastLength.Short)?.Show();
    }

    void PriorityUpdate(string id,Guid received)
    {
        var revision=Interlocked.Read(ref copyRevision);
        main.Post(()=>{
            if(current!=this || timer==null || Pairing || Link(id)==null) return;
            if(received!=Guid.Empty && Engine.Clips.Incoming is { } latest && latest.Id==received &&
               latest.Device==id && For(id).Text) ApplyText(latest,id,revision);
            Updated?.Invoke();
        });
    }

    void ApplyText(ClipMessage latest,string id,long revision)
    {
        if (!latest.Expired && revision == copyRevision &&
            SettingsFor(id).GetString("last-auto-text", "") != latest.Id.ToString("N"))
        {
            SettingsFor(id).Edit()!.PutString("last-auto-text", latest.Id.ToString("N"))!.Apply();
            try
            {
                CopyText(latest);
                AutoText = latest.Id;
                if (!OperatingSystem.IsAndroidVersionAtLeast(33)) Feedback(DeviceLabel(id)+" · 文字已复制",false,id);
            }
            catch (Exception)
            {
                FailedText = latest.Id;
                Feedback("自动复制失败，文字仍在收件箱", true);
            }
        }

    }

    async Task HandleIncoming(object target, ReceiveOptions initial, QuickJob? before, Guid previousText, long revision, CancellationToken cancel,string id="")
    {
        if (cancel.IsCancellationRequested || Link(id) != target || Pairing || (!Background && !Visible)) return;
        var latest = Engine.Clips.Incoming;
        if(latest?.Device!=id) latest=null;
        bool preferText = initial.Text && For(id).Text && latest != null && latest.Id != previousText && latest.Id == Engine.Clips.ReceivedFrom(id);
        if(preferText && latest!=null) ApplyText(latest,id,revision);
        var job = Engine.Quick.Incoming;
        if (job == null || job.Device!=id) return;
        if ((preferText || revision != copyRevision) && !job.Finished) textPriorityJob = job.Id;
        if (job.State == QuickState.Waiting && before?.Files != job.Files && initial.Files && For(id).Files &&
            initial.Folder == For(id).Folder && Engine.Quick.LimitFor(id) == "" &&
            SettingsFor(id).GetString(AutoJobKey, "") != job.Id)
        {
            string folder = initial.Folder;
            bool valid = job.CacheOnly || await CanReceive(folder);
            if (revision != copyRevision) textPriorityJob = job.Id;
            if (cancel.IsCancellationRequested || Link(id) != target || !For(id).Files || folder != For(id).Folder ||
                Engine.Quick.Incoming is not { State: QuickState.Waiting } current || current.Id != job.Id || current.Files != job.Files) return;
            if (!valid)
            {
                FailedOffer = job.Id;
                Configure(For(id) with { Files = false },id);
                Feedback("自动接收目录不可用，已改为手动接收，请重新选择目录", true);
                return;
            }
            Engine.Quick.Accept(job.Id, folder);
            SettingsFor(id).Edit()!.PutString(AutoJobKey, job.Id)!.Apply();
            return;
        }
        if (job.State != QuickState.Completed || before?.State == QuickState.Completed && before.Files == job.Files) return;
        // Tie completion to this exchange, not a later redraw of Quick.Incoming.
        // Ordinary files and pictures with no automatic processing still notify.
        try { await HandlePictures(job,initial,preferText,revision,cancel,id,target); }
        finally
        {
            if (current == this && Link(id) == target)
                Receipts.Show(job,ImageJob == job.Id ? ImageIssue : null);
        }
    }

    async Task HandlePictures(QuickJob job, ReceiveOptions initial, bool preferText, long revision,
        CancellationToken cancel, string id, object target)
    {
        bool copy = !preferText && job.Id != textPriorityJob && initial.Images && For(id).Images && revision == copyRevision;
        bool album = initial.Album && For(id).Album;
        if (!copy && !album) return;
        var images = job.Files.Where(f => f.Delivered && f.LocalPath != "" && MainActivity.IsImageName(f.Name)).ToArray();
        if (images.Length == 0) return;
        ImageJob = job.Id;
        ImageIssue = null;
        // Process the last picture first, and never replace a subsequent manual copy.
        foreach (var item in images.Reverse())
        {
            bool write = copy && item == images[^1] && For(id).Images && revision == copyRevision;
            bool save = album && For(id).Album;
            if (!write && !save) break;
            cancel.ThrowIfCancellationRequested();
            try
            {
                exportingImage = save;
                bool ok = await Task.Run(() =>
                {
                    using var grant = store.Authorized(item.LocalPath, false);
                    return MainActivity.CheckReceivedImage(application, item, save, cancel);
                }, cancel);
                cancel.ThrowIfCancellationRequested();
                if (Link(id) != target) return;
                if (!ok) ImageIssue = "部分图片未能另存到相册，原文件已接收";
                if (write && revision == copyRevision && For(id).Images)
                {
                    try
                    {
                        using var uri = store.Authorized(item.LocalPath, false);
                        Clipboard.PrimaryClip = ClipData.NewUri(application.ContentResolver!, "蓝莓同步", uri);
                        ManualCopy();
                        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) Feedback(DeviceLabel(id)+" · 图片已复制",false,id);
                    }
                    catch(Exception)
                    {
                        ImageIssue=ok ? "图片已接收，自动复制失败。可在「剪贴板 → 收到」手动复制。" :
                            "图片已接收，未能自动复制或保存到相册。";
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (InvalidDataException ex) { ImageIssue = "原图已接收。"+ex.Message; }
            catch (UnauthorizedAccessException) { ImageIssue = "原图已接收，请检查图片读取权限。"; }
            catch (Exception) { ImageIssue = "原图已接收，无法读取或校验。请在「剪贴板 → 收到」查看。"; }
            finally { exportingImage = false; }
        }
        if (ImageIssue != null) Feedback(ImageIssue, true);
    }
}
