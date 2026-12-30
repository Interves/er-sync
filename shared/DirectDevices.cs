using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Berry;

internal sealed record DeviceChoice(string Id, string Name, bool Online, bool Current, bool Recommended)
{
    internal string Glyph {get;init;}="";
    internal string Display=>Glyph+" "+Name;
    internal string Caption => Display + "  ·  " + (Online ? "在线" : "离线") +
        (Recommended ? "  ·  推荐" : Current ? "  ·  默认" : "") +
        (Id=="" && Name!="同步电脑" && Name!="同步手机" ? "  ·  同步" : "");
}

// Each additional pairing is an independent duplex channel. The empty key is
// reserved for the existing sync connection; it never enters this listener.
internal sealed class DirectPeer
{
    internal string Id = Guid.NewGuid().ToString("N"), Name = "", Credential = "";
    internal byte[]? Token;
    internal Transport? Client;
    internal int Busy, Again, Reconnect;
    internal int Failures;
    internal long NextCheck;
    // The listener owns these under DirectDevices.gate. A reconnect can
    // replace a stale idle socket, but never interrupt a transfer.
    internal TcpClient? Session;
    internal bool Exchanging;
    internal long Seen;
    internal bool Online => DateTime.UtcNow.Ticks-Interlocked.Read(ref Seen)<TimeSpan.FromSeconds(16).Ticks;
    internal volatile bool Removed;
}

internal sealed class DirectDevices : IDisposable
{
    readonly object gate = new();
    readonly List<DirectPeer> peers = new();
    readonly Dictionary<TcpClient,DirectPeer?> sockets = new();
    readonly string file;
    readonly Engine engine;
    readonly int port;
    TcpListener? listener;
    UdpClient? discovery;
    System.Threading.Timer? pulse;
    readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    X509Certificate2? certificate;
    byte[]? pfx, invite;
    DateTime expires;
    volatile bool enabled, closed;
    string selected="", primaryName="", localName;
    string[] recent=[];
    readonly Dictionary<string,byte> icons=new();
    internal int IconIndex(string id) {lock(gate) return icons.TryGetValue(id,out var icon)? icon:0;}
    internal string Glyph(string id,string name)
    {
#if ANDROID
        return QuickTools.Icon(name,IconIndex(id),false);
#else
        return QuickTools.Icon(name,IconIndex(id),id=="");
#endif
    }
    internal void SetIcon(string id,int value)
    {
        lock(gate)
        {
            if(value<0 || value>=QuickTools.Icons.Length || id!="" && !Known(id)) throw new IOException("设备或图标不可用");
            var old=IconIndex(id);
            if(value==0) icons.Remove(id);else icons[id]=(byte)value;
            try {Save();} catch {if(old==0) icons.Remove(id);else icons[id]=(byte)old;throw;}
        }
    }
    internal string DeviceName { get {lock(gate) return localName;} }
    internal string Selected { get {lock(gate) return selected;} }
    internal DirectPeer[] Peers { get {lock(gate) return peers.ToArray();} }
    internal bool HasPeers { get {lock(gate) return peers.Count!=0;} }
    internal event Action<string>? Updated;
    internal string Error { get; private set; } = "";
    internal string Name(string id,string primary)
    {
        lock(gate) return id=="" ? (primary=="" || primaryName=="" ? primary : primaryName) :
            peers.FirstOrDefault(p=>p.Id==id)?.Name ?? "已移除设备";
    }
    internal bool Online(string id,bool primary)
    {
        lock(gate) return id=="" ? primary : peers.Any(p=>p.Id==id && p.Online);
    }
    internal bool Known(string id) { lock(gate) return peers.Any(p=>p.Id==id); }

    // A hint never changes the destination. Only explicitly chosen defaults
    // influence ordering, never a one-off send, an incoming item or a rename.
    internal DeviceChoice[] Choices(string primary, bool connected)
    {
        lock(gate)
        {
            var devices = new List<(string Id, string Name, bool Online)>();
            if(primary!="") devices.Add(("",Name("",primary),connected));
            devices.AddRange(peers.Select(p=>(p.Id,p.Name,p.Online)));
            int Rank(string id)
            {
                if(id==selected) return -1;
                int index=Array.IndexOf(recent,id);
                return index<0 ? int.MaxValue : index;
            }
            var sorted=devices.OrderByDescending(p=>p.Online).ThenBy(p=>Rank(p.Id)).ToArray();
            bool suggest=sorted.Length>0 && sorted[0].Online && sorted[0].Id!=selected &&
                (sorted.Length==1 || !sorted[1].Online || recent.Contains(sorted[0].Id));
            return sorted.Select((p,index)=>new DeviceChoice(p.Id,p.Name,p.Online,p.Id==selected,
                suggest && index==0){Glyph=Glyph(p.Id,p.Name)}).ToArray();
        }
    }

