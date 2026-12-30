using Android.Content;
using Android.Content.PM;
using Uri = Android.Net.Uri;
using Process = Android.OS.Process;

namespace Berry;

public sealed partial class MainActivity
{
    static int cacheInitialized;
    CancellationTokenSource? shareCopy;
    bool readingShare;

    // A killed process cannot have an outstanding in-memory offer. Never delete a
    // previous Activity's live files when the same process recreates its screen.
    void ClearAbandonedShares()
    {
        if (Interlocked.Exchange(ref cacheInitialized, 1) != 0) return;
        try
        {
            foreach (var path in Directory.EnumerateDirectories(CacheDir!.AbsolutePath, "berry-share-*"))
                if (Guid.TryParseExact(Path.GetFileName(path)[12..], "N", out _)) RemoveShare(path);
        }
        catch (Exception) { /* cache cleanup is best effort */ }
    }

    static void RemoveShare(string path)
    {
        try { Directory.Delete(path, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    bool GrantedShare(Uri uri, bool initial)
    {
        const ActivityFlags read = ActivityFlags.GrantReadUriPermission;
        if (uri.Scheme != "content" || string.IsNullOrEmpty(uri.Authority) || uri.UserInfo != null ||
            CheckUriPermission(uri, Process.MyPid(), Process.MyUid(), read) != Permission.Granted) return false;
        // CurrentCaller is valid only inside the synchronous OnNewIntent callback.
        if (OperatingSystem.IsAndroidVersionAtLeast(35))
            return (int)(initial ? InitialCaller : CurrentCaller)!.CheckContentUriPermission(uri, read) == (int)Permission.Granted;
        // Older Android lacks per-launch caller checks. Require the actual grant
        // payload, not an arbitrary EXTRA_STREAM, and reject our own SAF trees.
        return !Android.Provider.DocumentsContract.IsTreeUri(uri) &&
            !ContentResolver!.PersistedUriPermissions.Any(p => p.Uri?.Equals(uri) == true);
    }

    void ReceiveShare(Intent? intent, bool initial)
    {
        if (intent == null || (intent.Action != Intent.ActionSend && intent.Action != Intent.ActionSendMultiple) ||
            (intent.Flags & ActivityFlags.LaunchedFromHistory) != 0) return;
        if (!session.HasDevices) { Problem("请先配对设备", "配对完成后，请从原应用重新分享文件。"); return; }
        if (readingShare || editing)
        { Notice("请先完成当前操作，再分享文件"); return; }
        try
        {
            // Android migrates EXTRA_STREAM (including lists) into ClipData for
            // SEND intents. Only the ClipData URI list participates in grants.
            var clip = intent.ClipData;
            if(intent.Action==Intent.ActionSend && intent.Type?.StartsWith("text/",StringComparison.OrdinalIgnoreCase)==true &&
               !intent.HasExtra(Intent.ExtraStream) && (clip==null || clip.ItemCount==1 && clip.GetItemAt(0)?.Uri==null))
            {
                var text=intent.GetCharSequenceExtra(Intent.ExtraText)?.ToString() ?? clip?.GetItemAt(0)?.Text;
                ShareText(text??"",intent.GetStringExtra(TargetKey));
                return;
            }
            if (clip == null || clip.ItemCount is < 1 or > 256 ||
                intent.Action == Intent.ActionSend && clip.ItemCount != 1 ||
                (intent.Flags & ActivityFlags.GrantReadUriPermission) == 0) throw new UnauthorizedAccessException();
            var uris = new Uri[clip.ItemCount];
            for (int i = 0; i < uris.Length; i++)
            {
                var uri = clip.GetItemAt(i)?.Uri;
                if (uri == null || !GrantedShare(uri, initial)) throw new UnauthorizedAccessException();
                uris[i] = uri;
            }
            string? requested=intent.GetStringExtra(TargetKey);
            var target=Targets().FirstOrDefault(d=>requested==ShortcutKey(d.Id));
            if(requested!=null && target==null) { Notice("该快捷设备已移除，请重新选择"); }
            _ = PreviewShare(uris,target?.Id);
        }
        catch (Exception)
        {
            Problem("无法读取分享", "请从原应用分享 1 至 256 个有读取授权的文件，或在快传中直接选取文件。");
        }
    }

    void ShareText(string value,string? requested)
    {
        ClipMessage message;
        try {message=ClipboardRelay.Prepare(value);}
        catch(Exception ex){Notice(ex.Message);return;}
        var choices=Targets();
        void Send(string id,object? expected)
        {
            if(expected==null || session.Link(id)!=expected) {Notice("配对已变化，请重新分享");return;}
            try
            {
                engine.Clips.Send(message,id);
                RefreshClipboard();
                BriefSuccess((Book.Online(id,Connected) ? "发往 " : "等待 ")+PeerName(id));
            }
            catch(Exception ex){Notice(ex.Message);}
        }
        if(requested!=null && choices.FirstOrDefault(d=>ShortcutKey(d.Id)==requested) is { } quick)
        {
            Send(quick.Id,session.Link(quick.Id));return;
        }
        var panel=Description(message.Preview);
        var dialog=Sheet("分享文字到",panel);
        foreach(var device in choices)
        {
            var expected=session.Link(device.Id);
            Option(panel,dialog,device.Caption,()=>Send(device.Id,expected),device.Current);
        }
        Option(panel,dialog,"取消",()=>{});
    }

    async Task PreviewShare(Uri[] uris, string? target, bool imagesOnly = false)
    {
        readingShare = true;
        try
        {
            var resolver = ContentResolver!;
            string[] names = await Task.Run(() => uris.Select((uri, index) =>
            {
                var type = imagesOnly ? resolver.GetType(uri) : null;
                if (imagesOnly && (type == null || !type.StartsWith("image/", StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException();
                string? name = null;
                try
                {
                    using var row = resolver.Query(uri, ["_display_name"], null, null, null);
                    if (row?.MoveToFirst() == true) name = row.GetString(0);
                }
                catch (Java.Lang.UnsupportedOperationException) { }
                // Some gallery apps supply a read grant and MIME type, but no display name.
                if (string.IsNullOrWhiteSpace(name) && ImageExtension(type ?? resolver.GetType(uri)) is { } extension)
                    return $"图片_{DateTime.Now:yyyyMMdd_HHmmss}_{index + 1}{extension}";
                if (name is not { Length: > 0 and <= 255 } ||
                    name.Any(c => char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format or
                        System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator))
                    throw new InvalidDataException();
                return Storage.Leaf(name);
            }).ToArray());
            if (stopped || IsFinishing) return;
            if (target==null) { SharePicker(uris,names); return; }
            if (session.Link(target)==null) { Notice("设备已移除，请重新分享"); return; }
            ConfirmQuick(names, () => CacheAndSend(uris, names,target), fromAlbum:true, once:target);
        }
        catch (Exception) { if (!stopped) Problem("无法读取文件名", "请选择名称有效且能读取的文件，或从应用内选择文件。"); }
        finally { readingShare = false; }
    }

    async Task CacheAndSend(Uri[] uris, string[] names,string target)
    {
        var resolver = ContentResolver!;
        string folder = Path.Combine(CacheDir!.AbsolutePath, "berry-share-" + Guid.NewGuid().ToString("N"));
        bool handedOff=false;
        using var copy = shareCopy = new CancellationTokenSource();
        var panel = Description("发送至 "+PeerName(target));
        var status = Text("正在准备…", 14, Blue);
        Put(panel, status, top: 10);
        var dialog = Sheet("准备快传", panel);
        dialog.DismissEvent += (_, _) => { if (shareCopy == copy) copy.Cancel(); };
        Option(panel, dialog, "取消", copy.Cancel);
        try
        {
            var sources = await Task.Run(() =>
            {
                Directory.CreateDirectory(folder);
                var files = new QuickSource[uris.Length];
                var buffer = new byte[65536];
                long available = Math.Max(0, new Android.OS.StatFs(folder).AvailableBytes - 64L * 1024 * 1024);
                for (int i = 0; i < uris.Length; i++)
                {
                    copy.Token.ThrowIfCancellationRequested();
                    string label = $"{i + 1} / {uris.Length}  ·  {names[i]}";
                    RunOnUiThread(() => { if (!stopped && shareCopy == copy) status.Text = label; });
                    // Never use a name supplied by a content provider as a path.
                    string file = Path.Combine(folder, Guid.NewGuid().ToString("N"));
                    using var source = resolver.OpenInputStream(uris[i]) ?? throw new IOException("无法读取分享文件");
                    using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    var stamp = Storage.ReadHash(source, output, buffer, bytes =>
                    {
                        copy.Token.ThrowIfCancellationRequested();
                        if ((available -= bytes) < 0) throw new IOException("手机剩余空间不足，无法暂存分享文件");
                    });
                    files[i] = QuickSource.Cached(names[i], file, stamp);
                }
                return files;
            }, copy.Token);
            copy.Token.ThrowIfCancellationRequested();
            shareCopy = null;
            dialog.Dismiss();
            await SendCachedFiles(sources, folder,target);
            handedOff=true;
        }
        catch (OperationCanceledException) when (copy.IsCancellationRequested) { throw new IOException("已取消分享"); }
        finally
        {
            shareCopy = null;
            dialog.Dismiss();
            if (!handedOff) RemoveShare(folder);
        }
    }

    async Task SendCachedFiles(QuickSource[] sources, string folder,string target)
    {
        if(session.Link(target)==null) throw new IOException("配对已变化，请重新发送");
        await engine.Quick.SendAsync(sources,target,()=>RemoveShare(folder));
    }
}
