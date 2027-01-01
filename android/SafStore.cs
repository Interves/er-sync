using Android.Content;
using Android.Provider;
using Docs = Android.Provider.DocumentsContract;
using Uri = Android.Net.Uri;
using Flags = Android.Provider.DocumentContractFlags;

namespace Berry;

// ExternalStorageProvider uses volume:relative/path document ids. No raw storage
// paths, opaque cloud ids, unrestricted content URIs or broad storage permission.
public sealed class SafStore : Storage
{
    const string Authority = "com.android.externalstorage.documents";
    const string DirectoryMime = "vnd.android.document/directory";
    readonly Context app;
    readonly ContentResolver resolver;

    public SafStore(Context context, string dataDir) : base(dataDir)
    {
        app = context.ApplicationContext ?? context;
        resolver = app.ContentResolver!;
    }

    static bool ValidId(string id)
    {
        int colon = id.IndexOf(':');
        if (colon <= 0 || id.LastIndexOf(':') != colon || id.Contains('\\') || id.Contains('\0')) return false;
        return colon == id.Length - 1 || id.Substring(colon + 1).Split('/').All(p => p is not ("" or "." or ".."));
    }

    static string ChildPrefix(string id) => id.EndsWith(':') ? id : id + "/";

    internal static Uri Parse(string path)
    {
        var uri = Uri.Parse(path) ?? throw new IOException("无效的文件地址。");
        if (uri.Scheme == "content" && uri.Authority == Authority && Docs.IsTreeUri(uri) &&
            uri.PathSegments is { Count: 4 } parts && parts[0] == "tree" && parts[2] == "document" &&
            uri.Query == null && uri.Fragment == null && ValidId(parts[1]) && ValidId(parts[3]) &&
            (parts[1] == parts[3] || parts[3].StartsWith(ChildPrefix(parts[1]), StringComparison.Ordinal))) return uri;
        uri.Dispose();
        throw new IOException("请在已授权的本机文件夹内选择文件。");
    }

    internal Uri Authorized(string path, bool write)
    {
        if(!write && CachedImages.Is(path))
        {
            var cached=Uri.Parse(path)!;
            CachedImages.Resolve(app,cached);
            return cached;
        }
        var uri = Parse(path);
        using var tree = Docs.BuildTreeDocumentUri(Authority, Docs.GetTreeDocumentId(uri)!);
        var grant = resolver.PersistedUriPermissions.FirstOrDefault(p => p.Uri?.Equals(tree) == true);
        var access = ActivityFlags.GrantReadUriPermission;
        if (write) access |= ActivityFlags.GrantWriteUriPermission;
        if (grant?.IsReadPermission == true && (!write || grant.IsWritePermission) &&
            app.CheckUriPermission(uri, Android.OS.Process.MyPid(), Android.OS.Process.MyUid(), access)
            == Android.Content.PM.Permission.Granted) return uri;
        uri.Dispose();
        throw new UnauthorizedAccessException(write ? "文件夹只读或授权失效，请重新授权读写。" : "文件夹授权已失效，请重新授权。");
    }

    static string Document(Uri uri, string id)
    {
        using var doc = Docs.BuildDocumentUriUsingTree(uri, id)!;
        return doc.ToString()!;
    }

    public override string Name(string path)
    {
        if(CachedImages.Is(path)) return Storage.Leaf(Uri.Parse(path)!.LastPathSegment!);
        using var uri = Parse(path);
        string id = Docs.GetDocumentId(uri)!;
        return id.Substring(Math.Max(id.LastIndexOf('/'), id.IndexOf(':')) + 1);
    }

    public override string Describe(string path)
    {
        using var uri = Parse(path);
        return Docs.GetDocumentId(uri)!.Replace("primary:", "内部存储/");
    }

    protected override string Parent(string path)
    {
        using var uri = Parse(path);
        string id = Docs.GetDocumentId(uri)!;
        if (id == Docs.GetTreeDocumentId(uri)) throw new IOException("授权根目录不能作为文件。");
        int slash = id.LastIndexOf('/');
        return Document(uri, id.Substring(0, slash < 0 ? id.IndexOf(':') + 1 : slash));
    }

