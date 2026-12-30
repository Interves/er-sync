using Android.Content;
using Android.Views;
using Android.Widget;

namespace Berry;

public sealed partial class MainActivity
{
    Guid? seenClip;
    bool clipBadge;
    LinearLayout clipBar = null!;
    TextView sendClip = null!, copyClip = null!, albumShortcut = null!, openLink=null!;
    Guid? homeClip;
    bool clipWaiting;

    void AddClipboardBar()
    {
        clipBar = Box(true);
        clipBar.SetPadding(D(12), 0, D(12), D(8));
        sendClip = ButtonText("发送剪贴板", () =>
        {
            if (clipWaiting || engine.Clips.Pending != null) OpenClips();
            else PickClips(SendTarget);
        });
        albumShortcut = ButtonText("相册快传", PickQuickPhotos);
        sendClip.LongClick += (_, e) => {
            e.Handled=true;
            if(Book.HasPeers) PickDevice(PickClips); else OpenClips();
        };
        albumShortcut.LongClick += (_,e)=>{ e.Handled=true; PickDevice(id=>PickPhotosFor(id)); };
        ButtonStyle(albumShortcut, White, Blue);
        copyClip = ButtonText("复制文字", () => CopyClip(engine.Clips.Messages.FirstOrDefault(m => m.Id == homeClip)), true);
        openLink=ButtonText("打开链接",()=>ReviewLink(engine.Clips.Messages.FirstOrDefault(m=>m.Id==homeClip)));
        foreach (var button in new[] { sendClip, albumShortcut, copyClip, openLink })
        {
            button.SetPadding(D(3), 0, D(3), 0);
            button.SetSingleLine(true);
            button.SetAutoSizeTextTypeUniformWithConfiguration(10, 14, 1, (int)Android.Util.ComplexUnitType.Sp);
        }
        Put(clipBar, sendClip, 0, 44, 1.1f);
        Put(clipBar, albumShortcut, 0, 44, 0.9f, left: 4);
        Put(clipBar, copyClip, 0, 44, 1.2f, left: 4);
        Put(clipBar,openLink,0,44,1,left:4);
        Put(root, clipBar);
    }

    void RefreshClipboard()
    {
        var clips = engine.Clips;
        clipBar.Visibility = !session.HasDevices ? ViewStates.Gone : ViewStates.Visible;
        bool waiting = clips.Pending != null;
        bool picturesOnly = clips.Restriction != "" && engine.Quick.Restriction == "";
        sendClip.Enabled = clips.Restriction == "" || picturesOnly;
        sendClip.Alpha = sendClip.Enabled ? 1f : 0.5f;
        string caption = waiting ? "待发送 · 管理" : picturesOnly ? "发送图片" : "发送剪贴板";
        if (clipWaiting != waiting || sendClip.Text != caption)
        {
            bool finished = clipWaiting && !waiting;
            clipWaiting = waiting;
            sendClip.Text = caption;
            if (finished && loop != null && clips.Status != "")
            {
                if(clips.Status.StartsWith("文字已送达")) BriefSuccess("已送达");
                else Notice(clips.Status);
            }
        }
        var latest = clips.Incoming;
        homeClip = latest?.Id;
        openLink.Visibility=latest!=null && QuickTools.WebAddress(latest.Text)!=null ? ViewStates.Visible : ViewStates.Gone;
        copyClip.Visibility = latest == null ? ViewStates.Gone : ViewStates.Visible;
        copyClip.Text = latest != null && session.CopiedClip == latest.Id ? "再次复制" : "复制文字";
        if(latest!=null && Book.HasPeers)
        {
            copyClip.Text=(session.CopiedClip==latest.Id ? "已复制 · " : "复制 · ")+PeerName(latest.Device);
            Ellipsis(copyClip);
        }
        if (latest == null) { seenClip = null; clipBadge = false; }
        else if (latest.Id != seenClip && loop != null)
        {
            seenClip = latest.Id;
            clipBadge = session.CopiedClip != latest.Id;
            if(clipBadge && Book.HasPeers) Notice(PeerName(latest.Device)+" 发来文字");
        }
        if (session.CopiedClip == latest?.Id) clipBadge = false;
        albumShortcut.Enabled = engine.Quick.Restriction == "";
        albumShortcut.Alpha = albumShortcut.Enabled ? 1f : .5f;
        moreButton.Text = clipBadge ? "更多 •" : "更多";
    }

