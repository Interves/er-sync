using Android.Widget;

namespace Berry;

public sealed partial class MainActivity
{
    static string CategoryName(string group) => string.IsNullOrEmpty(group) ? "未分类" : group;

    void OpenCategorySync()
    {
        var panel = Description("分类同步默认开启，可随时暂停。电脑和手机都开启时才会交换分类。两端均已绑定的文件，首次一边已有分组、另一边未分组时会自动补齐；已有不同分组时请在这里选择。\n\n不会修改文件内容、位置、置顶或排序。");
        var sheet = Sheet("分类同步", panel);
        var status = Text("", 14, Blue);
        Put(panel, status, top: 10);
        var toggle = ButtonText("", () => Apply(() => engine.SetCategorySyncAsync(!engine.CategorySyncEnabled)), true);
        Put(panel, toggle, Fill, 48, top: 10);
        var refresh = ButtonText("立即刷新", () => { if (loop != null) _ = Poll(); });
        Put(panel, refresh, Fill, 44, top: 8);
        var entries = Box();
        Put(panel, entries, top: 16);
        var choices = new List<TextView>();
        CategoryConflict[]? shown = null;

        void Apply(Func<Task> change)
        {
            if (stopped || loop == null || editing || pairing || !sheet.IsShowing) return;
            // Run serializes against other UI edits and requests the existing poll when done.
            _ = Run("正在保存分类同步…", change);
        }

        void Choose(CategoryConflict conflict, bool usePc)
        {
            if (stopped || loop == null || editing || pairing || !engine.CategorySyncEnabled) return;
            var source = usePc ? "电脑" : "手机";
            var category = CategoryName(usePc ? conflict.PcGroup : conflict.PhoneGroup);
            Confirm("确认分类", $"将「{conflict.Name}」的分类设为「{category}」（{source}分类）？\n\n只会更新分类，不会修改文件、置顶状态或排序设置。",
                "确认选用" + source + "分类", () => Apply(() => engine.ResolveCategoryAsync(conflict, usePc)));
        }

        static void Enable(TextView button, bool enabled)
        {
            button.Enabled = enabled;
            button.Alpha = enabled ? 1f : 0.5f;
        }

        void Refresh()
        {
            bool enabled = engine.CategorySyncEnabled;
            var hint = engine.CategorySyncStatus;
            status.Text = (enabled ? "本机：已开启" : "本机：已关闭") + (!enabled || string.IsNullOrEmpty(hint) ? "" : "\n" + hint);
            toggle.Text = enabled ? "在本机暂停分类同步" : "在本机启用分类同步";
            Enable(toggle, !editing && !pairing);
            Enable(refresh, enabled && peer != null && !editing && !pairing && !polling);
            var conflicts = engine.CategoryConflicts;
            if (shown == null || !shown.SequenceEqual(conflicts))
            {
                shown = conflicts;
                entries.RemoveAllViews();
                choices.Clear();
                Put(entries, Text(conflicts.Length == 0 ? "没有待处理的分类冲突" : $"待处理的分类冲突（{conflicts.Length}）", 15, Ink, true));
                foreach (var conflict in conflicts)
                {
                    var card = Box();
                    card.Background = Round(Paper);
                    card.SetPadding(D(12), D(10), D(12), D(12));
                    Put(entries, card, top: 10);
                    Put(card, Text(conflict.Name, 15, Ink, true));
                    Put(card, Text("电脑分类：" + CategoryName(conflict.PcGroup), 14, Sub), top: 6);
                    Put(card, Text("手机分类：" + CategoryName(conflict.PhoneGroup), 14, Sub));
                    var actions = Box(true);
                    Put(card, actions, top: 8);
                    var pc = ButtonText("选用电脑分类", () => Choose(conflict, usePc: true));
                    var phone = ButtonText("选用手机分类", () => Choose(conflict, usePc: false));
                    choices.Add(pc);
                    choices.Add(phone);
                    Put(actions, pc, 0, 48, 1);
                    Put(actions, phone, 0, 48, 1, left: 6);
                }
            }
            foreach (var choice in choices) Enable(choice, enabled && toggle.Enabled);
        }

        async Task Watch()
        {
            while (!stopped && sheet.IsShowing)
            {
                if (loop != null) Refresh();
                await Task.Delay(400);
            }
        }
        Refresh();
        _ = Watch();
    }
}