    internal DirectDevices(Engine owner, string root, string name,int port=Transport.DirectPort)
    {
        engine=owner;
        file=Path.Combine(root,"direct.bin");
        localName=BerryLan.Name(name);
        this.port=port;
        if(!File.Exists(file)) return;
        try
        {
            byte[] data=File.ReadAllBytes(file);
#if !ANDROID
            data=ProtectedData.Unprotect(data,null,DataProtectionScope.CurrentUser);
#endif
            using var r=new BinaryReader(new MemoryStream(data),BerryLan.Utf8);
            if(r.ReadInt32()!=1) throw new InvalidDataException();
            localName=r.ReadString(); primaryName=r.ReadString(); selected=r.ReadString();
            int size=r.ReadInt32();
            if(size<0 || size>65536) throw new InvalidDataException();
            if(size>0) pfx=BerryLan.Read(r.BaseStream,size);
            int n=r.ReadInt32();
            if(n<0 || n>64) throw new InvalidDataException();
            for(int i=0;i<n;i++)
            {
                var d=new DirectPeer {Id=r.ReadString(),Name=r.ReadString(),Credential=r.ReadString()};
                if(!Guid.TryParseExact(d.Id,"N",out _) || peers.Any(p=>p.Id==d.Id)) throw new InvalidDataException();
                if(d.Credential=="") d.Token=BerryLan.Read(r.BaseStream,32);
                else d.Client=new Transport(d.Credential,false,port);
                peers.Add(d);
            }
            if(selected!="" && !Known(selected)) throw new InvalidDataException();
            // Optional tail. Earlier releases stop after the paired devices.
            if(r.BaseStream.Position<r.BaseStream.Length)
            {
                int count=r.ReadByte();
                if(count>4) throw new InvalidDataException();
                recent=Enumerable.Range(0,count).Select(_=>r.ReadString())
                    .Where(id=>id=="" || Known(id)).Distinct().ToArray();
            }
            else if(selected!="") recent=[selected];
            if(r.BaseStream.Position<r.BaseStream.Length)
            {
                int count=r.ReadByte();
                if(count>65) throw new InvalidDataException();
                for(int i=0;i<count;i++)
                {
                    string id=r.ReadString();
                    var value=r.ReadByte();
                    if((id=="" || Known(id)) && value<QuickTools.Icons.Length) icons[id]=value;
                }
            }
            Route(selected); PublishNames();
        }
        catch(Exception ex) {throw new IOException("设备列表读取失败，请检查本机应用数据。",ex);}
    }

    string syncPeer="";
    internal void SetSyncPeer(string name)
    {
        lock(gate)
        {
            if(syncPeer==name) return;
            syncPeer=name;
            PublishNames();
        }
    }

    void PublishNames()
    {
        var labels=peers.ToDictionary(p=>p.Id,p=>p.Name);
        if(syncPeer!="") labels[""]=primaryName=="" ? syncPeer : primaryName;
        engine.Quick.Labels=labels;
    }
    void Save()
    {
        using var buffer=new MemoryStream();
        using var w=new BinaryWriter(buffer,BerryLan.Utf8,true);
        w.Write(1); w.Write(localName); w.Write(primaryName); w.Write(selected);
        w.Write(pfx?.Length??0); if(pfx!=null) w.Write(pfx);
        w.Write(peers.Count);
        foreach(var p in peers)
        {
            w.Write(p.Id); w.Write(p.Name); w.Write(p.Credential);
            if(p.Token!=null) w.Write(p.Token);
        }
        w.Write((byte)recent.Length);
        foreach(var id in recent) w.Write(id);
        var current=icons.Where(p=>p.Key=="" || Known(p.Key)).ToArray();
        w.Write((byte)current.Length);
        foreach(var entry in current) {w.Write(entry.Key);w.Write(entry.Value);}
        w.Flush();
        byte[] data=buffer.ToArray();
#if !ANDROID
        data=ProtectedData.Protect(data,null,DataProtectionScope.CurrentUser);
#endif
        using(var f=new FileStream(file+".tmp",FileMode.Create,FileAccess.Write,FileShare.None))
        { f.Write(data,0,data.Length); f.Flush(true); }
        if(File.Exists(file)) File.Replace(file+".tmp",file,null); else File.Move(file+".tmp",file);
        PublishNames();
    }

