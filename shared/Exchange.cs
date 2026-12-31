using System.IO;
using System.Text;
using System.Diagnostics;
using System.Security.Cryptography;

namespace Berry;

public sealed partial class Engine
{
    const int MaxManifest=32*1024*1024;
    const string ChangedDuringSync="版本已变化，请重新检查后再同步";
    public void Serve(Stream stream)
    {
        if(!pc) throw new InvalidOperationException();
        Exchange(stream, 0);
    }

    public Task PollAsync(Transport link) => PollCore(link,null,false);
    internal Task PollConnectedAsync(Transport link,Action wake,bool fast=false) => PollCore(link,wake,fast);
    async Task PollCore(Transport link, Action? wake,bool fast)
    {
        if(pc) throw new InvalidOperationException();
        if(Interlocked.CompareExchange(ref polling,1,0)!=0) return;
        try
        {
            await Task.Run(() =>
            {
                bool quickOnly=fast && link.Connected;
                if(wake!=null && link.TryLive(wake,quickOnly?LiveChannel.Fast:LiveChannel.Full,stream=>
                {
                    if(quickOnly) FastExchange(stream,false);
                    else Exchange(stream,Wire.Negotiated);
                })) return;
                link.Sync(Exchange);
            }).ConfigureAwait(false);
        }
        catch {Interlocked.Exchange(ref lastContact,0); throw;}
        finally {Interlocked.Exchange(ref polling,0);}
    }

    // A signalled round carries no catalog, so a clipboard send never waits
    // for a new scan. Normal scheduled rounds still verify the sync files.
    internal void FastExchange(Stream stream, bool host)
    {
        lock(gate)
        {
            if(disposed) throw new ObjectDisposedException(nameof(Engine));
            using var r=new BinaryReader(stream,BerryLan.Utf8,true);
            using var w=new BinaryWriter(stream,BerryLan.Utf8,true);
            Touch();
            var before=Clips.ReceivedFrom("");
            Clips.Exchange(host,r,w);
            var after=Clips.ReceivedFrom("");
            Quick.Exchange(host,r,w,before==after ? Guid.Empty : after);
            TransferUpdated?.Invoke();
            w.Write((byte)1); w.Flush();
            if(r.ReadByte()!=1) throw new EndOfStreamException();
            Touch();
        }
    }

    void Touch()=>Interlocked.Exchange(ref lastContact,DateTime.UtcNow.Ticks);

    void SendList(BinaryWriter w)
    {
        using var m=new MemoryStream();
        using(var b=new BinaryWriter(m,Encoding.UTF8,true))
            foreach(var e in db.Items.Values)
            {
                if(e.Paused) continue;
                e.Info.Write(b,remote:true);
                b.Write(e.FailedAt);
            }
        if(m.Length>MaxManifest) throw new IOException("同步列表过大");
        w.Write((int)m.Length); w.Write(m.GetBuffer(),0,(int)m.Length); w.Flush();
    }

    static Dictionary<string,Ticket> ReceiveList(BinaryReader r)
    {
        var length=r.ReadInt32();
        if(length<0 || length>MaxManifest) throw new InvalidDataException();
        var bytes=r.ReadBytes(length);
        if(bytes.Length!=length) throw new EndOfStreamException();
        using var reader=new BinaryReader(new MemoryStream(bytes),new UTF8Encoding(false,true));
        var result=new Dictionary<string,Ticket>();
        while(reader.BaseStream.Position<length)
        {
            var ticket=Ticket.Read(reader);
            ticket.RemoteFailure=reader.ReadString();
            if(ticket.RemoteFailure.Length>194) throw new InvalidDataException("同步版本信息无效");
            result.Add(ticket.Id,ticket);
        }
        return result;
    }

