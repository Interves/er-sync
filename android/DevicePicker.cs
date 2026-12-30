using Android.Content;
using Android.Graphics;
using Android.Widget;
using Android.Text;

namespace Berry;

public sealed partial class MainActivity
{
    DirectDevices Book => engine.Devices;
    string? SendTarget => session.Link(Book.Selected) == null ? null : Book.Selected;
    string PeerName(string id) => session.DeviceLabel(id);
    DeviceChoice[] Targets() => Book.Choices(peer==null ? "" : "同步电脑", Connected);
    string? suggestedTarget;

    void UseSuggestion()
    {
        if(editing || pairing || stopped) return;
        // Always expose the complete destination before switching.
        if(connection.Layout is { LineCount: >0 } layout && layout.GetEllipsisCount(0)>0)
        {
            PickDevice();
            return;
        }
        if(suggestedTarget is string id && Targets().Any(d=>d.Id==id && d.Recommended))
            ChooseDevice(id);
        else ShowConnection();
    }

    void PickDevice(Action<string>? once=null)
    {
        if (editing || pairing) { Notice("请先完成当前操作"); return; }
        var panel=Description(once==null ? "长按「发送剪贴板」或「相册快传」可临时选设备。同步列表仅与同步电脑共享。" : "只用于这一次发送，不改变默认目标。");
        var dialog=Sheet(once==null?"快传设备":"本次发送到",panel);
        foreach(var device in Targets())
        {
            var id=device.Id;
            var row=Box(true);
            var label=ButtonText(device.Caption,()=>{
                dialog.Dismiss();
                if(once!=null) once(id);
                else ChooseDevice(id);
            },device.Current);
            Ellipsis(label,2);
            Put(row,label,0,52,1);
            if(once==null) Put(row,ButtonText("管理",()=>{dialog.Dismiss(); ManagePeer(id);}),62,52,left:6);
            Put(panel,row,top:9);
        }
        if(once==null)
        {
            if(Book.Error!="") Put(panel,Text(Book.Error,13,Red),top:12);
            Put(panel,Text("本机 · "+Book.DeviceName,13,Sub),top:16);
            Option(panel,dialog,"添加互传设备",AddDirect);
            if(peer==null) Option(panel,dialog,"连接同步电脑",Devices);
            Option(panel,dialog,"修改本机名称",()=>RenamePeer("self",Book.DeviceName));
        }
        else Option(panel,dialog,"剪贴板收件箱",OpenClips);
        Option(panel,dialog,"取消",()=>{});
    }
    void ChooseDevice(string id)
    {
        try
        {
            Book.Select(id);
            PublishTargets();
            if(id=="" && !Connected && !polling) _=Poll();
            if (!stopped) { Render(); Notice("快传目标 · "+PeerName(id)); }
        }
        catch(Exception ex) { if(!stopped) Problem("切换失败",ex.Message); }
    }
    void ManagePeer(string id)
    {
        var panel=Description(id==""?"文件同步、剪贴板和快传":"剪贴板和快传 · 不共享同步列表");
        var sheet=Sheet(PeerName(id),panel);
        Option(panel,sheet,"设为发送目标",()=>ChooseDevice(id),true);
        Option(panel,sheet,"自动接收设置",()=>AutoSettingsFor(id));
        Option(panel,sheet,"修改备注",()=>RenamePeer(id,PeerName(id)));
        Option(panel,sheet,"设备图标  ·  "+QuickTools.Icons[Book.IconIndex(id)],()=>{
            var list=Box();
            var picker=Sheet("选择设备图标",list);
            for(int i=0;i<QuickTools.Icons.Length;i++)
            {
                int value=i;
                Option(list,picker,QuickTools.Icons[i],()=>{
                    try {Book.SetIcon(id,value);PublishTargets();Render();}
                    catch(Exception ex){Notice(ex.Message);}
                },Book.IconIndex(id)==value);
            }
        });
        if(id=="") Option(panel,sheet,"管理同步配对",Devices);
        else Option(panel,sheet,"移除互传设备",()=>Confirm("移除「"+PeerName(id)+"」？","待发送的文字会取消，已保存的文件保留。","移除",()=>{
            if(engine.Quick.HasOutgoing(id) ||
               engine.Quick.Incoming is { Finished:false } i && i.Device==id || editing || readingShare)
            { Notice("请先完成或取消当前任务"); return; }
            try
            {
                Book.Forget(id);
                PublishTargets();
                session.RemoveOptions(id);
                if(!session.HasDevices) DisableBackground();
                Render();
            }
            catch(Exception ex){Problem("移除失败",ex.Message);}
        },true),danger:true);
    }
    void RenamePeer(string id,string name)
    {
        var panel=Description(id=="self"?"用于今后的互传配对。":"备注仅在本机显示，例如「家用电脑」。");
        var input=new EditText(this) {Text=name,TextSize=16};
        input.SetSingleLine(true); input.SetTextColor(Ink);
        Put(panel,input,top:8);
        var sheet=Sheet("修改名称",panel);
        Option(panel,sheet,"保存",()=>{
            try {Book.Rename(id,input.Text??"");PublishTargets();Render();}
            catch(Exception ex){ Problem("修改失败",ex.Message); }
        },true);
    }
    void AddDirect()
    {
        var panel=Description("在同一局域网内，一端显示互传二维码，另一端扫码或输入配对码。只和自己信任的设备配对。");
        var dialog=Sheet("添加互传设备",panel);
        Option(panel,dialog,"扫描互传二维码",ScanPair,true);
        Option(panel,dialog,"输入互传配对码",EnterCode);
        Option(panel,dialog,"显示二维码 / 复制配对码",()=>{
            try
            {
                var addresses=DirectDevices.Addresses();
                if(addresses.Length==0) {Notice("请先连接局域网");return;}
                if(addresses.Length==1) ShowDirectCode(addresses[0]);
                else
                {
                    var area=Description("请选择与对方同一网段的地址。");
                    var picker=Sheet("本机地址",area);
                    foreach(var ip in addresses) Option(area,picker,ip,()=>ShowDirectCode(ip));
                }
            }
            catch(Exception ex) {Problem("无法获取本机地址",ex.Message);}
        });
    }
    async void ShowDirectCode(string ip)
    {
        var old=Book.Peers.Select(p=>p.Id).ToArray();
        var panel=Description("正在生成二维码…");
        var sheet=Sheet(Book.DeviceName,panel);
        Bitmap? bitmap=null;
        sheet.DismissEvent+=(_,_)=>{Book.CancelInvite();bitmap?.Dispose();};
        try
        {
            string code=await Task.Run(()=>Book.Invite(ip));
            if(stopped || !sheet.IsShowing) {Book.CancelInvite();return;}
            long until=Android.OS.SystemClock.ElapsedRealtime()+300000;
            panel.RemoveAllViews();
            var matrix=new ZXing.QrCode.QRCodeWriter().encode(code,ZXing.BarcodeFormat.QR_CODE,480,480);
            int w=matrix.Width,h=matrix.Height;
            var pixels=new int[w*h];
            for(int y=0;y<h;y++) for(int x=0;x<w;x++) pixels[y*w+x]=matrix[x,y]?Color.Black.ToArgb():Color.White.ToArgb();
            bitmap=Bitmap.CreateBitmap(pixels,w,h,Bitmap.Config.Argb8888!)!;
            var image=new ImageView(this); image.SetImageBitmap(bitmap);
            Put(panel,image,Fill,240);
            Put(panel,Text(ip+" · 一次性配对码，5 分钟有效。请勿公开。",13,Sub),top:6);
            Put(panel,ButtonText("复制互传配对码",()=>{
                try { ClipboardServiceManager.PrimaryClip=ClipData.NewPlainText("互传配对码",code); Notice("配对码已复制"); }
                catch(Exception){ Notice("无法复制配对码"); }
            }),Fill,48,top:10);
            while(!stopped && sheet.IsShowing)
            {
                await Task.Delay(400);
                if(stopped || !sheet.IsShowing) return;
                if(Book.Peers.FirstOrDefault(p=>!old.Contains(p.Id)) is { } added)
                { sheet.Dismiss(); ChooseDevice(added.Id); return; }
                if(Android.OS.SystemClock.ElapsedRealtime()>=until || loop==null)
                {sheet.Dismiss();Notice("请重新生成配对码");return;}
            }
        }
        catch(Exception ex)
        {
            if(!stopped && sheet.IsShowing){sheet.Dismiss();Problem("无法显示互传码",ex.Message+" 可在另一台设备上生成配对码。");}
        }
    }
}
