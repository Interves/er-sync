namespace Berry;

internal sealed record ReceivedFile(QuickRecord Record, string Location, long Modified, bool Cached)
{
    internal string Kind => QuickTools.FileKind(Record.Name);
    internal string Path => Record.LocalPath;
    internal long Size => Record.Size;
    internal string Digest { get; init; } = Record.Digest;
    internal ReceivedFile? Keeper { get; init; }
    internal string Detail(Func<long,string> size) =>
        $"{size(Size)} · {Record.Utc.ToLocalTime():yyyy/MM/dd HH:mm}" +
        (Record.DeviceName == "" ? "" : " · " + Record.DeviceName) +
        (Record.Digest == "" ? " · 旧记录" : "") + "\n" + Location;

    internal static string ConfirmRemoval(ReceivedFile[] files, Func<long,string> size) =>
        $"将永久删除本机的 {files.Length} 个文件（{size(files.Sum(f=>f.Size))}）和对应的接收记录。无法撤销，不影响另一台设备。" +
        (files.Any(f=>f.Record.Digest=="") ? "\n旧记录缺少接收时的内容校验值，请核对文件名和位置。" : "") +
        "\n\n" + string.Join("\n\n", files.Select(f => f.Location + " · " + size(f.Size) +
            (f.Keeper == null ? "" : "\n保留　" + f.Keeper.Location)));
}

internal sealed class ReceivedList(ReceivedFile[] files)
{
    internal readonly ReceivedFile[] Files = files;
    internal IEnumerable<string> Categories => Files.Select(f => f.Kind).Distinct();
    internal ReceivedFile[]? Copies { get; set; }
    internal readonly HashSet<ReceivedFile> Selected = new();
    internal ReceivedFile[] Visible = files;

    internal void Filter(string category, string text)
    {
        var terms = text.Split([' ', '　', '\t'], StringSplitOptions.RemoveEmptyEntries);
        var source = category == "重复" ? Copies ?? [] : Files;
        Visible = source.Where(f => (category is "全部" or "重复" || f.Kind == category) &&
            terms.All(term => QuickTools.SearchText(f.Record,DateTime.Today).IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0)).ToArray();
        // A changed filter must never delete an item that is no longer visible.
        Selected.IntersectWith(Visible);
    }

    internal static string Result(int done,int count) => done == count ? $"已删除 {done} 个文件" :
        $"已删除 {done} 个，跳过 {count-done} 个。文件可能已变化、正在使用或无法访问。";
    internal string Summary(Func<long,string> size) =>
        $"已占用 {size(Files.Sum(f=>f.Size))}　·　{Files.Length} 个文件";
    internal string Selection(Func<long,string> size) =>
        $"已选 {Selected.Count} 个　·　可释放 {size(Selected.Sum(f=>f.Size))}";
}

public sealed partial class QuickTransfer
{
    static bool Same(string a,string b) => string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    static bool Received(QuickRecord r) => r.Incoming && r.State==QuickState.Completed && r.LocalPath!="";
    bool Protected(string path,string location)
    {
        if(rows().Any(r=>r.LocalBound && (Same(path,r.LocalPath) || Same(location,r.DisplayPath)))) return true;
        lock(gate) return closed || queue.Any(b=>b.Sources.Any(s=>Same(s.Path,path) || Same(s.CachePath,path)));
    }

    Stamp? FileStamp(string path,bool cached)
    {
        if (!cached) return store.ReceivedMetadata(path);
        var info = new FileInfo(Cache!.Resolve(path));
        return new Stamp { Size=info.Length, Modified=new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeMilliseconds() };
    }

    ReceivedFile? Candidate(QuickRecord r)
    {
        var path = r.LocalPath;
        bool cached=ImageCache.Image(r.Name) && Cache!=null;
        // Permanently retained pictures are outside the private image cache.
        if (cached && !Cache!.Owns(path) || store.Name(path)!=r.Name) return null;
        string location=cached ? "临时图片缓存/" + r.Name : store.Describe(path);
        if (Protected(path,location)) return null;
        var stamp=FileStamp(path,cached);
        if(stamp==null || stamp.Size!=r.Size || stamp.Modified<=0) return null;
        if(r.SavedAt>0 && stamp.Modified!=r.SavedAt) return null;
        // Old receipts have no digest. Require a plausible local save time, then
        // explicitly flag them for manual review before any destructive action.
        if(r.Digest=="" && Math.Abs(stamp.Modified-new DateTimeOffset(r.Utc).ToUnixTimeMilliseconds())>300000) return null;
        return new ReceivedFile(r,location,stamp.Modified,cached);
    }

    string Verify(ReceivedFile f,CancellationToken token)
    {
        using var input=f.Cached ? File.OpenRead(Cache!.Resolve(f.Path)) : store.OpenRead(f.Path);
        var actual=Storage.ReadHash(input,null,new byte[65536],_=>token.ThrowIfCancellationRequested());
        if(actual.Size!=f.Size || f.Digest!="" && actual.Hash!=f.Digest ||
            FileStamp(f.Path,f.Cached)?.Modified!=f.Modified) throw new IOException("文件已变化");
        return actual.Hash;
    }