    void CopyClip(ClipMessage? msg)
    {
        if (msg == null || msg.Expired || !engine.Clips.Messages.Contains(msg))
        {
            Notice("消息已失效，请重新接收");
            RefreshClipboard();
            return;
        }
        try
        {
            session.CopyText(msg);
            if (!OperatingSystem.IsAndroidVersionAtLeast(33)) Notice("已复制到剪贴板");
            if (msg == engine.Clips.Incoming) clipBadge = false;
            RefreshClipboard();
        }
        catch (Exception) { Notice("无法写入剪贴板，请稍后再试"); }
    }

    void OpenTools()
    {
        var panel = Box();
        var sheet = Sheet("更多", panel);
        Option(panel, sheet, clipBadge ? "剪贴板互传  ·  有新文字" : "剪贴板互传", OpenClips, true);
        Option(panel,sheet,"设备互传 · 切换或添加",()=>PickDevice());
        Option(panel, sheet, "快传历史", OpenHistory);
        Option(panel,sheet,"快传设置 · "+QuickTools.Modes[(int)engine.Quick.Quality],TransferSettings);
        Option(panel, sheet, "自动接收设置", AutoSettings);
        Option(panel, sheet, "分类同步", OpenCategorySync);
        Option(panel, sheet, "后台运行", BackgroundSettings);
        Put(panel, Text("蓝莓同步 2.6.0  ·  仅与已配对的设备通信", 13, Sub), top: 16);
    }

    ClipboardManager ClipboardServiceManager => (ClipboardManager)GetSystemService(ClipboardService)!;

    void SendClipboard(bool preview, bool imageOnly = false,string? once=null)
    {
        var target = once ?? SendTarget;
        if (target == null) { PickDevice(); return; }
        if (editing || pairing || loop == null) { Notice("请先完成当前操作"); return; }
        if (imageOnly && engine.Quick.LimitFor(target) != "") { Notice(engine.Quick.LimitFor(target)); return; }
        if (!imageOnly && engine.Clips.LimitFor(target) != "") { Notice(engine.Clips.LimitFor(target)); return; }
        try
        {
            // User action only. Never coerce an arbitrary URI or intent to text.
            var clip = ClipboardServiceManager.PrimaryClip;
            var first = clip is { ItemCount: > 0 } ? clip.GetItemAt(0) : null;
            if (imageOnly || !preview && first?.Uri != null && clip?.Description?.HasMimeType("image/*") == true && string.IsNullOrEmpty(first.Text))
            {
                if (clip?.ItemCount != 1 || first?.Uri is not { } uri)
                { Notice("请先复制一张图片，或从相册分享到蓝莓同步"); return; }
                if (engine.Quick.LimitFor(target) != "") { Notice(engine.Quick.LimitFor(target)); return; }
                if (readingShare) { Notice("请先完成当前快传"); return; }
                if (!HasImageGrant(uri)) { Notice("无法读取这张图片，请从相册分享到蓝莓同步"); return; }
                if (preview) PreviewImage(uri, target);
                else _ = Run("正在准备图片…", () => SendClipboardImage(uri, target),false);
                return;
            }
            if (engine.Clips.PendingFor(target) != null) { Notice("上一条文字仍在等待送达"); return; }
            var item = ClipboardRelay.Prepare(first?.Text ?? "");
            void Send()
            {
                if (session.Link(target)==null || editing) { Notice("设备正在变更，请稍后重新发送"); return; }
                try
                {
                    engine.Clips.Send(item,target);
                    RefreshClipboard();
                    if (!Book.Online(target,Connected)) Notice($"等待 {PeerName(target)} 连接，5 分钟后过期");
                }
                catch (Exception ex) { Notice(ex.Message); }
            }
            if (!preview) { Send(); return; }
            string label = $"发往 {PeerName(target)} · {item.Text.Length} 个字符" + (item.Preview == item.Text ? "" : "，仅预览开头");
            Confirm("发送剪贴板文字？", label + "\n请勿发送密码或验证码。\n\n" + item.Preview, "确认发送", Send);
        }
        catch (IOException ex) { Notice(ex.Message); }
        catch (Exception) { Notice("无法读取剪贴板，请重新复制后再试"); }
    }

