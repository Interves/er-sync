using System.Text;

namespace Berry;

public sealed class QuickRecord(bool incoming, DateTime utc, string name, string localPath, long size, QuickState state, string jobId = "")
{
    public bool Incoming { get; } = incoming;
    public DateTime Utc { get; } = utc;
    public string Name { get; } = name;
    public string LocalPath { get; } = localPath;
    public long Size { get; } = size;
    public QuickState State { get; } = state;
    internal string JobId { get; } = jobId;
    public string DeviceName { get; internal set; } = "";
    internal string? DeviceId { get; set; }
    public string Label => (DeviceName=="" ? "" : DeviceName+" · ") + (Incoming ? "接收" : "发送") + (State switch
    {
        QuickState.Completed => "成功", QuickState.Cancelled => "已取消",
        QuickState.Rejected => "已拒绝", _ => "未完成"
    });
}

// Local receipts only. A failed history write must never invalidate a delivered file.
public sealed class QuickHistory
{
    const int Format = 0x51485331, BatchExtension = 0x51484231, DeviceExtension=0x51484431, PeerExtension=0x51485031;
    public const int Limit = 500;
    readonly object gate = new();
    readonly string path;
    readonly bool keepBatchIds;
    QuickRecord[] records = [];
    int revision;
    // A visible desktop panel polls for live jobs. Avoid cloning every record when nothing changed.
    internal QuickRecord[]? Changes(ref int seen)
    {
        lock (gate)
        {
            if (seen == revision) return null;
            seen = revision;
            return records.ToArray();
        }
    }
    public QuickRecord[] Items { get { lock (gate) return records.ToArray(); } }
    public bool StorageError { get; private set; }

    internal QuickHistory(string root, bool keepBatchIds = false)
    {
        this.keepBatchIds = keepBatchIds;
        path = Path.Combine(root, "quick-history.bin");
        try
        {
            if (!File.Exists(path)) return;
            using var stream = File.OpenRead(path);
            if (stream.Length > 16 * 1024 * 1024) throw new InvalidDataException();
            using var reader = new BinaryReader(stream, Encoding.UTF8);
            if (reader.ReadInt32() != Format) throw new InvalidDataException();
            int count = reader.ReadInt32();
            if (count is < 0 or > Limit) throw new InvalidDataException();
            var loaded = new QuickRecord[count];
            for (int i = 0; i < count; i++)
            {
                var item = new QuickRecord(reader.ReadBoolean(), new DateTime(reader.ReadInt64(), DateTimeKind.Utc),
                    Storage.Leaf(reader.ReadString()), reader.ReadString(), reader.ReadInt64(), (QuickState)reader.ReadByte());
                if (item.Size < 0 || item.State < QuickState.Completed || item.State > QuickState.Failed)
                    throw new InvalidDataException();
                loaded[i] = item;
            }
            records = loaded;
            // Older builds stop after the records, and can still read the history.
            int tag=stream.Length-stream.Position>=4 ? reader.ReadInt32() : 0;
            if (tag == BatchExtension)
            {
                for (int i = 0; i < count; i++)
                {
                    var item = loaded[i];
                    string id = reader.ReadString();
                    if (keepBatchIds && Guid.TryParseExact(id, "N", out _))
                        loaded[i] = new QuickRecord(item.Incoming, item.Utc, item.Name, item.LocalPath, item.Size, item.State, id);
                }
                tag=stream.Length-stream.Position>=4 ? reader.ReadInt32() : 0;
            }
            if(tag==DeviceExtension)
            {
                foreach(var item in records) item.DeviceName=reader.ReadString();
                tag=stream.Length-stream.Position>=4 ? reader.ReadInt32() : 0;
            }
            if(tag==PeerExtension)
                foreach(var item in records)
                {
                    string id=reader.ReadString();
                    if(id=="" || Guid.TryParseExact(id,"N",out _)) item.DeviceId=id;
                }
        }
        catch (Exception) { StorageError = true; }
    }

    internal void Record(QuickJob job, bool incoming, Storage store)
    {
        lock (gate)
        {
            try
            {
                var now = DateTime.UtcNow;
                records = job.Files.Select(f => new QuickRecord(incoming, now,
                    f.LocalPath.Length == 0 ? f.Name : store.Name(f.LocalPath), f.LocalPath, f.Size,
                    f.Delivered ? QuickState.Completed : job.State, keepBatchIds ? job.Id : "") { DeviceName=job.DeviceName, DeviceId=job.Device }).Concat(records).Take(Limit).ToArray();
                Write();
            }
            catch (Exception) { StorageError = true; }
        }
    }

    void Write()
    {
        revision++;
        var temp = path + ".new";
        using (var writer = new BinaryWriter(File.Create(temp), Encoding.UTF8))
        {
            writer.Write(Format);
            writer.Write(records.Length);
            foreach (var item in records)
            {
                writer.Write(item.Incoming); writer.Write(item.Utc.Ticks); writer.Write(item.Name);
                writer.Write(item.LocalPath); writer.Write(item.Size); writer.Write((byte)item.State);
            }
            if (keepBatchIds)
            {
                writer.Write(BatchExtension);
                foreach (var item in records) writer.Write(item.JobId);
            }
            if(records.Any(item=>item.DeviceName!=""))
            {
                writer.Write(DeviceExtension);
                foreach(var item in records) writer.Write(item.DeviceName);
            }
            // Local peer IDs survive renaming. Older readers ignore the trailing block.
            writer.Write(PeerExtension);
            foreach(var item in records) writer.Write(item.DeviceId ?? "-");
        }
        if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
        StorageError = false;
    }

    internal void Retained(string source,string target,string name)
    {
        lock(gate)
        {
            int index=Array.FindIndex(records,r=>r.Incoming && r.LocalPath==source);
            if(index<0) return;
            var old=records[index];
            records[index]=new QuickRecord(true,old.Utc,name,target,old.Size,old.State,old.JobId){DeviceName=old.DeviceName,DeviceId=old.DeviceId};
            try { Write(); } catch(Exception) { StorageError=true; }
        }
    }

    internal QuickRecord[] ReceivedBatch(string id)
    {
        lock (gate) return id.Length == 0 ? [] : records.Where(item => item.JobId == id && item.Incoming &&
            item.State == QuickState.Completed && item.LocalPath != "").ToArray();
    }

    public void Clear()
    {
        lock (gate)
        {
            File.Delete(path + ".new");
            File.Delete(path);
            records = [];
            revision++;
            StorageError = false;
        }
    }
}