    internal void Rename(string id,string value)
    {
        lock(gate)
        {
            if(string.IsNullOrWhiteSpace(value)) throw new IOException("请输入设备名称");
            var name=BerryLan.Name(value);
            if (id=="self") localName=name;
            else
            {
                if(peers.Any(p=>p.Id!=id && p.Name==name) || id!="" && primaryName==name) throw new IOException("请使用不同的设备名称");
                if(id=="") primaryName=name;
                else peers.Single(p=>p.Id==id).Name=name;
            }
            Save();
        }
    }
    internal void ClearPrimary()
    {
        lock(gate)
        {
            if(primaryName=="" && !recent.Contains("") && !icons.ContainsKey("")) return;
            icons.Remove("");
            primaryName="";
            recent=recent.Where(id=>id!="").ToArray();
            Save();
        }
    }
    void Route(string id) { engine.Clips.Target=id; engine.Quick.Target=id; }
    internal void Select(string id)
    {
        lock(gate)
        {
            if(id!="" && !Known(id)) throw new IOException("设备已移除");
            string old=selected;
            var previous=recent;
            selected=id;
            recent=new[]{id}.Concat(previous).Distinct().Take(4).ToArray();
            try {Save();} catch {selected=old;recent=previous;throw;}
            Route(id);
            if(id!="" && peers.Single(p=>p.Id==id) is { Online:false } peer) Request(peer,false);
        }
    }

    void Add(DirectPeer p)
    {
        if(closed || !enabled || peers.Count>=64) throw new IOException("无法再添加设备，请检查应用状态或移除不用的设备。");
        string name=p.Name;
        for(int i=2;peers.Any(d=>d.Name==p.Name) || p.Name==primaryName;i++) p.Name=name+" ("+i+")";
        peers.Add(p);
        try {Save();} catch {peers.Remove(p);throw;}
    }
    internal void Forget(string id)
    {
        lock(gate)
        {
            var d=peers.Single(p=>p.Id==id);
            var old=selected;
            var previous=recent;
            peers.Remove(d);
            if(selected==id) selected="";
            recent=recent.Where(key=>key!=id).ToArray();
            try { Save(); } catch { peers.Add(d); selected=old; recent=previous; throw; }
            Route(selected);
            icons.Remove(id);
            d.Removed=true;
            Schedule();
            if(invite==null && !peers.Any(p=>p.Token!=null)) StopListener();
            d.Client?.Cancel();
            foreach(var tcp in sockets.Where(p=>p.Value==d).Select(p=>p.Key)) BerryLan.Abort(tcp);
            engine.Quick.Forget(id); engine.Clips.Forget(id);
        }
    }

