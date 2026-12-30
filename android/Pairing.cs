using Android.App;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Widget;
using Android.Views;
using Android.Text;
using LL = Android.Widget.LinearLayout;

namespace Berry;

public sealed partial class MainActivity
{
    readonly HashSet<Dialog> dialogs = [];

    Dialog Sheet(string title, LL content)
    {
        var dialog = new Dialog(this);
        dialog.RequestWindowFeature((int)WindowFeatures.NoTitle);
        var panel = Box();
        panel.Background = Round(White, 22);
        panel.SetPadding(D(20), D(12), D(20), D(20));
        var head = Box(true);
        var heading = Text(title, 19, Ink, true);
        Ellipsis(heading, 2);
        Put(head, heading, 0, Wrap, 1);
        var close = ButtonText("×", dialog.Dismiss);
        close.ContentDescription = "关闭";
        close.TextSize = 22;
        ButtonStyle(close, White, Sub);
        Put(head, close, 44, 44);
        head.SetGravity(GravityFlags.CenterVertical);
        Put(panel, head);
        var scroll = new ScrollView(this);
        scroll.AddView(content);
        Put(panel, scroll, top: 10);
        dialog.SetContentView(panel);
        dialog.Window!.SetBackgroundDrawable(new ColorDrawable(Color.Transparent));
        dialog.Window.SetSoftInputMode(SoftInput.AdjustResize);
        dialog.DismissEvent += (_, _) => dialogs.Remove(dialog);
        dialogs.Add(dialog);
        dialog.Show();
        int available = root.Width > 0 ? root.Width : Resources!.DisplayMetrics!.WidthPixels;
        dialog.Window.SetLayout(Math.Min(D(480), available - D(32)), Wrap);
        return dialog;
    }

    void Option(LL content, Dialog dialog, string label, Action execute, bool primary = false, bool danger = false)
    {
        var btn = ButtonText(label, () => { dialog.Dismiss(); execute(); }, primary);
        if (danger) ButtonStyle(btn, Color.ParseColor("#FFF0F3"), Red);
        Put(content, btn, Fill, 48, top: 10);
    }

    LL Description(string message)
    {
        var panel = Box();
        var text = Text(message, 15, Sub);
        text.SetLineSpacing(D(3), 1);
        Put(panel, text);
        return panel;
    }

    void Notice(string message) => Toast.MakeText(this, message, ToastLength.Short)!.Show();

    void Problem(string title, string message)
    {
        var panel = Description(message);
        var dialog = Sheet(title, panel);
        Option(panel, dialog, "知道了", () => { });
    }

    void Confirm(string title, string message, string yes, Action execute, bool danger = false)
    {
        var panel = Description(message);
        var dialog = Sheet(title, panel);
        Option(panel, dialog, yes, execute, true, danger);
        Option(panel, dialog, "取消", () => { });
    }

    void Devices()
    {
        if (pairing) { Notice("正在配对，请稍候"); return; }
        if (peer == null)
        {
            var guide = Description("请在同一局域网打开电脑版 ErSync，显示配对二维码。只连接你信任的电脑。" +
                (connectionError == "" ? "" : "\n\n" + connectionError));
            var pair = Sheet("连接电脑", guide);
            Option(guide, pair, "扫码配对", ScanPair, true);
            Option(guide, pair, "输入配对码", EnterCode);
            return;
        }
        string status = Connected ? $"已连接 · 上次检查 {lastCheck:HH:mm:ss}" : session.ConnectionStatus;
        if (Connected && engine.Compatibility != "") status += "\n" + engine.Compatibility;
        string interval = session.Background ? "后台运行已开启，每 5 秒检查一次。" : "应用在前台时，每 5 秒检查一次文件变化。";
        var panel = Description($"{peer.Host}\n{status}\n\n{(connectionError == "" ? interval : connectionError)}");
        var dialog = Sheet("我的电脑", panel);
        Option(panel, dialog, "立即检查", () => _ = Run("正在检查文件…", engine.RefreshAsync), true);
        if (engine.Rows.Any(r => r.Status == Status.Paused && r.LocalBound))
            Option(panel, dialog, "恢复同步列表", () => ResumeFiles());
        Option(panel, dialog, "解除配对", () =>
        {
            if (readingShare || engine.Quick.Incoming is { Finished:false } || engine.Quick.Outgoing is { Finished:false })
            { Notice("请先完成或取消快传"); return; }
            var body = Description("保留本机列表、分类、历史备份和快传记录。此电脑的自动同步、分类同步和自动接收将关闭，其他互传设备仍保留。两端原文件都不会删除。");
            var confirm = Sheet("解除电脑配对？", body);
            var clear = new CheckBox(this) { Text = "同时清空本机同步列表（将失去备份入口）" };
            clear.SetTextColor(Ink);
            Put(body, clear, top:10);
            Option(body, confirm, "解除配对", () => Forget(clear.Checked), danger:true);
            Option(body, confirm, "取消", () => { });
        }, danger:true);
    }

