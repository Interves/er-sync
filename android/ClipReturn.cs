using Android.Content;

namespace Berry;

public sealed partial class MainActivity
{
    const string CollectOnHome = "clip-on-return-home";
    const string SensitiveClip = "android.content.extra.IS_SENSITIVE";
    readonly List<ClipPiece> clipRecents = new();
    long clipStamp;
    Task? clipExpiry;
    bool clipReturnPending;
    ClipScroll? clipPanel;
    Action? appendClip;
    CancellationTokenSource? homeRead;

    // Focus and resume can arrive in either order. A dialog owns a separate window.
    // Only a real pause/resume arms the next read, not ordinary focus changes.
    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if(hasFocus) CheckClipReturn();
    }

    void CheckClipReturn()
    {
        if(!clipReturnPending || !quickResumed || stopped || loop==null ||
            !(clipPanel?.HasWindowFocus ?? HasWindowFocus)) return;
        clipReturnPending=false;
        if(IsFinishing || !session.HasDevices || pairing || readingShare || receiptNotice!=null || quickNotice!=null ||
            !QuickNotifications.Unlocked(this)) return;
        if(appendClip!=null) appendClip();
        else if(dialogs.Count==0 && preferences.GetBoolean(CollectOnHome,false))
            _=ReadOnHome(loop.Token);
    }

    async Task ReadOnHome(CancellationToken visible)
    {
        homeRead?.Cancel();
        using var read=CancellationTokenSource.CreateLinkedTokenSource(visible);
        homeRead=read;
        try { await ReadClipBatch(true,read.Token); }
        finally { if(homeRead==read) homeRead=null; }
    }

    static bool SkipAutomatic(ClipDescription? description) =>
        description==null || description.Extras?.GetBoolean(SensitiveClip,false)==true ||
        description.Label is "蓝莓同步" or "互传配对码";

    static bool ExpiredClip(ClipPiece piece) => DateTime.UtcNow-piece.Created>=TimeSpan.FromMinutes(5);

    // This task holds only the list, never the activity. No clipboard polling.
    static async Task ForgetOldClips(List<ClipPiece> items)
    {
        while(items.Count>0)
        {
            var remaining=items.Min(c=>c.Created).AddMinutes(5)-DateTime.UtcNow;
            await Task.Delay((int)Math.Clamp(remaining.TotalMilliseconds+1,10,300000));
            items.RemoveAll(ExpiredClip);
        }
    }

    sealed record ClipBatch(List<ClipPiece> Current,string Note);

    async Task<ClipBatch?> ReadClipBatch(bool automatic,CancellationToken cancel)
    {
        var batch=new List<ClipPiece>();
        string note="";
        try
        {
            var manager=ClipboardServiceManager;
            if(automatic)
            {
                // Reading the description avoids opening an unchanged clipboard image.
                var info=manager.PrimaryClipDescription;
                if(SkipAutomatic(info) || (info!.Timestamp>0 && info.Timestamp==clipStamp)) return null;
            }
            var clip=manager.PrimaryClip;
            if(clip==null) return automatic ? null : new(batch,"剪贴板为空或当前无法读取。");
            var description=clip.Description;
            if(automatic && SkipAutomatic(description)) return null;
            bool sensitive=description?.Extras?.GetBoolean(SensitiveClip,false)==true || description?.Label=="互传配对码";
            if(clip.ItemCount>ClipSelection.Limit) note="仅显示前 20 项。";
            long bytes=0;
            for(int i=0;i<Math.Min(clip.ItemCount,ClipSelection.Limit);i++)
            {
                if(cancel.IsCancellationRequested || stopped) return null;
                var part=clip.GetItemAt(i);
                ClipPiece candidate;
                try
                {
                    if(!string.IsNullOrWhiteSpace(part?.Text)) candidate=new ClipPiece(part!.Text!);
                    else if(part?.Uri is { } uri && HasImageGrant(uri) && description?.HasMimeType("image/*")==true)
                        candidate=await Task.Run(()=>ReadPickerImage(uri,cancel),cancel);
                    else {note="部分内容不支持，请从相册或文件快传发送。";continue;}
                }
                catch(OperationCanceledException) {return null;}
                catch(Exception) {note="部分内容无法预览，请改用文件快传。";continue;}
                if(batch.Any(c=>c.Same(candidate))) continue;
                bytes+=candidate.Image?.Length??0;
                if(bytes>ClipPiece.MaxBytes){note="图片合计超过 32 MiB，请分批选择。";break;}
                batch.Add(candidate);
            }
            if(cancel.IsCancellationRequested || stopped || (automatic && (!quickResumed || batch.Count==0))) return null;
            clipStamp=description?.Timestamp??0;
            clipRecents.RemoveAll(ExpiredClip);
            for(int i=0;i<batch.Count;i++)
            {
                var previous=clipRecents.FirstOrDefault(c=>c.Same(batch[i]));
                if(previous==null) continue;
                clipRecents.Remove(previous);
                batch[i]=previous;
            }
            if(!sensitive) clipRecents.InsertRange(0,batch);
            long total=0;
            for(int i=0;i<clipRecents.Count;)
            {
                var size=clipRecents[i].Image?.Length??0;
                if(i>=ClipSelection.Limit || total+size>ClipPiece.MaxBytes)
                {
                    clipRecents.RemoveAt(i);
                    note="最多预览 20 项，图片合计不超过 32 MiB。";
                }
                else {total+=size;i++;}
            }
            if(clipRecents.Count>0 && clipExpiry is not { IsCompleted:false })
                clipExpiry=ForgetOldClips(clipRecents);
            return new(batch,note);
        }
        catch(Exception) {return automatic ? null : new([],"无法读取当前剪贴板。");}
    }
}
