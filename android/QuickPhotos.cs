using Android.App;
using Android.Content;
using Android.Content.PM;
using Uri = Android.Net.Uri;
using Process = Android.OS.Process;

namespace Berry;

public sealed partial class MainActivity
{
    const int QuickPhotoRequest = 4812;
    const int PhotoLimit = 100;
    string? albumTarget;

    void PickQuickPhotos()=>PickPhotosFor(SendTarget);
    void PickPhotosFor(string? device)
    {
        if (device == null) { PickDevice(); return; }
        if (albumTarget != null || readingShare || editing) { Notice("请先完成当前操作"); return; }
        if (engine.Quick.LimitFor(device) != "") { Notice(engine.Quick.LimitFor(device)); return; }
        albumTarget = device;
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
            {
                try
                {
                    using var photos = new Intent("android.provider.action.PICK_IMAGES");
                    photos.SetType("image/*");
                    photos.PutExtra("android.provider.extra.PICK_IMAGES_MAX", MediaStorePhotoLimit());
                    StartActivityForResult(photos, QuickPhotoRequest);
                    return;
                }
                catch (ActivityNotFoundException) { }
            }
            using var fallback = new Intent(Intent.ActionOpenDocument);
            fallback.AddCategory(Intent.CategoryOpenable);
            fallback.SetType("image/*");
            fallback.PutExtra(Intent.ExtraAllowMultiple, true);
            StartActivityForResult(fallback, QuickPhotoRequest);
        }
        catch (Exception)
        {
            albumTarget = null;
            Notice("无法打开系统图片选择器，请使用「选择文件」或从相册分享");
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android33.0")]
    static int MediaStorePhotoLimit() => Math.Min(PhotoLimit, Android.Provider.MediaStore.PickImagesMaxLimit);

    void ReceiveQuickPhotos(Result result, Intent? data)
    {
        var target = albumTarget;
        albumTarget = null;
        if (result != Result.Ok || data == null || stopped || IsFinishing) return;
        if (target == null || session.Link(target)==null) { Notice("请选择要发送的图片后重试"); return; }
        if (readingShare || editing) { Notice("请先完成当前操作"); return; }
        try
        {
            var clip = data.ClipData;
            int count = clip?.ItemCount ?? 1;
            if (count is < 1 or > PhotoLimit) { Notice($"每次最多选择 {PhotoLimit} 张图片"); return; }
            var uris = new Uri[count];
            for (int i = 0; i < count; i++)
            {
                var uri = clip != null ? clip.GetItemAt(i)?.Uri : data.Data;
                if (uri?.Scheme != "content" || string.IsNullOrEmpty(uri.Authority) || uri.UserInfo != null ||
                    CheckUriPermission(uri, Process.MyPid(), Process.MyUid(), ActivityFlags.GrantReadUriPermission) != Permission.Granted)
                    throw new UnauthorizedAccessException();
                uris[i] = uri;
            }
            _ = PreviewShare(uris.DistinctBy(uri => uri.ToString()).ToArray(), target, imagesOnly: true);
        }
        catch (Exception) { Notice("无法读取所选图片，请重新选择"); }
    }
}
