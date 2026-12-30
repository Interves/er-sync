using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;

namespace Berry;

// Authentication is separate from the file protocol. Only the TLS stream after
// mutual identification ever reaches the sync engine.
internal sealed class BerryStream(Stream stream,bool leaveOpen,RemoteCertificateValidationCallback? verify=null)
    : SslStream(stream,leaveOpen,verify)
{
    internal bool Priority, Resume;
}

internal static class BerryLan
{
#if BERRY_TEST_PORT
    internal const int Port = 38779;
#else
    internal const int Port = 38769;
#endif
    internal const int HandshakeMs = 10000, IdleMs = 120000;
    internal const byte Pair = 1, Call = 2, Live = 3, Priority = 4, Resume = 5, OK = 0, Rejected = 1, Busy = 2;
    internal static readonly byte[] Header = Encoding.ASCII.GetBytes("BERRY1");
    internal static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    internal static bool Private(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        return b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168;
    }

    internal static byte[] Random32()
    {
        using var rng = RandomNumberGenerator.Create();
        var bytes = new byte[32];
        rng.GetBytes(bytes);
        return bytes;
    }

    internal static byte[] Hash(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return sha.ComputeHash(bytes);
    }

    internal static bool Equal(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        int diff = 0;
        for (int i = 0; i < a.Length; ++i) diff |= a[i] ^ b[i];
        return diff == 0;
    }

    internal static byte[] Read(Stream stream, int count)
    {
        var bytes = new byte[count];
        for (int offset = 0; offset < count;)
        {
            int n = stream.Read(bytes, offset, count - offset);
            if (n == 0) throw new EndOfStreamException();
            offset += n;
        }
        return bytes;
    }

    internal static void Abort(TcpClient tcp)
    {
        // Close the underlying socket even when a synchronous handshake or read is pending.
        try { tcp.Client?.Close(0); } catch (ObjectDisposedException) { }
    }

    internal static string Name(string value)
    {
        var text = new string(value.Where(c => !char.IsControl(c) && !char.IsSurrogate(c) &&
            char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).Take(48).ToArray()).Trim();
        return text.Length == 0 ? "Android" : text;
    }

    // Only paired clients can elicit a discovery response. The UDP traffic
    // carries a fresh nonce, not a reusable credential or any file metadata.
    internal static byte[] Discovery(byte[] key, byte[] nonce, bool reply)
    {
        using var mac = new HMACSHA256(key);
        byte[] body = Header.Concat(new byte[] { reply ? (byte)'R' : (byte)'Q' }).Concat(nonce).ToArray();
        return body.Concat(mac.ComputeHash(body)).ToArray();
    }
}

public sealed class Transport
{
    const string Invitation = "BERRY1", Credential = "BERRY1-PEER";
    volatile IPAddress address;
    readonly byte[] pin, secret;
    readonly int port;
    internal const string DirectPrefix = "BERRY-DIRECT|";
    internal const int DirectPort = BerryLan.Port + 1;
    readonly HashSet<CancellationTokenSource> calls = new();
    public string Host => address.ToString();

    internal static string Encode(IPAddress ip, byte[] pin, byte[] secret, bool invitation) =>
        string.Join("|", invitation ? Invitation : Credential, ip.ToString(),
            Convert.ToBase64String(pin), Convert.ToBase64String(secret));

    public Transport(string credential) : this(credential, false) { }

    internal Transport(string text, bool invitation, int servicePort = BerryLan.Port)
    {
        port = servicePort;
        if (text != null && text.Length <= 200)
        {
            string[] fields = text.Trim().Split('|');
            if (fields.Length == 4 && fields[0] == (invitation ? Invitation : Credential) &&
                IPAddress.TryParse(fields[1], out var ip) && ip.ToString() == fields[1] && BerryLan.Private(ip))
            {
                try
                {
                    address = ip;
                    pin = Convert.FromBase64String(fields[2]);
                    secret = Convert.FromBase64String(fields[3]);
                    if (pin.Length == 32 && secret.Length == 32) return;
                }
                catch (FormatException) { }
            }
        }
        throw new FormatException(invitation ? "配对码格式错误，请使用电脑端生成的二维码。" : "设备凭证无效，请重新配对。");
    }

    public static string Pair(string invitation, string phoneName)
    {
        var client = new Transport(invitation, true);
        byte[] name = BerryLan.Utf8.GetBytes(BerryLan.Name(phoneName ?? ""));
        string result = "";
        try
        {
            client.Exchange(client.address, name, CancellationToken.None, stream =>
                result = Encode(client.address, client.pin, BerryLan.Read(stream, 32), false));
        }
        catch (Exception ex) when (NetworkError(ex))
        {
            throw new IOException("配对连接失败，请检查电脑地址、同一局域网及防火墙。", ex);
        }
        return result;
    }

