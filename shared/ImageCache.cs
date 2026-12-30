namespace Berry;

// Each received batch has a private directory. Only unchanged images listed
// in its receipt are eligible for expiry; never sweep the user's destination.
internal sealed class ImageCache : IDisposable
{
    internal const int Days = 7;
    readonly string root;
    readonly Func<string,string> expose;
    readonly Func<string,bool> inUse;
    readonly System.Threading.Timer timer;
    readonly object gate=new();
    const string Receipt=".berry-receipt";

    internal ImageCache(string folder,Func<string,bool> inUse,Func<string,string>? expose=null)
    {
        root=Path.GetFullPath(folder);
        this.inUse=inUse;
        this.expose=expose ?? (path=>path);
        timer=new System.Threading.Timer(_=>Clean(DateTime.UtcNow),null,TimeSpan.FromSeconds(5),TimeSpan.FromHours(6));
    }
    internal static bool Image(string name) => Path.GetExtension(name).ToLowerInvariant() is
        ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp" or ".gif" or ".heif" or ".heic" or ".avif";
    static bool Plain(string path) => (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0;
    internal bool Owns(string path)
    {
        try { Resolve(path);return true; } catch(Exception) {return false;}
    }

    internal string Resolve(string path)
    {
        string file=path;
#if ANDROID
        var uri=new Uri(path);
        if(uri.Segments.Length!=3) throw new IOException();
        file=Path.Combine(root,uri.Segments[1].TrimEnd('/'),Storage.Leaf(Uri.UnescapeDataString(uri.Segments[2])));
#endif
        string dir=Path.GetDirectoryName(file)??"";
        if(Path.GetDirectoryName(dir)!=root || !Guid.TryParseExact(Path.GetFileName(dir),"N",out _) ||
           !Image(file) || expose(file)!=path || !Plain(root) || !Plain(dir) || !Plain(file))
            throw new IOException("图片缓存已失效");
        return file;
    }
    internal string NewFolder() => Path.Combine(root,Guid.NewGuid().ToString("N"));
    internal string Save(string folder, QuickFile file, string temp)
    {
        lock(gate)
        {
            Directory.CreateDirectory(root);
            if(!Plain(root) || Path.GetDirectoryName(folder)!=root || !Image(file.Name)) throw new IOException();
            Directory.CreateDirectory(folder);
            if(!Plain(folder)) throw new IOException();
            string path=Path.Combine(folder,Storage.Leaf(file.Name));
            if(File.Exists(path) || Directory.Exists(path))
                path=Path.Combine(folder,Guid.NewGuid().ToString("N")+Path.GetExtension(file.Name));
            string result=expose(path);
            var receipt=Path.Combine(folder,Receipt);
            if(File.Exists(receipt) && !Plain(receipt)) throw new IOException();
            using(var log=new BinaryWriter(new FileStream(receipt,FileMode.Append,FileAccess.Write,FileShare.None)))
            {
                log.Write(Path.GetFileName(path));
                log.Write(file.Hash);
            }
#if !ANDROID
            File.SetAttributes(receipt,File.GetAttributes(receipt)|FileAttributes.Hidden);
#endif
            File.Move(temp,path);
            return result;
        }
    }

    internal void Clean(DateTime now)
    {
        try
        {
            if(!Directory.Exists(root) || !Plain(root)) return;
            foreach(var dir in Directory.EnumerateDirectories(root))
            {
                if(!Guid.TryParseExact(Path.GetFileName(dir),"N",out _)) continue;
                try
                {
                    string log=Path.Combine(dir,Receipt);
                    var limit=now.AddDays(-Days);
                    if(!Plain(dir) || !File.Exists(log) || !Plain(log) || File.GetLastWriteTimeUtc(log)>limit) continue;
                    var files=new List<(string Path,string Hash)>();
                    using(var reader=new BinaryReader(File.OpenRead(log)))
                    {
                        if(reader.BaseStream.Length>128*1024) continue;
                        while(reader.BaseStream.Position<reader.BaseStream.Length)
                        {
                            string name=Storage.Leaf(reader.ReadString()), hash=reader.ReadString();
                            if(!Image(name) || hash.Length!=64) throw new IOException();
                            files.Add((Path.Combine(dir,name),hash));
                        }
                    }
                    bool keep=false;
                    foreach(var item in files)
                    {
                        if(!File.Exists(item.Path)) continue;
                        if(!Plain(item.Path) || File.GetLastWriteTimeUtc(item.Path)>limit || inUse(expose(item.Path)))
                        {keep=true;continue;}
                        using(var input=File.OpenRead(item.Path))
                            if(Storage.ReadHash(input).Hash!=item.Hash) {keep=true;continue;}
                        if(Plain(dir) && Plain(item.Path) && File.GetLastWriteTimeUtc(item.Path)<=limit &&
                            !inUse(expose(item.Path))) File.Delete(item.Path);
                        else keep=true;
                    }
                    if(!keep && Plain(dir) && File.GetLastWriteTimeUtc(log)<=limit)
                    {
                        File.Delete(log);
                        if(!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
                    }
                }
                catch(Exception) { /* In use or modified; leave it for a later pass. */ }
            }
        }
        catch(Exception) { }
    }
    public void Dispose() => timer.Dispose();
}
