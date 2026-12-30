using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Berry;

internal partial class FloatDrop : Window
{
    const int ExStyle = -20, NoActivate = 0x08000000, ToolWindow = 0x80;
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr window, int index, int value);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string className, string? title);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [StructLayout(LayoutKind.Sequential)] struct NativeRect { public int Left, Top, Right, Bottom; }

    static readonly Brush Ready = Frozen(216, 229, 255), ActiveEdge = Frozen(59, 93, 222), IdleEdge = Frozen(185, 201, 248), Blocked = Frozen(255, 237, 231);
    static Brush Frozen(byte r, byte g, byte b) { var brush = new SolidColorBrush(Color.FromRgb(r,g,b)); brush.Freeze(); return brush; }
    readonly Func<string> peer, blocked;
    readonly Action<string[]> send;
    internal Func<DeviceChoice[]>? Choices;
    internal Action<string[],string>? SendTo;
    readonly DispatcherTimer hover = new() { Interval=TimeSpan.FromMilliseconds(380) };
    readonly DispatcherTimer leaveDelay = new() { Interval=TimeSpan.FromMilliseconds(280) };
    Popup? targets;
    readonly DispatcherTimer reset = new() { Interval = TimeSpan.FromSeconds(4) };
    readonly DispatcherTimer moving = new() { Interval = TimeSpan.FromMilliseconds(16) };
    string? dragPeer;
    PlacementMode? iconPlacement;
    internal void ShowOverIcon(Rect bounds,PlacementMode placement)
    {
        iconPlacement=placement;
        var handle=new WindowInteropHelper(this).EnsureHandle();
        var dpi=VisualTreeHelper.GetDpi(this);
        Width=bounds.Width/dpi.DpiScaleX;
        Height=bounds.Height/dpi.DpiScaleY;
        Left=bounds.Left/dpi.DpiScaleX;
        Top=bounds.Top/dpi.DpiScaleY;
        Surface.Opacity=0;
        Surface.ToolTip=null;
        Surface.Cursor=null;
        // Alpha zero is click-through on a layered window. One alpha unit
        // allows OLE to find the target before there is any drag feedback.
        Background=new SolidColorBrush(Color.FromArgb(1,255,255,255));
        var size=Math.Min(36,Math.Min(Width,Height)*.78);
        DropIcon.Width=DropIcon.Height=size;
        Surface.CornerRadius=new CornerRadius(Math.Min(12,size/3));
        Show();
        SetWindowPos(handle,new IntPtr(-1),(int)bounds.Left,(int)bounds.Top,
            (int)bounds.Width,(int)bounds.Height,0x0010);
    }
    bool reporting, moved;
    Point mouseStart, windowStart;
    Point? preferred;
    readonly Action<Point?> savePosition;
    readonly Action? disable;

    internal FloatDrop(Func<string> peer, Func<string> blocked, Action<string[]> send, Point? preferred = null, Action<Point?>? savePosition = null, Action? disable = null)
    {
        this.peer = peer; this.blocked = blocked; this.send = send;
        this.preferred = preferred; this.savePosition = savePosition ?? (_ => { });
        this.disable = disable;
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, ExStyle, GetWindowLong(handle, ExStyle) | NoActivate | ToolWindow);
        };
        reset.Tick += (_, _) => { reset.Stop(); reporting = false; Meter.Visibility = Visibility.Collapsed; Idle(); };
        moving.Tick += (_, _) =>
        {
            if (GetAsyncKeyState(Forms.SystemInformation.MouseButtonsSwapped ? 2 : 1) >= 0) EndMove();
            else TrackMove();
        };
        hover.Tick+=(_,_)=>ExpandTargets();
        leaveDelay.Tick+=(_,_)=>EndDrag();
        Closed += (_, _) => { moving.Stop(); reset.Stop(); EndDrag(); };
    }

    internal static Rect Position(Rect screen, Rect work, Rect bar, double size, double gap)
    {
        if (work.Width < size || work.Height < size) work = screen;
        var available = work;
        var clipped = Rect.Intersect(screen, bar);
        // For auto-hide the screen work area can include the taskbar. Reserve
        // its full edge even when Windows currently exposes just a thin strip.
        if (!clipped.IsEmpty)
        {
            bool horizontal = bar.Width >= bar.Height;
            double thickness = horizontal ? Math.Max(size, clipped.Height) : Math.Max(size, clipped.Width);
            Rect safe = horizontal
                ? new Rect(screen.Left, clipped.Top < screen.Top + screen.Height / 2 ? screen.Top + thickness : screen.Top, screen.Width, Math.Max(0,screen.Height - thickness))
                : new Rect(clipped.Left < screen.Left + screen.Width / 2 ? screen.Left + thickness : screen.Left, screen.Top, Math.Max(0,screen.Width - thickness), screen.Height);
            var overlap = Rect.Intersect(work, safe);
            if (overlap.Width >= size + gap * 2 && overlap.Height >= size + gap * 2) available = overlap;
        }
        bool atTop = work.Top > screen.Top || !clipped.IsEmpty && bar.Width >= bar.Height && clipped.Top < screen.Top + screen.Height / 2;
        bool atLeft = work.Left > screen.Left || !clipped.IsEmpty && bar.Width < bar.Height && clipped.Left < screen.Left + screen.Width / 2;
        double x = atLeft ? available.Left + gap : available.Right - size - gap;
        double y = atTop ? available.Top + gap : available.Bottom - size - gap;
        return new Rect(Math.Max(available.Left, x), Math.Max(available.Top, y), size, size);
    }

    internal void PlaceByTaskbar()
    {
        if (iconPlacement!=null || moving.IsEnabled || dragPeer != null) return;
        var screen = Forms.Screen.PrimaryScreen;
        if (screen == null) return;
        var handle = new WindowInteropHelper(this).EnsureHandle();
        Rect Convert(System.Drawing.Rectangle r) => new(r.X, r.Y, r.Width, r.Height);
        Rect bar = Rect.Empty;
        var shell = FindWindow("Shell_TrayWnd", null);
        // The auto-hide taskbar rectangle can be just outside the screen.
        if (shell != IntPtr.Zero && GetWindowRect(shell, out var r) && r.Right > r.Left && r.Bottom > r.Top)
        {
            bar = new Rect(r.Left - 2, r.Top - 2, r.Right - r.Left + 4, r.Bottom - r.Top + 4);
            if (Rect.Intersect(bar, Convert(screen.Bounds)).IsEmpty) bar = Rect.Empty;
        }
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (preferred is { } spot && Forms.Screen.AllScreens.FirstOrDefault(s => Convert(s.Bounds).Contains(spot)) is { } monitor)
        {
            var position = ClampPosition(spot, Convert(monitor.WorkingArea), NativeSize(handle, Width * scale));
            PlaceNative(handle, position);
            return;
        }
        var place = Position(Convert(screen.Bounds), Convert(screen.WorkingArea), bar, Width * scale, 10 * scale);
        PlaceNative(handle, place.TopLeft);
    }

    static Size NativeSize(IntPtr handle, double fallback) => GetWindowRect(handle, out var r) && r.Right > r.Left && r.Bottom > r.Top
        ? new Size(r.Right - r.Left, r.Bottom - r.Top) : new Size(fallback, fallback);

    internal static Point ClampPosition(Point p, Rect work, Size size) => new(
        Math.Max(work.Left, Math.Min(p.X, work.Right - size.Width)),
        Math.Max(work.Top, Math.Min(p.Y, work.Bottom - size.Height)));

    static void PlaceNative(IntPtr handle, Point p)
    {
        int x = (int)Math.Round(p.X), y = (int)Math.Round(p.Y);
        if (!GetWindowRect(handle, out var current) || x != current.Left || y != current.Top)
            SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, 0x0015); // no activation, resize or z-order change
    }

    void MoveDown(object sender, MouseButtonEventArgs e)
    {
        var cursor = Forms.Cursor.Position;
        if (!StartMove(new Point(cursor.X, cursor.Y))) return;
        e.Handled = true;
        CaptureMouse();
    }

    internal bool StartMove(Point pointer)
    {
        if (iconPlacement!=null || dragPeer != null || moving.IsEnabled) return false;
        var handle = new WindowInteropHelper(this).Handle;
        if (!GetWindowRect(handle, out var bounds)) return false;
        mouseStart = pointer;
        windowStart = new Point(bounds.Left,bounds.Top);
        moved = false;
        // A non-activating window can lose mouse messages when the pointer
        // outruns the icon. Follow it only after a left press on this window.
        moving.Start();
        return true;
    }

    void TrackMove()
    {
        var cursor = Forms.Cursor.Position;
        ContinueMove(new Point(cursor.X, cursor.Y));
    }

    internal void ContinueMove(Point pointer)
    {
        if (!moving.IsEnabled) return;
        var delta = pointer - mouseStart;
        if (!moved && Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                      Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        moved = true;
        var work = Forms.Screen.FromPoint(new System.Drawing.Point((int)pointer.X, (int)pointer.Y)).WorkingArea;
        var handle = new WindowInteropHelper(this).Handle;
        PlaceNative(handle, ClampPosition(windowStart + delta, new Rect(work.X,work.Y,work.Width,work.Height),
            NativeSize(handle, Width * VisualTreeHelper.GetDpi(this).DpiScaleX)));
    }

    internal void EndMove()
    {
        if (!moving.IsEnabled) return;
        moving.Stop();
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (moved && GetWindowRect(new WindowInteropHelper(this).Handle, out var bounds))
            savePosition(preferred = new Point(bounds.Left,bounds.Top));
    }

    void MoveUp(object sender, MouseButtonEventArgs e)
    {
        if (!moving.IsEnabled) return;
        e.Handled = true;
        TrackMove();
        EndMove();
    }

    void MoveLost(object sender, MouseEventArgs e)
    {
        if (GetAsyncKeyState(Forms.SystemInformation.MouseButtonsSwapped ? 2 : 1) >= 0) EndMove();
    }

    internal void ResetPosition()
    {
        preferred = null;
        PlaceByTaskbar();
        savePosition(null);
    }

    internal Action<ContextMenu>? ExtraOptions;
    internal ContextMenu Options()
    {
        var menu = new ContextMenu { PlacementTarget = Surface, Placement = PlacementMode.MousePoint, FontFamily = FontFamily, FontSize = 14 };
        var resetPosition = new MenuItem { Header = "移回任务栏旁" };
        resetPosition.Click += (_, _) => ResetPosition();
        var close = new MenuItem { Header = "关闭快传浮标", IsEnabled = disable != null };
        close.Click += (_, _) => disable?.Invoke();
        ExtraOptions?.Invoke(menu);
        menu.Items.Add(resetPosition);
        menu.Items.Add(close);
        return menu;
    }

    void ShowOptions(object sender, MouseButtonEventArgs e)
    {
        if (iconPlacement!=null || moving.IsEnabled || dragPeer != null) return;
        e.Handled = true;
        Options().IsOpen = true;
    }

    void Paint(Brush fill, Brush border) { Surface.Background = fill; Surface.BorderBrush = border; }

    void Idle()
    {
        Paint(reporting ? Ready : Brushes.White, reporting ? ActiveEdge : IdleEdge);
        if (reporting) return;
        Heading.Text = "拖入文件快传";
        Caption.Text = "按住左键可移动浮标；拖入文件可快传";
        AutomationPropertiesState(Caption.Text);
    }

    string Check(DragEventArgs e)
    {
        if ((e.AllowedEffects & DragDropEffects.Copy) == 0 || !e.Data.GetDataPresent(DataFormats.FileDrop, false)) return "仅支持拖入本地文件";
        if (dragPeer != peer()) return "配对已变化，请重新拖入";
        return blocked();
    }

    void Over(object sender, DragEventArgs e)
    {
        e.Handled = true; e.Effects = DragDropEffects.None;
        if (moving.IsEnabled) return;
        leaveDelay.Stop();
        if (e.RoutedEvent == DragDrop.PreviewDragEnterEvent) dragPeer = peer();
        if (dragPeer == null) return;
        try
        {
            if(iconPlacement!=null)
            {
                if(!e.Data.GetDataPresent(DataFormats.FileDrop,false)) return;
                Surface.Opacity=1;
            }
            var reason = Check(e);
            Paint(reason == "" ? Ready : Blocked, reason == "" ? ActiveEdge : IdleEdge);
            if (reason == "")
            {
                e.Effects = DragDropEffects.Copy;
                if(targets==null && Choices!=null && !hover.IsEnabled) hover.Start();
            }
        }
        catch (COMException) { Paint(Blocked, IdleEdge); }
    }

    void Leave(object sender, DragEventArgs e)
    {
        e.Handled = true;
        hover.Stop();
        if(targets!=null) leaveDelay.Start();
        else EndDrag();
    }

    void EndDrag()
    {
        hover.Stop();
        leaveDelay.Stop();
        if(targets!=null) targets.IsOpen=false;
        targets=null;
        if(iconPlacement!=null) Surface.Opacity=0;
        dragPeer = null;
        Idle();
    }

    void ExpandTargets()
    {
        hover.Stop();
        if(dragPeer==null || targets!=null || Choices==null || SendTo==null || !IsVisible) return;
        var options=Choices();
        if(options.Length<(iconPlacement==null ? 2 : 1)) return;
        var list=new StackPanel();
        if(iconPlacement!=null)
            list.Children.Add(new TextBlock {Text="松开发送到",Foreground=Brushes.SlateGray,
                FontSize=12,Margin=new Thickness(10,5,10,4),IsHitTestVisible=false});
        foreach(var device in options)
        {
            var row=new Border {Background=Brushes.White,CornerRadius=new CornerRadius(7),Padding=new Thickness(10,8,10,8),
                AllowDrop=true,Child=new TextBlock { Text=device.Caption,TextTrimming=TextTrimming.CharacterEllipsis,
                    FontSize=13,Foreground=device.Online ? ActiveEdge : Brushes.SlateGray,IsHitTestVisible=false }};
            list.Children.Add(row);
            void Highlight(object source,DragEventArgs e)
            {
                leaveDelay.Stop();
                e.Handled=true;
                e.Effects=Check(e)=="" ? DragDropEffects.Copy : DragDropEffects.None;
                row.Background=e.Effects==DragDropEffects.Copy ? Ready : Blocked;
            }
            row.DragEnter+=Highlight;
            row.DragOver+=Highlight;
            row.DragLeave+=(_,_)=>{row.Background=Brushes.White;leaveDelay.Start();};
            row.Drop+=(_,e)=>{
                e.Handled=true;
                e.Effects=DragDropEffects.None;
                try
                {
                    if(Check(e)!="" || !Choices().Any(d=>d.Id==device.Id && d.Name==device.Name))
                    { Status("无法快传","设备已变化，请重新拖入",error:true);return; }
                    if(e.Data.GetData(DataFormats.FileDrop,false) is not string[] files || !ShellMenu.Valid(files))
                    {Status("无法快传","请拖入本地文件或文件夹",error:true);return;}
                    SendTo(files,device.Id);
                    e.Effects=DragDropEffects.Copy;
                }
                catch(Exception) {Status("无法快传","请重新拖入文件",error:true);}
                finally {EndDrag();}
            };
        }
        var scroll=new ScrollViewer {Content=list,MaxHeight=310,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        scroll.PreviewDragOver+=(_,e)=>{
            var y=e.GetPosition(scroll).Y;
            if(y<10) scroll.LineUp();
            else if(y>scroll.ActualHeight-10) scroll.LineDown();
        };
        var frame=new Border {Child=scroll,Padding=new Thickness(4),Background=Brushes.White,Width=238,
            CornerRadius=new CornerRadius(11),BorderBrush=IdleEdge,BorderThickness=new Thickness(1),AllowDrop=true};
        frame.PreviewDragOver+=(_,_)=>leaveDelay.Stop();
        frame.PreviewDragLeave+=(_,_)=>leaveDelay.Start();
        targets=new Popup {PlacementTarget=Surface,Placement=iconPlacement??PlacementMode.Left,Child=frame,StaysOpen=true,
            AllowsTransparency=true,Focusable=false,IsOpen=true};
    }

    void Dropped(object sender, DragEventArgs e)
    {
        e.Handled = true; e.Effects = DragDropEffects.None;
        if (moving.IsEnabled || dragPeer == null) return;
        try
        {
            var reason = Check(e);
            if (reason != "") { Status("无法快传", reason, error:true); return; }
            if (e.Data.GetData(DataFormats.FileDrop, false) is not string[] files || !ShellMenu.Valid(files))
            { Status("无法快传", "请拖入 1 至 256 个本地文件或文件夹", error:true); return; }
            Status("正在检查文件…", $"共 {files.Length} 个文件");
            send(files);
            e.Effects = DragDropEffects.Copy;
        }
        catch (Exception) { Status("无法快传", "请重新选择本地文件", error:true); }
        finally { EndDrag(); }
    }

    internal void Status(string title, string caption, double? progress = null, bool error = false)
    {
        reporting = true;
        Paint(error ? Blocked : Ready, error ? IdleEdge : ActiveEdge);
        Heading.Text = title;
        Caption.Text = caption;
        AutomationPropertiesState(title + "。" + caption);
        Meter.Visibility = progress.HasValue ? Visibility.Visible : Visibility.Collapsed;
        Meter.Value = progress ?? 0;
        reset.Stop(); reset.Start();
    }

    void AutomationPropertiesState(string message) => System.Windows.Automation.AutomationProperties.SetHelpText(this, message);
}
