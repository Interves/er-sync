using System.Net;
using System.Net.NetworkInformation;

namespace Berry;

// Inspect only this machine's interfaces and the selected peer's existing session.
internal sealed record ConnectionCheck(string Title, string Advice)
{
    internal static (string Addresses, bool? SameSubnet) LocalNetwork(string? host)
    {
        var addresses = new List<string>();
        bool? same = null;
        var peer = IPAddress.TryParse(host, out var remote) && BerryLan.Private(remote) ? remote.GetAddressBytes() : null;
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var entry in nic.GetIPProperties().UnicastAddresses)
                {
                    if (!BerryLan.Private(entry.Address)) continue;
                    addresses.Add(entry.Address.ToString());
                    if (peer == null || same == true) continue;
                    int prefix;
                    try { prefix = entry.PrefixLength; }
                    catch (Exception) { continue; }
                    if (prefix is < 1 or > 32) continue;
                    same = Matches(entry.Address.GetAddressBytes(), peer, prefix);
                }
            }
            return (string.Join("、", addresses.Distinct()),same);
        }
        catch (Exception) { return ("无法读取",null); }
    }

    internal static bool Matches(byte[] local, byte[] peer, int bits)
    {
        for (int i = 0; bits > 0; i++, bits -= 8)
            if (((local[i] ^ peer[i]) >> Math.Max(0,8-bits)) != 0) return false;
        return true;
    }

    internal static ConnectionCheck Evaluate(bool paired, bool online, bool hasAddress, bool? sameSubnet,
        string error, string compatibility, bool pending)
    {
        if (error.StartsWith("配对已撤销") || error.StartsWith("配对记录不可用"))
            return new("配对已失效", "请在电脑端显示新的配对码，用手机重新扫码。");
        if (!paired) return new("尚未连接设备", "先让两端接入同一局域网，再打开设备管理进行配对。");
        if (error == Wire.Incompatible || compatibility == Wire.Incompatible)
            return new("两端版本不兼容", Wire.Incompatible);
        if (online) return new("连接正常", compatibility != "" ? compatibility :
            pending ? "连接可用。请查看快传或剪贴板中等待确认的任务。" : "已与这台设备完成通信，可以收发文件和剪贴板内容。");
        if (!hasAddress) return new("未检测到局域网地址", "请连接 Wi-Fi 或有线网络，确认本机已分配局域网 IPv4 地址。");
        if (error.StartsWith("互传监听失败")) return new("未能启动设备互传", "请检查本机的互传端口是否被占用，然后重启应用。");
        if (error.StartsWith("电脑已响应")) return new("电脑已响应，协议无响应", "请确认对方正在运行蓝莓同步，检查两端版本。");
        if (sameSubnet == false) return new("上次连接地址与本机不在同一网段", "对方可能更换了网络或地址。请确认两端在同一局域网，打开对方应用后重新检测。");
        return new("设备离线或暂时不可达", "请先在对方设备打开蓝莓同步。如果两端已在同一局域网，请检查访客网络、设备隔离和防火墙。仅凭超时无法确定是否被隔离。");
    }

    internal static async Task<ConnectionCheck> Inspect(Engine engine, string id, bool paired,
        Func<bool> online, Func<string> error, string? host)
    {
        var local = await Task.Run(() => LocalNetwork(host));
        var direct = id != "";
        var peer = direct ? engine.Devices.Peers.FirstOrDefault(p => p.Id == id) : null;
        var result = Evaluate(paired, online(), local.Addresses != "", local.SameSubnet,
            direct ? peer?.Client == null ? engine.Devices.Error : "" : error(),
            direct ? "" : engine.Compatibility, engine.PendingTransfer(id));
        string detail = "本机地址　" + (local.Addresses == "" ? "未连接" : local.Addresses);
        if (host != null) detail += "\n上次地址　" + host;
        if (paired)
        {
            long seen = peer == null ? engine.LastContactTicks : Interlocked.Read(ref peer.Seen);
            if (seen > 0) detail += "\n最近通信　" + new DateTime(seen, DateTimeKind.Utc).ToLocalTime().ToString("MM-dd HH:mm:ss");
        }
        detail += "\n" + (direct ? "设备互传　" + Transport.DirectPort : "同步配对　" + BerryLan.Port) + " · TCP / UDP";
        return result with { Advice = result.Advice + "\n\n" + detail };
    }
}