    internal void CheckDestination(string folder)
    {
        using var uri = Authorized(folder, true);
        if (Query(uri, true, Flags.DirSupportsCreate) == null) throw new DirectoryNotFoundException("目标文件夹不存在。");
    }

    public override string CreatePath(string folder, string name)
    {
        using var uri = Parse(folder);
        return Document(uri, ChildPrefix(Docs.GetDocumentId(uri)!) + Leaf(name));
    }

    Stamp? Query(Uri uri, bool directory, Flags required = 0)
    {
        using var cursor = resolver.Query(uri, ["mime_type", "_size", "last_modified", "flags"], null, null, null);
        if (cursor == null)
        {
            // DocumentsProvider can translate FileNotFoundException to a null
            // cursor. Distinguish this from a provider outage by listing the parent.
            if (!directory && AbsentFromParent(uri)) return null;
            throw new IOException("无法访问存储设备，请确认目录可用并已授权。");
        }
        if (!cursor.MoveToFirst()) return null;
        if ((cursor.GetString(0) == DirectoryMime) != directory) throw new IOException("目标不是所需的文件或目录。");
        if (((Flags)cursor.GetInt(3) & required) != required)
            throw new IOException("目录只读或不支持安全替换，请更换文件夹。");
        return new Stamp { Size = cursor.IsNull(1) ? -1 : cursor.GetLong(1), Modified = cursor.IsNull(2) ? 0 : cursor.GetLong(2) };
    }

