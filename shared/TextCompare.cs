using System.IO;
using System.Text;

namespace Berry;

public sealed partial class Engine
{
    // Called only from the negotiated phase, under the engine gate. The peer can
    // name a catalog id but never a path. Require an existing bilateral binding
    // AND the fresh ticket from this same poll, before Merge can change either.
    internal byte[] ReadCompareSnapshot(string id, string version, Dictionary<string,Ticket> remote,
        out Leaf other)
    {
        var e = Active.FirstOrDefault(entry => entry.WireId == id);
        if (disposed || e == null || e.Paused || !remote.TryGetValue(id, out var ticket) || ticket.Deleted || ticket.Id != e.WireId ||
            e.Path == "" || e.Info.Request != "" || ticket.Request != "" ||
            e.There.Binding != ticket.Here.Binding || e.There.Name != ticket.Here.Name ||
            !Valid(e.Here) || !Valid(ticket.Here) || store.Name(e.Path) != e.Here.Name)
            throw new IOException(TextCompare.Stale);

        other = ticket.Here;
        var a = pc ? e.Here : other;
        var b = pc ? other : e.Here;
        if (version != a.Binding + b.Binding + ":" + a.Hash + ":" + b.Hash)
            throw new IOException(TextCompare.Stale);

        // Never rely on cached metadata, including when size/time are unchanged.
        using var input = store.OpenRead(e.Path);
        var bytes = new byte[(int)e.Here.Size];
        for (int offset = 0; offset < bytes.Length;)
        {
            int n = input.Read(bytes, offset, bytes.Length - offset);
            if (n <= 0) throw new IOException(TextCompare.Stale);
            offset += n;
        }
        if (input.ReadByte() != -1 || Catalog.Hash(bytes) != e.Here.Hash) throw new IOException(TextCompare.Stale);
        return bytes;

        static bool Valid(Leaf f) => f.Error == "" && f.Binding.Length == 32 && Catalog.Hex(f.Binding,32) &&
            f.Hash.Length == 64 && Catalog.Hex(f.Hash,64) && f.Size is >= 0 and <= TextCompare.MaxBytes && TextCompare.IsTxt(f.Name);
    }
}

public sealed class TextCompare
{
    public const int MaxBytes = 4 * 1024 * 1024;
    internal const string Stale = "文件、绑定或同步状态已变化，请刷新后重新对比。";
    const string Failed = "无法读取文件，请检查两端文件和授权后重试。";
    const string Interrupted = "对比连接中断，请重新对比。";
    const int VersionSize = 32 + 32 + 1 + 64 + 1 + 64;
    readonly Engine owner;
    readonly object gate = new();
    volatile string restriction = "";
    bool closed;
    Request? pending;
    public string Restriction => restriction;

