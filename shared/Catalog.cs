using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Berry;

// Only Leaf and Ticket travel over the authenticated connection. A remote
// filename is display metadata, never a path to read or overwrite.
internal sealed class Leaf
{
    public string Name = "", Hash = "", Error = "", Binding = "";
    public long Size, Time;
    public bool Bound => Binding.Length != 0;
    public bool Missing => Bound && Hash == "" && Error == "";

    public void Write(BinaryWriter w, bool remote=false)
    {
        w.Write(Name); w.Write(Hash); w.Write(Size); w.Write(Time);
        w.Write(remote && Error!="" ? "文件无法读取，请在本机检查授权或占用情况" : Error); w.Write(Binding);
    }

    public static Leaf Read(BinaryReader r)
    {
        var v = new Leaf {Name=r.ReadString(), Hash=r.ReadString(), Size=r.ReadInt64(), Time=r.ReadInt64(),
            Error=r.ReadString(), Binding=r.ReadString()};
        if (v.Size < 0 || v.Size > 1L<<44 || v.Name.Length>1024 || v.Error.Length>2048 ||
            !Catalog.Hex(v.Hash,64) || !Catalog.Hex(v.Binding,32) || (!v.Bound && v.Hash!=""))
            throw new InvalidDataException("文件信息无效");
        return v;
    }
}

internal sealed class Ticket
{
    public string Id = "", Baseline = "", Pair = "", Request = "";
    // Read only on the wire. The local catalog persists this separately on Entry.
    public string RemoteFailure = "";
    public long Revision;
    public bool Auto, Deleted;
    public Leaf Here = new();
    public void Write(BinaryWriter w, bool remote=false)
    {
        w.Write(Id); w.Write(Deleted); w.Write(Auto); w.Write(Revision); w.Write(Baseline); w.Write(Pair);
        w.Write(Request); Here.Write(w,remote);
    }

    public static Ticket Read(BinaryReader r)
    {
        var v=new Ticket { Id=r.ReadString(), Deleted=r.ReadBoolean(), Auto=r.ReadBoolean(), Revision=r.ReadInt64(),
            Baseline=r.ReadString(), Pair=r.ReadString(), Request=r.ReadString(), Here=Leaf.Read(r) };
        if(v.Id.Length!=32 || !Catalog.Hex(v.Id,32) || !Catalog.Hex(v.Baseline,64) || v.Pair.Length>64 ||
           v.Revision<0 || v.Revision>long.MaxValue/2 || v.Request.Length>208)
            throw new InvalidDataException("同步记录无效");
        return v;
    }
}

// Resuming protects a retained file until the first live reply. Offered means
// the peer has acknowledged the new offer but has not bound a file yet.
internal enum Recovery : byte { Normal, Paused, Resuming, Offered }

internal sealed class Entry
{
    internal TransferStats LastSync; // Session only, never part of the pairing or catalog format.
    public Recovery RecoveryState;
    public bool Paused => RecoveryState == Recovery.Paused;
    public Ticket Info=new();
    public string Path="", Message="", FailedAt="";
    public Leaf There=new();
    // Backups, pins and manual order use a stable local key. Only the ticket
    // id changes when explicitly attaching a retained file to a new offer.
    public string LocalId = "";
    public string Id => LocalId.Length == 0 ? Info.Id : LocalId;
    public string WireId => Info.Id;
    public Leaf Here => Info.Here;
    public void Remove()
    {
        // Keep a tombstone so an offline peer cannot resurrect an old binding.
        LastSync=default;
        Info=new Ticket {Id=WireId, Deleted=true}; There=new(); Path=Message=FailedAt="";
        RecoveryState=Recovery.Normal;
    }
}

internal sealed class Catalog
{
    const int Format=0x42535931, WithPaused=0x42535932, WithRecovery=0x42535933;
    readonly string path;
    byte[]? saved;
    public readonly Dictionary<string,Entry> Items=new();
    public static bool Hex(string s,int n) => s.Length==0 || s.Length==n && s.All(c=> c is >= '0' and <= '9' or >= 'A' and <= 'F' or >= 'a' and <= 'f');
    public static string Hash(byte[] data)
    {
        using var sha=SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
    }

    public Catalog(string root)
    {
        Directory.CreateDirectory(root);
        path=Path.Combine(root,"catalog.bin");
        if (!File.Exists(path)) return;
        using var file=File.OpenRead(path);
        using var r=new BinaryReader(file, Encoding.UTF8);
        var hash=r.ReadString(); var bytes=r.ReadBytes(checked((int)(file.Length-file.Position)));
        if(Hash(bytes)!=hash) throw new InvalidDataException("绑定记录损坏，请检查本地数据，未修改原文件。");
        using var b=new BinaryReader(new MemoryStream(bytes));
        int format=b.ReadInt32();
        if(format!=Format && format!=WithPaused && format!=WithRecovery) throw new InvalidDataException("不支持的同步记录版本");
        var tickets=new HashSet<string>();
        while(b.BaseStream.Position<bytes.Length)
        {
            var e=new Entry {Info=Ticket.Read(b), Path=b.ReadString(), There=Leaf.Read(b), Message=b.ReadString(), FailedAt=b.ReadString()};
            if(format==WithPaused && b.ReadBoolean()) e.RecoveryState=Recovery.Paused;
            if(format==WithRecovery)
            {
                e.LocalId=b.ReadString();
                e.RecoveryState=(Recovery)b.ReadByte();
                if(!Hex(e.LocalId,32) || e.RecoveryState>Recovery.Offered)
                    throw new InvalidDataException("恢复记录无效");
            }
            if(!tickets.Add(e.WireId)) throw new InvalidDataException("同步记录重复");
            Items.Add(e.Id,e);
        }
        saved=bytes;
    }

    public void Save()
    {
        using var m=new MemoryStream();
        using(var w=new BinaryWriter(m,Encoding.UTF8,true))
        {
            int format=Items.Values.Any(e=>e.Id!=e.WireId || e.RecoveryState>=Recovery.Resuming)
                ? WithRecovery : Items.Values.Any(e=>e.Paused) ? WithPaused : Format;
            w.Write(format);
            foreach(var e in Items.Values)
            {
                e.Info.Write(w); w.Write(e.Path); e.There.Write(w); w.Write(e.Message); w.Write(e.FailedAt);
                if(format==WithPaused) w.Write(e.Paused);
                if(format==WithRecovery) { w.Write(e.LocalId); w.Write((byte)e.RecoveryState); }
            }
        }
        var data=m.ToArray();
        if(saved!=null && saved.SequenceEqual(data)) return;
        var temp=path+".new";
        using(var file=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None))
        using(var w=new BinaryWriter(file)) { w.Write(Hash(data)); w.Write(data); w.Flush(); file.Flush(true); }
        if(File.Exists(path)) File.Replace(temp,path,null); else File.Move(temp,path);
        saved=data;
    }

}
