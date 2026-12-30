using Android.Content;
using Android.Content.PM;
using Android.Provider;
using Android.Widget;
using Bitmap = Android.Graphics.Bitmap;
using BitmapFactory = Android.Graphics.BitmapFactory;
using Uri = Android.Net.Uri;

namespace Berry;

public sealed partial class MainActivity
{
    // Only the in-app preview has these limits. Normal, explicitly selected files
    // (including gallery shares) still use the regular file-transfer path.
    const long PictureLimit = 32L * 1024 * 1024;
    static string? ImageExtension(string? mime) => mime?.ToLowerInvariant() switch
    {
        "image/jpeg" => ".jpg", "image/png" => ".png", "image/webp" => ".webp",
        "image/gif" => ".gif", "image/bmp" => ".bmp", "image/heif" => ".heif",
        "image/heic" => ".heic", "image/avif" => ".avif", _ => null
    };

    bool HasImageGrant(Uri uri) => CachedImages.Is(uri.ToString()!) || uri.Scheme == "content" && uri.UserInfo == null &&
        !string.IsNullOrEmpty(uri.Authority) && CheckUriPermission(uri, Android.OS.Process.MyPid(),
            Android.OS.Process.MyUid(), ActivityFlags.GrantReadUriPermission) == Permission.Granted;

    void ReceivedImageButtons(LinearLayout panel, string[] saved)
    {
        var images = saved.Where(path => IsImageName(Location(path))).ToArray();
        if (images.Length == 0) return;
        if(images.Length>1) Put(panel,ButtonText("缩略图选取复制",()=>RecentPictures(images)),Fill,46,top:10);
        void Open(string path)
        {
            try
            {
                var uri = CachedImages.Is(path) ? Uri.Parse(path)! : SafStore.Parse(path);
                if (!HasFolderGrant(path) || !HasImageGrant(uri)) throw new UnauthorizedAccessException();
                PreviewImage(uri, null);
            }
            catch (Exception) { Notice("请重新授权图片所在的文件夹"); }
        }
        void Choose()
        {
            if (images.Length == 1) { Open(images[0]); return; }
            var list = Box();
            var dialog = Sheet("选择要预览的图片", list);
            foreach (string path in images)
                Option(list, dialog, Path.GetFileName(Location(path)), () => Open(path));
        }
        Put(panel, ButtonText(images.Length == 1 ? "预览图片" : $"预览图片（{images.Length}）", Choose), Fill, 46, top: 10);
    }

    internal static bool IsImageName(string name) => Path.GetExtension(name).ToLowerInvariant() is
        ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".bmp" or ".heif" or ".heic" or ".avif";

    // Share the preview's bounded decoder, but only act on the exact bytes that
    // passed transfer verification. Never publish an unrelated replacement file.
    internal static bool CheckReceivedImage(Context app, QuickFile item, bool album, CancellationToken cancel)
    {
        if (item.Size > PictureLimit) throw new InvalidDataException();
        string folder = Path.Combine(app.CacheDir!.AbsolutePath, "berry-share-" + Guid.NewGuid().ToString("N"));
        string file = Path.Combine(folder, "image");
        using var uri = CachedImages.Is(item.LocalPath) ? Uri.Parse(item.LocalPath)! : SafStore.Parse(item.LocalPath);
        try
        {
            var picture = LoadPicture(app.ContentResolver!, uri, file, cancel);
            using var thumbnail = picture.Thumbnail;
            if (picture.Stamp.Hash != item.Hash || picture.Stamp.Size != item.Size) throw new IOException();
            if (!album || !OperatingSystem.IsAndroidVersionAtLeast(29)) return true;
            string id = CachedImages.Is(item.LocalPath) ? "" : DocumentsContract.GetDocumentId(uri)!;
            if (id.StartsWith("primary:Pictures/蓝莓同步/", StringComparison.OrdinalIgnoreCase)) return true;
            string name = $"蓝莓_{DateTime.Now:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid().ToString("N")[..6]}{picture.Extension}";
            cancel.ThrowIfCancellationRequested();
            try { WriteAlbum(app.ContentResolver!, name, picture, file, cancel); return true; }
            catch (Exception) when (!cancel.IsCancellationRequested) { return false; }
        }
        finally { RemoveShare(folder); }
    }

    sealed record Picture(Bitmap Thumbnail, string Mime, string Extension, int Width, int Height, Stamp Stamp);

