using System.IO.Compression;
using System.Text;

namespace Berry;

internal enum PictureMode : byte { Original, High, Small }
internal sealed record PackageEntry(string RelativePath, Func<Stream>? Open);

internal static class QuickTools
{
    internal static readonly string[] Modes=["原图","高清","轻量"];
    internal static readonly string[] Icons=["自动","🏠 家用","🏢 办公","💻 电脑","📱 手机","🖥 台式机","📟 平板"];
    internal static string Icon(string name, int choice, bool phone)
    {
        if(choice>0 && choice<Icons.Length) return Icons[choice].Split(' ')[0];
        string n=name.ToLowerInvariant();
        if(n.Contains("家") || n.Contains("home")) return "🏠";
        if(n.Contains("办公") || n.Contains("office") || n.Contains("工作")) return "🏢";
        if(n.Contains("手机") || n.Contains("phone") || n.Contains("安卓") || n.Contains("android")) return "📱";
        if(n.Contains("电脑") || n.Contains("pc") || n.Contains("desktop")) return "💻";
        return phone ? "📱" : "💻";
    }

    // Require one unambiguous web address. Never turn arbitrary clipboard
    // text into a shell command or pass through custom application schemes.
    internal static Uri? WebAddress(string text)
    {
        string value=text.Trim();
        if(value.Length>4096 || value.Any(c=>char.IsWhiteSpace(c) || char.IsControl(c) || c=='\\' ||
           char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format)) return null;
        if(!value.StartsWith("https://",StringComparison.OrdinalIgnoreCase) &&
           !value.StartsWith("http://",StringComparison.OrdinalIgnoreCase)) return null;
        if(!Uri.TryCreate(value,UriKind.Absolute,out var uri) || uri.UserInfo!="" ||
            uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6)) return null;
        try { _=uri.IdnHost;return uri; } catch(UriFormatException) {return null;}
    }

    internal static string FileKind(string name) => ImageCache.Image(name) ? "图片" : Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".bz2" or ".xz" => "压缩包",
        ".mp4" or ".mkv" or ".mov" or ".avi" or ".webm" => "视频",
        ".mp3" or ".wav" or ".flac" or ".aac" or ".m4a" => "音频",
        ".txt" or ".md" or ".doc" or ".docx" or ".xlsx" or ".xls" or ".ppt" or ".pptx" or ".pdf" or ".epub" or ".csv" => "文档",
        _ => "其他"
    };

    internal static string SearchText(QuickRecord item,DateTime today)
    {
        var local=item.Utc.ToLocalTime();
        string kind=FileKind(item.Name) switch
        {
            "图片" => "图片 照片", "压缩包" => "压缩包 文件夹", "其他" => "其他 文件", var other => other
        };
        string day=local.Date==today ? "今天" : local.Date==today.AddDays(-1) ? "昨天" : "";
        return $"{item.Name} {item.Label} {kind} {day} {local:yyyy-MM-dd} {local:yyyy/MM/dd} {local:yyyyMMdd}";
    }

    internal static string DeviceFolder(string name,string id)
    {
        var clean=new string(name.Where(c=>char.IsLetterOrDigit(c) || c=='-' || c=='_').Take(26).ToArray());
        if(clean=="") clean="设备";
        return Storage.Leaf(clean+"-"+(id=="" ? "同步" : id.Substring(0,6)));
    }
}

// Build the search strings once per open history, only when a search is made.
internal sealed class HistorySearch(QuickRecord[] records)
{
    static readonly char[] Separators = [' ', '　', '\t'];
    DateTime indexedDay;
    string[]? text;

    internal QuickRecord[] Filter(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return records;
        var terms = query.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        var today = DateTime.Today;
        if (text == null || indexedDay != today)
        {
            text = records.Select(item => QuickTools.SearchText(item, today)).ToArray();
            indexedDay = today;
        }
        var matches = new List<QuickRecord>();
        for (int i=0; i<records.Length; i++)
        {
            bool match = true;
            foreach (var term in terms)
                if (text[i].IndexOf(term, StringComparison.OrdinalIgnoreCase)<0) { match=false; break; }
            if (match) matches.Add(records[i]);
        }
        return matches.ToArray();
    }
}

public sealed partial class QuickTransfer
{
    internal PictureMode Quality { get; private set; }
    internal bool SortDevices {get;private set;}=true;
    internal Func<QuickSource,PictureMode,string,bool>? Compress {get;set;}
    string SettingsFile=>Path.Combine(root,"quick-options.bin");

