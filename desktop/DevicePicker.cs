using System.Windows;
using System.Windows.Controls;

namespace Berry;

public partial class MainWindow
{
    DirectDevices Devices => engine.Devices;
    string PeerName(string id) => Devices.Name(id,server.Peer);
    string Destination => PeerName(Devices.Selected);
    bool IsOnline(string id) => Devices.Online(id,engine.Online);
    string Sender(string id) => Devices.HasPeers || id!="" ? PeerName(id) : "手机";
    DeviceChoice[] Targets() => Devices.Choices(server.Peer,engine.Online);

    void UseSuggestion(object sender,RoutedEventArgs e)
    {
        if(busy || closing) return;
        if(SuggestedTarget.Tag is string id && Targets().Any(d=>d.Id==id && d.Recommended))
            ChooseDevice(id);
        else UpdatePeer();
    }

    void OnTargets(object sender,RoutedEventArgs e) => PickDevice();
    void PickDevice(Action<string>? send = null,string title="本次发送剪贴板到")
    {
        if (busy || closing) return;
        var sheet = new Sheet(this,send==null ? "选择快传设备" : title);
        if(send==null) sheet.Note("选择文字、图片和快传的发送目标。右键「发送剪贴板」或「快传」可临时选设备。文件同步仍使用同步配对。");
        foreach(var device in Targets())
        {
            var id=device.Id;
            var line=sheet.Add(new DockPanel { Margin=new Thickness(0,8,0,0) });
            if(send==null)
            {
                var manage=new Button {Content="管理", Margin=new Thickness(8,0,0,0)};
                DockPanel.SetDock(manage,Dock.Right);
                manage.Click+=(_,_)=>{sheet.Close(); ManageDevice(id);};
                line.Children.Add(manage);
            }
            var button=new Button {Content=new TextBlock {Text=device.Caption,
                TextTrimming=TextTrimming.CharacterEllipsis},ToolTip=device.Caption,MinHeight=40};
            if(device.Current) button.Style=(Style)FindResource("Primary");
            else if(device.Recommended) button.Style=(Style)FindResource("Action");
            button.Click+=(_,_)=>{
                sheet.Close();
                if(send!=null) send(id);
                else ChooseDevice(id);
            };
            line.Children.Add(button);
        }
        if(send==null)
        {
            if(Devices.Error!="") sheet.Note(Devices.Error);
            sheet.Note("本机名称  ·  "+Devices.DeviceName);
            sheet.Command("添加互传设备", AddDirect);
            if(server.Peer=="") sheet.Command("连接同步手机",()=>OnDevice(this,new RoutedEventArgs()),!Devices.HasPeers);
            sheet.Command("修改本机名称",()=>RenameDevice("self",Devices.DeviceName));
        }
        sheet.Command("取消");
        sheet.ShowDialog();
    }
    void ChooseDevice(string id)
    {
        try
        {
            Devices.Select(id);
            lastPeer=null;
            UpdatePeer(); RefreshClipboard();
            Report("快传目标 · "+Destination);
        }
        catch(Exception ex) {Report(ex.Message);}
    }
    void RenameDevice(string id,string name)
    {
        var sheet=new Sheet(this,id=="self"?"修改本机名称":"修改设备备注");
        sheet.Note(id=="self"?"用于今后的互传配对。":"仅本机可见，例如「办公电脑」。");
        var field=sheet.Add(new TextBox { Text=name, MaxLength=32,Padding=new Thickness(10) });
        sheet.Command("保存",()=>{
            try {Devices.Rename(id,field.Text);lastPeer=null; UpdatePeer(); sheet.Close();}
            catch(Exception ex){MessageBox.Show(sheet,ex.Message);}
        },true,true);
        sheet.Command("取消"); sheet.ShowDialog();
    }
    void ManageDevice(string id)
    {
        var sheet=new Sheet(this,PeerName(id));
        sheet.Note(id==""?"文件同步、剪贴板和快传":"仅剪贴板和快传 · 不共享同步列表");
        sheet.Command("设为发送目标",()=>ChooseDevice(id),true);
        sheet.Command("自动接收设置",()=>ReceiveSettingsFor(id));
        sheet.Command("修改备注",()=>RenameDevice(id,PeerName(id)));
        sheet.Command("设备图标  ·  "+QuickTools.Icons[Devices.IconIndex(id)],()=>{
            var picker=new Sheet(this,"选择设备图标");
            for(int i=0;i<QuickTools.Icons.Length;i++)
            {
                int value=i;
                picker.Command(QuickTools.Icons[i],()=>{
                    try {Devices.SetIcon(id,value);lastPeer=null;UpdatePeer();}
                    catch(Exception ex){Report(ex.Message);}
                },Devices.IconIndex(id)==i);
            }
            picker.Command("取消");picker.ShowDialog();
        });
        if(id=="") sheet.Command("管理同步配对",()=>OnDevice(this,new RoutedEventArgs()));
        else sheet.Command("移除互传设备",()=>{
            if(engine.Quick.HasOutgoing(id) ||
              engine.Quick.Incoming is {Finished:false} i && i.Device==id || preparingQuick)
            {Report("请先完成或取消该设备的快传。");return;}
            if (!Confirm("移除「"+PeerName(id)+"」？待发送的文字会取消，已保存的文件保留。")) return;
            try
            {
                Devices.Forget(id);
                directReceive.Remove(id);
                try { File.Delete(ConfigPath(id)); } catch(IOException) { }
                lastPeer=null;
                UpdatePeer(); RefreshClipboard();
            }
            catch(Exception ex){ Report(ex.Message); }
        });
        sheet.Command("返回",()=>PickDevice());
        sheet.ShowDialog();
    }
    void AddDirect()
    {
        var sheet=new Sheet(this,"添加互传设备");
        sheet.Note("同一局域网内，一端显示二维码，另一端扫码或粘贴配对码。只与自己信任的设备配对。");
        sheet.Command("显示二维码 / 复制配对码",()=>PairDialog(true),true);
        sheet.Command("输入另一台设备的配对码",()=>{
            var join=new Sheet(this,"输入互传配对码");
            var field=join.Add(new TextBox { MaxLength=220,Padding=new Thickness(9),TextWrapping=TextWrapping.Wrap });
            join.Command("配对",()=>{
                string code=field.Text.Trim();
                _=Run(async ()=>{
                    var peer=await Task.Run(()=>Devices.Join(code));
                    if(!closing) ChooseDevice(peer.Id);
                },"",()=>"已连接互传设备 · "+Destination);
            },true);
            join.Command("取消");join.ShowDialog();
        });
        sheet.Command("取消");sheet.ShowDialog();
    }
}
