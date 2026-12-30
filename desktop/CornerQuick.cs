using System.Windows;
using System.Globalization;

namespace Berry;

public partial class MainWindow
{
    string cornerEnabled = "";
    string cornerPosition = "";
    FloatDrop? corner;
    ShellDropTargets? iconDrop;
    string disableIconDrop="";

    void InitIconDrop(string folder)
    {
        disableIconDrop=Path.Combine(folder,"quick-icons.disabled");
        if(File.Exists(disableIconDrop)) return;
        try { iconDrop=new ShellDropTargets(()=>CreateDrop(false),tray.Text); }
        catch(Exception ex) { Notice.Text="图标快传暂不可用："+ex.Message; }
    }

    void ToggleIconDrop()
    {
        try
        {
            if(iconDrop!=null)
            {
                using(var file=File.Create(disableIconDrop)) { }
                iconDrop.Dispose();
                iconDrop=null;
                Report("已关闭任务栏和托盘图标快传");
            }
            else
            {
                File.Delete(disableIconDrop);
                iconDrop=new ShellDropTargets(()=>CreateDrop(false),tray.Text);
                Report("已开启任务栏和托盘图标快传");
            }
        }
        catch(Exception ex) {Report("图标快传设置失败："+ex.Message);}
    }

    FloatDrop CreateDrop(bool persistent)
    {
        string Identity()=>Devices.Selected+"|"+server.PairingId+"|"+Destination;
        var target=new FloatDrop(Identity,CornerBlock,paths=>_ = SendCorner(paths),
            persistent ? LoadCornerPosition() : null, persistent ? SaveCornerPosition : null,
            persistent ? ()=>ToggleCorner(false) : null);
        target.Choices=Targets;
        if(persistent) target.ExtraOptions=CornerMenu;
        target.SendTo=(paths,id)=>_ = SendCorner(paths,id);
        return target;
    }
    string? cornerJob;
    QuickState? cornerState;
    bool cornerOnline;

    void InitCorner(string folder)
    {
        cornerEnabled = Path.Combine(folder, "quick-float.enabled");
        cornerPosition = Path.Combine(folder, "quick-float.position");
        if (File.Exists(cornerEnabled))
            try { StartCorner(); } catch (Exception ex) { Report("快传浮标暂不可用：" + ex.Message); }
    }

    void StartCorner()
    {
        if (corner != null) return;
        var icon = CreateDrop(true);
        try
        {
            icon.PlaceByTaskbar();
            icon.Show();
            icon.PlaceByTaskbar();
            corner = icon;
        }
        catch { icon.Close(); throw; }
    }

    Point? LoadCornerPosition()
    {
        try
        {
            if (!File.Exists(cornerPosition)) return null;
            var parts = File.ReadAllText(cornerPosition).Split(',');
            return parts.Length == 2 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) &&
                int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) ? new Point(x, y) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    void SaveCornerPosition(Point? point)
    {
        try
        {
            if (point is not { } p) { File.Delete(cornerPosition); return; }
            var temp = cornerPosition + ".new";
            File.WriteAllText(temp, FormattableString.Invariant($"{(int)p.X},{(int)p.Y}"));
            if (File.Exists(cornerPosition)) File.Replace(temp, cornerPosition, null); else File.Move(temp, cornerPosition);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Report("无法记住浮标位置：" + ex.Message); }
    }

    void SetCornerEnabled(bool enabled)
    {
        if (!enabled) { File.Delete(cornerEnabled); StopCorner(); return; }
        StartCorner();
        try { using var marker = File.Open(cornerEnabled, FileMode.OpenOrCreate, FileAccess.Write); marker.Flush(true); }
        catch { StopCorner(); throw; }
    }

    void StopCorner()
    {
        corner?.Close();
        corner = null;
        cornerJob = null;
    }