    internal ReceivedList ReceivedFiles(CancellationToken token)
    {
        var files=new List<ReceivedFile>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var item in History.Items)
        {
            token.ThrowIfCancellationRequested();
            if(!Received(item) || !seen.Add(item.LocalPath)) continue;
            try { if(Candidate(item) is { } f) files.Add(f); }
            catch(Exception) { /* An unavailable file or lost grant is not a deletion target. */ }
        }
        return new ReceivedList(files.ToArray());
    }

    internal ReceivedFile[] FindCopies(ReceivedFile[] files,CancellationToken token)
    {
        var copies=new List<ReceivedFile>();
        foreach(var group in files.GroupBy(f=>(f.Size,Path.GetExtension(f.Record.Name).ToLowerInvariant())))
        {
            if(group.Count()<2) continue;
            var newest=new Dictionary<string,ReceivedFile>();
            foreach(var f in group.OrderByDescending(f=>f.Record.Utc))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var hash=Verify(f,token);
                    if(newest.TryGetValue(hash,out var keeper)) copies.Add(f with {Digest=hash,Keeper=keeper});
                    else newest.Add(hash,f with {Digest=hash});
                }
                catch(Exception) when (!token.IsCancellationRequested) { }
            }
        }
        return copies.ToArray();
    }

    bool TryReuse(QuickJob job,QuickFile file,QuickRecord[] previous)
    {
        bool cached=job.HasCachedImages && ImageCache.Image(file.Name);
        string extension=Path.GetExtension(file.Name);
        var checkedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var r in previous)
        {
            if(!Received(r) || !checkedPaths.Add(r.LocalPath) || r.DeviceId!=job.Device || r.Size!=file.Size || r.Digest!="" && r.Digest!=file.Hash ||
                !Same(Path.GetExtension(r.Name),extension) || job.Files.Any(f=>Same(f.LocalPath,r.LocalPath))) continue;
            try
            {
                if (!cached)
                {
                    job.CheckFolder?.Invoke();
                    if(job.Subfolder!="") job.Folder=store.ReceiveDirectory(job.BaseFolder,job.Subfolder);
                    if(!Same(store.CreatePath(job.Folder,r.Name),r.LocalPath)) continue;
                }
                var existing=Candidate(r);
                if(existing==null || existing.Cached!=cached || Verify(existing,default)!=file.Hash || Stopped(job)) continue;
                if(cached) File.SetLastWriteTimeUtc(Cache!.Resolve(r.LocalPath),DateTime.UtcNow);
                if (!cached) job.CheckFolder?.Invoke();
                file.LocalPath=r.LocalPath;
                file.Reused=true;
                return true;
            }
            catch(Exception) { /* Fall back to an ordinary non-overwriting receive. */ }
        }
        return false;
    }

    internal int DeleteFiles(ReceivedFile[] selected,object syncGate)
    {
        var removed=new HashSet<QuickRecord>();
        int deleted=0;
        foreach(var f in selected.Distinct())
        {
            try
            {
                var current=History.Items.Where(r=>Received(r) && Same(r.LocalPath,f.Path)).ToArray();
                if(current.FirstOrDefault()!=f.Record || Candidate(f.Record)?.Modified!=f.Modified) continue;
                if(f.Keeper is { } keeper && (selected.Any(other=>Same(other.Path,keeper.Path)) ||
                    Verify(keeper,default)!=f.Digest)) continue;
                Verify(f,default);
                // Do expensive reads outside the engine lock. Serialize only the final checks
                // and deletion with binding, incoming transfers and queue changes.
                lock(syncGate)
                lock(gate)
                {
                    if(incoming is { Finished:false } || Protected(f.Path,f.Location) ||
                        History.Items.FirstOrDefault(r=>Received(r) && Same(r.LocalPath,f.Path))!=f.Record ||
                        f.Keeper is { } keep && FileStamp(keep.Path,keep.Cached)?.Modified!=keep.Modified ||
                        FileStamp(f.Path,f.Cached)?.Modified!=f.Modified) continue;
                    if(f.Cached) File.Delete(Cache!.Resolve(f.Path));
                    else store.DeleteReceived(f.Path);
                    if(incoming?.Files.Any(item=>Same(item.LocalPath,f.Path))==true) incoming=null;
                }
                removed.UnionWith(current);
                deleted++;
            }
            catch(Exception) { /* Report skipped files without abandoning the rest of the selection. */ }
        }
        if(removed.Count!=0) History.RemoveReceived(removed);
        return deleted;
    }
}

public sealed partial class Engine
{
    internal Task<int> DeleteReceivedAsync(ReceivedFile[] selected) =>
        Task.Run(() => disposed ? 0 : Quick.DeleteFiles(selected,gate));
}
