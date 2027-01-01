using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Berry;

public enum QuickState : byte { Waiting, Accepted, Transferring, Completed, Rejected, Cancelled, Failed }

public sealed class QuickSource(string name, Func<Stream> open)
{
    public string Name { get; } = name;
    internal Func<Stream> Open { get; } = open;
    internal string Path = "", CachePath = "";
    internal Stamp? CachedStamp { get; private set; }

    // Only for private snapshots hashed while copying. The receiver still
    // verifies the actual transmitted bytes before committing the file.
    internal static QuickSource Cached(string name, string file, Stamp stamp) =>
        new(name, () => File.OpenRead(file))
        {
            CachedStamp = new Stamp { Size = stamp.Size, Hash = stamp.Hash }
        };
}

public sealed class QuickFile
{
    public string Name { get; }
    public long Size { get; }
    internal string Hash { get; }
    internal string LocalPath = "";
    internal bool Delivered, Reused;
    internal long SavedAt;
    internal string? Partial;
    internal long Saved;
    internal QuickFile(string name, long size, string hash)
    {
        Name = Storage.Leaf(name);
        if (name.Any(c => c is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069' or '\u2028' or '\u2029'))
            throw new IOException("文件名包含无法安全显示的字符，请先重命名");
        if (size < 0 || hash.Length != 64 || !hash.All(Uri.IsHexDigit)) throw new InvalidDataException();
        Size = size; Hash = hash;
    }
}

public sealed class QuickJob
{
    public string Id { get; internal set; } = "";
    public string DeviceName { get; internal set; } = "";
    public string Device { get; internal set; } = "";
    public string Folder { get; internal set; } = "";
    public QuickFile[] Files { get; internal set; } = [];
    public QuickState State { get; internal set; }
    public long Bytes { get; internal set; }
    public long Total { get; internal set; }
    public double Speed { get; internal set; }
    public string Message { get; internal set; } = "";
    internal Guid AccompanyingText;
    internal bool CacheOnly, HasCachedImages;
    internal string CacheFolder = "", Subfolder = "", BaseFolder="";
    internal Action? CheckFolder;
    internal bool Interrupted;
    long activeTicks, started, sampleStart, sampleBytes;
    internal long Skipped;
    internal long ElapsedMs { get; private set; }
    internal TransferStats Stats => State == QuickState.Completed ? new(Files.Length, Total, ElapsedMs) : default;

    // Only measure accepted transfers. Waiting for a person or a reconnect is idle time.
    internal void StartTiming()
    {
        started = sampleStart = Stopwatch.GetTimestamp();
        sampleBytes = Skipped = Bytes = 0;
    }

    internal void PauseTiming()
    {
        if (started != 0)
        {
            activeTicks += Stopwatch.GetTimestamp() - started;
            started = 0;
            ElapsedMs = Math.Max(1, (long)Math.Round(activeTicks * 1000d / Stopwatch.Frequency));
        }
        Speed = 0;
    }

    internal void Advance(int count)
    {
        Bytes += count;
        long now = Stopwatch.GetTimestamp();
        if (now - sampleStart < Stopwatch.Frequency) return;
        Speed = (Bytes - Skipped - sampleBytes) * (double)Stopwatch.Frequency / (now - sampleStart);
        sampleStart = now;
        sampleBytes = Bytes - Skipped;
    }

    public bool Finished => State >= QuickState.Completed;
    internal QuickJob Snapshot()
    {
        var copy = (QuickJob)MemberwiseClone();
        if (started == 0) return copy;
        long now = Stopwatch.GetTimestamp();
        copy.ElapsedMs = (long)((activeTicks + now - started) * 1000d / Stopwatch.Frequency);
        if (sampleStart == started || now - sampleStart > Stopwatch.Frequency * 2)
            copy.Speed = (Bytes - Skipped - sampleBytes) / Math.Max(.001, (now - sampleStart) / (double)Stopwatch.Frequency);
        return copy;
    }
}

// A batch is a one-shot offer, not a sync entry. A poll exchanges the two offers
// in fixed order. Never hold a network connection open for a human decision.
public sealed partial class QuickTransfer
{
    const int Limit = 256, Block = 1024 * 1024;
    readonly Storage store;
    readonly string root;
    readonly Func<Row[]> rows;
    readonly Action touch;
    readonly object gate = new();
    sealed class Batch(string device, QuickSource[] sources)
    {
        internal readonly string Device=device;
        internal readonly QuickSource[] Sources=sources;
        internal QuickJob? Job;
        internal Action? Release;
    }
    // Reserve the position before hashing, so a small second batch cannot
    // overtake a larger first one. Different peers never wait on each other.
    readonly List<Batch> queue = new();
    QuickJob? incoming, lastOutgoing;
    internal ImageCache? Cache;
    internal void UseImageCache(string folder,Func<string,string>? expose=null)
    {
        Cache=new ImageCache(folder,path=>{
            lock(gate) return queue.Any(b=>b.Sources.Any(s=>s.Path==path || s.CachePath==path)) ||
                rows().Any(r=>r.LocalBound && string.Equals(path,r.LocalPath,StringComparison.OrdinalIgnoreCase));
        },expose);
    }
    internal event Action<QuickJob>? Sent;
    bool closed;
    readonly HashSet<string> stopping = new(), waitingDevices = new();
    public QuickHistory History { get; }
    volatile string restriction = "";
    internal Action<string>? Ready;
    internal ClipboardRelay Clips=null!;
    internal volatile string Target = "";
    internal volatile Dictionary<string,string> Labels = new();
    string Label(string id) => Labels.TryGetValue(id,out var name) ? name : "";
    internal string LimitFor(string device) => device == "" ? restriction : "";
    public string Restriction => LimitFor(Target);
    readonly Dictionary<string,QuickJob> finishedByDevice = new();

    internal void SetRestriction(string reason)
    {
        lock (gate)
        {
            restriction = reason;
            if (reason == "") return;
            foreach(var b in queue.Where(b=>b.Device=="").ToArray())
                if(b.Job!=null) End(b.Job,QuickState.Failed,reason); else Remove(b);
            if (incoming is { Finished: false, Device: "" }) End(incoming, QuickState.Failed, reason);
        }
    }

    internal QuickTransfer(Storage store, string root, Func<Row[]> rows, Action touch, bool keepBatchIds = false)
    {
        this.store = store; this.root = root; this.rows = rows; this.touch = touch;
        History = new QuickHistory(root, keepBatchIds);
        LoadOptions();
    }

    public QuickJob? Incoming { get { lock (gate) return incoming?.Snapshot(); } }
    public QuickJob? Outgoing
    {
        get
        {
            lock(gate) return (queue.FirstOrDefault(b=>b.Job?.State==QuickState.Transferring)?.Job ??
                queue.FirstOrDefault(b=>b.Device==Target && b.Job!=null)?.Job ??
                queue.FirstOrDefault(b=>b.Job!=null)?.Job ?? lastOutgoing)?.Snapshot();
        }
    }
    internal QuickJob[] PendingJobs
    {
        get { lock(gate) return queue.Where(b=>b.Job!=null).Select(b=>b.Job!.Snapshot()).ToArray(); }
    }
    internal int QueueCount { get { lock(gate) return queue.Count; } }
    internal bool Active { get { lock(gate) return queue.Count!=0 || incoming is { Finished:false }; } }
    internal bool PendingFor(string device)
    {
        lock(gate)
        {
            if (incoming is { Finished:false } && incoming.Device==device) return true;
            foreach(var batch in queue) if(batch.Device==device) return true;
            return false;
        }
    }
    internal bool HasOutgoing(string device) {lock(gate) return queue.Any(b=>b.Device==device);}
    internal QuickJob? FindOutgoing(string id)
    {
        lock(gate) return (queue.FirstOrDefault(b=>b.Job?.Id==id)?.Job ??
            (lastOutgoing?.Id==id ? lastOutgoing : null))?.Snapshot();
    }
    void Remove(Batch batch)
    {
        if(!queue.Remove(batch)) return;
        if(batch.Release is { } release) ThreadPool.QueueUserWorkItem(_=>{try { release(); } catch(Exception) { }});
        if(!closed && LimitFor(batch.Device)=="" && queue.Any(b=>b.Device==batch.Device && b.Job!=null))
            Ready?.Invoke(batch.Device);
    }

    public bool UsesTree(string tree)
    {
        bool Under(string path) => path.StartsWith(tree + "/", StringComparison.Ordinal);
        lock (gate) return (incoming is { Finished: false } && Under(incoming.Folder)) ||
            queue.Any(b=>b.Sources.Any(s=>Under(s.Path)));
    }

    public Task SendAsync(string[] paths) => SendFilesAsync(paths,Target);
    internal Task<string> SendFilesAsync(string[] paths,string device) => SendAsync(paths.Distinct(StringComparer.Ordinal)
        .Select(p => Cache?.Owns(p)==true
            ? new QuickSource(store.Name(p),()=>File.OpenRead(Cache.Resolve(p))) { CachePath=p }
            : new QuickSource(store.Name(p), () => store.OpenRead(p)) { Path = p }).ToArray(),device);

    public Task SendAsync(QuickSource[] selection) => SendAsync(selection,Target);
    internal async Task<string> SendAsync(QuickSource[] selection,string device,Action? release=null)
    {
        if (selection.Length is < 1 or > Limit) throw new IOException($"一次请选择 1 至 {Limit} 个文件");
        var batch = new Batch(device,selection.ToArray());
        var staged=new List<string>();
        var quality=Quality;
        void Cleanup() {foreach(var temp in staged) DeleteStage(temp);}
        lock (gate)
        {
            if (closed) throw new ObjectDisposedException(nameof(QuickTransfer));
            if (LimitFor(device) != "") throw new IOException(restriction);
            if(queue.Count(b=>b.Device==device)>=32) throw new IOException("此设备已有 32 批快传，请先完成或取消部分任务");
            queue.Add(batch);
        }
        try
        {
            var files = await Task.Run(() => batch.Sources.Select((original,index) =>
            {
                lock (gate) if (!queue.Contains(batch)) throw new OperationCanceledException();
                var source=PreparePicture(original,quality,staged);
                batch.Sources[index]=source;
                Stamp stamp;
                if (source.CachedStamp != null) stamp = source.CachedStamp;
                else if (source.Path.Length != 0) stamp = store.Inspect(source.Path, true);
                else { using var input = source.Open(); stamp = Storage.ReadHash(input); }
                if (stamp.Hash == "") throw new IOException("文件不存在，请重新选择");
                return new QuickFile(source.Name, stamp.Size, stamp.Hash) { LocalPath = source.Path };
            }).ToArray()).ConfigureAwait(false);
            lock (gate)
            {
                if (!queue.Contains(batch)) throw new OperationCanceledException();
                if (LimitFor(device) != "") throw new IOException(restriction);
                var job = NewJob(Guid.NewGuid().ToString("N"), files);
                job.Device = device; job.DeviceName=Label(device);
                batch.Job=job;
                batch.Release=staged.Count==0 ? release : ()=>{ Cleanup(); release?.Invoke(); };
                Ready?.Invoke(device);
                return job.Id;
            }
        }
        catch { Cleanup(); lock (gate) Remove(batch); throw; }
    }

    static QuickJob NewJob(string id, QuickFile[] files) => new() { Id = id, Files = files, Total = files.Sum(f => f.Size) };

    public void Accept(string id, string folder)
        => Accept(id, folder, null, null);

    internal void Accept(string id, string folder, QuickFile[]? expected, Action? checkFolder)
    {
        lock (gate)
        {
            if (incoming?.Id != id || incoming.State != QuickState.Waiting || expected != null && incoming.Files != expected) throw new IOException("快传请求已失效");
            if(!incoming.CacheOnly)
            {
                if (string.IsNullOrWhiteSpace(folder)) throw new IOException("请选择接收文件夹");
                store.CreatePath(folder, incoming.Files[0].Name);
                incoming.CheckFolder = checkFolder;
                incoming.BaseFolder=folder;
                if(SortDevices && Labels.Count>1) incoming.Subfolder=QuickTools.DeviceFolder(incoming.DeviceName,incoming.Device);
            }
            if(incoming.HasCachedImages) incoming.CacheFolder=Cache!.NewFolder();
            incoming.Folder = incoming.CacheOnly ? incoming.CacheFolder : folder;
            incoming.State = QuickState.Accepted;
            Ready?.Invoke(incoming.Device);
        }
    }

    public void Reject(string id)
    {
        lock (gate) if (incoming?.Id == id && incoming.State == QuickState.Waiting)
        {
            End(incoming, QuickState.Rejected);
            Ready?.Invoke(incoming.Device);
        }
    }

    public void Cancel(string id)
    {
        lock (gate)
        {
            var job = queue.FirstOrDefault(b=>b.Job?.Id==id)?.Job ?? (incoming?.Id == id ? incoming : null);
            if (job == null || job.Finished) return;
            if (job.State == QuickState.Transferring) stopping.Add(job.Id);
            else { End(job, QuickState.Cancelled); Ready?.Invoke(job.Device); }
        }
    }

    internal void Reset(bool close = false)
    {
        lock (gate)
        {
            closed |= close;
            if(close) {Cache?.Dispose(); Discard(incoming);}
            if (close) { foreach(var b in queue.ToArray()) Remove(b); incoming = lastOutgoing = null; stopping.Clear(); waitingDevices.Clear(); finishedByDevice.Clear(); }
            else Forget("");
        }
    }

    internal void Forget(string device)
    {
        lock(gate)
        {
            foreach(var b in queue.Where(b=>b.Device==device).ToArray())
            {
                if(b.Job!=null) { stopping.Remove(b.Job.Id); b.Job.State=QuickState.Cancelled; }
                Remove(b);
            }
            if(lastOutgoing?.Device==device) lastOutgoing=null;
            if (incoming?.Device == device) { Discard(incoming); stopping.Remove(incoming.Id); incoming=null; }
            finishedByDevice.Remove(device);
            waitingDevices.Remove(device);
        }
    }

    static void Discard(QuickJob? job)
    {
        if(job==null) return;
        foreach(var file in job.Files)
            if(file.Partial is { } temp)
            {
                try { File.Delete(temp); } catch(IOException) { } catch(UnauthorizedAccessException) { }
                file.Partial=null; file.Saved=0;
            }
    }

    bool Stopped(QuickJob j) { lock (gate) return closed || stopping.Contains(j.Id) || j.Finished; }

    void End(QuickJob j, QuickState state, string detail = "")
    {
        lock (gate)
        {
            if (j.Finished) return;
            Discard(j);
            j.PauseTiming();
            j.State = state; j.Interrupted=false;
            if (state == QuickState.Completed) j.Bytes = j.Total;
            j.Message = detail != "" ? detail : state switch
            {
                QuickState.Completed => $"已{(j == incoming ? "接收" : "发送")} {j.Files.Length} 个文件",
                QuickState.Rejected => j == incoming ? "已拒绝快传" : "对方拒绝了快传",
                QuickState.Cancelled => "快传已取消",
                _ => "快传未完成，请检查文件、目录权限和剩余空间"
            };
            if (state == QuickState.Completed && j.Files.Any(f => f.Reused))
                j.Message += $" · 已复用 {j.Files.Count(f => f.Reused)} 个";
            stopping.Remove(j.Id);
            if (j == incoming)
            {
                finishedByDevice[j.Device] = j;
                foreach(var waiting in waitingDevices) Ready?.Invoke(waiting);
                waitingDevices.Clear();
            }
            if (j == incoming) History.Record(j,true,store);
            else if(queue.FirstOrDefault(b=>b.Job==j) is { } batch)
            {
                lastOutgoing=j;
                History.Record(j,false,store);
                Remove(batch);
                Sent?.Invoke(j.Snapshot());
            }
        }
    }

    internal void Exchange(bool pc, BinaryReader r, BinaryWriter w, Guid text = default, string device = "")
    {
        if (pc) { Offer(r, w, device); Listen(r, w, text, device); }
        else { Listen(r, w, text, device); Offer(r, w, device); }
    }

    // Only a fixed id and bounded, validated leaf names, sizes and hashes cross
    // the wire. Neither side can supply a path on the other device.
    void Offer(BinaryReader r, BinaryWriter w, string device)
    {
        QuickJob? j; QuickSource[] batch;
        lock (gate)
        {
            var head=queue.FirstOrDefault(b=>b.Device==device);
            j=head?.Job;
            batch=head?.Sources ?? [];
        }
        if (j == null) { w.Write(0); w.Flush(); return; }
        using var manifest = new MemoryStream();
        using (var writer = new BinaryWriter(manifest, BerryLan.Utf8, true))
        {
            writer.Write(j.Id); writer.Write(j.Files.Length);
            foreach (var f in j.Files) { writer.Write(f.Name); writer.Write(f.Size); writer.Write(f.Hash); }
        }
        w.Write((int)manifest.Length); w.Write(manifest.GetBuffer(), 0, (int)manifest.Length); w.Flush();
        var reply = (QuickState)r.ReadByte();
        if (reply == QuickState.Waiting) return;
        if (reply == QuickState.Accepted) Transfer(j, batch, r, w);
        else if (reply >= QuickState.Completed && reply <= QuickState.Failed) End(j, reply);
        else throw new InvalidDataException();
    }

    void Listen(BinaryReader r, BinaryWriter w, Guid text, string device)
    {
        int length = r.ReadInt32();
        if (length == 0)
        {
            lock (gate) if (incoming is { Finished: false } && incoming.Device==device) End(incoming, QuickState.Cancelled, "对方已取消快传");
            return;
        }
        if (length is < 0 or > 100000) throw new InvalidDataException();
        using var reader = new BinaryReader(new MemoryStream(BerryLan.Read(r.BaseStream, length)), BerryLan.Utf8);
        var id = reader.ReadString(); int count = reader.ReadInt32();
        if (!Guid.TryParseExact(id, "N", out _) || count is < 1 or > Limit) throw new InvalidDataException();
        var files = new QuickFile[count];
        for (int i = 0; i < count; i++) files[i] = new QuickFile(reader.ReadString(), reader.ReadInt64(), reader.ReadString());
        QuickJob j; QuickState reply;
        lock (gate)
        {
            if (finishedByDevice.TryGetValue(device,out var done) && done.Id==id)
            {
                w.Write((byte)done.State); w.Flush(); return;
            }
            if (incoming is { Finished:false } && incoming.Device!=device)
            {
                waitingDevices.Add(device);
                w.Write((byte)QuickState.Waiting); w.Flush(); return;
            }
            if (incoming?.Id != id || incoming.Device != device)
            {
                if (incoming is { Finished: false }) End(incoming, QuickState.Cancelled);
                incoming = NewJob(id, files);
                incoming.HasCachedImages=Cache!=null && files.Any(f=>ImageCache.Image(f.Name));
                incoming.CacheOnly=incoming.HasCachedImages && files.All(f=>ImageCache.Image(f.Name));
                incoming.Device = device; incoming.DeviceName=Label(device);
            }
            j = incoming;
            if (files.Length != j.Files.Length || files.Where((f,i) => f.Name != j.Files[i].Name ||
                f.Size != j.Files[i].Size || f.Hash != j.Files[i].Hash).Any()) throw new InvalidDataException("快传清单已变化");
            if (text != Guid.Empty && !j.Finished) j.AccompanyingText = text;
            reply = j.State;
        }
        w.Write((byte)reply); w.Flush();
        if (reply == QuickState.Accepted) Transfer(j, null, r, w);
    }

    // Acknowledgements at block boundaries carry cancellation and disk errors
    // without tearing down the paired connection or desynchronizing the stream.
    enum Signal : byte { Continue, Cancel, Error, Text }
    static Signal Get(BinaryReader r) => r.ReadByte() switch
    {
        0 => Signal.Continue, 1 => Signal.Cancel, 2 => Signal.Error, 3 when r.BaseStream is BerryStream { Priority:true } => Signal.Text, _ => throw new InvalidDataException()
    };
    static void Put(BinaryWriter w, Signal signal) { w.Write((byte)signal); w.Flush(); }

    void Transfer(QuickJob j, QuickSource[]? batch, BinaryReader r, BinaryWriter w)
    {
        bool resume=r.BaseStream is BerryStream {Resume:true};
        var previous = batch == null ? History.Items : Array.Empty<QuickRecord>();
        lock (gate)
        {
            if(j.Interrupted && !resume)
            {
                End(j,QuickState.Failed,"对方不支持续传，请重新发送");
                throw new InvalidDataException("无法续传");
            }
            if(!j.Finished) j.State=QuickState.Transferring;
            j.Interrupted=false;
            j.StartTiming();
        }
        // No file can use more than its own length. Full wire blocks stay 1 MiB.
        var buffer = new byte[(int)Math.Max(1, Math.Min(Block, j.Files.Max(f => f.Size)))];
        var renamed = new List<string>();
        int completed = 0;
        try
        {
            foreach (var file in j.Files)
            {
                long offset=0;
                if(resume)
                {
                    // The receiver owns the temporary file. An offset of -1
                    // acknowledges a file already installed before a lost reply.
                    if(batch==null)
                    {
                        offset=file.Delivered ? -1 : file.Saved;
                        w.Write(offset); w.Flush();
                    }
                    else offset=r.ReadInt64();
                    if(offset < -1 || offset>file.Size || offset>0 && offset%Block!=0)
                        throw new InvalidDataException("续传位置无效");
                    long saved=offset==-1 ? file.Size : offset;
                    lock(gate) { j.Bytes+=saved; j.Skipped+=saved; }
                    if(offset==-1) {file.Delivered=true; completed++;continue;}
                }
                var signal = batch != null ? Send(j, file, batch[completed], buffer, r, w,offset)
                    : Receive(j, file, buffer, renamed, r, w,offset,resume,previous);
                if (signal != Signal.Continue)
                {
                    string text = signal == Signal.Cancel ? "快传已取消" : "快传失败，请检查源文件是否变化、保存权限及空间";
                    End(j, signal == Signal.Cancel ? QuickState.Cancelled : QuickState.Failed,
                        completed == 0 ? text : $"{text}，已完成 {completed} 个文件");
                    return;
                }
                file.Delivered = true;
                completed++;
            }
            End(j, QuickState.Completed, renamed.Count == 0 ? "" : $"已接收 {completed} 个文件，重名另存为 {renamed[0]}" +
                (renamed.Count == 1 ? "" : $" 等 {renamed.Count} 个文件"));
        }
        catch(Exception ex) when(resume && ex is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException)
        {
            lock(gate)
            {
                if(Stopped(j)) End(j,QuickState.Cancelled);
                else
                {
                    j.PauseTiming(); j.Interrupted=true;
                    j.State=batch==null ? QuickState.Accepted : QuickState.Waiting;
                    j.Message="连接中断，等待恢复后续传";
                }
            }
            throw;
        }
        catch
        {
            End(j, QuickState.Failed, "连接中断，请检查已保存的文件后再试");
            throw;
        }
    }

    void Advance(QuickJob j, int bytes)
    {
        if (j.Device=="") touch();
        lock (gate) j.Advance(bytes);
    }

    Signal Send(QuickJob j, QuickFile file, QuickSource source, byte[] buffer, BinaryReader r, BinaryWriter w,long offset)
    {
        Stream input;
        try { input = source.Open(); }
        catch { Put(w, Signal.Error); return Signal.Error; }
        using (input)
        {
            try
            {
                if(offset>0 && input.CanSeek) input.Seek(offset,SeekOrigin.Begin);
                else for(long skip=offset;skip>0;)
                {
                    if(Stopped(j)) { Put(w,Signal.Cancel);return Signal.Cancel; }
                    int n=input.Read(buffer,0,(int)Math.Min(buffer.Length,skip));
                    if(n==0) throw new EndOfStreamException();
                    skip-=n;
                }
            }
            catch { Put(w,Signal.Error);return Signal.Error; }
            long left = file.Size-offset;
            do
            {
                if (Stopped(j)) { Put(w, Signal.Cancel); return Signal.Cancel; }
                int count = (int)Math.Min(buffer.Length, left);
                try
                {
                    for (int done = 0; done < count;)
                    {
                        int n = input.Read(buffer, done, count - done);
                        if (n == 0) throw new EndOfStreamException();
                        done += n;
                    }
                    if (left == count && input.ReadByte() >= 0) throw new IOException("文件已变更");
                }
                catch { Put(w, Signal.Error); return Signal.Error; }
                bool text=w.BaseStream is BerryStream {Priority:true} && Clips.PendingFor(j.Device)!=null;
                w.Write((byte)(text ? Signal.Text : Signal.Continue)); w.Write(buffer, 0, count); w.Flush();
                Advance(j, count);
                var signal = Get(r);
                if(signal==Signal.Text) Clips.PriorityExchange(true,r,w,j.Device);
                else if (signal != Signal.Continue) return signal;
                left -= count;
            } while (left > 0);
            return Signal.Continue;
        }
    }

    Signal Receive(QuickJob j, QuickFile file, byte[] buffer, List<string> renamed, BinaryReader r, BinaryWriter w,long offset,bool resume,QuickRecord[] previous)
    {
        var temp = file.Partial ??= Path.Combine(root, "receive-" + Guid.NewGuid().ToString("N") + ".part");
        bool preserve=false;
        FileStream? output = null;
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long left = file.Size-offset;
            if(offset!=0)
            {
                try
                {
                    output=new FileStream(temp,FileMode.Open,FileAccess.ReadWrite,FileShare.None,65536);
                    if(output.Length!=offset) throw new IOException();
                    int n;
                    while((n=output.Read(buffer,0,buffer.Length))!=0) sha.AppendData(buffer,0,n);
                }
                catch
                {
                    End(j,QuickState.Failed,"临时文件已变化，请重新发送");
                    throw new InvalidDataException("临时文件不可用");
                }
            }
            do
            {
                var signal = Get(r);
                if (signal is not (Signal.Continue or Signal.Text)) return signal;
                int count = (int)Math.Min(buffer.Length, left);
                for (int done = 0; done < count;)
                {
                    int n = r.Read(buffer, done, count - done);
                    if (n == 0) throw new EndOfStreamException();
                    done += n;
                }
                left -= count;
                try
                {
                    if (Stopped(j)) throw new OperationCanceledException();
                    output ??= new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536);
                    output.Write(buffer, 0, count); sha.AppendData(buffer, 0, count);
                    Advance(j, count);
                    if(left!=0) file.Saved+=count;
                    if (left == 0)
                    {
                        output.Dispose(); output = null;
                        if (BitConverter.ToString(sha.GetHashAndReset()).Replace("-", "") != file.Hash) throw new IOException();
                        string installed;
                        // Check the actual payload first. A stale source digest must never
                        // turn a changed or truncated transfer into a successful receipt.
                        if (TryReuse(j,file,previous))
                            installed=file.LocalPath;
                        else if(j.HasCachedImages && ImageCache.Image(file.Name))
                            installed=Cache!.Save(j.CacheFolder,file,temp);
                        else
                        {
                            j.CheckFolder?.Invoke();
                            if(j.Subfolder!="") j.Folder=store.ReceiveDirectory(j.BaseFolder,j.Subfolder);
                            var path = Available(j.Folder, file.Name);
                            installed = store.SaveNew(path, temp, file.Hash, () =>
                            {
                                if (Stopped(j)) throw new OperationCanceledException();
                                j.CheckFolder?.Invoke();
                            });
                        }
                        file.LocalPath = installed;
                        file.Delivered = true;
                        try { file.SavedAt = FileStamp(installed, j.HasCachedImages && ImageCache.Image(file.Name))?.Modified ?? 0; }
                        catch (Exception) { /* The receipt can still be verified by digest. */ }
                        if (!file.Reused && store.Name(installed) != file.Name) renamed.Add(store.Name(installed));
                    }
                }
                catch (OperationCanceledException) { signal = Signal.Cancel; }
                catch (Exception) { signal = Signal.Error; }
                if(signal==Signal.Continue && w.BaseStream is BerryStream {Priority:true} && Clips.PendingFor(j.Device)!=null)
                    signal=Signal.Text;
                Put(w, signal);
                if(signal==Signal.Text)
                {
                    var text=Clips.PriorityExchange(false,r,w,j.Device);
                    if(text!=Guid.Empty) j.AccompanyingText=text;
                }
                else if (signal != Signal.Continue) return signal;
            } while (left > 0);
            return Signal.Continue;
        }
        catch(Exception ex) when(resume && ex is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException)
        {
            preserve=!file.Delivered && file.Saved>0 && !Stopped(j);
            throw;
        }
        finally
        {
            try { output?.Dispose(); } catch(IOException) {preserve=false;}
            if(!preserve || Stopped(j))
            {
                try { File.Delete(temp); } catch(IOException) { } catch(UnauthorizedAccessException) { }
                file.Partial=null; file.Saved=0;
            }
        }
    }

    string Available(string folder, string name)
    {
        // A missing bound file is still reserved: receiving into its place would
        // make the next sync propagate an unrelated one-off transfer.
        var reserved = new HashSet<string>(rows().Where(row => row.LocalBound).Select(row => row.DisplayPath), StringComparer.OrdinalIgnoreCase);
        string extension = Path.GetExtension(name);
        if (extension == name || Encoding.UTF8.GetByteCount(extension) > 128) extension = "";
        string stem = name.Substring(0, name.Length - extension.Length);
        for (int i = 0; i < 10000; i++)
        {
            string suffix = (i == 0 ? "" : $" ({i})") + extension;
            while (Encoding.UTF8.GetByteCount(stem + suffix) > 255)
                stem = stem.Substring(0, stem.Length - (char.IsLowSurrogate(stem[stem.Length - 1]) ? 2 : 1));
            string path = store.CreatePath(folder, stem + suffix);
            if (!reserved.Contains(store.Describe(path)) && !store.OccupiedName(path)) return path;
        }
        throw new IOException("目录内的同名文件过多");
    }
}
