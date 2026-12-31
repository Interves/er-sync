using System.IO;

namespace Berry;

public sealed partial class Engine : IDisposable
{
    readonly Storage store;
    readonly Catalog db;
    readonly string root;
    readonly bool pc;
    readonly object gate=new();
    volatile Row[] view=Array.Empty<Row>();
    volatile bool disposed;
    long lastContact;
    int polling;
    public Row[] Rows => view;
    internal DirectDevices Devices { get; }
    public QuickTransfer Quick { get; }
    public TextCompare Compare { get; }
    public ClipboardRelay Clips { get; } = new();
    internal long LastContactTicks => Interlocked.Read(ref lastContact);
    public bool Online => !disposed && DateTime.UtcNow.Ticks-Interlocked.Read(ref lastContact)<TimeSpan.FromSeconds(18).Ticks;
    public event Action? Changed;
    internal bool PendingTransfer(string id) => Clips.PendingFor(id)!=null ||
        Quick.PendingFor(id);
    internal event Action<string>? Ready;
    internal event Action? TransferUpdated;
    // Never do network I/O, or enter the device book, on the UI thread or
    // under a transfer lock. Only the local peer key leaves the queue here.
    void Signal(string device)
    {
        var ready=Ready;
        if (ready!=null) ThreadPool.QueueUserWorkItem(_=>ready(device));
    }
    public event Action<string,long,long>? Progress;
    internal event Action<string,long,long,long>? SyncProgress;

    public Engine(string dataDir, Storage store, bool isPc)
    {
        root=dataDir; this.store=store; pc=isPc; db=new Catalog(dataDir);
        categorySyncEnabled = !File.Exists(CategorySyncPauseMarker);
        Quick=new QuickTransfer(store,root,()=>Rows,Touch,keepBatchIds: !isPc);
        Compare=new TextCompare(this);
        Quick.Clips=Clips;
        Quick.Ready=Signal;
        Clips.Ready=Signal;
#if ANDROID
        Devices=new DirectDevices(this,root,Android.OS.Build.Model ?? "Android");
#else
        Devices=new DirectDevices(this,root,Environment.MachineName);
#endif
        foreach(var f in Directory.GetFiles(root,"receive-*.part"))
            try {File.Delete(f);} catch(IOException) { }
        UpdateView();
    }

    IEnumerable<Entry> Active => db.Items.Values.Where(e=>!e.Info.Deleted);
    IEnumerable<Entry> Scannable => Active.Where(e=>!e.Paused && e.Here.Bound);
    Entry Find(string id) => db.Items.TryGetValue(id,out var e) && !e.Info.Deleted ? e : throw new IOException("绑定已解除");
    static string Unique()=>Guid.NewGuid().ToString("N");
    Leaf Pc(Entry e)=>pc?e.Here:e.There;
    Leaf Phone(Entry e)=>pc?e.There:e.Here;
    string Pair(Entry e)=>Pc(e).Binding+Phone(e).Binding;
    string Snapshot(Entry e)=>Pair(e)+":"+Pc(e).Hash+":"+Phone(e).Hash;
    static string Error(Exception ex)=>ex.Message.Length<=1024?ex.Message:ex.Message.Substring(0,1024);

    Status State(Entry e)
    {
        if(e.Paused) return Status.Paused;
        var a=Pc(e); var b=Phone(e);
        if(a.Error!="" || b.Error!="") return Status.Error;
        if(!a.Bound || !b.Bound) return Status.Waiting;
        if(a.Missing || b.Missing) return Status.Missing;
        if(a.Hash==b.Hash) return Status.Synced;
        if(e.Info.Pair==Pair(e))
        {
            if(b.Hash==e.Info.Baseline) return Status.PcNew;
            if(a.Hash==e.Info.Baseline) return Status.PhoneNew;
        }
        return Status.Conflict;
    }

    void UpdateView()
    {
        view=Active.Select(e=>{
            var a=Pc(e); var b=Phone(e);
            string display=e.Path;
            if(e.Path!="") try {display=store.Describe(e.Path);} catch(Exception) { }
            return new Row {Id=e.Id, WireId=e.WireId, LastSync=e.LastSync, Version=Snapshot(e), Name=e.Here.Bound?e.Here.Name:e.There.Name,
                PcName=a.Name, PhoneName=b.Name, PcSize=a.Size, PhoneSize=b.Size, PcTime=a.Time, PhoneTime=b.Time,
                LocalBound=e.Here.Bound, RemoteBound=e.There.Bound, LocalMissing=e.Here.Missing, RemoteMissing=e.There.Missing,
                DisplayPath=display, LocalPath=e.Path, Status=State(e), Auto=e.Info.Auto, Queued=e.Info.Request!="",
                Message=e.Here.Error!=""?e.Here.Error:e.There.Error!=""?"对方："+e.There.Error:e.Message};
        }).ToArray();
    }