    internal TextCompare(Engine owner) => this.owner = owner;
    internal static bool IsTxt(string name) => name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);

    public string Check(Row row)
    {
        if (!IsTxt(row.PcName) || !IsTxt(row.PhoneName)) return "仅支持两端都已绑定的 TXT 文件。";
        if (!row.LocalBound || !row.RemoteBound || row.LocalMissing || row.RemoteMissing ||
            row.Status is Status.Waiting or Status.Error or Status.Missing) return "请先确认两端文件均已绑定且可读。";
        if (row.PcSize is < 0 or > MaxBytes || row.PhoneSize is < 0 or > MaxBytes) return "每份 TXT 文件不能超过 4 MiB。";
        if (row.Queued) return "此文件正在等待同步，请稍后再对比。";
        if (restriction != "") return restriction;
        if (!owner.Online) return "请在两端连接后再对比。";
        return "";
    }

    sealed class Request(string id, string version)
    {
        internal readonly string Id = id, Version = version;
        internal readonly TaskCompletionSource<TextComparison> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Started;
    }

    public async Task<TextComparison> RequestAsync(Row row, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var request = new Request(row.WireId, row.Version);
        lock (gate)
        {
            if (closed) throw new ObjectDisposedException(nameof(TextCompare));
            string reason = Check(row);
            if (reason != "") throw new IOException(reason);
            if (pending != null) throw new IOException("已有对比任务，请先完成或取消。");
            pending = request;
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var cancel = token.Register(() => Finish(request));
        using var expired = timeout.Token.Register(() => Finish(request, "对比超时，请确认设备在线后重试。"));
        return await request.Result.Task.ConfigureAwait(false);
    }

    void Finish(Request? request, string? error = null, TextComparison? result = null)
    {
        lock (gate)
        {
            if (request == null || pending != request) return;
            pending = null;
            if (result != null) request.Result.TrySetResult(result);
            else if (error != null) request.Result.TrySetException(new IOException(error));
            else request.Result.TrySetCanceled();
        }
    }

    internal void Reset(bool close = false)
    {
        lock (gate) { closed |= close; Finish(pending); }
    }

    internal void SetRestriction(string reason)
    {
        lock (gate)
        {
            restriction = reason;
            if (reason != "") Finish(pending, reason);
        }
    }

    // One request per direction, in deterministic order. Each request carries
    // exactly 32 + 194 ASCII bytes, never an arbitrary-length string or a path.
    internal void Exchange(bool pc, BinaryReader r, BinaryWriter w, Dictionary<string,Ticket> remote)
    {
        Request? request;
        lock (gate)
        {
            request = pending is { Started: false } ? pending : null;
            if (request != null) request.Started = true;
        }
        try
        {
            if (!pc) Answer(r,w,remote);
            Ask(request,pc,r,w,remote);
            if (pc) Answer(r,w,remote);
        }
        catch { Finish(request, Interrupted); throw; }
    }

    enum Reply : byte { Ok, Stale, Unsupported, Failed }
    static string Reason(Reply code) => code switch
    {
        Reply.Stale => Stale,
        Reply.Unsupported => TextDiff.Unsupported,
        Reply.Failed => Failed,
        _ => throw new InvalidDataException("对比响应无效")
    };

    Reply Snapshot(string id, string version, Dictionary<string,Ticket> remote,
        out byte[] bytes, out Leaf other, out TextDiff.Document local)
    {
        bytes = []; other = null!; local = default;
        if (id.Length != 32 || !Catalog.Hex(id,32) || version.Length != VersionSize) return Reply.Stale;
        try
        {
            bytes = owner.ReadCompareSnapshot(id,version,remote,out other);
            local = TextDiff.Decode(bytes);
            return Reply.Ok;
        }
        catch (IOException ex) when (ex.Message == Stale) { return Reply.Stale; }
        catch (InvalidDataException) { return Reply.Unsupported; }
        catch (Exception) { return Reply.Failed; } // Never send filesystem errors to the peer.
    }

    void Answer(BinaryReader r, BinaryWriter w, Dictionary<string,Ticket> remote)
    {
        int marker = r.ReadByte();
        if (marker == 0) return;
        if (marker != 1) throw new InvalidDataException("对比请求无效");
        string id = Encoding.ASCII.GetString(Read(r,32));
        string version = Encoding.ASCII.GetString(Read(r,VersionSize));
        var code = Snapshot(id,version,remote,out var bytes,out _,out _);
        w.Write((byte)code);
        if (code == Reply.Ok) { w.Write(bytes.Length); w.Write(bytes); }
        w.Flush();
    }

    static byte[] Read(BinaryReader r, int count)
    {
        byte[] data = r.ReadBytes(count);
        return data.Length == count ? data : throw new EndOfStreamException();
    }

    void Ask(Request? request, bool pc, BinaryReader r, BinaryWriter w, Dictionary<string,Ticket> remote)
    {
        if (request == null || request.Result.Task.IsCompleted) { w.Write((byte)0); w.Flush(); return; }
        var code = Snapshot(request.Id, request.Version, remote, out _, out var other, out var local);
        if (code != Reply.Ok || request.Result.Task.IsCompleted)
        {
            if (code != Reply.Ok) Finish(request,Reason(code));
            w.Write((byte)0); w.Flush(); return;
        }
        w.Write((byte)1);
        w.Write(Encoding.ASCII.GetBytes(request.Id + request.Version)); w.Flush();
        code = (Reply)r.ReadByte();
        if (code != Reply.Ok) { Finish(request,Reason(code)); return; }
        int length = r.ReadInt32();
        if (length < 0 || length > MaxBytes || length != other.Size) throw new InvalidDataException("对比文件大小无效");
        // Even when the user cancels mid-frame, consume the exact body so the
        // normal sync phase starts at the right offset. Never replay this request.
        var bytes = Read(r,length);
        if (request.Result.Task.IsCompleted) return;
        if (Catalog.Hash(bytes) != other.Hash) { Finish(request,Stale); return; }
        _ = Task.Run(() =>
        {
            try
            {
                var peer = TextDiff.Decode(bytes);
                var result = TextDiff.Build(pc ? local : peer, pc ? peer : local, () => request.Result.Task.IsCompleted);
                Finish(request,result:result);
            }
            catch (InvalidDataException) { Finish(request,TextDiff.Unsupported); }
            catch (Exception) { Finish(request,Failed); }
        });
    }
}
