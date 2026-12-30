using System.Text;

namespace Berry;

// Explicit, short-lived text messages. No OS clipboard polling or disk storage.
public sealed class ClipMessage
{
    public Guid Id { get; }
    public string Text { get; }
    public string Device { get; internal set; } = "";
    public DateTime Created { get; } = DateTime.UtcNow;
    internal ClipMessage(Guid id, string text) { Id = id; Text = text; }
    internal bool Expired => DateTime.UtcNow - Created >= TimeSpan.FromMinutes(5);
    public string Preview => Text.Length <= 350 ? Text : Text.Substring(0, char.IsHighSurrogate(Text[349]) ? 349 : 350) + "…";
}

public sealed class ClipboardRelay
{
    const int Limit = 64 * 1024;
    static readonly UTF8Encoding Utf8 = new(false, true);
    readonly object gate = new();
    readonly List<ClipMessage> inbox = new();
    readonly Dictionary<string,ClipMessage> outgoing = new();
    Guid lastReceived;
    readonly Dictionary<string,Guid> receipts = new();
    internal Action<string>? Ready;
    internal event Action<string,Guid>? PriorityUpdated;
    internal Guid PriorityExchange(bool first,BinaryReader r,BinaryWriter w,string device)
    {
        var before=ReceivedFrom(device);
        Exchange(first,r,w,device);
        var after=ReceivedFrom(device);
        var received=after==before ? Guid.Empty : after;
        PriorityUpdated?.Invoke(device,received);
        return received;
    }
    internal volatile string Target = "";
    internal Guid ReceivedFrom(string device) { lock (gate) return receipts.TryGetValue(device,out var id) ? id : Guid.Empty; }
    internal string LimitFor(string device) => device == "" ? restriction : "";
    bool closed;
    readonly Dictionary<string,string> statuses = new();
    volatile string restriction = "";
    public string Restriction => LimitFor(Target);
    internal void SetRestriction(string reason)
    {
        lock (gate)
        {
            restriction = reason;
            if (reason != "" && outgoing.Remove("")) statuses[""] = "文字未发送：" + reason;
            else if (reason == "" && statuses.TryGetValue("",out string? status) && status.StartsWith("文字未发送：", StringComparison.Ordinal)) statuses.Remove("");
        }
    }
    public ClipMessage? Incoming { get { lock (gate) { Prune(); return inbox.LastOrDefault(); } } }
    internal Guid LastReceived { get { lock (gate) return lastReceived; } }
    public ClipMessage? Pending => PendingFor(Target);
    internal ClipMessage? PendingFor(string device)
    {
        lock(gate) { Prune(); return outgoing.TryGetValue(device,out var item) ? item : null; }
    }
    public string Status { get { lock (gate) { Prune(); return statuses.TryGetValue(Target,out var status)?status:""; } } }
    public ClipMessage[] Messages { get { lock (gate) { Prune(); return inbox.AsEnumerable().Reverse().ToArray(); } } }

    void Prune()
    {
        inbox.RemoveAll(item => item.Expired);
        if(outgoing.Count>0)
            foreach(var item in outgoing.Values.Where(m=>m.Expired).ToArray())
            { outgoing.Remove(item.Device); statuses[item.Device] = "发送已过期，请重新发送"; }
    }

    public static ClipMessage Prepare(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Contains('\0')) throw new IOException("请先复制一段文字或链接");
        if (text.Length > Limit || Utf8.GetByteCount(text) > Limit) throw new IOException("文字超过 64 KB，请改用文件快传");
        return new ClipMessage(Guid.NewGuid(), text);
    }

    public void Send(ClipMessage item) => Send(item, Target);
    internal void Send(ClipMessage item, string device)
    {
        lock (gate)
        {
            Prune();
            if (closed || item.Expired) throw new IOException("发送已过期，请重新读取剪贴板");
            if (LimitFor(device) != "") throw new IOException(restriction);
            if (outgoing.ContainsKey(device) || outgoing.ContainsValue(item)) throw new IOException("请先等待上一条文字送达或取消发送");
            item.Device = device;
            outgoing[device] = item;
            statuses[device] = "等待对方连接并接收…";
            Ready?.Invoke(device);
        }
    }

    public void Cancel(Guid id)
    {
        lock (gate)
            if (outgoing.Values.FirstOrDefault(m=>m.Id==id) is { } item) { outgoing.Remove(item.Device); statuses[item.Device] = "已停止发送，无法撤回已传出的文字"; }
    }

    public void Remove(Guid id) { lock (gate) inbox.RemoveAll(item => item.Id == id); }

    internal void Reset(bool close = false)
    {
        lock (gate)
        {
            closed |= close;
            if (close) { inbox.Clear(); receipts.Clear(); outgoing.Clear(); statuses.Clear(); lastReceived = Guid.Empty; }
            else Forget("");
        }
    }

    internal void Forget(string device)
    {
        lock(gate)
        {
            inbox.RemoveAll(m=>m.Device==device);
            receipts.Remove(device);
            outgoing.Remove(device); statuses.Remove(device);
            if (!receipts.Values.Contains(lastReceived)) lastReceived=Guid.Empty;
        }
    }

    internal void Exchange(bool pc, BinaryReader r, BinaryWriter w, string device = "")
    {
        // One writer at a time, so two large messages cannot fill both TLS buffers.
        if (pc) SendOne(r, w, device);
        ReceiveOne(r, w, device);
        if (!pc) SendOne(r, w, device);
    }

    void SendOne(BinaryReader r, BinaryWriter w, string device)
    {
        var item = PendingFor(device);
        if (item == null || item.Device != device) { w.Write(0); w.Flush(); return; }
        var bytes = Utf8.GetBytes(item.Text);
        w.Write(bytes.Length); w.Write(item.Id.ToByteArray()); w.Write(bytes); w.Flush();
        var ack = r.ReadBytes(16);
        if (ack.Length != 16 || new Guid(ack) != item.Id) throw new IOException("未收到文字回执");
        lock (gate)
            if (outgoing.TryGetValue(device,out var pending) && pending == item) { outgoing.Remove(device); statuses[device] = $"文字已送达  ·  {DateTime.Now:HH:mm:ss}"; }
    }

    void ReceiveOne(BinaryReader r, BinaryWriter w, string device)
    {
        int size = r.ReadInt32();
        if (size == 0) return;
        if (size < 0 || size > Limit) throw new InvalidDataException();
        var id = new Guid(BerryLan.Read(r.BaseStream, 16));
        var text = Utf8.GetString(BerryLan.Read(r.BaseStream, size));
        if (id == Guid.Empty || string.IsNullOrWhiteSpace(text) || text.Contains('\0')) throw new InvalidDataException();
        lock (gate)
        {
            if (closed) throw new ObjectDisposedException(nameof(ClipboardRelay));
            // Lost receipt: acknowledge a retry without displaying it twice, even after removal.
            if (ReceivedFrom(device) != id)
            {
                Prune();
                if (inbox.Count == 10) inbox.RemoveAt(0);
                inbox.Add(new ClipMessage(id, text) {Device=device});
                receipts[device]=id;
                lastReceived = id;
            }
        }
        w.Write(id.ToByteArray()); w.Flush();
    }
}
