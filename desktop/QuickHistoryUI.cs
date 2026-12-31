using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Berry;

public partial class MainWindow
{
    void OpenHistory()
    {
        var history = engine.Quick.History;
        var items = history.Items;
        var index = new HistorySearch(items);
        var sheet = new Sheet(this, "快传历史") { Width = 550 };
        if (items.Length > 0) sheet.Note($"最近 {items.Length} 条记录中，" + QuickHistory.Totals(items, FileView.Size));
        if (history.StorageError) sheet.Note("本机记录读写失败，部分记录可能未保存。");
        var search=sheet.Add(new TextBox {Padding=new Thickness(10,8,10,8),Margin=new Thickness(0,8,0,2),
            BorderBrush=(Brush)FindResource("Line"),ToolTip="按文件名、设备、日期或类型搜索"});
        var status=sheet.Note("搜索文件名、设备、日期或类型，例如「办公 昨天 图片」");
        var actions=sheet.Add(new DockPanel {Margin=new Thickness(0,4,0,4)});
        var pictures=new Button {Content="最近图片",Style=(Style)FindResource("Action")};
        pictures.Click+=(_,_)=>{sheet.Close();ShowRecentPictures();};
        actions.Children.Add(pictures);
        if (items.Length != 0 || history.StorageError)
        {
            var clear=new Button {Content="清空记录",Style=(Style)FindResource("Plain"),
                HorizontalAlignment=HorizontalAlignment.Right,ToolTip="仅删除本机记录，保留文件"};
            clear.Click+=(_,_)=>{
                if (MessageBox.Show(sheet, "清空本机全部快传记录？不会删除文件，也不会影响另一台设备。",
                    App.DisplayName + " · 清空快传历史", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                try { history.Clear(); sheet.Close(); Report("已清空本机快传记录，文件已保留。"); }
                catch (Exception ex) { MessageBox.Show(sheet, ex.Message, "无法清空快传历史"); }
            };
            actions.Children.Add(clear);
        }
        if(items.Length==0) sheet.Note("暂无快传记录。");
        var list = sheet.Add(new StackPanel());
        var more = sheet.Command("显示更多", stay: true);
        int start = 0;
        void More()
        {
            foreach (var item in items.Skip(start).Take(30))
                list.Children.Add(HistoryButton(sheet, item));
            start = list.Children.Count;
            more.Visibility = start < items.Length ? Visibility.Visible : Visibility.Collapsed;
        }
        search.TextChanged+=(_,_)=>{
            items=index.Filter(search.Text);
            status.Text=$"找到 {items.Length} 条";
            list.Children.Clear();start=0;More();
        };
        more.Click += (_, _) => More();
        More();
        sheet.ShowDialog();
    }

    static string HistoryCaption(QuickRecord item) =>
        $"{item.Label}   ·   {FileView.Size(item.Size)}   ·   {item.Utc.ToLocalTime():yyyy/MM/dd HH:mm:ss}";

    Button HistoryButton(Sheet sheet, QuickRecord item)
    {
        var row = new DockPanel();
        row.Children.Add(new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(8), Margin = new Thickness(0,0,12,0),
            Background = (Brush)FindResource("Pale"),
            Child = new TextBlock { Style = (Style)FindResource("Glyph"), Text = item.Incoming ? "\uE896" : "\uE724",
                HorizontalAlignment = HorizontalAlignment.Center, Foreground = (Brush)FindResource("Blue") }
        });
        var stamp = item.Utc.ToLocalTime();
        var time = new TextBlock { Style = (Style)FindResource("Small"), Margin = new Thickness(10,0,0,0),
            Text = stamp.ToString(stamp.Date == DateTime.Today ? "HH:mm" : "yyyy/MM/dd HH:mm") };
        DockPanel.SetDock(time, Dock.Right);
        row.Children.Add(time);
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = item.Name, FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = item.Label + "   ·   " + FileView.Size(item.Size),
            Style = (Style)FindResource("Small"), Margin = new Thickness(0,3,0,0) });
        row.Children.Add(text);
        var button = new Button { Content = row, Padding = new Thickness(12,8,12,8), MinHeight = 56,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0,6,0,0),
            ToolTip = item.Name + "\n" + HistoryCaption(item) };
        if (item.LocalPath != "") button.ContextMenu = FileLocationMenu(item.LocalPath);
        button.Click += (_, _) => HistoryDetails(sheet, item);
        return button;
    }

    void HistoryDetails(Sheet parent, QuickRecord item)
    {
        var detail = new Sheet(parent, "快传详情");
        detail.Card(item.Incoming ? "接收文件" : "发送文件", item.Name, HistoryCaption(item));
        if (item.Stats.Milliseconds > 0) detail.Note(item.Stats.Summary(FileView.Size));
        var path = item.LocalPath;
        if (path.Length == 0) detail.Note("本次快传未保存本地文件。");
        else
        {
            detail.Note(path);
            var row = new Row { Name = item.Name, LocalPath = path, LocalBound = true };
            if (!File.Exists(path)) detail.Note("文件可能已移动或删除，无法访问原位置。");
            else
            {
                if(engine.Quick.Cache?.Owns(path)==true)
                    detail.Command("永久保留",()=>{ parent.Close();KeepPicture(path); });
                if (PicturePath(path)) detail.Command("预览 / 复制图片", () => PreviewSavedPicture(detail, path), stay: true);
                if (CanOpen(row)) detail.Command("打开文件", () => Open(row, false));
                detail.Command("打开所在文件夹", () => Open(row, true));
                detail.Command(item.Incoming ? "发送到当前设备" : "重新发送", () =>
                {
                    parent.Close();
                    if (ReadyToSend() && Confirm($"将「{item.Name}」的当前版本快传给「{Destination}」？\n\n不会建立同步绑定。"))
                        _ = SendQuick([path]);
                }, primary: true);
            }
        }
        detail.Command("返回");
        detail.ShowDialog();
    }
}
