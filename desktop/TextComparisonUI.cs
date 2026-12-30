using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Berry;

public partial class MainWindow
{
    static bool CanCompare(Row row) => row.LocalBound && row.RemoteBound && !row.Queued &&
        TextCompare.IsTxt(row.PcName) && TextCompare.IsTxt(row.PhoneName);

    void ShowComparison(Window owner, Row row)
    {
        string reason = engine.Compare.Check(row);
        if (reason != "") { MessageBox.Show(owner, reason, App.DisplayName + " · TXT 对比"); return; }
        var sheet = new Sheet(owner, "TXT 内容对比") { Width = Math.Min(SystemParameters.WorkArea.Width - 32, 870) };
        sheet.Note(row.PcName == row.PhoneName ? row.Name : $"电脑：{row.PcName}　手机：{row.PhoneName}");
        var state = sheet.Note("正在获取两端快照，请保持手机在线…");
        var body = sheet.Add(new StackPanel());
        var close = sheet.Command("取消对比");
        using var cancel = new CancellationTokenSource();
        sheet.Closed += (_, _) => cancel.Cancel();
        sheet.Loaded += async (_, _) =>
        {
            try
            {
                var result = await engine.Compare.RequestAsync(row, cancel.Token);
                if (cancel.IsCancellationRequested) return;
                state.Text = $"电脑 {result.PcCount:N0} 字 · {result.PcEncoding}　　 手机 {result.PhoneCount:N0} 字 · {result.PhoneEncoding}　（不计空白）";
                RenderComparison(body, result);
            }
            catch (OperationCanceledException) { if (!cancel.IsCancellationRequested) state.Text = "对比已取消。"; }
            catch (Exception ex) { if (!cancel.IsCancellationRequested) state.Text = ex.Message; }
            if (!cancel.IsCancellationRequested) close.Content = "返回";
        };
        sheet.ShowDialog();
    }

    void RenderComparison(StackPanel body, TextComparison result)
    {
        var changes = result.Changes;
        TextBlock Caption() => new() { Margin = new Thickness(2, 7, 2, 7), TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)FindResource("Sub"), FontSize = 13 };
        var info = Caption();
        info.Text = changes.Length == 0 ? "文本一致。编码、BOM 或换行格式不同仍可能导致文件冲突。" :
            "只读快照，不会覆盖文件。已有自动同步设置仍生效。" + (result.Truncated ? "  内容较长，仅展示部分差异。" : "");
        body.Children.Add(info);
        if (changes.Length == 0) return;
        var nav = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
        var prev = new Button { Content = "上一处" };
        var next = new Button { Content = "下一处" };
        var number = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
        DockPanel.SetDock(next, Dock.Right);
        nav.Children.Add(prev); nav.Children.Add(next); nav.Children.Add(number);
        body.Children.Add(nav);
        var before = Caption(); var after = Caption();
        body.Children.Add(before);
        var columns = new UniformGrid { Columns = 2 };
        body.Children.Add(columns);
        body.Children.Add(after);
        var left = Column("#FFF0F2", "#A42E4B");
        var right = Column("#E3F7F0", "#09674E");
        Action<string,string> Column(string background, string color)
        {
            var stack = new StackPanel();
            var title = new TextBlock { FontWeight = FontWeights.SemiBold, Foreground = (Brush)new BrushConverter().ConvertFromString(color)! };
            stack.Children.Add(title);
            var text = new TextBox { IsReadOnly = true, IsUndoEnabled = false, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                MaxHeight = Math.Min(270, SystemParameters.WorkArea.Height * .35), Margin = new Thickness(0, 10, 0, 0), FontSize = 15 };
            stack.Children.Add(text);
            columns.Children.Add(new Border { CornerRadius = new CornerRadius(10), Background = (Brush)new BrushConverter().ConvertFromString(background)!,
                Margin = new Thickness(2), Padding = new Thickness(14), Child = stack });
            return (label, content) => { title.Text = label; text.Text = content == "" ? "（无此段）" : content; text.ScrollToHome(); };
        }
        int index = 0;
        void Update(int i)
        {
            var change = changes[index = i];
            prev.IsEnabled = i != 0; next.IsEnabled = i + 1 < changes.Length;
            number.Text = $"差异 {i+1} / {changes.Length}";
            before.Text = change.Before; after.Text = change.After;
            left($"电脑 · 第 {change.PcLine:N0} 行", change.PcText);
            right($"手机 · 第 {change.PhoneLine:N0} 行", change.PhoneText);
        }
        prev.Click += (_, _) => Update(index - 1);
        next.Click += (_, _) => Update(index + 1);
        Update(0);
    }
}