    internal static (string Credential, string Name) Join(string code, string localName, int servicePort)
    {
        if (!code.StartsWith(DirectPrefix, StringComparison.Ordinal)) throw new IOException("请使用设备互传配对码");
        var client = new Transport(Invitation+"|"+code.Substring(DirectPrefix.Length),true,servicePort);
        string key="", name="";
        client.Exchange(client.address, BerryLan.Utf8.GetBytes(BerryLan.Name(localName)), CancellationToken.None, stream =>
        {
            key=Encode(client.address,client.pin,BerryLan.Read(stream,32),false);
            int length=stream.ReadByte();
            if (length is < 1 or > 144) throw new InvalidDataException();
            name=BerryLan.Name(BerryLan.Utf8.GetString(BerryLan.Read(stream,length)));
        });
        return (key,name);
    }

    public void Cancel()
    {
        LiveChannel.Client? previous;
        lock (calls)
        {
            previous=live; live=null;
            foreach (var source in calls) source.Cancel();
        }
        previous?.Dispose();
    }

    static bool NetworkError(Exception ex) => ex is IOException or SocketException or AuthenticationException or ObjectDisposedException;

    public void Call(Action<Stream> talk) => CallCore(talk);

    sealed class LiveUnavailable : Exception { }
    volatile LiveChannel.Client? live;
    DateTime tryLiveAgain, tryPriorityAgain, tryResumeAgain;
    internal bool Connected => live is { Closed:false };
    internal int Connections { get; private set; }

    // Called by the same single-flight scheduler as short calls. A peer that
    // rejects the new operation has not received any application payload.
    internal bool TryLive(Action wake, byte command, Action<Stream> round)
    {
        if (DateTime.UtcNow < tryLiveAgain) return false;
        var current=live;
        if(current==null || current.Closed)
        {
            // Only retry a capability rejected before any application data.
            byte mode=DateTime.UtcNow>=tryResumeAgain ? BerryLan.Resume :
                DateTime.UtcNow>=tryPriorityAgain ? BerryLan.Priority : BerryLan.Live;
            while(true)
            {
                try { CallCore(_=>{},liveWake:wake,mode:mode); break; }
                catch(LiveUnavailable)
                {
                    var retry=DateTime.UtcNow.AddMinutes(5);
                    if(mode==BerryLan.Resume) { tryResumeAgain=retry; mode=BerryLan.Priority; }
                    else if(mode==BerryLan.Priority) { tryPriorityAgain=retry; mode=BerryLan.Live; }
                    else { tryLiveAgain=retry; return false; }
                }
            }
            current=live;
            if(current==null) throw new OperationCanceledException();
        }
        try { current.Run(command,round); return true; }
        catch
        {
            current.Dispose();
            throw;
        }
    }

    // A fixed-version PC closes the authenticated stream on an unrecognised
    // first header. Retry only that case, never after any reply or operation.
    internal sealed class NoProtocolReply : IOException { }
    int preferred = Wire.Negotiated;
    DateTime probeAgain;
    internal void Sync(Action<Stream, int> talk)
    {
        int first = DateTime.UtcNow >= probeAgain ? Wire.Negotiated : preferred;
        int[] formats = [Wire.Negotiated, Wire.V12, Wire.V11, Wire.V10];
        var order = new[] { first }.Concat(formats.Where(f => f != first)).ToArray();
        int index = 0;
        CallCore(stream =>
        {
            int header = order[index];
            talk(stream, header);
            if (preferred != header || DateTime.UtcNow >= probeAgain)
            {
                preferred = header;
                probeAgain = DateTime.UtcNow.AddMinutes(1);
            }
        }, () => ++index < order.Length);
    }

    void CallCore(Action<Stream> talk, Func<bool>? next = null, Action? liveWake = null, byte mode=BerryLan.Live)
    {
        using var source = new CancellationTokenSource();
        lock (calls) calls.Add(source);
        bool canDiscover = true;
        void Run(Stream stream)
        {
            canDiscover = false;
            talk(stream);
        }
        try
        {
            // A failed address can trigger discovery once, before the first
            // authenticated stream. Header fallback never invokes discovery.
            var target = address;
            while (true)
            {
                try { Exchange(target, null, source.Token, Run, liveWake, mode); return; }
                catch (Exception ex) when (canDiscover && NetworkError(ex))
                {
                    source.Token.ThrowIfCancellationRequested();
                    var found = Discover(source.Token);
                    if (found == null) throw new IOException("找不到电脑，请检查同一局域网及防火墙。", ex);
                    target = found;
                    canDiscover = false;
                    continue;
                }
                catch (NoProtocolReply) when (next != null)
                {
                    if (!next()) throw new IOException("电脑已响应，但未返回同步协议。请检查连接或更新电脑端。");
                }
                source.Token.ThrowIfCancellationRequested();
            }
        }
        catch (Exception ex) when (source.IsCancellationRequested)
        {
            throw new OperationCanceledException("连接已取消。", ex, source.Token);
        }
        finally { lock (calls) calls.Remove(source); }
    }

