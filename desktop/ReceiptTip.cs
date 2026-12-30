using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace Berry;

public partial class MainWindow
{
    ReceiptTip? receiptTip;

    void ShowReceiptTip(string text,string device="",string? path=null)
    {
        if (closing || IsActive || !ReceiveFor(device).Notify) return;
        (receiptTip ??= new ReceiptTip(Brand.Source)).Show(text,corner,null,
            path==null ? null : ()=>LocateQuick(path));
    }

    void Brief(string text)
    {
        if (!closing && !string.IsNullOrWhiteSpace(text))
            (receiptTip ??= new ReceiptTip(Brand.Source)).Show(text, corner);
    }

    void Attention(string text)
    {
        if (!closing) (receiptTip ??= new ReceiptTip(Brand.Source)).Show(text, corner, RestoreWindow);
    }

    // Keep actionable prompts visible when a routine update arrives in the same tick.
    sealed class ReceiptTip
    {
        readonly TextBlock label = new()
        {
            FontFamily = new FontFamily("Microsoft YaHei UI, Microsoft YaHei, Segoe UI"),
            MaxWidth = 300, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13, Foreground = new SolidColorBrush(Color.FromRgb(24,65,133)), VerticalAlignment = VerticalAlignment.Center
        };
        readonly Popup popup = new()
        {
            Placement = PlacementMode.Absolute, AllowsTransparency = true,
            StaysOpen = true, IsHitTestVisible = false, Focusable = false
        };
        readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(1350) };

        Action? open, locate;
        Window? avoid;

        public ReceiptTip(ImageSource logo)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            var mark = new Image
            {
                Source = logo, Width = 18, Height = 18, Margin = new Thickness(0,0,7,0),
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(mark, BitmapScalingMode.HighQuality);
            line.Children.Add(mark);
            line.Children.Add(label);
            var frame = new Border
            {
                Child = line, Padding = new Thickness(10,7,12,7), CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush(Color.FromRgb(225,241,255)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(156,201,250)),
                BorderThickness = new Thickness(1), UseLayoutRounding = true
            };
            popup.Child = frame;
            frame.SizeChanged += (_,e) => { if (popup.IsOpen) Position(e.NewSize); };
            popup.Child.MouseLeftButtonUp += (_,e) =>
            {
                if(open==null) return;
                var action = open;
                e.Handled = true;
                Close();
                action?.Invoke();
            };
            popup.Child.MouseRightButtonUp+=(_,e)=>
            {
                if(locate==null) return;
                var action=locate;
                e.Handled=true;
                Close();
                action();
            };
            timer.Tick += (_,_) => Close();
        }

        public void Show(string text, Window? floating, Action? action = null, Action? reveal = null)
        {
            if (open != null && action == null) return;
            timer.Stop();
            bool interactive = action != null || reveal!=null;
            locate=reveal;
            if (popup.IsHitTestVisible != interactive) popup.IsOpen = false;
            open = action;
            popup.IsHitTestVisible = interactive;
            ((Border)popup.Child).Cursor = interactive ? System.Windows.Input.Cursors.Hand : null;
            avoid = floating;
            label.Text = text.Replace('\r',' ').Replace('\n',' ').Trim();
            timer.Interval = TimeSpan.FromMilliseconds(action != null ? 4000 : reveal!=null ? 1900 : 1050);
            popup.Child.Measure(SystemParameters.WorkArea.Size);
            Position(popup.Child.DesiredSize);
            popup.IsOpen = true;
            timer.Start();
        }

        // AbsolutePoint can flip to the left of its anchor on right-aligned menu systems.
        void Position(Size size)
        {
            var area = SystemParameters.WorkArea;
            var floating = avoid;
            var bounds = new Rect(area.Right - size.Width - 10, area.Bottom - size.Height - 10, size.Width, size.Height);
            if (floating is { IsVisible: true } && bounds.IntersectsWith(
                new Rect(floating.Left, floating.Top, floating.ActualWidth, floating.ActualHeight)))
                bounds.Y = floating.Top - size.Height - 10;
            popup.HorizontalOffset = bounds.X;
            popup.VerticalOffset = bounds.Y;
        }

        public void Close()
        {
            timer.Stop();
            open = locate = null;
            avoid = null;
            popup.IsOpen = false;
        }
    }
}