    void ReviewLink(ClipMessage? message)
    {
        if(message==null || message.Expired || !engine.Clips.Messages.Contains(message) ||
            QuickTools.WebAddress(message.Text) is not { } url) { Notice("网址已过期或无效");return; }
        Confirm("核对网址","来自 "+PeerName(message.Device)+"\n目标域名  "+url.IdnHost+"\n\n"+url.AbsoluteUri,"打开链接",()=>{
            if(message.Expired || !engine.Clips.Messages.Contains(message)){ Notice("网址已过期");return; }
            try {using var view=new Intent(Intent.ActionView,Android.Net.Uri.Parse(url.AbsoluteUri));view.AddCategory(Intent.CategoryBrowsable!);StartActivity(view);}
            catch(Exception){Notice("未找到能打开此网址的应用");}
        });
    }

    void OpenClips()
    {
        if (SendTarget == null) { PickDevice(); return; }
        var clips = engine.Clips;
        var panel = Description($"发往 {PeerName(Book.Selected)}。仅在点击发送时读取剪贴板。文字最多保留 10 条，5 分钟后过期。图片预览确认后按文件快传，收到的图片可在快传历史中查看。");
        var sheet = Sheet("剪贴板互传", panel);
        var status = Text("", 13, Blue);
        Put(panel, status, top: 8);
        var send = ButtonText("预览并发送文字", () => SendClipboard(preview: true), true);
        Put(panel, send, Fill, 48, top: 10);
        var picture = ButtonText("预览并发送剪贴板图片", () => SendClipboard(preview: true, imageOnly: true));
        Put(panel, picture, Fill, 48, top: 10);
        Guid? waiting = null;
        var cancel = ButtonText("取消待发送文字", () => { if (waiting is Guid id) clips.Cancel(id); RefreshClipboard(); });
        Put(panel, cancel, Fill, 48, top: 10);
        var entries = Box();
        Put(panel, entries, top: 16);
        string? signature = null;
        void Refresh()
        {
            waiting = clips.Pending?.Id;
            status.Text = clips.Restriction == "" ? clips.Status : engine.Quick.Restriction == "" ?
                "当前设备支持图片快传，文字互传需更新对方版本。" : clips.Restriction;
            send.Enabled = clips.Restriction == "";
            picture.Enabled = engine.Quick.Restriction == "";
            picture.Alpha = picture.Enabled ? 1f : 0.5f;
            send.Alpha = send.Enabled ? 1f : 0.5f;
            status.Visibility = string.IsNullOrEmpty(status.Text) ? ViewStates.Gone : ViewStates.Visible;
            send.Visibility = waiting == null ? ViewStates.Visible : ViewStates.Gone;
            cancel.Visibility = waiting == null ? ViewStates.Gone : ViewStates.Visible;
            var messages = clips.Messages;
            var next = string.Join(",", messages.Select(m => m.Id));
            if (signature == next) return;
            signature = next;
            seenClip = messages.FirstOrDefault()?.Id;
            clipBadge = false;
            RefreshClipboard();
            entries.RemoveAllViews();
            Put(entries, Text(messages.Length == 0 ? "暂无收到的文字" : "收件箱", 15, Ink, true));
            foreach (var msg in messages)
            {
                var card = Box();
                card.Background = Round(Paper);
                card.SetPadding(D(12), D(10), D(12), D(12));
                Put(entries, card, top: 10);
                Put(card, Text($"{PeerName(msg.Device)} · {msg.Created.ToLocalTime():HH:mm:ss}  ·  {msg.Text.Length} 字符", 13, Sub));
                Put(card, Text(msg.Preview, 15, Ink), top: 8);
                if(QuickTools.WebAddress(msg.Text)!=null)
                    Put(card,ButtonText("打开链接",()=>ReviewLink(msg)),Fill,42,top:6);
                var actions = Box(true);
                Put(card, actions, top: 8);
                Put(actions, ButtonText("移除", () => { clips.Remove(msg.Id); Refresh(); }), 0, 44, 1);
                if (msg.Preview != msg.Text)
                    Put(actions, ButtonText("全文", () => { if (!msg.Expired) Problem(PeerName(msg.Device), msg.Text); }), 0, 44, 1, left: 6);
                Put(actions, ButtonText("复制", () => { CopyClip(msg); Refresh(); }, true), 0, 44, 1, left: 6);
            }
        }
        async Task Watch()
        {
            while (!stopped && sheet.IsShowing)
            {
                if (loop != null) Refresh();
                await Task.Delay(400);
            }
        }
        _ = Watch();
    }
}
