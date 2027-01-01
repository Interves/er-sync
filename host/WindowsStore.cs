namespace Berry;

public sealed class WindowsStore : Storage
{
    readonly string privateDir;

    public WindowsStore(string dataDir) : base(dataDir)
        => privateDir = Path.GetFullPath(dataDir).TrimEnd('\\') + "\\";

    public override string Name(string path) => Path.GetFileName(path);
    public override string Describe(string path) => path;
    protected override string Parent(string path) => Path.GetDirectoryName(path)!;

    string Local(string path)
    {
        string full = Path.GetFullPath(path);
        if (full.Length < 4 || full[1] != ':' || full[2] != '\\' || full.IndexOf(':', 2) >= 0 ||
            full.StartsWith(privateDir, StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择本地磁盘上的普通文件，不可同步程序私有目录。");
        return full;
    }

    public override string CreatePath(string folder, string name)
        => Local(Path.Combine(Path.GetFullPath(folder), Leaf(name)));

    internal override string ReceiveDirectory(string parent,string name)
    {
        string path=CreatePath(parent,name);
        Directory.CreateDirectory(path);
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) throw new IOException("不支持链接目录");
        return path;
    }

    internal override bool OccupiedName(string path) => Directory.Exists(Local(path)) || File.Exists(path);

    protected override Stamp? Metadata(string path)
    {
        string full = Local(path);
        try
        {
            var attributes = File.GetAttributes(full);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("请选择普通文件，不支持文件夹或符号链接。");
            var info = new FileInfo(full);
            return new Stamp { Size = info.Length, Modified = new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeMilliseconds() };
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal override Stamp? ReceivedMetadata(string path)
    {
        string full = Local(path);
        if (!string.Equals(path, full, StringComparison.OrdinalIgnoreCase)) throw Changed();
        for (var dir = Directory.GetParent(full); dir != null; dir = dir.Parent)
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) throw Changed();
        return Metadata(full);
    }

    internal override void DeleteReceived(string path)
    {
        if (ReceivedMetadata(path) == null) throw Changed();
        File.Delete(path);
    }

    public override Stream OpenRead(string path) => new FileStream(Local(path), FileMode.Open,
        FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);

    protected override string Publish(string path, string expectedHash, Stream input, string newHash, Action beforePublish)
    {
        path = Local(path);
        bool replace = expectedHash != "";
        if (!replace && Metadata(path) != null) throw Occupied();
        if (replace && (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0)
            throw new IOException("目标文件只读，不能覆盖。");

        // Same volume for atomic Move/Replace. Keep the actual displaced file
        // until verified as well: another editor could rename just before Replace.
        string stage = Path.Combine(Parent(path), ".berry-" + Guid.NewGuid().ToString("N") + ".tmp");
        string old = stage + ".old";
        var output = NewFile(stage);
        try
        {
            using (output) CopyChecked(input, output, newHash);
            using (var check = File.OpenRead(stage))
                if (ReadHash(check).Hash != newHash) throw new IOException("临时文件校验失败。");
            beforePublish();
            if (replace)
            {
                File.Replace(stage, path, old);
                try
                {
                    string actual;
                    using (var displaced = File.OpenRead(old)) actual = ReadHash(displaced).Hash;
                    if (actual != expectedHash)
                    {
                        // A concurrent save won the race. Give it its name back
                        // only if the installed bytes are still ours.
                        if (Inspect(path, true).Hash == newHash)
                            File.Replace(old, path, stage + ".incoming");
                        throw Changed();
                    }
                    if (Inspect(path, true).Hash != newHash) throw Changed();
                }
                catch (Exception e) when (File.Exists(old))
                {
                    throw new IOException($"替换后文件发生变化，已保留替换前的文件：{old}", e);
                }
                RemoveTemp(old);
            }
            else
            {
                File.Move(stage, path); // never overwrite, even if a file appeared after the check
                if (Inspect(path, true).Hash != newHash) throw Changed();
            }
            return path;
        }
        finally { RemoveTemp(stage); }
    }
}
