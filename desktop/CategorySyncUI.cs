using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace Berry;

public partial class MainWindow
{
    bool categorySyncApplying;

    static string CategoryName(string group) => string.IsNullOrEmpty(group) ? "未分类" : group;

    void OpenCategorySync()
    {
        var sheet = new Sheet(this, "分类同步");
        sheet.Note("分类同步默认开启。电脑和手机都开启时才会交换分类；暂停会保留已有分类，并在重启后继续暂停。");
        sheet.Note("只同步分类名称和两端均已绑定文件的分类归属，不修改文件内容或位置，也不改变本机的置顶及排序设置。");
        sheet.Note("首次一边已有分类、另一边未分类时会自动补齐。两端已有不同分类时，请在下方选择。");
        var status = sheet.Note("");
        var feedback = sheet.Note("");
        var toggle = sheet.Command("", primary: true, stay: true);
        var entries = sheet.Add(new StackPanel { Margin = new Thickness(0, 16, 0, 0) });
        sheet.Command("完成");
        CategoryConflict[]? shown = null;
        toggle.Click += (_, _) => _ = Apply(() => engine.SetCategorySyncAsync(!engine.CategorySyncEnabled));

        async Task Apply(Func<Task> change)
        {
            if (closing || busy || categorySyncApplying) return;
            categorySyncApplying = true;
            feedback.Text = "正在保存…";
            Refresh();
            try { await change(); feedback.Text = ""; }
            catch (Exception ex)
            {
                feedback.Text = "未能保存：" + ex.Message;
                if (!sheet.IsVisible && !closing) Report(feedback.Text);
            }
            finally
            {
                categorySyncApplying = false;
                if (sheet.IsVisible) Refresh();
            }
        }

        void Choose(CategoryConflict conflict, bool usePc)
        {
            if (!entries.IsEnabled || !engine.CategorySyncEnabled) return;
            var source = usePc ? "电脑" : "手机";
            var category = CategoryName(usePc ? conflict.PcGroup : conflict.PhoneGroup);
            if (MessageBox.Show(sheet, $"将「{conflict.Name}」的分类设为「{category}」（{source}分类）？\n\n只会更新分类，不会修改文件、置顶状态或排序设置。",
                "确认分类", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
                _ = Apply(() => engine.ResolveCategoryAsync(conflict, usePc));
        }

        void Refresh()
        {
            bool enabled = engine.CategorySyncEnabled;
            var hint = engine.CategorySyncStatus;
            status.Text = (enabled ? "本机：已开启" : "本机：已关闭") + (!enabled || string.IsNullOrEmpty(hint) ? "" : "\n" + hint);
            toggle.Content = enabled ? "在本机暂停分类同步" : "在本机启用分类同步";
            toggle.IsEnabled = !closing && !busy && !categorySyncApplying;
            entries.IsEnabled = enabled && toggle.IsEnabled;
            var conflicts = engine.CategoryConflicts;
            if (shown != null && shown.SequenceEqual(conflicts)) return;
            shown = conflicts;
            entries.Children.Clear();
            entries.Children.Add(new TextBlock
            {
                Text = conflicts.Length == 0 ? "没有待处理的分类冲突" : $"待处理的分类冲突（{conflicts.Length}）",
                FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4)
            });
            foreach (var conflict in conflicts)
            {
                var card = new StackPanel();
                card.Children.Add(new TextBlock { Text = conflict.Name, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold });
                card.Children.Add(new TextBlock { Text = "电脑分类：" + CategoryName(conflict.PcGroup), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
                card.Children.Add(new TextBlock { Text = "手机分类：" + CategoryName(conflict.PhoneGroup), TextWrapping = TextWrapping.Wrap });
                var actions = new UniformGrid { Columns = 2, Margin = new Thickness(0, 8, 0, 0) };
                var pc = new Button { Content = "选用电脑分类", MinHeight = 34, Margin = new Thickness(0, 0, 3, 0) };
                var phone = new Button { Content = "选用手机分类", MinHeight = 34, Margin = new Thickness(3, 0, 0, 0) };
                pc.Click += (_, _) => Choose(conflict, usePc: true);
                phone.Click += (_, _) => Choose(conflict, usePc: false);
                actions.Children.Add(pc);
                actions.Children.Add(phone);
                card.Children.Add(actions);
                entries.Children.Add(new Border { Child = card, Background = Brushes.White, CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12), Margin = new Thickness(0, 6, 0, 0) });
            }
        }

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) => Refresh();
        try { Refresh(); timer.Start(); sheet.ShowDialog(); }
        finally { timer.Stop(); }
    }
}
