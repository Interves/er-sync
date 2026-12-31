using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Berry;

public partial class MainWindow
{
    void OnQuickSend(object sender, RoutedEventArgs e)
    {
        var sheet = new Sheet(this, "文件快传") { Width = 508, AllowDrop = true };
        var blue = (Brush)FindResource("Blue");
        void Leave(Action action)
        {
            sheet.Close();
            action();
        }

        Button Link(string caption, Action action)
        {
            var link = new Button { Content = caption, Style = (Style)FindResource("Plain"),
                Foreground = blue, FontSize = 13, Padding = new Thickness(6,4,6,4) };
            link.Click += (_, _) => Leave(action);
            return link;
        }

        var destination = sheet.Add(new DockPanel());
        var settings = Link("快传设置", TransferSettings);
        DockPanel.SetDock(settings, Dock.Right);
        destination.Children.Add(settings);
        var deviceText = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        var device = new Button { Content = deviceText, Style = (Style)FindResource("Plain"),
            HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(0,4,6,4) };
        destination.Children.Add(device);
        void ChooseTarget(object sender, RoutedEventArgs args)
        {
            var targets = Targets();
            if (targets.Length == 0) { Leave(() => PickDevice()); return; }
            var menu = new ContextMenu { PlacementTarget = device, Placement = PlacementMode.Bottom };
            menu.Items.Add(new MenuItem { Header = "切换默认发送设备", IsEnabled = false });
            foreach (var target in targets)
            {
                var choice = new MenuItem { Header = target.Caption, IsChecked = target.Current };
                choice.Click += (_, _) => { ChooseDevice(target.Id); Refresh(); };
                menu.Items.Add(choice);
            }
            menu.IsOpen = true;
        }

        var area = sheet.Add(new Grid { Margin = new Thickness(0,10,0,4) });
        var actions = new UniformGrid { Rows = 1 };
        area.Children.Add(actions);
        Button SendAction(string glyph, string label, Action action, bool primary = false)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new TextBlock { Text = glyph, Style = (Style)FindResource("Glyph"),
                Margin = new Thickness(0,0,7,0) });
            content.Children.Add(new TextBlock { Text = label });
            var button = new Button { Content = content, MinHeight = 42, Padding = new Thickness(6),
                Margin = new Thickness(actions.Children.Count == 0 ? 0 : 8,0,0,0) };
            if (primary) button.Style = (Style)FindResource("Primary");
            button.Click += (_, _) => Leave(action);
            actions.Children.Add(button);
            return button;
        }
        var files = SendAction("\uE8E5", "选择文件", () => ChooseQuickFiles(Devices.Selected), true);
        var folder = SendAction("\uE8DA", "发送文件夹", ChooseFolder);
        folder.ToolTip = "打包成 ZIP 快传，保留文件夹结构";
        var pictures = SendAction("\uEB9F", "最近图片", () => ShowRecentPictures());
        ToolTipService.SetShowOnDisabled(pictures, true);
        var warning = sheet.Note("");
        var dropText = new TextBlock { Foreground = blue, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var drop = new Border { Child = dropText, CornerRadius = new CornerRadius(8), BorderBrush = blue,
            Background = (Brush)FindResource("Pale"), BorderThickness = new Thickness(1), Padding = new Thickness(12,0,12,0),
            Visibility = Visibility.Hidden, IsHitTestVisible = false };
        area.Children.Add(drop);

        // Reuse the task cards on the main window so auto-accept and manual review stay in sync.
        Button TaskButton()
        {
            var button = sheet.Add(new Button { Style = (Style)FindResource("Action"),
                Margin = new Thickness(0,8,0,0), HorizontalContentAlignment = HorizontalAlignment.Stretch });
            button.Click += (_, _) => { if (button.Tag is QuickCard card) Leave(() => OpenQuickCard(card)); };
            return button;
        }
        var receiving = TaskButton();
        var sending = TaskButton();
        var heading = sheet.Add(new DockPanel { Margin = new Thickness(0,12,0,0) });
        var more = Link("查看全部  ›", OpenHistory);
        DockPanel.SetDock(more, Dock.Right);
        heading.Children.Add(more);
        heading.Children.Add(new TextBlock { Text = "快传历史", FontSize = 15, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center });
        var recent = sheet.Add(new StackPanel());
        int revision = -1;

        void TaskState(Button button, ContentControl strip)
        {
            var card = strip.Content as QuickCard;
            if (card is not { Job.Finished: false }) card = null;
            button.Visibility = card == null ? Visibility.Collapsed : Visibility.Visible;
            if (button.Tag == card) return;
            button.Tag = card;
            if (card == null) { button.Content = button.ToolTip = null; return; }
            var row = new DockPanel();
            var action = new TextBlock { Text = card.Action + "  ›", Margin = new Thickness(10,0,0,0) };
            DockPanel.SetDock(action, Dock.Right);
            row.Children.Add(action);
            row.Children.Add(new TextBlock { Text = card.Heading + "  ·  " +
                (card.Job.State == QuickState.Transferring ? FileView.Size((long)card.Job.Speed) + "/s  ·  " : "") + card.Job.Files[0].Name,
                TextTrimming = TextTrimming.CharacterEllipsis });
            button.Content = row;
            button.ToolTip = card.Summary;
        }

        void Refresh()
        {
            var name = Destination;
            string reason = engine.Quick.Restriction;
            bool switchable = name == "" || Devices.HasPeers;
            device.IsHitTestVisible = device.Focusable = switchable;
            device.Foreground = switchable ? blue : (Brush)FindResource("Sub");
            deviceText.Text = name == "" ? (Devices.HasPeers ? "选择发送设备" : "连接设备") :
                "发往 " + name + (IsOnline(Devices.Selected) ? "  ·  在线" : "  ·  离线") + (switchable ? "  ▾" : "");
            device.ToolTip = name != "" && switchable ? deviceText.Text + "\n点击切换默认发送设备" : deviceText.Text;
            files.IsEnabled = folder.IsEnabled = name != "" && reason == "" && !preparingQuick;
            warning.Text = name == "" ? "" : preparingQuick ? "正在准备快传文件…" : reason;
            warning.Visibility = warning.Text == "" ? Visibility.Collapsed : Visibility.Visible;
            TaskState(receiving, QuickIn);
            TaskState(sending, QuickOut);
            if (engine.Quick.History.Changes(ref revision) is not { } items) return;
            recent.Children.Clear();
            pictures.IsEnabled = items.Any(i => i.Incoming && i.State == QuickState.Completed && ImageCache.Image(i.Name));
            pictures.ToolTip = pictures.IsEnabled ? "查看最近接收的图片，点选复制" : "暂无接收的图片";
            if (items.Length == 0)
                recent.Children.Add(new TextBlock { Text = engine.Quick.History.StorageError ? "暂时无法读取快传历史" : "暂无收发记录",
                    Style = (Style)FindResource("Small"),
                    HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0,20,0,16) });
            foreach (var item in items.Take(4)) recent.Children.Add(HistoryButton(sheet, item));
        }

        void DragOverPanel(object source, DragEventArgs args)
        {
            bool allowed = files.IsEnabled && args.Data.GetDataPresent(DataFormats.FileDrop);
            dropText.Text = "松开鼠标，快传到" + Destination;
            drop.Visibility = allowed ? Visibility.Visible : Visibility.Hidden;
            args.Effects = allowed ? DragDropEffects.Copy : DragDropEffects.None;
            args.Handled = true;
        }
        sheet.PreviewDragEnter += DragOverPanel;
        sheet.PreviewDragOver += DragOverPanel;
        sheet.PreviewDragLeave += (_,_) => drop.Visibility = Visibility.Hidden;
        sheet.PreviewDrop += (_,args) =>
        {
            drop.Visibility = Visibility.Hidden;
            args.Handled = true;
            args.Effects = DragDropEffects.None;
            if (!files.IsEnabled || args.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
            args.Effects = DragDropEffects.Copy;
            Leave(() => _ = SendQuick(paths));
        };
        void TickPanel(object? _, EventArgs args) => Refresh();
        device.Click += ChooseTarget;
        Refresh();
        pulse.Tick += TickPanel;
        sheet.Closed += (_,_) => pulse.Tick -= TickPanel;
        sheet.ShowDialog();
    }
}
