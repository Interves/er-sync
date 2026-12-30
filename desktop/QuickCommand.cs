using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace Berry;

// Keep this grammar independent of Explorer's opt-in --shell-send verb.
internal sealed class QuickCommand
{
    internal const string Usage = "ErSync.exe --devices | --send <文件或文件夹>... [--to <phone|设备ID|备注>] [--dry-run] [--wait 0-120] | --text <文字> [--to <设备>] [--dry-run] | --status <任务ID>";
    internal string Action = "", Target = "phone", Value = "";
    internal int Wait;
    internal bool Preview;
    internal string[] Files = [];

    internal static QuickCommand Parse(string[] args)
    {
        var cmd = new QuickCommand { Action = args[0] };
        if (cmd.Action == "--devices" && args.Length == 1) return cmd;
        if (cmd.Action == "--status" && args.Length == 2 && Guid.TryParseExact(args[1],"N",out var job))
        {
            cmd.Value = job.ToString("N");
            return cmd;
        }
        if (cmd.Action is not ("--send" or "--text")) throw new ArgumentException(Usage);
        bool target = false, wait = false;
        var paths = new List<string>();
        int i=1;
        if (cmd.Action == "--text")
        {
            if (args.Length < 2 || args[1].StartsWith("--",StringComparison.Ordinal)) throw new ArgumentException(Usage);
            cmd.Value = args[i++];
        }
        else cmd.Wait=5;

        for (; i<args.Length; i++)
        {
            switch(args[i])
            {
                case "--to" when !target && i+1<args.Length:
                    target=true;
                    cmd.Target=args[++i];
                    if (string.IsNullOrWhiteSpace(cmd.Target) || cmd.Target.StartsWith("--",StringComparison.Ordinal))
                        throw new ArgumentException("请指定设备 ID 或完整备注");
                    break;
                case "--dry-run" when !cmd.Preview:
                    cmd.Preview=true;
                    break;
                case "--wait" when !wait && cmd.Action=="--send" && i+1<args.Length:
                    wait=true;
                    if (!int.TryParse(args[++i],out cmd.Wait) || cmd.Wait is < 0 or > 120)
                        throw new ArgumentException("等待时间应为 0 至 120 秒");
                    break;
                default:
                    if (cmd.Action!="--send" || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--",StringComparison.Ordinal))
                        throw new ArgumentException(Usage);
                    // Resolve against the caller's working directory before forwarding to the tray.
                    args[i]=Path.GetFullPath(args[i]).TrimEnd('\\');
                    paths.Add(args[i]);
                    break;
            }
        }
        if (cmd.Action=="--send")
        {
            if (!ShellMenu.Valid(paths.ToArray())) throw new ArgumentException("请指定 1 至 256 个普通本地文件或文件夹，不能发送整个磁盘或网络路径。");
            cmd.Files=paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        return cmd;
    }

    internal static string Json(object value) => new JavaScriptSerializer().Serialize(value);
    internal static string Error(string message) => Json(new {ok=false,state="error",message});

    internal static int Run(string[] args)
    {
        string result;
        int code;
        try
        {
            if (args.Length==1 && args[0] is "--help" or "-h")
            {
                Output(Json(new {ok=true,usage=Usage,defaultTarget="phone",note="默认只发给同步手机。文件仅 delivered 表示已送达，排队时用 --status 查询，勿重复发送。"}));
                return 0;
            }
            var cmd=Parse(args);
            if (EventWaitHandle.TryOpenExisting(App.Instance,out var handle)) handle.Dispose();
            else
            {
                if(cmd.Action=="--status") throw new IOException("蓝莓同步未运行，无法查询上次会话的任务。");
                using var host = Process.Start(new ProcessStartInfo(ShellMenu.Exe,"--command-host")
                {
                    UseShellExecute=true, WindowStyle=ProcessWindowStyle.Hidden,
                    WorkingDirectory=Path.GetDirectoryName(ShellMenu.Exe)!
                });
                if(host==null) throw new IOException("未能启动蓝莓同步");
            }
            result=ShellBridge.Command(args);
            var timer=Stopwatch.StartNew();
            var json=new JavaScriptSerializer();
            while(true)
            {
                var reply=json.Deserialize<Dictionary<string,object>>(result);
                code=reply["ok"] is true ? 0 : 1;
                if(code!=0 || timer.Elapsed.TotalSeconds>=cmd.Wait || reply["state"] is not ("queued" or "transferring")) break;
                Thread.Sleep(300);
                // Only query an accepted job. Never replay a send after a lost response.
                try { result=ShellBridge.Command(["--status",(string)reply["jobId"]]); }
                catch(IOException) { break; }
            }
        }
        catch(ArgumentException ex) { result=Error(ex.Message); code=2; }
        catch(Exception ex) { result=Error(ex.Message); code=1; }
        Output(result);
        return code;
    }

    [DllImport("kernel32.dll")] static extern bool AttachConsole(uint processId);
    [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int kind);
    [DllImport("kernel32.dll")] static extern bool GetConsoleMode(IntPtr handle,out uint mode);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    static extern bool WriteConsoleW(IntPtr handle,string text,int size,out uint written,IntPtr reserved);

    // GUI binaries do not inherit an interactive console. Preserve redirected
    // handles for automation, including PowerShell's native-command pipeline.
    static void Output(string json)
    {
        try
        {
            var handle=GetStdHandle(-11);
            if(handle==IntPtr.Zero || handle==new IntPtr(-1))
            {
                if(!AttachConsole(uint.MaxValue)) return;
                handle=GetStdHandle(-11);
            }
            string line=json+"\r\n";
            if(GetConsoleMode(handle,out _)) WriteConsoleW(handle,line,line.Length,out _,IntPtr.Zero);
            else
            {
                using var output=Console.OpenStandardOutput();
                var bytes=Encoding.UTF8.GetBytes(line);
                output.Write(bytes,0,bytes.Length);
            }
        }
        catch(IOException) { /* The caller closed its output pipe. */ }
    }
}

public partial class MainWindow
{
    // Store only terminal states, not file contents, paths or clipboard text.
    readonly Queue<(string Id,string Json)> commandResults = new();

    string CommandStatus(string id)
    {
        var result=commandResults.FirstOrDefault(r=>r.Id==id);
        if(result.Json!=null) return result.Json;
        return engine.Quick.FindOutgoing(id) is { } job ? DescribeJob(job)
            : QuickCommand.Error("找不到本次运行中的任务，请查看快传历史。");
    }

    string DescribeJob(QuickJob job)
    {
        var state=job.State switch
        {
            QuickState.Completed=>"delivered", QuickState.Rejected=>"rejected",
            QuickState.Cancelled=>"cancelled", QuickState.Failed=>"failed",
            QuickState.Transferring=>"transferring", _=>"queued"
        };
        var target=job.DeviceName.Length==0 ? PeerName(job.Device) : job.DeviceName;
        return QuickCommand.Json(new {ok=!job.Finished || job.State==QuickState.Completed,
            state,jobId=job.Id,target,count=job.Files.Length,bytes=job.Total,
            message=job.Finished ? job.Message : new QuickCard(job,false,IsOnline(job.Device)).Heading});
    }

    internal async Task<string> RunQuickCommand(string[] args)
    {
        try
        {
            if (closing) return QuickCommand.Error("蓝莓同步正在退出");
            var cmd=QuickCommand.Parse(args);
            if(cmd.Action=="--status") return CommandStatus(cmd.Value);
            var targets=Targets();
            if(cmd.Action=="--devices")
                return QuickCommand.Json(new {ok=true,state="devices",devices=targets.Select(d=>new {
                    id=d.Id==""?"phone":d.Id,name=d.Name,online=d.Online,isSyncPhone=d.Id=="",selected=d.Current
                }).ToArray()});

            // "phone" is reserved. Never route a missing phone to a default/online PC.
            bool phone=string.Equals(cmd.Target,"phone",StringComparison.OrdinalIgnoreCase);
            var matches=targets.Where(d=>phone ? d.Id=="" : string.Equals(d.Id,cmd.Target,StringComparison.OrdinalIgnoreCase)
                || string.Equals(d.Name,cmd.Target,StringComparison.OrdinalIgnoreCase)).ToArray();
            if(matches.Length!=1)
                return QuickCommand.Error(phone ? "未配对同步手机。请用 --devices 查看设备，必要时用 --to 指定设备 ID。" :
                    "没有唯一匹配的设备。请用 --devices 查看设备，再用 --to 指定设备 ID。");
            var device=matches[0];
            string id=device.Id, target=device.Name, pair=PairId(id);
            if(pair=="" || busy) return QuickCommand.Error("设备或同步状态正在变化，请稍后再试。");
            if(cmd.Action=="--text")
            {
                var item=ClipboardRelay.Prepare(cmd.Value);
                if(engine.Clips.LimitFor(id)!="") return QuickCommand.Error(engine.Clips.LimitFor(id));
                if(!cmd.Preview) engine.Clips.Send(item,id);
                return QuickCommand.Json(new {ok=true,state=cmd.Preview?"preview":"submitted",target,online=device.Online,
                    message=cmd.Preview?"未发送":"文字已提交，最多等待 5 分钟，不代表已送达。"});
            }

            if(engine.Quick.LimitFor(id)!="") return QuickCommand.Error(engine.Quick.LimitFor(id));
            if(preparingQuick) return QuickCommand.Error("正在准备其他文件，请稍后再试。");
            preparingQuick=true;
            try
            {
                var archive = await Task.Run(()=>
                {
                    bool package=false;
                    foreach(var file in cmd.Files)
                    {
                        bool folder=Directory.Exists(file);
                        ShellMenu.CheckLocal(file,engine.Quick.History,folder);
                        package|=folder;
                    }
                    return package;
                });
                if(closing || busy || PairId(id)!=pair || PeerName(id)!=target)
                    return QuickCommand.Error("目标设备已变化，未发送。");
                if(cmd.Preview) return QuickCommand.Json(new {ok=true,state="preview",target,online=IsOnline(id),
                    files=cmd.Files,archive,message="未发送"});
                string jobId=await QueuePaths(cmd.Files,id);
                return CommandStatus(jobId);
            }
            finally {preparingQuick=false;}
        }
        catch(Exception ex) { return QuickCommand.Error(ex.Message); }
    }
}
