namespace Berry;

// A picker sends the bytes the user previewed. Never reread a changing clipboard on Send.
internal sealed class ClipPiece
{
    internal const int MaxBytes = 32 * 1024 * 1024;
    internal string Text { get; }
    internal byte[]? Image { get; }
    internal string Extension { get; }
    internal DateTime Created { get; } = DateTime.UtcNow;
    internal bool Picture => Image != null;
    internal string Preview => Text.Length<=220 ? Text :
        Text.Substring(0,char.IsHighSurrogate(Text[219])?219:220)+"…";

    internal ClipPiece(string text)
    {
        Text=ClipboardRelay.Prepare(text).Text;
        Extension="";
    }

    internal ClipPiece(byte[] image,string extension)
    {
        if (image.Length is 0 or > MaxBytes || !ImageCache.Image("clip"+extension))
            throw new IOException("图片不可用或超过 32 MiB");
        Text="";
        Image=image;
        Extension=extension;
    }

    internal bool Same(ClipPiece other) => Picture == other.Picture &&
        (Image==null ? Text==other.Text : Image.SequenceEqual(other.Image!));
}

internal static class ClipSelection
{
    internal const int Limit = 20;
    internal static string Caption(ICollection<ClipPiece> selected)
    {
        if (selected.Count==0) return "请选择要发送的内容";
        int images=selected.Count(c=>c.Picture), words=selected.Count-images;
        string summary=images==0 ? $"{words} 段文字" : words==0 ? $"{images} 张图片" : $"{words} 段文字和 {images} 张图片";
        return "发送 "+summary;
    }

    internal static async Task Send(Engine engine,string id,IEnumerable<ClipPiece> selection,Func<bool> current)
    {
        var items=selection.ToArray();
        if (items.Length is 0 or > Limit || !current()) throw new IOException("内容或目标设备已变化，请重新选择。");
        var pictures=items.Where(c=>c.Picture).ToArray();
        var text=string.Join("\n",items.Where(c=>!c.Picture).Select(c=>c.Text));
        var message=text=="" ? null : ClipboardRelay.Prepare(text);
        if (message!=null)
        {
            if(engine.Clips.LimitFor(id)!="") throw new IOException(engine.Clips.LimitFor(id));
            if(engine.Clips.PendingFor(id)!=null) throw new IOException("上一条文字仍在等待送达。");
        }
        if (pictures.Length>0)
        {
            var prefix="剪贴板_"+DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
            var files=pictures.Select((c,i)=>new QuickSource($"{prefix}_{i+1}{c.Extension}",
                ()=>new MemoryStream(c.Image!,false))).ToArray();
            await engine.Quick.SendAsync(files,id);
        }
        if (message==null) return;
        try
        {
            if (!current()) throw new IOException("设备已变化");
            engine.Clips.Send(message,id);
        }
        catch(Exception ex) when(pictures.Length>0)
        { throw new IOException("图片已加入快传，文字未发送："+ex.Message,ex); }
    }
}
