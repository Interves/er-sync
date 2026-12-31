using System.Text;

namespace Berry;

internal static class SupportChecks
{
    internal static void Run(Action<bool,string> check)
    {
        string Release(string tag, string asset, string preview = "false", string draft = "false", string state = "uploaded")
            => $$"""{"tag_name":"{{tag}}","draft":{{draft}},"prerelease":{{preview}},"assets":[{"name":"{{asset}}","state":"{{state}}","size":123}]}""";
        var win = Updates.Asset(false);
        var apk = Updates.Asset(true);
        var json = Encoding.UTF8.GetBytes("[" + string.Join(",",
            Release("v5.3.1", apk),Release("v6.0.0",win,"true"),Release("v5.4.0",win,draft:"true"),
            Release("v5.2.0",win,state:"starter"),Release("v8.0.0", "unknown.apk"),Release("v6.0.0-beta",apk),
            Release("v3.11.0",win),Release("v3.9.0",win),Release("v3.4.0",apk)) + "]");
        check(Updates.Find(json,true,out _) == new Version(5,3,1) && Updates.Find(json,false,out _) == new Version(3,11,0),
            "release checks select stable uploaded artifacts independently and compare versions numerically");
        check(Updates.Find(Encoding.UTF8.GetBytes("[]"),false,out bool more)==null && !more &&
            Updates.Download(new Version(2,7,0),true)=="https://github.com/Interves/er-sync/releases/download/v2.7.0/ErSync-Android-arm64.apk",
            "missing release is not reported as current and QR download uses the canonical repository");
        check(ConnectionCheck.Matches([192,168,5,100],[192,168,4,22],23) &&
            !ConnectionCheck.Matches([192,168,5,100],[192,168,4,22],24),
            "diagnosis uses the network prefix, including networks wider than /24");
        ConnectionCheck Test(bool paired=true,bool online=false,bool address=true,bool? local=null,string error="") =>
            ConnectionCheck.Evaluate(paired,online,address,local,error,"",false);
        check(Test(false).Title.Contains("尚未") && Test(address:false).Title.Contains("局域网地址") &&
            Test(local:false).Title.Contains("网段") && Test().Advice.Contains("无法确定") &&
            Test(online:true,local:false).Title=="连接正常" && Test(error:Wire.Incompatible).Title.Contains("不兼容") &&
            Test(error:"配对已撤销").Title.Contains("失效"), "diagnosis distinguishes an active link, pairing, missing LAN, changed subnet, offline and version mismatch");
        var stats = new TransferStats(2,8192,2000);
        check(stats.Timing(n=>n.ToString()).Contains("4096/s") && !new TransferStats(1,0,1200).Timing(n=>"").Contains("/s") &&
            !new TransferStats(1,4,2).Timing(n=>"").Contains("/s") && default(TransferStats).Timing(n=>"")=="",
            "average speed uses actual batch bytes and suppresses misleading numbers for empty, instant and legacy jobs");
        check(ConnectionTiming.PrimarySeconds(4,false,false,false,true)==90 &&
            ConnectionTiming.PrimarySeconds(4,true,false,false,true)==8 &&
            ConnectionTiming.PrimarySeconds(4,false,false,true,true)==30 &&
            ConnectionTiming.PrimarySeconds(0,false,true,false,true)==12,
            "only a background phone without a LAN, a live link or queued work extends failed retries");
        var sample = new QuickJob();
        sample.StartTiming();
        sample.Advance(1000);
        sample.PauseTiming();
        long paused = sample.ElapsedMs;
        Thread.Sleep(45);
        check(sample.Snapshot().ElapsedMs == paused && paused > 0, "interruption freezes transfer time");
    }
}
