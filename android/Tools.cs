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
        Option(panel, sheet, clipBadge ? "剪贴板收件箱  ·  有新文字" : "剪贴板收件箱", OpenClips, true);
        Option(panel,sheet,"设备互传 · 切换或添加",()=>PickDevice());
        Option(panel, sheet, "快传历史", OpenHistory);
        Option(panel,sheet,"快传设置 · "+QuickTools.Modes[(int)engine.Quick.Quality],TransferSettings);
        Option(panel, sheet, "自动接收设置", AutoSettings);
        Option(panel, sheet, "分类同步", OpenCategorySync);
        Option(panel, sheet, "后台运行", BackgroundSettings);
        var footer = Box(true);
        Put(footer, ButtonText("连接诊断", () => { sheet.Dismiss(); Diagnose(); }), 0, 48, 1);
        Put(footer, ButtonText("检查更新 · " + CurrentVersion, () => { sheet.Dismiss(); CheckUpdates(); }), 0, 48, 1, left: 8);
        Put(panel, footer, top: 14);
    }

    ClipboardManager ClipboardServiceManager => (ClipboardManager)GetSystemService(ClipboardService)!;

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

    void OpenClips() => PickClips(SendTarget,true);
    Action? refreshReceived;

    Action BuildClipInbox(LinearLayout panel,Android.App.Dialog sheet,string device)
    {
        var clips=engine.Clips;
        Guid? waiting=null;
        var cancel=ButtonText("取消待发送文字",()=>{
            if(waiting is Guid id) clips.Cancel(id);
            RefreshClipboard();
            refreshReceived?.Invoke();
        });
        Put(panel,cancel,Fill,44,top:6);
        var photos=Box();
        Put(panel,photos);
        var entries=Box();
        Put(panel,entries,top:12);
        string? signature=null;
        int revision=-1;
        var loaded=new List<(ImageView,Android.Graphics.Bitmap)>();
        void Release()
        {
            foreach(var (cell,image) in loaded){cell.SetImageDrawable(null);image.Dispose();}
            loaded.Clear();
        }
        sheet.DismissEvent+=(_,_)=>Release();

        async Task DrawPhotos(QuickRecord[] records,int version)
        {
            Release();
            photos.RemoveAllViews();
            var paths=records.Where(r=>r.Incoming && r.State==QuickState.Completed && r.LocalPath!="" &&
                ImageCache.Image(r.Name)).Select(r=>r.LocalPath).Distinct().Where(HasFolderGrant).Take(3).ToArray();
            if(paths.Length==0) return;
            var header=Box(true);
            Put(photos,header,top:8);
            Put(header,Text("最近图片",15,Ink,true),0,Wrap,1);
            Put(header,ButtonText("全部图片",()=>RecentPictures()),96,36);
            var grid=Box(true);
            Put(photos,grid,top:8);
            var resolver=ContentResolver!;
            foreach(var path in paths)
            {
                var box=Box();
                Put(grid,box,0,Wrap,1,left:grid.ChildCount==0?0:6);
                var cell=new ImageView(this){Background=Round(Ice,10),ContentDescription="预览 "+Path.GetFileName(Location(path))};
                cell.SetScaleType(ImageView.ScaleType.FitCenter);
                cell.SetPadding(D(3),D(3),D(3),D(3));
                cell.Click+=(_,_)=>{
                    if(HasFolderGrant(path)) PreviewImage(Android.Net.Uri.Parse(path)!);
                    else Notice("图片已清理或授权已失效");
                };
                Put(box,cell,Fill,82);
                TextView copy=null!;
                copy=ButtonText("复制图片",()=>{
                    try
                    {
                        if(!HasFolderGrant(path)) throw new IOException();
                        using var uri=Android.Net.Uri.Parse(path)!;
                        ClipboardServiceManager.PrimaryClip=ClipData.NewUri(resolver,"蓝莓同步",uri);
                        session.ManualCopy();
                        copy.Text="已复制";
                    }
                    catch(Exception) {Notice("图片已清理或无法复制，请点图查看");}
                });
                Put(box,copy,Fill,40,top:4);
                try
                {
                    var image=await Task.Run(()=>PictureThumb(resolver,path));
                    if(!sheet.IsShowing || stopped || version!=revision){image.Dispose();return;}
                    loaded.Add((cell,image));
                    cell.SetImageBitmap(image);
                }
                catch(Exception)
                {
                    if(!sheet.IsShowing || stopped || version!=revision) return;
                    cell.SetImageResource(Android.Resource.Drawable.IcMenuGallery);
                }
            }
            while(grid.ChildCount<3) Put(grid,new View(this),0,82,1,left:6);
        }

        void Refresh()
        {
            waiting=clips.PendingFor(device)?.Id;
            cancel.Visibility=waiting==null?ViewStates.Gone:ViewStates.Visible;
            var records=engine.Quick.History.Changes(ref revision);
            if(records!=null) _=DrawPhotos(records,revision);
            var messages = clips.Messages;
            var next = string.Join(",", messages.Select(m => m.Id));
            if (signature == next) return;
            signature = next;
            seenClip = messages.FirstOrDefault()?.Id;
            clipBadge = false;
            RefreshClipboard();
            entries.RemoveAllViews();
            Put(entries, Text(messages.Length == 0 ? "暂无收到的文字" : "最近文字 · 保留 5 分钟", 15, Ink, true));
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
        return Refresh;
    }
}