    void Publish()
    {
        db.Save(); UpdateView(); Changed?.Invoke();
    }

    void Check(Entry e,bool force)
    {
        if(!e.Here.Bound) return;
        try
        {
            var stamp=store.Inspect(e.Path,force);
            e.Here.Hash=stamp.Hash; e.Here.Size=stamp.Size; e.Here.Time=stamp.Modified; e.Here.Error="";
        }
        catch(Exception ex) { e.Here.Error=Error(ex); }
    }

    Task Change(Action action)=>Task.Run(()=>{
        lock(gate)
        {
            if(disposed) throw new ObjectDisposedException(nameof(Engine));
            action(); Publish();
        }
    });

    public Task RefreshAsync()=>Change(()=>{foreach(var e in Scannable) Check(e,true);});
    public Task ScanAsync()=>Change(()=>{foreach(var e in Scannable) Check(e,false);});

    Entry? BoundPath(string path,string except="")
    {
        if(string.IsNullOrWhiteSpace(path)) throw new IOException("请选择文件");
        string display=store.Describe(path);
        var comparison=pc?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal;
        foreach(var other in Active.Where(e=>e.Id!=except && e.Path!=""))
            if(string.Equals(other.Path,path,comparison) || string.Equals(store.Describe(other.Path),display,comparison))
                return other;
        return null;
    }

    Leaf Bind(string path, bool mustExist)
    {
        var existing=BoundPath(path);
        if(existing?.Paused==true)
            throw new IOException("此文件已暂停。请恢复原条目，或在对方新添加的条目中选择「绑定已有文件」。");
        if(existing!=null) throw new IOException(store.Name(path)+" 已在同步列表中");
        return InspectBinding(path,mustExist);
    }

    Leaf InspectBinding(string path,bool mustExist)
    {
        var stamp=store.Inspect(path,true);
        if(mustExist && stamp.Hash=="") throw new IOException("请选择现有文件");
        if(!mustExist && stamp.Hash!="") throw new IOException("同名文件已存在，请改用「绑定已有文件」");
        return new Leaf {Name=store.Name(path), Binding=Unique(), Hash=stamp.Hash, Size=stamp.Size, Time=stamp.Modified};
    }

    public Task AddAsync(string[] paths)=>Change(()=>{
        var entries=new List<Entry>();
        foreach(string path in paths.Distinct(pc?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal))
        {
            var leaf=Bind(path,true);
            entries.Add(new Entry {Info=new Ticket {Id=Unique(), Here=leaf}, Path=path});
        }
        foreach(var e in entries) db.Items.Add(e.Id,e);
    });

    public Task BindAsync(string id,string path)=>Change(()=>{
        var e=Find(id);
        if(e.Paused) throw new IOException("请先恢复同步关系");
        var retained=BoundPath(path,id);
        if(retained!=null)
        {
            // Only an explicit "bind existing" on a remote offer can reuse
            // a retained path. Never match by leaf name or displace a live pair.
            if(e.Here.Bound || !e.There.Bound || retained.There.Bound || retained.RecoveryState==Recovery.Normal)
                throw new IOException(store.Name(path)+" 已在同步列表中");
            var leaf=InspectBinding(path,true);
            if(!retained.Paused)
            {
                // Retire the placeholder we previously offered on this connection.
                var retired=new Entry { LocalId=Unique(), Info=new Ticket { Id=retained.WireId, Deleted=true } };
                db.Items.Add(retired.Id,retired);
            }
            db.Items.Remove(e.Id);
            retained.LocalId=retained.Id;
            retained.Info=new Ticket { Id=e.WireId, Here=leaf, Revision=Math.Min(e.Info.Revision+1,long.MaxValue/2) };
            retained.There=e.There;
            retained.Path=path;
            retained.Message=retained.FailedAt="";
            retained.RecoveryState=Recovery.Normal;
            return;
        }
        e.Info.Here=InspectBinding(path,true); e.Path=path;
        e.Info.Baseline=e.Info.Pair=e.Info.Request=e.Message=e.FailedAt="";
    });

