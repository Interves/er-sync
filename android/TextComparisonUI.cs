using Android.Graphics;
using Android.Views;
using Android.Widget;

namespace Berry;

public sealed partial class MainActivity
{
    void AddComparison(LinearLayout panel, Row row)
    {
        if (row.LocalBound && row.RemoteBound && !row.Queued && TextCompare.IsTxt(row.PcName) && TextCompare.IsTxt(row.PhoneName))
            Put(panel, ButtonText("对比 TXT 内容", () => ShowComparison(row)), Fill, 48, top: 10);
    }

    async void ShowComparison(Row row)
    {
        if (stopped || loop == null) return;
        string reason = engine.Compare.Check(row);
        if (reason != "") { Notice(reason); return; }
        var panel = Box();
        var status = Text("正在获取两端快照…", 14, Sub);
        Put(panel, status);
        var dialog = Sheet("TXT 内容对比", panel);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(loop.Token);
        void Dismiss(object? sender, EventArgs e) => cancel.Cancel();
        dialog.DismissEvent += Dismiss;
        try
        {
            var task = engine.Compare.RequestAsync(row, cancel.Token);
            if (!task.IsCompleted) _ = Poll();
            var result = await task;
            if (cancel.IsCancellationRequested || stopped || !dialog.IsShowing) return;
            status.Text = $"电脑 {result.PcCount:N0} 字 · {result.PcEncoding}\n手机 {result.PhoneCount:N0} 字 · {result.PhoneEncoding}";
            Put(panel, Text("字数不计空白。只读快照，原有自动同步设置仍生效。" + (result.Truncated ? "内容较长，仅展示部分差异。" : ""), 12, Sub), top: 6);
            if (result.Changes.Length == 0)
                Put(panel, Text("文本一致。编码、BOM 或换行格式不同仍可能导致文件冲突。", 14, Green), top: 12);
            else RenderComparison(panel, result.Changes);
            Option(panel, dialog, "返回", () => { });
        }
        catch (OperationCanceledException) { if (dialog.IsShowing) dialog.Dismiss(); }
        catch (Exception ex) { if (!stopped && dialog.IsShowing) status.Text = ex.Message; }
        finally { dialog.DismissEvent -= Dismiss; }
    }

    void RenderComparison(LinearLayout panel, TextChange[] changes)
    {
        int index = 0;
        var nav = Box(true);
        var number = Text("", 13, Ink, true, GravityFlags.Center);
        var content = Box();
        TextView prev = null!, next = null!;
        prev = ButtonText("上一处", () => Update(index - 1));
        next = ButtonText("下一处", () => Update(index + 1));
        Put(nav, prev, 0, 42, 1); Put(nav, number, 0, 42, 1); Put(nav, next, 0, 42, 1);
        Put(panel, nav, top: 12);
        Put(panel, content, top: 6);
        void Side(string name, string text, Color label, string background)
        {
            var card = Box();
            card.SetPadding(D(12), D(10), D(12), D(10));
            card.Background = Round(Color.ParseColor(background), 10);
            Put(card, Text(name, 13, label, true));
            var value = Text(text == "" ? "（无此段）" : text, 15, Ink);
            value.SetTextIsSelectable(true);
            Put(card, value, top: 6);
            Put(content, card, top: 8);
        }
        void Update(int i)
        {
            if (i < 0 || i >= changes.Length) return;
            var change = changes[index = i];
            prev.Enabled = i > 0; next.Enabled = i + 1 < changes.Length;
            prev.Alpha = prev.Enabled ? 1f : .45f; next.Alpha = next.Enabled ? 1f : .45f;
            number.Text = $"{i+1} / {changes.Length}";
            content.RemoveAllViews();
            if (change.Before.Length > 0) Put(content, Text(change.Before, 13, Sub), top: 8);
            Side($"电脑 · 第 {change.PcLine:N0} 行", change.PcText, Red, "#FFF0F2");
            Side($"手机 · 第 {change.PhoneLine:N0} 行", change.PhoneText, Green, "#E3F7F0");
            if (change.After.Length > 0) Put(content, Text(change.After, 13, Sub), top: 8);
        }
        Update(0);
    }
}
