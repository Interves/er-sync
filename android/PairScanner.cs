using Android.App;
using Android.Content.PM;
using Android.Views;
using Android.Widget;
using G = Android.Views.GravityFlags;
using Camera = Android.Hardware.Camera;

namespace Berry;

public sealed partial class MainActivity
{
    const int ScanPermission = 724;
    Dialog? scannerDialog;

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (HandleBackgroundPermission(requestCode, grantResults)) return;
        if (requestCode != ScanPermission || stopped || IsFinishing || IsDestroyed) return;
        if (grantResults.FirstOrDefault(Permission.Denied) == Permission.Granted) ScanPair();
        else { Notice("未开启相机权限，也可以粘贴配对码"); EnterCode(); }
    }

    void ScanPair()
    {
        if (pairing || scannerDialog != null) return;
        if (CheckSelfPermission(Android.Manifest.Permission.Camera) != Permission.Granted)
        {
            RequestPermissions([Android.Manifest.Permission.Camera], ScanPermission);
            return;
        }
        var panel = Box();
        var preview = new SurfaceView(this);
        var finder = new FrameLayout(this) { Background = Round(Ink), ClipToOutline = true };
        finder.AddView(preview, new FrameLayout.LayoutParams(Fill, Fill, G.Center));
        Put(panel, finder, Fill, Math.Clamp(root.Height / Math.Max(1, D(1)) - 245, 160, 330));
        var prompt = Text("请对准另一台设备的配对二维码", 14, Sub, false, G.Center);
        Put(panel, prompt, top: 12);
        var dialog = Sheet("扫码配对", panel);
        scannerDialog = dialog;
        var scanner = new PairScanner(preview, code =>
        {
            if (!dialog.IsShowing) return;
            dialog.Dismiss();
            _ = PairComputer(code);
        }, () => prompt.Text = "无法使用相机，请粘贴配对码");
        dialog.DismissEvent += (_, _) =>
        {
            scannerDialog = null;
            scanner.Close();
        };
        Put(panel, ButtonText("粘贴配对码", () => { dialog.Dismiss(); EnterCode(); }), Fill, 46, top: 12);
        preview.Holder!.AddCallback(scanner);
    }
}

// Adapted from er-read. Decode a single luminance plane at a time and release
// the camera as soon as the scanner is dismissed or leaves the foreground.
internal sealed class PairScanner(SurfaceView view, Action<string> found, Action failed) :
    Java.Lang.Object, ISurfaceHolderCallback, Camera.IPreviewCallback
{
    Camera? device;
    int width, height;
    bool closed;

    public void SurfaceCreated(ISurfaceHolder holder)
    {
        if (closed) return;
        try
        {
            device = Camera.Open() ?? throw new InvalidOperationException();
            using var settings = device.GetParameters()!;
            var size = settings.SupportedPreviewSizes!.OrderBy(s => Math.Abs(s.Width - 1280) + Math.Abs(s.Height - 720)).First();
            width = size.Width;
            height = size.Height;
            settings.SetPreviewSize(width, height);
            if (settings.SupportedFocusModes?.Contains("continuous-picture") == true) settings.FocusMode = "continuous-picture";
            else if (settings.SupportedFocusModes?.Contains("continuous-video") == true) settings.FocusMode = "continuous-video";
            device.SetParameters(settings);
            using var info = new Camera.CameraInfo();
            for (int i = 0; i < Camera.NumberOfCameras; i++)
            {
                Camera.GetCameraInfo(i, info);
                if (info.Facing == Android.Hardware.CameraFacing.Back) break;
            }
            int angle = (int)(view.Display?.Rotation ?? SurfaceOrientation.Rotation0) * 90;
            int rotation = (info.Orientation - angle + 360) % 360;
            device.SetDisplayOrientation(rotation);
            float ratio = rotation % 180 == 0 ? (float)width / height : (float)height / width;
            if (view.Width > 0 && view.Height > 0)
            {
                int w = Math.Min(view.Width, (int)(view.Height * ratio));
                view.LayoutParameters = new FrameLayout.LayoutParams(w, (int)(w / ratio), G.Center);
            }
            device.SetPreviewDisplay(holder);
            device.StartPreview();
            device.SetOneShotPreviewCallback(this);
        }
        catch (Exception) { Close(); failed(); }
    }

    public void SurfaceChanged(ISurfaceHolder holder, Android.Graphics.Format format, int w, int h) { }
    public void SurfaceDestroyed(ISurfaceHolder holder) => Close();

    public void Close()
    {
        closed = true;
        view.Holder?.RemoveCallback(this);
        try { device?.Release(); } catch (Exception) { }
        device?.Dispose();
        device = null;
    }

    public async void OnPreviewFrame(byte[]? frame, Camera? camera)
    {
        if (closed) return;
        string? code = null;
        if (frame != null)
        {
            try
            {
                code = await Task.Run(() =>
                {
                    var reader = new ZXing.BarcodeReaderGeneric();
                    reader.Options.PossibleFormats = [ZXing.BarcodeFormat.QR_CODE];
                    return reader.Decode(new ZXing.PlanarYUVLuminanceSource(frame, width, height, 0, 0, width, height, false))?.Text;
                });
            }
            catch (Exception) { /* Skip a damaged preview frame. */ }
        }
        if (closed) return;
        if (code?.StartsWith("BERRY1|", StringComparison.Ordinal) == true || code?.StartsWith(Transport.DirectPrefix,StringComparison.Ordinal)==true) { found(code); return; }
        view.PostDelayed(() =>
        {
            if (closed) return;
            try { device?.SetOneShotPreviewCallback(this); } catch (Exception) { Close(); failed(); }
        }, 220);
    }
}