    bool AbsentFromParent(Uri uri)
    {
        string id = Docs.GetDocumentId(uri)!;
        using var parent = Parse(Parent(uri.ToString()!));
        using var children = Docs.BuildChildDocumentsUriUsingTree(parent, Docs.GetDocumentId(parent)!);
        using var cursor = resolver.Query(children!, ["document_id"], null, null, null);
        if (cursor == null) return false;
        while (cursor.MoveToNext())
            if (string.Equals(cursor.GetString(0), id, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    internal IEnumerable<PackageEntry> FolderItems(string folder,string name,int depth=0)
    {
        if(depth>60) throw new IOException("文件夹层级过深");
        using var here=Authorized(folder,false);
        string id=Docs.GetDocumentId(here)!;
        if(id.EndsWith(':')) throw new IOException("请选择子目录，不可发送整个磁盘");
        yield return new PackageEntry(name,null);
        using var children=Docs.BuildChildDocumentsUriUsingTree(here,id);
        using var rows=resolver.Query(children!,["document_id","_display_name","mime_type","flags"],null,null,null)
            ?? throw new IOException("无法列出目录");
        while(rows.MoveToNext())
        {
            string childId=rows.GetString(0)??"";
            string childName=Storage.Leaf(rows.GetString(1)??"");
            if(childId!=ChildPrefix(id)+childName || ((Flags)rows.GetInt(3)&Flags.VirtualDocument)!=0)
                throw new IOException("目录中有不可读取的项目");
            string child=Document(here,childId);
            string relative=name+"/"+childName;
            if(rows.GetString(2)==DirectoryMime)
            {
                foreach(var item in FolderItems(child,relative,depth+1)) yield return item;
            }
            else yield return new PackageEntry(relative,()=>OpenRead(child));
        }
    }

    internal override string ReceiveDirectory(string parent,string name)
    {
        string child=CreatePath(parent,name);
        using var dir=Authorized(parent,true);
        using var target=Authorized(child,true);
        if(AbsentFromParent(target))
        {
            using var made=Docs.CreateDocument(resolver,dir,DirectoryMime,Leaf(name));
            if(made?.ToString()!=child) throw new IOException("无法创建设备文件夹");
        }
        CheckDestination(child);
        return child;
    }

    internal override bool OccupiedName(string path)
    {
        using var uri = Authorized(path, false);
        return !AbsentFromParent(uri);
    }

    protected override Stamp? Metadata(string path)
    {
        if(CachedImages.Is(path))
        {
            using var cached=Uri.Parse(path)!;
            var file=new FileInfo(CachedImages.Resolve(app,cached));
            return new Stamp {Size=file.Length,Modified=new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeMilliseconds()};
        }
        using var uri = Authorized(path, false);
        try { return Query(uri, false); }
        catch (Java.IO.FileNotFoundException) { return null; }
        // Some versions reject a missing descendant in enforceTree() before
        // queryDocument() can report it as missing. Never swallow revoked access.
        // Android 14 AOSP wraps FileNotFoundException in IllegalArgumentException
        // during isChildDocument. OEMs can also surface an IllegalStateException.
        catch (Java.Lang.RuntimeException) when (AbsentFromParent(uri)) { return null; }
    }

    public override Stream OpenRead(string path)
    {
        using var uri = Authorized(path, false);
        return resolver.OpenInputStream(uri) ?? throw new IOException("文件无法打开，请重新绑定。");
    }

    string Rename(string source, string name)
    {
        using var uri = Authorized(source, true);
        using var result = Docs.RenameDocument(resolver, uri, name) ?? throw new IOException("存储设备无法安全重命名文件。");
        return result.ToString()!;
    }

    internal override void DeleteReceived(string path)
    {
        using var uri = Authorized(path, true);
        if (Query(uri, false, Flags.SupportsDelete) == null || !Docs.DeleteDocument(resolver, uri))
            throw new IOException("文件已经移动或无法删除");
    }

    void DeleteOwn(string path)
    {
        try
        {
            using var uri = Authorized(path, true);
            Docs.DeleteDocument(resolver, uri);
        }
        catch (Exception) { /* the leftover sibling is safer than another replacement */ }
    }

    protected override string Publish(string path, string expectedHash, Stream input, string newHash, Action beforePublish)
    {
        bool replace = expectedHash != "";
        string target = Leaf(Name(path));
        using var parent = Authorized(Parent(path), true);
        if (Query(parent, true, Flags.DirSupportsCreate) == null) throw new DirectoryNotFoundException("目标文件夹不存在。");
        using var file = Authorized(path, true);
        if (replace)
        {
            if (Query(file, false, Flags.SupportsWrite | Flags.SupportsRename | Flags.SupportsDelete) == null) throw Changed();
        }
        else if (Metadata(path) != null) throw Occupied();

        // Never truncate the bound document. Stage and verify a sibling, move the
        // old document aside, then promote the staged file. ExternalStorageProvider
        // chooses a unique name on collision; never accept a silently renamed target.
        string tag = "berry-" + Guid.NewGuid().ToString("N");
        using var temporary = Docs.CreateDocument(resolver, parent, "application/octet-stream", tag + ".tmp")
            ?? throw new IOException("无法在目标目录创建临时文件。");
        string stage = temporary.ToString()!;
        string? displaced = null;
        bool published = false;
        try
        {
            using (var output = resolver.OpenOutputStream(temporary, "wt") ?? throw new IOException("无法写入临时文件。"))
                CopyChecked(input, output, newHash);
            if (Inspect(stage, true).Hash != newHash) throw new IOException("临时文件校验失败。");
            beforePublish();
            if (replace)
            {
                displaced = Rename(path, tag + ".old");
                if (Inspect(displaced, true).Hash != expectedHash) throw Changed();
            }
            if (Metadata(path) != null) throw Occupied();
            string installed = Rename(stage, target);
            published = true;
            if (Name(installed) != target) throw new IOException("目标重名，接收的文件另存为：" + Describe(installed));
            if (Inspect(installed, true).Hash != newHash) throw Changed();
            if (displaced != null && Inspect(displaced, true).Hash == expectedHash) DeleteOwn(displaced);
            return installed;
        }
        catch (Exception error) when (displaced != null)
        {
            // Only roll back to a vacant name. Never clobber a concurrent edit.
            try
            {
                if (Metadata(path) == null) displaced = Rename(displaced, target);
            }
            catch (Exception) { /* retain both the sibling and private backup */ }
            throw new IOException(error.Message + " 原文件保留位置：" + Describe(displaced), error);
        }
        finally { if (!published) DeleteOwn(stage); }
    }
}