    internal static string[] Addresses() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n=>n.OperationalStatus==OperationalStatus.Up && n.NetworkInterfaceType!=NetworkInterfaceType.Loopback)
        .SelectMany(n=>n.GetIPProperties().UnicastAddresses).Select(a=>a.Address)
        .Where(BerryLan.Private).Select(a=>a.ToString()).Distinct().ToArray();

    internal string Invite(string ip)
    {
        if(!Addresses().Contains(ip)) throw new IOException("请选择同一局域网的本机地址");
        lock(gate)
        {
            if(!enabled || closed) throw new IOException("请先打开应用");
            if(peers.Count>=64) throw new IOException("互传设备已达 64 台，请先移除不用的设备。");
            Listen();
            invite=BerryLan.Random32(); expires=DateTime.UtcNow.AddMinutes(5);
            return Transport.DirectPrefix+ip+"|"+Convert.ToBase64String(BerryLan.Hash(certificate!.RawData))+"|"+Convert.ToBase64String(invite);
        }
    }
    internal void CancelInvite()
    {
        lock(gate)
        {
            invite=null;
            if(!peers.Any(p=>p.Token!=null)) StopListener();
        }
    }

    void StopListener()
    {
        var tcp=listener; listener=null;
        var udp=discovery; discovery=null;
        tcp?.Stop(); udp?.Close();
    }

    void Schedule()
    {
        // Called under gate. One timer for all outbound peers, asleep while
        // they are busy. Each completion schedules its own next deadline.
        if(!enabled || !peers.Any(d=>d.Client!=null))
        {
            pulse?.Dispose(); pulse=null;
            return;
        }
        long next=long.MaxValue;
        foreach(var d in peers)
            if(d.Client!=null && Volatile.Read(ref d.Busy)==0) next=Math.Min(next,d.NextCheck);
        pulse??=new System.Threading.Timer(_=>Tick(),null,Timeout.Infinite,Timeout.Infinite);
        pulse.Change(next==long.MaxValue ? Timeout.Infinite : (int)Math.Max(0,next-clock.ElapsedMilliseconds),
            Timeout.Infinite);
    }
    internal DirectPeer Join(string code, int? remotePort=null)
    {
        code=code.Trim();
        lock(gate) if(invite!=null && code.EndsWith("|"+Convert.ToBase64String(invite),StringComparison.Ordinal))
            throw new IOException("请选择另一台设备的配对码");
        var pair=Transport.Join(code,DeviceName,remotePort??port);
        var item=new DirectPeer {Name=pair.Name,Credential=pair.Credential,Client=new Transport(pair.Credential,false,remotePort??port)};
        lock(gate) {Add(item);Request(item,false);}
        return item;
    }

    void Listen()
    {
        if(listener!=null) return;
        if(certificate==null)
        {
            if(pfx==null)
            {
                using var key=RSA.Create(2048);
                var req=new CertificateRequest("CN=BerrySync",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
                using var cert=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddYears(10));
                pfx=cert.Export(X509ContentType.Pfx);
            }
#if ANDROID
            certificate=X509CertificateLoader.LoadPkcs12(pfx,null);
#else
            certificate=new X509Certificate2(pfx,(string?)null,X509KeyStorageFlags.UserKeySet);
#endif
        }
        var tcp=new TcpListener(IPAddress.Any,port);
        var udp=new UdpClient(AddressFamily.InterNetwork);
        try {udp.Client.Bind(new IPEndPoint(IPAddress.Any,port)); tcp.Start(8);}
        catch {udp.Close();tcp.Stop();throw;}
        listener=tcp; discovery=udp; Error="";
        _=Task.Run(()=>Accept(tcp));
        _=Task.Run(()=>Discover(udp));
    }
    internal void Enable(bool on)
    {
        lock(gate)
        {
            if(enabled==on || closed) return;
            enabled=on;
            if(on)
            {
                engine.Ready+=OnReady;
                foreach(var p in peers) { p.NextCheck=0; p.Failures=0; }
                if(peers.Any(p=>p.Token!=null))
                    try {Listen();} catch(Exception ex){Error="互传监听失败："+ex.Message;}
                Schedule();
            }
            else
            {
                engine.Ready-=OnReady;
                pulse?.Dispose();pulse=null;
                StopListener();
                invite=null;
                foreach(var c in sockets.Keys) BerryLan.Abort(c);
                foreach(var p in peers) { p.Client?.Cancel(); Interlocked.Exchange(ref p.Seen,0); }
            }
        }
    }

    void Tick()
    {
        lock(gate)
        {
            if(!enabled) return;
            long now=clock.ElapsedMilliseconds;
            foreach(var d in peers)
                if(d.NextCheck<=now) Request(d,false);
            Schedule();
        }
    }

    internal void RetryOffline()
    {
        foreach(var d in Peers)
            if(!d.Online) Request(d,false);
    }

    // Drop the old socket at the next round boundary, never mid-file.
    internal void NetworkChanged()
    {
        foreach(var peer in Peers.Where(p=>p.Client!=null))
        {
            Interlocked.Exchange(ref peer.Reconnect,1);
            Request(peer,true);
        }
    }

    void OnReady(string id)
    {
        if(id=="") return;
        var d=Peers.FirstOrDefault(p=>p.Id==id);
        if(d!=null) Request(d,true);
    }

    void Request(DirectPeer d,bool urgent)
    {
        if(!enabled || d.Removed || d.Client==null) return;
        if(urgent) Interlocked.Exchange(ref d.Again,1);
        if(Interlocked.CompareExchange(ref d.Busy,1,0)!=0) return;
        _=Task.Run(()=>
        {
            bool success=false;
            try
            {
                Interlocked.Exchange(ref d.Again,0);
                if(!enabled || d.Removed) return;
                if(Interlocked.Exchange(ref d.Reconnect,0)!=0)
                {
                    d.Client.Cancel();
                    d.Failures=0;
                }
                void Round(Stream stream) => Exchange(d,stream,false);
                if(!d.Client.TryLive(()=>Request(d,true),LiveChannel.Fast,Round)) d.Client.Call(Round);
                success=true;
            }
            catch(Exception) { Interlocked.Exchange(ref d.Seen,0); }
            finally
            {
                bool pending=!success && engine.PendingTransfer(d.Id);
                lock(gate)
                {
                    d.Failures=success ? 0 : Math.Min(4,d.Failures+1);
                    int seconds=ConnectionTiming.DirectSeconds(d.Failures,pending,d.Client.Connected);
                    d.NextCheck=clock.ElapsedMilliseconds+seconds*1000L;
                    Interlocked.Exchange(ref d.Busy,0);
                    Schedule();
                }
                if(!enabled || d.Removed) d.Client.Cancel();
                else
                {
                    Updated?.Invoke(d.Id);
                    if(Interlocked.Exchange(ref d.Again,0)!=0) Request(d,true);
                }
            }
        });
    }

    async Task Discover(UdpClient udp)
    {
        while(udp==discovery)
        {
            try
            {
                var packet=await udp.ReceiveAsync().ConfigureAwait(false);
                int offset=BerryLan.Header.Length+1;
                if(packet.Buffer.Length!=offset+64 || !BerryLan.Private(packet.RemoteEndPoint.Address)) continue;
                byte[] nonce=new byte[32]; Buffer.BlockCopy(packet.Buffer,offset,nonce,0,32);
                foreach(var p in Peers)
                    if(p.Token!=null && BerryLan.Equal(packet.Buffer,BerryLan.Discovery(p.Token,nonce,false)))
                    {
                        var answer=BerryLan.Discovery(p.Token,nonce,true);
                        udp.Send(answer,answer.Length,packet.RemoteEndPoint);
                        break;
                    }
            }
            catch(ObjectDisposedException){return;}
            catch(SocketException){await Task.Delay(200).ConfigureAwait(false);}
        }
    }

    async Task Accept(TcpListener tcp)
    {
        while(tcp==listener)
        {
            try
            {
                var client=await tcp.AcceptTcpClientAsync().ConfigureAwait(false);
                lock(gate)
                {
                    if(tcp!=listener || sockets.Count>=peers.Count+16 || invite==null && !peers.Any(d=>d.Token!=null))
                    {client.Dispose();continue;}
                    sockets.Add(client,null);
                }
                _=Task.Run(()=>Handle(client));
            }
            catch(Exception) when(tcp!=listener || !enabled){return;}
            catch(SocketException){await Task.Delay(200).ConfigureAwait(false);}
        }
    }

    async Task Handle(TcpClient tcp)
    {
        DirectPeer? peer=null;
        bool liveSession=false;
        try
        {
            if(tcp.Client.LocalEndPoint is not IPEndPoint local || !BerryLan.Private(local.Address) ||
               tcp.Client.RemoteEndPoint is not IPEndPoint endpoint || !BerryLan.Private(endpoint.Address)) return;
            tcp.NoDelay=true;
            using var timeout=new CancellationTokenSource(BerryLan.HandshakeMs);
            using var abort=timeout.Token.Register(()=>BerryLan.Abort(tcp));
            using var tls=new BerryStream(tcp.GetStream(),false);
            tls.AuthenticateAsServer(certificate!,false,SslProtocols.Tls12,false);
            if(!BerryLan.Equal(BerryLan.Read(tls,BerryLan.Header.Length),BerryLan.Header)) return;
            int op=tls.ReadByte();
            var key=BerryLan.Read(tls,32);
            int n=tls.ReadByte();
            if(n is <0 or >144) return;
            var name=BerryLan.Utf8.GetString(BerryLan.Read(tls,n));
            byte[] reply=[BerryLan.Rejected];
            lock(gate)
            {
                if(!enabled || closed) return;
                if(op==BerryLan.Pair && n>0 && invite!=null && DateTime.UtcNow<expires && BerryLan.Equal(key,invite))
                {
                    var d=new DirectPeer {Name=BerryLan.Name(name),Token=BerryLan.Random32()};
                    Add(d); invite=null;
                    byte[] mine=BerryLan.Utf8.GetBytes(localName);
                    reply=new byte[]{BerryLan.OK}.Concat(d.Token).Concat(new[]{(byte)mine.Length}).Concat(mine).ToArray();
                }
                else if((op==BerryLan.Call || (op is BerryLan.Live or BerryLan.Priority or BerryLan.Resume)) && n==0)
                {
                    var d=peers.FirstOrDefault(p=>p.Token!=null && BerryLan.Equal(p.Token,key));
                    if(d!=null && !d.Exchanging)
                    {
                        if(d.Session!=null) BerryLan.Abort(d.Session);
                        d.Session=tcp;
                        d.Exchanging=op==BerryLan.Call;
                        peer=d; sockets[tcp]=peer; reply=[BerryLan.OK];
                    }
                    else if(d!=null && (op is BerryLan.Live or BerryLan.Priority or BerryLan.Resume)) reply=[BerryLan.Busy];
                }
            }
            tls.Write(reply,0,reply.Length);tls.Flush();
            if(peer==null) return;
            timeout.CancelAfter(Timeout.Infinite);
            tls.ReadTimeout=tls.WriteTimeout=BerryLan.IdleMs;
            tls.Resume=op==BerryLan.Resume;
            tls.Priority=tls.Resume || op==BerryLan.Priority;
            if(op==BerryLan.Live || tls.Priority)
            {
                liveSession=true;
                await LiveChannel.Serve(tls,engine,peer.Id,_=>{
                    lock(gate)
                    {
                        if(peer.Session!=tcp) throw new IOException("设备已重新连接");
                        peer.Exchanging=true;
                    }
                    try { Exchange(peer,tls,true); }
                    finally { lock(gate) peer.Exchanging=false; }
                    if(enabled && !peer.Removed) Updated?.Invoke(peer.Id);
                },()=>BerryLan.Abort(tcp)).ConfigureAwait(false);
            }
            else Exchange(peer,tls,true);
        }
        catch(Exception) { }
        finally
        {
            tcp.Dispose();
            lock(gate)
            {
                sockets.Remove(tcp);
                if(peer?.Session==tcp)
                {
                    if(liveSession) Interlocked.Exchange(ref peer.Seen,0);
                    peer.Session=null;
                    peer.Exchanging=false;
                }
            }
            if(peer!=null && enabled && !peer.Removed) Updated?.Invoke(peer.Id);
        }
    }

    void Exchange(DirectPeer peer,Stream stream,bool host)
    {
        if(!enabled || peer.Removed) return;
        try { Transfer(peer,stream,host); }
        finally
        {
            if(peer.Removed) { engine.Quick.Forget(peer.Id); engine.Clips.Forget(peer.Id); }
        }
    }

    void Transfer(DirectPeer peer,Stream stream,bool host)
    {
        using var r=new BinaryReader(stream,BerryLan.Utf8,true);
        using var w=new BinaryWriter(stream,BerryLan.Utf8,true);
        const int format=0x42445131;
        w.Write(format);w.Flush();
        if(r.ReadInt32()!=format) throw new InvalidDataException();
        Interlocked.Exchange(ref peer.Seen,DateTime.UtcNow.Ticks);
        var before=engine.Clips.ReceivedFrom(peer.Id);
        engine.Clips.Exchange(host,r,w,peer.Id);
        var after=engine.Clips.ReceivedFrom(peer.Id);
        if(peer.Removed || !enabled) return;
        engine.Quick.Exchange(host,r,w,before==after?Guid.Empty:after,peer.Id);
        w.Write((byte)1);w.Flush();
        if(r.ReadByte()!=1) throw new EndOfStreamException();
        Interlocked.Exchange(ref peer.Seen,DateTime.UtcNow.Ticks);
    }
    public void Dispose()
    {
        lock(gate)
        {
            Enable(false); closed=true;
            certificate?.Dispose();
        }
    }
}