    Features BeginPoll(int header, BinaryReader r, BinaryWriter w)
    {
        int first;
        try
        {
            w.Write(header);
            if (header == Wire.Negotiated) { w.Write((int)Features.All); w.Flush(); }
            else SendList(w);
            first = r.BaseStream.ReadByte();
        }
        catch (IOException ex) when (ex.InnerException is System.Net.Sockets.SocketException socket &&
            socket.SocketErrorCode is System.Net.Sockets.SocketError.ConnectionReset or System.Net.Sockets.SocketError.Shutdown)
        { throw new Transport.NoProtocolReply(); }
        if (first < 0) throw new Transport.NoProtocolReply();
        // No fallback past this point, even for a truncated or malformed reply.
        int reply = first | r.ReadByte() << 8 | r.ReadByte() << 16 | r.ReadByte() << 24;
        if (reply != header) throw Mismatch();
        if (header != Wire.Negotiated) return Wire.Legacy(header);
        var common = (Features)r.ReadInt32();
        if (common == Features.None || common != Wire.Agree(common)) throw Mismatch();
        SendList(w);
        return common;
    }

    void Exchange(Stream stream, int header)
    {
        lock(gate)
        {
            if(disposed) throw new ObjectDisposedException(nameof(Engine));
            using var r=new BinaryReader(stream,Encoding.UTF8,true);
            using var w=new BinaryWriter(stream,Encoding.UTF8,true);
            Features common = Features.None;
            if (pc) common = AcceptProtocol(r, w, out header);
            foreach(var e in Scannable) Check(e,false);
            if (!pc) common = BeginPoll(header, r, w);
            var remote=ReceiveList(r);
            // A remote-only placeholder carries no local binding. Let its owner offer it again.
            // Ignore all other matching tickets, including stale deletes, before TXT or category exchange.
            foreach(var entry in Active.Where(e=>e.Paused))
                if(remote.TryGetValue(entry.WireId,out var offer))
                {
                    if(!entry.Here.Bound && !offer.Deleted && offer.Here.Bound) entry.RecoveryState=Recovery.Normal;
                    else remote.Remove(entry.WireId);
                }
            if(pc)
            {
                if (header != Wire.Negotiated) w.Write(header);
                SendList(w);
            }
            SetFeatures(common);
            Touch();
            Guid previousClip = Clips.ReceivedFrom("");
            if ((common & Features.Clipboard) != 0) Clips.Exchange(pc,r,w);
            if ((common & Features.Compare) != 0) Compare.Exchange(pc,r,w,remote);
            var byTicket=db.Items.Values.ToDictionary(e=>e.WireId);
            var plans=new SortedDictionary<string,string>(StringComparer.Ordinal);
            foreach(var t in remote.Values)
            {
                if(!byTicket.TryGetValue(t.Id,out var e))
                {
                    e=new Entry { Info=new Ticket { Id=t.Id } };
                    if(db.Items.ContainsKey(e.Id)) e.LocalId=Unique();
                    db.Items.Add(e.Id,e);
                    byTicket.Add(t.Id,e);
                }
                var plan=Merge(e,t);
                if(plan!="") plans.Add(t.Id,plan);
            }
            // Unknown on peer means the peer has not received our binding yet.
            foreach(var e in Active.Where(e=>!e.Paused && !remote.ContainsKey(e.WireId))) e.There=new();
            Publish();
            // Each side independently authorizes exactly the same transfers.
            var fingerprint=Catalog.Hash(Encoding.ASCII.GetBytes(string.Join("\n",plans.Select(p=>p.Key+p.Value))));
            w.Write(Encoding.ASCII.GetBytes(fingerprint)); w.Flush();
            if(Encoding.ASCII.GetString(r.ReadBytes(64))!=fingerprint) throw new IOException("同步计划不一致，已停止传输");
            foreach(var p in plans)
            {
                var e=byTicket[p.Key]; bool fromPc=p.Value[0]!='F';
                try
                {
                    var timing = Stopwatch.StartNew();
                    var result=fromPc==pc ? Send(e,r,w) : Receive(e,p.Value[0]=='B',r,w);
                    if(result!="") Fail(e,result);
                    else
                    {
                        if(fromPc==pc)
                        {
                            e.There.Hash=e.Here.Hash; e.There.Size=e.Here.Size; e.There.Time=0;
                        }
                        Accept(e);
                        e.LastSync = new TransferStats(1,e.Here.Size,Math.Max(1,timing.ElapsedMilliseconds));
                    }
                }
                catch(Exception ex)
                {
                    e.Message="传输中断："+Error(ex); throw;
                }
                finally { Touch(); Publish(); }
            }
            // Independent, user-approved batches never enter the binding catalog.
            if ((common & Features.Quick) != 0) Quick.Exchange(pc,r,w,previousClip == Clips.ReceivedFrom("") ? Guid.Empty : Clips.ReceivedFrom(""));
            TransferUpdated?.Invoke();
            if ((common & Features.Categories) != 0) ExchangeCategories(r,w,remote);
            Touch();
            // The mobile poll must not finish (or request the next poll) until
            // both catalogs, including the last transfer receipt, are durable.
            w.Write((byte)1); w.Flush();
            if(r.ReadByte()!=1) throw new IOException("未收到对方确认，请刷新后检查");
        }
    }