    // Decode the bounds and thumbnail from the *same* capped, private snapshot.
    // Never trust the provider's file size, extension, or a second open of its URI.
    static Picture LoadPicture(ContentResolver resolver, Uri uri, string file, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        long free = new Android.OS.StatFs(Path.GetDirectoryName(file)!).AvailableBytes - 64L * 1024 * 1024;
        Stamp stamp;
        using (var source = resolver.OpenInputStream(uri) ?? throw new FileNotFoundException())
        using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stamp = Storage.ReadHash(source, output, new byte[65536], count =>
            {
                cancel.ThrowIfCancellationRequested();
                if (output.Position + count > PictureLimit) throw new InvalidDataException("图片超过 32 MiB，请使用普通文件快传或外部应用打开。");
                if ((free -= count) < 0) throw new InvalidDataException("手机剩余空间不足，无法预览图片。");
            });
        }
        cancel.ThrowIfCancellationRequested();
        using var options = new BitmapFactory.Options { InJustDecodeBounds = true, InScaled = false };
        BitmapFactory.DecodeFile(file, options)?.Dispose();
        int width = options.OutWidth, height = options.OutHeight;
        string mime = options.OutMimeType ?? "";
        if (ImageExtension(mime) is not { } extension || width <= 0 || height <= 0)
            throw new InvalidDataException("图片格式不支持或文件已损坏。");
        if (width > 16384 || height > 16384 || (long)width * height > 48_000_000)
            throw new InvalidDataException("图片尺寸过大，请使用普通文件快传或外部应用打开。");
        int sample = 1;
        while (Math.Max(width, height) > sample * 1024) sample *= 2;
        options.InSampleSize = sample;
        options.InJustDecodeBounds = false;
        cancel.ThrowIfCancellationRequested();
        var thumbnail = BitmapFactory.DecodeFile(file, options) ?? throw new InvalidDataException("无法解码图片。");
        return new Picture(thumbnail, mime, extension, width, height, stamp);
    }

    async Task SendClipboardImage(Uri uri, string target)
    {
        if (loop == null || stopped) return;
        var cancel = loop.Token;
        var resolver = ContentResolver!;
        string folder = Path.Combine(CacheDir!.AbsolutePath, "berry-share-" + Guid.NewGuid().ToString("N"));
        string file = Path.Combine(folder, "image");
        bool handedOff=false;
        try
        {
            var picture = await Task.Run(() => LoadPicture(resolver, uri, file, cancel), cancel);
            picture.Thumbnail.Dispose();
            if (cancel.IsCancellationRequested || stopped || session.Link(target)==null) return;
            if (engine.Quick.LimitFor(target) != "") throw new IOException(engine.Quick.LimitFor(target));
            string name = $"蓝莓_{DateTime.Now:yyyyMMdd_HHmmss}{picture.Extension}";
            await SendCachedFiles([QuickSource.Cached(name, file, picture.Stamp)], folder,target);
            handedOff=true;
            if (!stopped && loop != null) UpdateQuick();
        }
        finally { if (!handedOff) RemoveShare(folder); }
    }

    // Non-null target denotes an explicitly requested clipboard send. The preview
    // holds the bytes until dismissal, then either discards or hands them to Quick.
    async void PreviewImage(Uri uri, string? target)
    {
        if (stopped || loop == null || IsFinishing) return;
        var resolver = ContentResolver!;
        var app = ApplicationContext!;
        string folder = Path.Combine(CacheDir!.AbsolutePath, "berry-share-" + Guid.NewGuid().ToString("N"));
        string file = Path.Combine(folder, "image");
        var panel = Box();
        var dialog = Sheet(target == null ? "收到的图片" : "发送剪贴板图片", panel);
        var status = Text("正在读取图片…", 14, Sub);
        Put(panel, status);
        var preview = new ImageView(this) { ContentDescription = "图片预览" };
        preview.SetScaleType(ImageView.ScaleType.FitCenter);
        var close = new CancellationTokenSource();
        Picture? picture = null;
        bool busyImage = true, dismissed = false, handedOff = false;
        bool Visible() => !stopped && loop != null && !IsFinishing && !IsDestroyed && dialog.IsShowing;
        void Cleanup()
        {
            if (!dismissed || busyImage) return;
            close.Dispose();
            preview.SetImageDrawable(null);
            picture?.Thumbnail.Dispose();
            if (!handedOff) RemoveShare(folder);
        }
        dialog.DismissEvent += (_, _) => { dismissed = true; close.Cancel(); Cleanup(); };
        try
        {
            using var read = CancellationTokenSource.CreateLinkedTokenSource(close.Token, loop.Token);
            picture = await Task.Run(() => LoadPicture(resolver, uri, file, read.Token), read.Token);
            if (!Visible() || read.IsCancellationRequested) { dialog.Dismiss(); return; }
            string name = $"蓝莓_{DateTime.Now:yyyyMMdd_HHmmss}{picture.Extension}";
            status.Text = $"{picture.Width} × {picture.Height}  ·  {Size(picture.Stamp.Size)}";
            preview.SetImageBitmap(picture.Thumbnail);
            Put(panel, preview, Fill, 260, top: 10);
            if (target != null)
            {
                Put(panel, Text($"快传原图到 {PeerName(target)}\n{name} · 可能包含拍摄地点等信息", 13, Sub), top: 10);
                Put(panel, ButtonText("确认快传", () =>
                {
                    if (busyImage || !Visible()) return;
                    if (session.Link(target)==null) { Notice("配对已变化，请重新复制"); return; }
                    if (engine.Quick.LimitFor(target) != "") { Notice(engine.Quick.LimitFor(target)); return; }
                    _ = Run("正在准备图片…", async () =>
                    {
                        busyImage = true;
                        dialog.Dismiss();
                        try
                        {
                            await SendCachedFiles([QuickSource.Cached(name, file, picture.Stamp)], folder,target);
                            handedOff = true;
                            if (!stopped && loop != null) { UpdateQuick(); OpenQuick(); }
                        }
                        finally { busyImage = false; Cleanup(); }
                    },false);
                }, true), Fill, 48, top: 12);
                Option(panel, dialog, "取消", () => { });
                return;
            }
            Put(panel, Text(Path.GetFileName(Location(uri.ToString()!)), 13, Sub), top: 8);
            Put(panel, ButtonText("复制图片", () =>
            {
                if (busyImage || !Visible()) return;
                try
                {
                    if (!HasImageGrant(uri) || !HasFolderGrant(uri.ToString()!)) throw new UnauthorizedAccessException();
                    // Give the system only the original document URI, never a folder or a file:// path.
                    ClipboardServiceManager.PrimaryClip = ClipData.NewUri(resolver, "蓝莓同步", uri);
                    session.ManualCopy();
                    if (!OperatingSystem.IsAndroidVersionAtLeast(33)) Notice("已复制图片");
                }
                catch (Exception) { Notice("无法复制图片，请检查原文件和目录授权"); }
            }, true), Fill, 48, top: 10);
            TextView save = null!;
            save = ButtonText("保存到相册", () =>
            {
                if (!Visible() || busyImage) return;
                if (OperatingSystem.IsAndroidVersionAtLeast(29)) Save(null);
                else browser.Pick("选择相册目录（如 Pictures）", true, false, paths => Save(paths.Single()));
            });
            Put(panel, save, Fill, 48, top: 10);
            async void Save(string? destination)
            {
                if (busyImage || !Visible()) return;
                busyImage = true;
                save.Enabled = false;
                save.Text = "正在保存…";
                try
                {
                    await Task.Run(() =>
                    {
                        close.Token.ThrowIfCancellationRequested();
                        if (OperatingSystem.IsAndroidVersionAtLeast(29)) WriteAlbum(resolver, name, picture, file, close.Token);
                        else
                        {
                            var store = new SafStore(app, folder);
                            store.SaveNew(store.CreatePath(destination!, name), file, picture.Stamp.Hash, close.Token.ThrowIfCancellationRequested);
                        }
                    }, close.Token);
                    if (Visible()) save.Text = destination == null ? "已保存至 Pictures/蓝莓同步" : "已保存至所选目录";
                }
                catch (Exception)
                {
                    if (Visible()) { save.Enabled = true; save.Text = "保存到相册"; Notice("保存失败，请检查可用空间或目录权限"); }
                }
                finally { busyImage = false; Cleanup(); }
            }
        }
        catch (OperationCanceledException) { dialog.Dismiss(); }
        catch (Exception ex)
        {
            if (Visible()) status.Text = ex is InvalidDataException ? ex.Message : "无法读取图片，请检查文件及读取权限。";
            else dialog.Dismiss();
        }
        finally { busyImage = false; Cleanup(); }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android29.0")]
    static void WriteAlbum(ContentResolver resolver, string name, Picture picture, string file, CancellationToken cancel)
    {
        using var values = new ContentValues();
        values.Put("_display_name", name);
        values.Put("mime_type", picture.Mime);
        values.Put("relative_path", "Pictures/蓝莓同步/");
        values.Put("is_pending", 1);
        using var uri = resolver.Insert(MediaStore.Images.Media.ExternalContentUri!, values) ?? throw new IOException();
        try
        {
            using (var input = File.OpenRead(file))
            using (var output = resolver.OpenOutputStream(uri, "w") ?? throw new IOException())
                if (Storage.ReadHash(input, output).Hash != picture.Stamp.Hash) throw new IOException();
            cancel.ThrowIfCancellationRequested();
            values.Clear();
            values.Put("is_pending", 0);
            if (resolver.Update(uri, values, null, null) != 1) throw new IOException();
        }
        catch
        {
            try { resolver.Delete(uri, null, null); } catch (Exception) { }
            throw;
        }
    }
}