    internal void Configure(PictureMode mode,bool sort)
    {
        if((byte)mode>2) throw new ArgumentException();
        var tmp=SettingsFile+".new";
        File.WriteAllBytes(tmp,[(byte)mode,sort?(byte)1:(byte)0]);
        if(File.Exists(SettingsFile)) File.Replace(tmp,SettingsFile,null); else File.Move(tmp,SettingsFile);
        Quality=mode;SortDevices=sort;
    }
    void LoadOptions()
    {
        try
        {
            if(File.Exists(SettingsFile) && File.ReadAllBytes(SettingsFile) is {Length:2} bytes && bytes[0]<=2)
            {Quality=(PictureMode)bytes[0]; SortDevices=bytes[1]!=0;}
        }
        catch(Exception) { }
        foreach(var temp in Directory.EnumerateFiles(root,"outgoing-*.part"))
            if(Guid.TryParseExact(Path.GetFileNameWithoutExtension(temp).Substring(9),"N",out _)) DeleteStage(temp);
    }

    string Stage()=>Path.Combine(root,"outgoing-"+Guid.NewGuid().ToString("N")+".part");
    static void DeleteStage(string path)
    {
        try {File.Delete(path);} catch(IOException){} catch(UnauthorizedAccessException){}
    }
    internal async Task<string> SendPackageAsync(string name,IEnumerable<PackageEntry> entries,string device,CancellationToken stop=default)
    {
        var temp=Stage();
        try
        {
            await Task.Run(()=>{
                var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using var zip=new ZipArchive(new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None),
                    ZipArchiveMode.Create,false,Encoding.UTF8);
                var buffer=new byte[65536];
                foreach(var entry in entries)
                {
                    stop.ThrowIfCancellationRequested();
                    if(closed) throw new OperationCanceledException();
                    var path=entry.RelativePath;
                    if(path.Length>2048 || path.Split('/').Length>64 || seen.Count>=50000)
                        throw new IOException("文件夹层级过深或项目超过 50000 个");
                    foreach(string part in path.Split('/')) Storage.Leaf(part);
                    if(!seen.Add(path)) throw new IOException("文件夹中有重复路径，请先重命名");
                    var member=zip.CreateEntry(path+(entry.Open==null?"/":""),CompressionLevel.Fastest);
                    if(entry.Open==null) continue;
                    using var input=entry.Open();
                    using var output=member.Open();
                    int n;
                    while((n=input.Read(buffer,0,buffer.Length))>0)
                    {
                        stop.ThrowIfCancellationRequested();
                        if(closed) throw new OperationCanceledException();
                        output.Write(buffer,0,n);
                    }
                }
                if(seen.Count==0) throw new IOException("没有可发送的项目");
            },stop).ConfigureAwait(false);
            stop.ThrowIfCancellationRequested();
            return await SendAsync([new QuickSource(Storage.Leaf(name+".zip"),()=>File.OpenRead(temp))],
                device,()=>DeleteStage(temp)).ConfigureAwait(false);
        }
        catch {DeleteStage(temp);throw;}
    }

    QuickSource PreparePicture(QuickSource source,PictureMode mode,List<string> staged)
    {
        if(mode==PictureMode.Original || Compress==null || Path.GetExtension(source.Name).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".bmp"))
            return source;
        var temp=Stage();
        bool used=false;
        try
        {
            if(!Compress(source,mode,temp)) return source;
            using var encoded=File.OpenRead(temp);
            var result=QuickSource.Cached(Path.GetFileNameWithoutExtension(source.Name)+".jpg",temp,Storage.ReadHash(encoded));
            staged.Add(temp); used=true;
            return result;
        }
        finally {if(!used) DeleteStage(temp);}
    }

    internal string? SourceDevice(QuickRecord item)
    {
        var labels=Labels;
        if(item.DeviceId is string id) return labels.ContainsKey(id) ? id : null;
        var matches=labels.Where(pair=>pair.Value==item.DeviceName).Take(2).ToArray();
        return matches.Length==1 ? matches[0].Key : null;
    }

    internal string Retain(string source,string folder,string name,string? device=null)
    {
        if(!ImageCache.Image(name) || Cache==null || !Cache.Owns(source)) throw new IOException("这张图片已不在缓存中");
        string copy=Stage();
        try
        {
            Stamp stamp;
            using(var input=File.OpenRead(Cache.Resolve(source)))
            using(var output=new FileStream(copy,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                stamp=Storage.ReadHash(input,output);
            if(device!=null && SortDevices && Labels.Count>1 && Labels.TryGetValue(device,out var label))
                folder=store.ReceiveDirectory(folder,QuickTools.DeviceFolder(label,device));
            string saved=store.SaveNew(Available(folder,name),copy,stamp.Hash,()=>{});
            History.Retained(source,saved,store.Name(saved));
            return saved;
        }
        finally {DeleteStage(copy);}
    }
}
