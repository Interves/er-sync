using Android.Content;
using Android.Database;
using Android.OS;
using Uri=Android.Net.Uri;

namespace Berry;

// Read-only, non-exported provider. The clipboard or a viewer can receive
// a grant for one cached image, never the cache directory or a sync file.
[ContentProvider(["app.berrysync.mobile.received"],Exported=false,GrantUriPermissions=true)]
public sealed class CachedImages : ContentProvider
{
    const string Prefix="content://app.berrysync.mobile.received/";
    internal static string Root(Context app)=>Path.Combine(app.CacheDir!.AbsolutePath,"received-images");
    internal static string Expose(string path)=>Prefix+Path.GetFileName(Path.GetDirectoryName(path))+"/"+
        Uri.Encode(Path.GetFileName(path));
    internal static bool Is(string path)=>path.StartsWith(Prefix,StringComparison.Ordinal);
    internal static string Resolve(Context app,Uri uri)
    {
        if(!Is(uri.ToString()!) || uri.PathSegments is not { Count:2 } parts ||
            !Guid.TryParseExact(parts[0],"N",out _) || !ImageCache.Image(parts[1])) throw new FileNotFoundException();
        string path=Path.Combine(Root(app),parts[0],Storage.Leaf(parts[1]));
        if(Expose(path)!=uri.ToString() || !File.Exists(path)) throw new FileNotFoundException("图片缓存已清理");
        return path;
    }
    public override bool OnCreate()=>true;
    public override string GetType(Uri uri)
    {
        if(!Is(uri.ToString()!) || !ImageCache.Image(uri.LastPathSegment??"")) return "application/octet-stream";
        string ext=Path.GetExtension(uri.LastPathSegment!)[1..].ToLowerInvariant();
        return Android.Webkit.MimeTypeMap.Singleton!.GetMimeTypeFromExtension(ext) ?? "image/"+ext;
    }
    public override ParcelFileDescriptor OpenFile(Uri uri,string mode)
    {
        if(mode!="r") throw new Java.Lang.SecurityException();
        try {return ParcelFileDescriptor.Open(new Java.IO.File(Resolve(Context!,uri)),ParcelFileMode.ReadOnly)!;}
        catch(Exception) {throw new Java.IO.FileNotFoundException();}
    }
    public override ICursor Query(Uri uri,string[]? projection,string? selection,string[]? args,string? sortOrder)
    {
        var cols=(projection ?? ["_display_name","_size"]).Where(c=>c is "_display_name" or "_size").ToArray();
        var cursor=new MatrixCursor(cols);
        try
        {
            var file=new FileInfo(Resolve(Context!,uri));
            var row=cursor.NewRow()!;
            foreach(var col in cols) row.Add(col=="_size" ? new Java.Lang.Long(file.Length) : new Java.Lang.String(file.Name));
        }
        catch(Exception) { }
        return cursor;
    }
    public override int Delete(Uri uri,string? selection,string[]? args)=>0;
    public override int Update(Uri uri,ContentValues? values,string? selection,string[]? args)=>0;
    public override Uri? Insert(Uri uri,ContentValues? values)=>null;
}