    void Exchange(IPAddress ip, byte[]? name, CancellationToken cancel, Action<Stream> run, Action? liveWake=null,byte mode=BerryLan.Live)
    {
        var tcp = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        BerryStream? tls=null;
        bool retained=false;
        try
        {
            using var registration = cancel.Register(() => BerryLan.Abort(tcp));
            using var deadline = new CancellationTokenSource(name == null ? 3000 : BerryLan.HandshakeMs);
            using var abort = deadline.Token.Register(() => BerryLan.Abort(tcp));
            cancel.ThrowIfCancellationRequested();
            tcp.Connect(ip, port);
            deadline.CancelAfter(BerryLan.HandshakeMs);
            tls = new BerryStream(tcp.GetStream(), false, (_, cert, _, _) =>
                cert != null && BerryLan.Equal(pin, BerryLan.Hash(cert.GetRawCertData())));
            tls.AuthenticateAsClient("BerrySync", null, SslProtocols.Tls12, false);
            byte[] hello = BerryLan.Header.Concat(new[] { name != null ? BerryLan.Pair : liveWake == null ? BerryLan.Call : mode })
                .Concat(secret).Concat(new[] { (byte)(name?.Length ?? 0) }).Concat(name ?? Array.Empty<byte>()).ToArray();
            tls.Write(hello, 0, hello.Length);
            tls.Flush();
            byte status = BerryLan.Read(tls, 1)[0];
            if (status == BerryLan.Busy && liveWake != null) throw new InvalidOperationException("设备正在传输，请稍后再试。");
            if (status == BerryLan.Rejected && liveWake != null) throw new LiveUnavailable();
            if (status == BerryLan.Rejected) throw new UnauthorizedAccessException(name == null ?
                "配对已撤销，请重新配对。" : "配对码已使用或已失效，请在电脑上刷新。");
            if (status != BerryLan.OK) throw new InvalidDataException("不支持的电脑端版本。");
            if (name == null)
            {
                deadline.CancelAfter(Timeout.Infinite);
                tls.ReadTimeout = tls.WriteTimeout = BerryLan.IdleMs;
                address = ip;
            }
            cancel.ThrowIfCancellationRequested();
            if(liveWake==null) run(tls);
            else
            {
                lock(calls)
                {
                    cancel.ThrowIfCancellationRequested();
                    tls.Resume=mode==BerryLan.Resume;
                    tls.Priority=tls.Resume || mode==BerryLan.Priority;
                    live=new LiveChannel.Client(tcp,tls,liveWake);
                    Connections++;
                    retained=true;
                }
            }
        }
        finally { if(!retained) { tls?.Dispose(); tcp.Dispose(); } }
    }

    static IEnumerable<IPAddress> Broadcasts()
    {
        var targets = new HashSet<IPAddress> { IPAddress.Broadcast };
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                foreach (var entry in nic.GetIPProperties().UnicastAddresses)
                {
                    if (!BerryLan.Private(entry.Address) || entry.IPv4Mask == null) continue;
                    var ip = entry.Address.GetAddressBytes();
                    var mask = entry.IPv4Mask.GetAddressBytes();
                    var target = new IPAddress(ip.Zip(mask, (a, b) => (byte)(a | ~b)).ToArray());
                    if (BerryLan.Private(target) && !target.Equals(entry.Address)) targets.Add(target);
                }
            }
        }
        catch (Exception ex) when (ex is NetworkInformationException or NotSupportedException or SocketException)
        { /* Some Android versions expose only the limited broadcast route. */ }
        return targets;
    }

    IPAddress? Discover(CancellationToken cancel)
    {
        byte[] nonce = BerryLan.Random32();
        byte[] query = BerryLan.Discovery(secret, nonce, false), expected = BerryLan.Discovery(secret, nonce, true);
        using var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        using var registration = cancel.Register(udp.Close);
        var targets = Broadcasts();
        for (int attempt = 0; attempt < 2; attempt++)
        {
            cancel.ThrowIfCancellationRequested();
            bool sent = false;
            foreach (var target in targets)
            {
                try { udp.Send(query, query.Length, new IPEndPoint(target, port)); sent = true; }
                catch (SocketException) { }
            }
            if (!sent) break;
            var wait = Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < 600)
            {
                cancel.ThrowIfCancellationRequested();
                udp.Client.ReceiveTimeout = Math.Max(1, 600 - (int)wait.ElapsedMilliseconds);
                var sender = new IPEndPoint(IPAddress.Any, 0);
                try
                {
                    byte[] reply = udp.Receive(ref sender);
                    if (sender != null && sender.Port == port && BerryLan.Private(sender.Address) &&
                        BerryLan.Equal(reply, expected)) return sender.Address;
                }
                catch (SocketException) { break; }
            }
        }
        return null;
    }
}