    void ResumeFiles(Row? single = null)
    {
        var target = peer;
        if (target == null) { Devices(); return; }
        var rows = engine.Rows.Where(r => r.Status == Status.Paused && r.LocalBound && (single == null || single.Id == r.Id)).ToArray();
        if (rows.Length == 0) return;
        var panel = Description($"只向电脑 {target.Host} 共享勾选的文件信息。电脑上可恢复原条目或绑定已有文件。双方确认后比对内容，自动同步保持关闭。");
        var dialog = Sheet("恢复同步列表", panel);
        var boxes = rows.Select(r => new CheckBox(this) { Text = r.DisplayPath, Checked = single != null }).ToArray();
        if (rows.Length > 1) Put(panel, ButtonText("全选 / 取消全选", () =>
        {
            bool select = boxes.Any(b => !b.Checked);
            foreach (var box in boxes) box.Checked = select;
        }), Fill, 44, top:8);
        foreach(var box in boxes) { box.SetTextColor(Ink); Put(panel,box,top:6); }
        Put(panel, ButtonText("恢复所选", () =>
        {
            var selected = rows.Where((_,i) => boxes[i].Checked).ToArray();
            if (selected.Length == 0) { Notice("请先选择要恢复的文件"); return; }
            dialog.Dismiss();
            if (peer == target) _ = Run("正在恢复列表…", () => engine.ResumeFilesAsync(selected));
        },true), Fill,48,top:10);
        Option(panel,dialog,"暂不恢复",()=>{});
    }

    void Forget(bool clearList)
    {
        _ = Run("正在解除配对…", async () =>
        {
            if(!Book.HasPeers) DisableBackground();
            session.CancelAutomatic();
            peer?.Cancel();
            // Poll must release the engine before its bindings can be cleared.
            if (session.Check != null) await session.Check.Task;
            if (stopped) return;
            engine.Reset(clearList);
            if (!session.ChangePair(null)) throw new IOException("无法清除配对凭证");
            peer = null;
            session.ClearCheckSchedule();
            Book.ClearPrimary();
            PublishTargets();
            session.Pending = false;
            lastCheck = null;
            connectionError = query = "";
            tab = 0;
            Notice(clearList ? "已解除配对并清空本机列表" : "已解除配对，列表和原文件已保留");
        }, false);
    }

    void EnterCode()
    {
        var field = new EditText(this) { Hint = "粘贴另一台设备的配对码", TextSize = 14,
            InputType = InputTypes.ClassText | InputTypes.TextVariationPassword };
        field.SetSingleLine(true);
        var panel = Box();
        Put(panel, field);
        var dialog = Sheet("输入配对码", panel);
        Option(panel, dialog, "配对", () => _ = PairComputer(field.Text ?? ""), true);
    }

    async Task PairComputer(string code)
    {
        if(pairing || stopped || editing) return;
        if(code.Trim().StartsWith(Transport.DirectPrefix,StringComparison.Ordinal))
        {
            pairing=true;
            try
            {
                var d=await Task.Run(()=>Book.Join(code));
                if(!stopped) ChooseDevice(d.Id);
            }
            catch(Exception ex) { if(!stopped) Problem("互传配对失败",ex.Message); }
            finally {pairing=false; if(!stopped) Render(); else DisposeWhenIdle();}
            return;
        }
        if(peer!=null){ Notice("请使用「添加互传设备」中的二维码");return; }
        pairing = true;
        ShowConnection();
        try
        {
            string credential = await Task.Run(() => Transport.Pair(code.Trim(), Android.OS.Build.Model ?? "Android"));
            if (!session.ChangePair(credential))
                throw new IOException("无法保存配对凭证，请在电脑端解除配对后重试");
            peer = new Transport(credential);
            PublishTargets();
            connectionError = "";
            if (!stopped) { Notice("配对成功"); ResumeFiles(); }
        }
        catch (Exception ex) { if (!stopped) Problem("配对失败", ex.Message); }
        finally { pairing = false; if (!stopped) Render(); else DisposeWhenIdle(); }
        await Poll();
    }
}