    void Accept(Entry e)
    {
        e.Info.Baseline=e.Here.Hash; e.Info.Pair=Pair(e);
        e.Info.Request=e.Message=e.FailedAt="";
    }

    void Fail(Entry e,string reason)
    {
        e.FailedAt=Snapshot(e); e.Message=reason; e.Info.Request="";
    }

    string Merge(Entry e,Ticket other)
    {
        var local=e.Info;
        if(other.Deleted && e.RecoveryState==Recovery.Resuming)
        {
            // This peer retired the old ticket while our file was private.
            // Re-offer the explicitly selected file under a fresh ticket, without
            // applying the old baseline, auto mode or transfer requests.
            e.LocalId=e.Id;
            e.Here.Binding=Unique();
            e.Info=new Ticket { Id=Unique(), Here=e.Here };
            e.There=new();
            e.Message=e.FailedAt="";
            return "";
        }
        if(local.Deleted || other.Deleted) {e.Remove(); return "";}
        e.There=other.Here;
        if(e.RecoveryState is Recovery.Resuming or Recovery.Offered)
            e.RecoveryState=e.There.Bound ? Recovery.Normal : Recovery.Offered;
        // A concurrent disable wins; never infer ordering from device clocks.
        if(other.Revision>local.Revision) {local.Auto=other.Auto; local.Revision=other.Revision; e.Message=e.FailedAt="";}
        else if(other.Revision==local.Revision) local.Auto &= other.Auto;
        if(local.Pair!=Pair(e) || local.Pair!=other.Pair || local.Baseline!=other.Baseline)
            local.Baseline=local.Pair="";
        var status=State(e);
        string key=Snapshot(e);
        if(e.FailedAt!="" && key!=e.FailedAt) e.Message=e.FailedAt="";
        if(status==Status.Synced) {Accept(e); return "";}
        if(status is Status.Error or Status.Waiting) return "";
        var request=local.Request!=""?local.Request:other.Request;
        if(request!="")
        {
            if(local.Request!="" && other.Request!="" && local.Request!=other.Request)
            { Fail(e,"两端选择不同，请重新确认"); return ""; }
            if(request.Substring(1)!=key || "PFB".IndexOf(request[0])<0 ||
                (request[0]=='F'?Phone(e):Pc(e)).Missing)
            { Fail(e,ChangedDuringSync); return ""; }
            return request;
        }
        // A receipt can be lost on just one side. Both peers must suspend
        // automatic retry for that exact pair of versions until manual retry.
        if(other.Revision==local.Revision && other.RemoteFailure==key && e.FailedAt!=key)
            Fail(e,"上次传输未完成，请检查后手动重试");
        if(!local.Auto || e.FailedAt==key) return "";
        return status switch {Status.PcNew=>"P"+key,Status.PhoneNew=>"F"+key,_=>""};
    }