    void ToggleCorner(bool enabled)
    {
        try
        {
            SetCornerEnabled(enabled);
            Report(enabled ? "已开启快传浮标。" : "已关闭快传浮标。");
        }
        catch (Exception ex) { Report("无法保存快传浮标设置：" + ex.Message); }
    }

    void CornerSettings()
    {
        bool enabled = corner != null;
        var sheet = new Sheet(this, "快传浮标");
        sheet.Card("任务栏和托盘图标",iconDrop==null ? "已关闭" : "已开启（默认）",
            "将文件拖到蓝莓同步图标，亮起后松手发送。稍停可选设备，无需开启常驻浮标。");
        sheet.Command(iconDrop==null ? "开启图标快传" : "关闭图标快传",ToggleIconDrop);
        sheet.Card("桌面快传浮标", enabled ? "已开启" : "已关闭（默认）", "主窗口收进托盘后也能用");
        sheet.Note("开启后会显示一个独立的蓝莓小图标。把文件拖到这个图标上，高亮后松手就能发起快传。不需要等弹窗，也不会加入同步。");
        sheet.Note("支持一次拖入 1 至 256 个本地文件或文件夹。文件夹会打包为 ZIP。目标离线时会等待上线。未开启自动接收时，请在对方设备上确认。");
        sheet.Note("拖到浮标上稍停即可展开设备，移到对应设备上松手只发送这一次。直接松手仍发给默认设备。");
        sheet.Note("按住浮标左键可以移动，松开会记住位置。右键可移回任务栏旁，或关闭浮标。");
        sheet.Command(enabled ? "关闭快传浮标" : "开启快传浮标", () => ToggleCorner(!enabled), primary: !enabled);
        sheet.Command("返回");
        sheet.ShowDialog();
    }

    string CornerBlock() => closing || busy || preparingQuick || sortDrag != null || OwnedWindows.Count > 0 || !IsEnabled ? "正在处理，请稍后再试" :
        Destination.Length == 0 ? $"请先在{App.DisplayName}配对设备" : engine.Quick.Restriction;

    async Task SendCorner(string[] files,string? once=null)
    {
        var popup = corner;
        string id=once??Devices.Selected;
        string peer = PeerName(id);
        preparingQuick = true;
        cornerJob = null;
        try
        {
            await Task.Run(() => { foreach (var file in files) ShellMenu.CheckLocal(file,engine.Quick.History,Directory.Exists(file)); });
            if (closing) return;
            if (busy || peer.Length == 0 || peer != PeerName(id) || (id!="" && !Devices.Known(id))) throw new IOException("设备正在变更，请重新拖入");
            string queued=await QueuePaths(files,id);
            if (closing || popup != corner) return;
            if(popup==null)
            {
                if(!IsOnline(id)) Brief("等待 "+peer+" 上线");
                else if(engine.Quick.QueueCount>1) Brief("已排队 · "+peer);
                return;
            }
            cornerJob = queued;
            cornerState = null;
            UpdateCornerJob();
        }
        catch (Exception ex)
        {
            if (closing) return;
            Notice.Text = "无法快传：" + ex.Message;
            if (corner == popup) popup?.Status("无法快传", ex.Message, error:true);
            if(!IsActive) Attention(Notice.Text);
        }
        finally { preparingQuick = false; }
    }

    void UpdateCornerJob()
    {
        if (cornerJob == null || corner == null) return;
        var job = engine.Quick.FindOutgoing(cornerJob);
        if (job == null || job.Id != cornerJob) { cornerJob = null; return; }
        bool online = IsOnline(job.Device);
        if (job.State == cornerState && job.State != QuickState.Transferring && online == cornerOnline) return;
        cornerState = job.State;
        cornerOnline = online;
        var card = new QuickCard(job, false, online);
        corner.Status(card.Heading, job.State == QuickState.Waiting ?
            $"{job.Files.Length} 个文件 · 等待对方接收" : card.Summary,
            job.State == QuickState.Transferring ? card.Percent : null);
        if (job.Finished) cornerJob = null;
    }
}