    public Task DownloadAsync(string id,string folder)=>Change(()=>{
        var e=Find(id);
        if(e.Here.Bound || !e.There.Bound || e.There.Missing || e.There.Error!="") throw new IOException("对方文件不可用，或已绑定");
        string path=store.CreatePath(folder,e.There.Name);
        e.Info.Here=Bind(path,false); e.Path=path;
        Queue(e,Choice.Sync);
    });

    void RemoveBinding(Entry e)
    {
        if(e.Paused) db.Items.Remove(e.Id);
        else e.Remove();
    }
    public Task UnbindAsync(string id)=>Change(()=>RemoveBinding(Find(id)));
    public Task SetAutoAsync(string id,bool enabled)=>Change(()=>{
        var e=Find(id); if(e.Paused) throw new IOException("请先恢复同步关系");
        e.Info.Revision++; e.Info.Auto=enabled;
        e.FailedAt=e.Message="";
    });
    public Task SyncAsync(string id,Choice choice=Choice.Sync)=>Change(()=>Queue(Find(id),choice));
    public Task SyncAsync(Row shown,Choice choice=Choice.Sync)=>Change(()=>{
        var e=Find(shown.Id);
        if(shown.Version!=Snapshot(e) || shown.Status!=State(e)) throw new IOException(ChangedDuringSync);
        Queue(e,choice);
    });
    public Task SyncAllAsync()=>Change(()=>{
        foreach(var e in Active) if(State(e) is Status.PcNew or Status.PhoneNew) Queue(e,Choice.Sync);
    });

    void Queue(Entry e,Choice choice)
    {
        var state=State(e);
        string direction=state switch {
            Status.Missing when !Pc(e).Missing=>"P",
            Status.Missing when !Phone(e).Missing=>"F",
            Status.PcNew=>"P", Status.PhoneNew=>"F",
            Status.Conflict when choice==Choice.UsePc=>"P",
            Status.Conflict when choice==Choice.UsePhone=>"F",
            Status.Conflict when choice==Choice.Both=>"B",
            Status.Conflict=>throw new IOException("请先选择保留哪个版本"),
            _=>throw new IOException("当前无法同步，请刷新文件状态")};
        e.Info.Request=direction+Snapshot(e); e.Message=e.FailedAt="";
    }

    public string[] Backups(string id)=>store.Backups(id);
    public Task RestoreAsync(string id,string backup)=>Change(()=>{
        var e=Find(id);
        if(!e.Here.Bound || e.Here.Error!="") throw new IOException("本机文件不可用");
        e.Path=store.Restore(e.Path,e.Here.Hash,id,backup);
        e.Info.Request=e.Message=e.FailedAt="";
        Check(e,true);
    });

    public Task ResumeFilesAsync(Row[] selected)=>Change(()=>{
        var entries=selected.Select(row=>{
            var e=Find(row.Id);
            if(!e.Paused || !e.Here.Bound || row.Status!=Status.Paused || row.Version!=Snapshot(e))
                throw new IOException("列表已变化，请重新选择");
            return e;
        }).ToArray();
        foreach(var e in entries) { Check(e,true); e.RecoveryState=Recovery.Resuming; }
    });

    public void Reset(bool clearList=false)
    {
        lock(gate)
        {
            ConfigureCategorySync(false);
            Clips.Reset(); Quick.Reset(); Compare.Reset(); SetFeatures(Features.None);
            // Do not forward deletion records or pending operations to a future peer.
            foreach(var e in db.Items.Values.ToArray())
            {
                if(clearList || e.Info.Deleted) { db.Items.Remove(e.Id); continue; }
                e.LastSync=default;
                e.RecoveryState=Recovery.Paused;
                e.Info.Auto=false;
                e.Info.Revision=Math.Min(e.Info.Revision+1,long.MaxValue/2);
                e.Info.Request=e.Message=e.FailedAt="";
                e.There=new Leaf { Name=e.Here.Bound ? "" : e.There.Name };
            }
            Publish();
        }
    }
    public void Dispose() { disposed=true; Devices.Dispose(); Clips.Reset(close:true); Quick.Reset(close:true); Compare.Reset(close:true); }
}