    static void SendResult(BinaryWriter w,string text)
    {
        byte[] b=Encoding.UTF8.GetBytes(text); w.Write(b.Length); w.Write(b); w.Flush();
    }
    static string ReadResult(BinaryReader r)
    {
        int length=r.ReadInt32();
        if(length<0 || length>8192) throw new InvalidDataException();
        var bytes=r.ReadBytes(length);
        return bytes.Length==length?Encoding.UTF8.GetString(bytes):throw new EndOfStreamException();
    }

    string Send(Entry e,BinaryReader r,BinaryWriter w)
    {
        Stream input;
        try { input=store.OpenRead(e.Path); }
        catch(Exception ex) {SendResult(w,"对方无法读取原文件"); return Error(ex);}
        using(input)
        {
            SendResult(w,"");
            var hash=Copy(e.Id,input,w.BaseStream,e.Here.Size,r,w);
            string error=hash==e.Here.Hash && store.Inspect(e.Path,true).Hash==hash?"":ChangedDuringSync;
            SendResult(w,error);
            return ReadResult(r);
        }
    }

    string Receive(Entry e,bool keepBoth,BinaryReader r,BinaryWriter w)
    {
        var error=ReadResult(r);
        if(error!="") return error;
        var temp=Path.Combine(root,"receive-"+Unique()+".part");
        try
        {
            string hash;
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536))
                hash=Copy(e.Id,r.BaseStream,output,e.There.Size,r,w);
            error=ReadResult(r);
            if(hash!=e.There.Hash) error="文件校验失败，请重新同步";
            if(error=="")
            {
                try
                {
                    if(keepBoth) store.KeepCopy(e.Path,e.Here.Hash);
                    e.Path=store.Install(e.Path,e.Here.Hash,temp,hash,e.Id);
                    Check(e,true);
                    if(e.Here.Error!="" || e.Here.Hash!=hash) throw new IOException(ChangedDuringSync);
                }
                catch(Exception ex)
                {
                    SendResult(w,"对方保存失败，请检查目录权限、空间或版本");
                    return Error(ex);
                }
            }
            SendResult(w,error);
            return error;
        }
        finally {try {File.Delete(temp);} catch(IOException) { }}
    }

    string Copy(string id,Stream source,Stream target,long length,BinaryReader r,BinaryWriter w)
    {
        // Bound the stream by exact offsets, including when TLS returns short reads.
        const int block=1024*1024;
        bool priority=w.BaseStream is BerryStream { Priority:true };
        byte[] buffer=new byte[(int)Math.Max(1,Math.Min(65536,length))]; long count=0;
        using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var clock=Stopwatch.StartNew();
        long reported=0;
        void ReportProgress()
        {
            reported=clock.ElapsedMilliseconds;
            Progress?.Invoke(id,count,length);
            SyncProgress?.Invoke(id,count,length,Math.Max(1,reported));
        }
        while(count<length)
        {
            int size=(int)Math.Min(length-count,buffer.Length);
            if(priority) size=Math.Min(size,block-(int)(count%block));
            int n=source.Read(buffer,0,size);
            if(n==0) throw new EndOfStreamException("文件或连接提前结束");
            target.Write(buffer,0,n); sha.AppendData(buffer,0,n); count+=n;
            if(priority && count<length && count%block==0)
            {
                bool local=Clips.PendingFor("")!=null;
                w.Write(local); w.Flush();
                bool remote=r.ReadBoolean();
                if(local || remote) Clips.PriorityExchange(pc,r,w,"");
            }
            if(clock.ElapsedMilliseconds-reported>=160 && count<length) {Touch(); ReportProgress();}
        }
        target.Flush(); ReportProgress();
        return BitConverter.ToString(sha.GetHashAndReset()).Replace("-","");
    }
}
