using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;

namespace Berry;

public sealed class Stamp
{
    public string Hash = "";
    public long Size;
    public long Modified;
}

// All paths accepted here are local. Only a single, validated leaf name may come
// from the peer. The engine serializes writes; a preview stamp is never a lock.
public abstract class Storage
{
    const long HistoryLimit = 200L * 1024 * 1024;
    const int BufferSize = 65536;
    readonly string history;
    readonly Dictionary<string, (Stamp Value, long Time)> cache = new();

    protected Storage(string dataDir) => history = Path.Combine(Path.GetFullPath(dataDir), "history");
    public abstract string Name(string path);
    public abstract string Describe(string path);
    public abstract string CreatePath(string folder, string name);
    public abstract Stream OpenRead(string path);
    protected abstract string Parent(string path);
    protected abstract Stamp? Metadata(string path);
    internal virtual Stamp? ReceivedMetadata(string path) => Metadata(path);
    internal virtual void DeleteReceived(string path) => throw new NotSupportedException();
    // Write to a new sibling, verify it, call beforePublish immediately before
    // committing, then verify the installed contents before discarding the old file.
    protected abstract string Publish(string path, string expectedHash, Stream input,
        string newHash, Action beforePublish);

    protected internal static string Leaf(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.EndsWith(".", StringComparison.Ordinal) ||
            name != name.Trim() || name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)) ||
            System.Text.Encoding.UTF8.GetByteCount(name) > 255)
            throw new IOException("文件名无效或过长，请先重命名。");
        string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
             stem.StartsWith("LPT", StringComparison.Ordinal)) && "0123456789¹²³".Contains(stem[3])))
            throw new IOException("文件名是系统保留名称，请先重命名。");
        return name;
    }

    static Stamp Clone(Stamp s) => new() { Hash = s.Hash, Size = s.Size, Modified = s.Modified };

    public Stamp Inspect(string path, bool force = false)
    {
        var before = Metadata(path);
        if (before == null)
        {
            lock (cache) cache.Remove(path);
            return new Stamp();
        }
        if (!force && before.Modified > 0 && before.Size >= 0)
        {
            lock (cache)
                if (cache.TryGetValue(path, out var hit) && hit.Value.Modified == before.Modified &&
                    hit.Value.Size == before.Size && Stopwatch.GetTimestamp() - hit.Time < 60L * Stopwatch.Frequency)
                    return Clone(hit.Value);
        }
        using var input = OpenRead(path);
        var digest = ReadHash(input);
        var after = Metadata(path);
        if (after == null || before.Modified != after.Modified || before.Size != after.Size ||
            (after.Size >= 0 && digest.Size != after.Size)) throw Changed();
        digest.Modified = after.Modified;
        lock (cache)
        {
            if (cache.Count >= 2048) cache.Clear();
            cache[path] = (Clone(digest), Stopwatch.GetTimestamp());
        }
        return digest;
    }

    protected static IOException Changed() => new("文件正在写入或内容已变化，请刷新后重试。");
    protected static IOException Occupied() => new("目标已存在同名文件，请绑定已有文件或更换目录。");

    protected internal static Stamp ReadHash(Stream input, Stream? output = null)
        => ReadHash(input, output, new byte[BufferSize], null);

    internal static Stamp ReadHash(Stream input, Stream? output, byte[] buffer, Action<int>? beforeWrite)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long size = 0;
        int count;
        while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            beforeWrite?.Invoke(count);
            output?.Write(buffer, 0, count);
            sha.AppendData(buffer, 0, count);
            size += count;
        }
        return new Stamp { Hash = BitConverter.ToString(sha.GetHashAndReset()).Replace("-", ""), Size = size };
    }

    protected static void CopyChecked(Stream input, Stream output, string expected)
    {
        if (ReadHash(input, output).Hash != expected) throw new IOException("文件内容校验失败，已停止写入。");
        if (output is FileStream file) file.Flush(true);
        else output.Flush();
    }

    protected static FileStream NewFile(string path) => new(path, FileMode.CreateNew, FileAccess.Write,
        FileShare.None, BufferSize, FileOptions.SequentialScan);

    protected static void RemoveTemp(string file)
    {
        try { File.Delete(file); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    void CheckCurrent(string path, string expected)
    {
        if (Inspect(path, true).Hash != expected) throw expected == "" ? Occupied() : Changed();
    }

    public string Install(string path, string expectedHash, string tempFile, string newHash, string id)
    {
        string directory = HistoryDir(id);
        string result;
        using (var input = File.OpenRead(tempFile))
        {
            result = Publish(path, expectedHash, input, newHash, () =>
            {
                if (expectedHash.Length != 0) Backup(directory, path, expectedHash);
                // Backup can take seconds on a large file. Recheck after staging both files.
                CheckCurrent(path, expectedHash);
            });
        }
        if (expectedHash.Length != 0) TrimHistory();
        return result;
    }

    internal virtual string ReceiveDirectory(string parent,string name)=>throw new IOException("此目录不支持按设备分类");

    internal virtual bool OccupiedName(string path) => Metadata(path) != null;

    internal string SaveNew(string path, string tempFile, string hash, Action beforeCommit)
    {
        using var input = File.OpenRead(tempFile);
        return Publish(path, "", input, hash, () =>
        {
            if (OccupiedName(path)) throw Occupied();
            beforeCommit();
        });
    }

    public string KeepCopy(string path, string expectedHash)
    {
        if (expectedHash.Length == 0) throw new FileNotFoundException("原文件不存在，无法保留副本。");
        string original = Name(path), extension = Path.GetExtension(original);
        string stem = Path.GetFileNameWithoutExtension(original);
        if (stem.Length == 0) { stem = original; extension = ""; }
        if (stem.Length > 52) stem = stem.Substring(0, char.IsHighSurrogate(stem[51]) ? 51 : 52);
        if (extension.Length > 16) extension = "";
        string copy = CreatePath(Parent(path), $"{stem} (副本 {DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N").Substring(0, 6)}){extension}");
        using var input = OpenRead(path);
        return Publish(copy, "", input, expectedHash, () => CheckCurrent(copy, ""));
    }

    string HistoryDir(string id)
    {
        if (id.Length != 32 || !id.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
            throw new ArgumentException("无效的同步项目编号。", nameof(id));
        return Path.Combine(history, id);
    }

    void Backup(string directory, string path, string expected)
    {
        Directory.CreateDirectory(directory);
        string key = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss.fff", CultureInfo.InvariantCulture)
            + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        string tmp = Path.Combine(directory, key + ".part");
        using var source = OpenRead(path);
        var output = NewFile(tmp);
        try
        {
            using (output) CopyChecked(source, output, expected);
            using (var check = File.OpenRead(tmp))
                if (ReadHash(check).Hash != expected) throw new IOException("备份校验失败，未覆盖原文件。");
            File.Move(tmp, Path.Combine(directory, key + "." + expected + ".bak"));
        }
        finally { RemoveTemp(tmp); }
    }

    public string[] Backups(string id)
    {
        var dir = new DirectoryInfo(HistoryDir(id));
        if (!dir.Exists) return Array.Empty<string>();
        return dir.GetFiles("*.bak").OrderByDescending(f => f.LastWriteTimeUtc)
            .ThenByDescending(f => f.Name, StringComparer.Ordinal).Select(f => f.FullName).ToArray();
    }

    public string Restore(string path, string expectedHash, string id, string backup)
    {
        if (!Backups(id).Contains(backup, StringComparer.Ordinal)) throw new IOException("该备份不属于此文件或已清理。");
        string hash = Path.GetFileNameWithoutExtension(backup).Split('.').Last();
        return Install(path, expectedHash, backup, hash, id);
    }

    void TrimHistory()
    {
        // Best effort: never discard the single newest snapshot even if it alone
        // exceeds the quota. Cleanup failure must not turn a good commit into a retry.
        try
        {
            long total = 0;
            var counts = new Dictionary<string, int>();
            foreach (var backup in new DirectoryInfo(history).GetDirectories()
                .Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0)
                .SelectMany(d => d.GetFiles("*.bak")).OrderByDescending(f => f.LastWriteTimeUtc)
                .ThenByDescending(f => f.Name, StringComparer.Ordinal))
            {
                string group = backup.DirectoryName!;
                counts.TryGetValue(group, out int n);
                if (n >= 3 || (counts.Count != 0 && total + backup.Length > HistoryLimit))
                    RemoveTemp(backup.FullName);
                else
                {
                    counts[group] = n + 1;
                    total += backup.Length;
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
