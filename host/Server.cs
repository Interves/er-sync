using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Berry;

public sealed class Server : IDisposable
{
    readonly object gate = new();
    readonly HashSet<TcpClient> sessions = new();
    readonly Action<Stream> serve;
    readonly Engine? live;
    readonly string file;
    readonly byte[] pfx, pin;
    readonly X509Certificate2 certificate;
    readonly TcpListener listener = new(IPAddress.Any, BerryLan.Port) { ExclusiveAddressUse = true };
    UdpClient? discovery;
    volatile bool closed;
    byte[]? token, invite;
    DateTime expires;
    string peer = "";
    public string Peer { get { lock (gate) return peer; } }
    // Scope local preferences to the protected identity file, not a display
    // name. A fresh pairing always rewrites that file, including on older builds.
    string pairingId = "";
    internal string PairingId { get { lock (gate) return peer.Length == 0 ? "" : pairingId; } }

    public Server(string dataDir, Engine engine) : this(dataDir,engine.Serve) => live=engine;

    public Server(string dataDir, Action<Stream> serve)
    {
        this.serve = serve ?? throw new ArgumentNullException(nameof(serve));
        Directory.CreateDirectory(dataDir);
        file = Path.Combine(dataDir, "identity.bin");
        if (File.Exists(file))
        {
            byte[] saved = File.ReadAllBytes(file);
            pairingId = Catalog.Hash(saved);
            byte[] bytes = ProtectedData.Unprotect(saved, null, DataProtectionScope.CurrentUser);
            using var reader = new BinaryReader(new MemoryStream(bytes), BerryLan.Utf8);
            if (reader.ReadByte() != 1) throw new InvalidDataException("电脑身份文件版本不兼容。");
            peer = reader.ReadString();
            if (peer.Length > 0) token = BerryLan.Read(reader.BaseStream, 32);
            int length = reader.ReadInt32();
            if (length < 1 || reader.BaseStream.Length - reader.BaseStream.Position != length)
                throw new InvalidDataException("电脑身份文件不完整。");
            pfx = BerryLan.Read(reader.BaseStream, length);
        }
        else
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=BerrySync", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
            pfx = cert.Export(X509ContentType.Pfx);
            Save("", null);
        }
        certificate = new X509Certificate2(pfx, (string?)null, X509KeyStorageFlags.UserKeySet);
        pin = BerryLan.Hash(certificate.RawData);
    }

    void Save(string name, byte[]? key)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data, BerryLan.Utf8, true);
        writer.Write((byte)1);
        writer.Write(name);
        if (key != null) writer.Write(key);
        writer.Write(pfx.Length);
        writer.Write(pfx);
        writer.Flush();
        var encrypted = ProtectedData.Protect(data.ToArray(), null, DataProtectionScope.CurrentUser);
        string temp = file + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(encrypted, 0, encrypted.Length);
                output.Flush(true);
            }
            if (File.Exists(file)) File.Replace(temp, file, null);
            else File.Move(temp, file);
            pairingId = Catalog.Hash(encrypted);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public string[] Addresses() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .Select(n => n.GetIPProperties()).OrderByDescending(p => p.GatewayAddresses.Count > 0)
        .SelectMany(p => p.UnicastAddresses).Select(a => a.Address).Where(BerryLan.Private)
        .Select(a => a.ToString()).Distinct().ToArray();

    public void Start()
    {
        lock (gate)
        {
            if (closed) throw new ObjectDisposedException(nameof(Server));
            if (discovery != null) return;
            var udp = new UdpClient(AddressFamily.InterNetwork) { ExclusiveAddressUse = true };
            try
            {
                udp.Client.Bind(new IPEndPoint(IPAddress.Any, BerryLan.Port));
                listener.Start(8);
            }
            catch { udp.Close(); throw; }
            discovery = udp;
            _ = Task.Run(() => Discover(udp));
            _ = Task.Run(Accept);
        }
    }

    public string Invite(string ip)
    {
        if (!Addresses().Contains(ip)) throw new ArgumentException("请选择本机有效的局域网 IPv4 地址。");
        lock (gate)
        {
            if (closed || discovery == null) throw new InvalidOperationException("局域网服务未开启。");
            if (token != null) throw new InvalidOperationException("请先解除原手机的配对。");
            invite = BerryLan.Random32();
            expires = DateTime.UtcNow.AddMinutes(5);
            return Transport.Encode(IPAddress.Parse(ip), pin, invite, true);
        }
    }

    public void CancelInvite()
    {
        lock (gate) invite = null;
    }

    public void Forget()
    {
        lock (gate)
        {
            if (closed) throw new ObjectDisposedException(nameof(Server));
            if (token != null) Save("", null);
            token = invite = null;
            peer = "";
            foreach (var tcp in sessions) BerryLan.Abort(tcp);
        }
    }

    async Task Discover(UdpClient udp)
    {
        while (!closed)
        {
            try
            {
                var packet = await udp.ReceiveAsync().ConfigureAwait(false);
                int offset = BerryLan.Header.Length + 1;
                if (packet.Buffer.Length != offset + 64 || !BerryLan.Private(packet.RemoteEndPoint.Address)) continue;
                byte[]? key;
                lock (gate) key = token;
                if (key == null) continue;
                var nonce = new byte[32];
                Buffer.BlockCopy(packet.Buffer, offset, nonce, 0, nonce.Length);
                if (!BerryLan.Equal(packet.Buffer, BerryLan.Discovery(key, nonce, false))) continue;
                var response = BerryLan.Discovery(key, nonce, true);
                udp.Send(response, response.Length, packet.RemoteEndPoint);
            }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { if (!closed) await Task.Delay(200).ConfigureAwait(false); }
        }
    }

    async Task Accept()
    {
        while (!closed)
        {
            try
            {
                var tcp = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                lock (gate)
                {
                    if (closed || sessions.Count >= 6 || token == null && (invite == null || DateTime.UtcNow >= expires))
                    {
                        tcp.Dispose();
                        continue;
                    }
                    sessions.Add(tcp);
                }
                _ = Task.Run(() => Handle(tcp));
            }
            catch (Exception) when (closed) { return; }
            catch (SocketException) { await Task.Delay(200).ConfigureAwait(false); }
        }
    }

    async Task Handle(TcpClient tcp)
    {
        try
        {
            if (tcp.Client.LocalEndPoint is not IPEndPoint local || !BerryLan.Private(local.Address) ||
                tcp.Client.RemoteEndPoint is not IPEndPoint remote || !BerryLan.Private(remote.Address)) return;
            tcp.NoDelay = true;
            using var deadline = new CancellationTokenSource(BerryLan.HandshakeMs);
            using var abort = deadline.Token.Register(() => BerryLan.Abort(tcp));
            using var tls = new BerryStream(tcp.GetStream(), false);
            tls.AuthenticateAsServer(certificate, false, SslProtocols.Tls12, false);
            if (!BerryLan.Equal(BerryLan.Read(tls, BerryLan.Header.Length), BerryLan.Header)) return;
            int op = tls.ReadByte();
            byte[] key = BerryLan.Read(tls, 32);
            int length = tls.ReadByte();
            if (length is < 0 or > 144) return;
            string name = BerryLan.Utf8.GetString(BerryLan.Read(tls, length));
            byte[] reply = [BerryLan.Rejected];
            lock (gate)
            {
                if (closed) return;
                if (op == BerryLan.Pair && name.Length > 0 && token == null && invite != null &&
                    DateTime.UtcNow < expires && BerryLan.Equal(invite, key))
                {
                    string phone = BerryLan.Name(name);
                    var secret = BerryLan.Random32();
                    Save(phone, secret);
                    peer = phone;
                    token = secret;
                    invite = null;
                    reply = new byte[] { BerryLan.OK }.Concat(secret).ToArray();
                }
                else if ((op == BerryLan.Call || (op is BerryLan.Live or BerryLan.Priority or BerryLan.Resume) && live!=null) && length == 0 && token != null && BerryLan.Equal(token, key))
                    reply = [BerryLan.OK];
            }
            tls.Write(reply, 0, reply.Length);
            tls.Flush();
            if (op == BerryLan.Pair || reply[0] != BerryLan.OK) return;
            deadline.CancelAfter(Timeout.Infinite);
            tls.ReadTimeout = tls.WriteTimeout = BerryLan.IdleMs;
            tls.Resume=op==BerryLan.Resume;
            tls.Priority=tls.Resume || op==BerryLan.Priority;
            if(op==BerryLan.Live || tls.Priority)
                await LiveChannel.Serve(tls,live!,"",command=>{
                    if(command==LiveChannel.Full) serve(tls);
                    else live!.FastExchange(tls,true);
                },()=>BerryLan.Abort(tcp)).ConfigureAwait(false);
            else serve(tls);
        }
        catch (Exception) { /* A failed handshake or interrupted transfer ends only this session. */ }
        finally
        {
            lock (gate) sessions.Remove(tcp);
            tcp.Dispose();
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (closed) return;
            closed = true;
            token = invite = null;
            listener.Stop();
            discovery?.Close();
            foreach (var tcp in sessions) BerryLan.Abort(tcp);
            certificate.Dispose();
        }
    }
}
