using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Berry;

public partial class MainWindow
{
    const int PictureLimit = 32 * 1024 * 1024;
    static bool PicturePath(string path) => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif";

    static void ValidatePixels(BitmapSource image)
    {
        if (image.PixelWidth is < 1 or > 16384 || image.PixelHeight is < 1 or > 16384 ||
            (long)image.PixelWidth * image.PixelHeight > 20_000_000)
            throw new IOException("图片过大，请改用文件快传或外部查看器。");
    }

    static BitmapSource ReadClipboardPicture()
    {
        var image = Clipboard.GetImage() ?? throw new IOException("剪贴板中没有图片，请先截图或复制图片。");
        ValidatePixels(image);
        // Windows screenshot tools can supply a DIB whose unused alpha byte is zero.
        BitmapSource snapshot = new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0);
        snapshot.Freeze();
        return snapshot;
    }

    static QuickSource EncodePicture(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var output = new MemoryStream();
        encoder.Save(output);
        if (output.Length > PictureLimit) throw new IOException("剪贴板图片超过 32 MiB，请保存后用文件快传。");
        byte[] bytes = output.GetBuffer();
        int length = (int)output.Length;
        return new QuickSource($"截图_{DateTime.Now:yyyyMMdd_HHmmss}.png", () => new MemoryStream(bytes, 0, length, false));
    }

    async Task SendPicture(BitmapSource image, string peer,string? once = null)
    {
        string id=once ?? Devices.Selected;
        if (!ReadyToSend(id) || busy || closing) return;
        preparingQuick = true;
        try
        {
            Notice.Text = "正在准备剪贴板图片…";
            var source = await Task.Run(() => EncodePicture(image));
            if (closing || busy || PeerName(id) != peer) throw new IOException("设备状态已变化，请重新发送。");
            await engine.Quick.SendAsync([source],id);
            if (!closing) Notice.Text="已发起图片快传";
        }
        catch (Exception ex) { if (!closing) Report("图片未发送：" + ex.Message); }
        finally { preparingQuick = false; }
    }

    static Sheet PictureSheet(Sheet parent, string title, BitmapSource image)
    {
        var preview = new Sheet(parent, title) { Width = Math.Min(620, SystemParameters.WorkArea.Width - 32) };
        preview.Note($"{image.PixelWidth} × {image.PixelHeight} 像素");
        preview.Add(new Image { Source = image, MaxHeight = Math.Min(400, SystemParameters.WorkArea.Height * .48), Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly });
        return preview;
    }

    void PreviewClipboardPicture(Sheet parent, string peer)
    {
        try
        {
            var image = ReadClipboardPicture();
            var preview = PictureSheet(parent, "剪贴板图片", image);
            preview.Command("快传到「" + peer + "」", () => { parent.Close(); _ = SendPicture(image, peer); }, true);
            preview.Command("取消");
            preview.ShowDialog();
        }
        catch (Exception ex) { MessageBox.Show(parent, ex.Message, "无法读取剪贴板图片"); }
    }

    static BitmapSource ReadPicture(string path, string? expected = null)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > PictureLimit) throw new IOException("超过 32 MiB，请使用外部查看器。");
        if (expected != null)
        {
            if (Storage.ReadHash(stream).Hash != expected) throw new IOException("图片已变化");
            stream.Position = 0;
        }
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
        ValidatePixels(frame);
        var copy = new WriteableBitmap(new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0));
        copy.Freeze();
        return copy;
    }

    async void PreviewSavedPicture(Sheet parent, string path)
    {
        try
        {
            var image = await Task.Run(() => ReadPicture(path));
            if (!parent.IsActive) return;
            var preview = PictureSheet(parent, Path.GetFileName(path), image);
            var status = preview.Note("仅复制当前画面，不改变已保存的文件。");
            preview.Command("复制图片", () =>
            {
                try { Clipboard.SetImage(image); ManualCopy(); copiedClip = null; status.Text = "已复制图片，可以直接粘贴。"; }
                catch (Exception) { status.Text = "无法写入剪贴板，请稍后重试。"; }
            }, true, stay:true);
            preview.Command("返回");
            preview.ShowDialog();
        }
        catch (Exception ex) { if (parent.IsActive) MessageBox.Show(parent, ex.Message, "无法预览图片"); }
    }
}
