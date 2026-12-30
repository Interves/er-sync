using System.IO;
using System.Text;

namespace Berry;

public sealed class TextComparison
{
    public int PcCount, PhoneCount;
    public string PcEncoding = "", PhoneEncoding = "";
    public bool Truncated;
    public TextChange[] Changes = [];
}

public sealed class TextChange
{
    public int PcLine, PhoneLine;
    public string Before = "", After = "", PcText = "", PhoneText = "";
}

internal static class TextDiff
{
    internal const string Unsupported = "文件不是可识别的文本，请使用 UTF-8、带 BOM 的 UTF-16 或 GBK。";
    internal readonly struct Document(string text, string encoding)
    {
        internal readonly string Text = text, Encoding = encoding;
    }

    internal static Document Decode(byte[] bytes)
    {
        if (bytes.Length > TextCompare.MaxBytes) throw new InvalidDataException(Unsupported);
        var utf8 = new UTF8Encoding(false,true);
        string text, name;
        try
        {
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                name = "UTF-8 BOM";
                text = utf8.GetString(bytes,3,bytes.Length-3);
            }
            else if (bytes.Length >= 2 && (bytes[0] == 0xFF && bytes[1] == 0xFE || bytes[0] == 0xFE && bytes[1] == 0xFF))
            {
                bool be = bytes[0] == 0xFE;
                name = be ? "UTF-16 BE" : "UTF-16 LE";
                text = new UnicodeEncoding(be,false,true).GetString(bytes,2,bytes.Length-2);
            }
            else
            {
                try { text = utf8.GetString(bytes); name = "UTF-8"; }
                catch (DecoderFallbackException)
                {
#if NETFRAMEWORK
                    var gbk = Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
#else
                    var gbk = CodePagesEncodingProvider.Instance.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback)
                        ?? throw new InvalidDataException(Unsupported);
#endif
                    name = "GBK";
                    text = gbk.GetString(bytes);
                }
            }
        }
        catch (DecoderFallbackException) { throw new InvalidDataException(Unsupported); }
        foreach (char c in text)
            if (char.IsControl(c) && c is not ('\t' or '\n' or '\r')) throw new InvalidDataException(Unsupported);
        return new Document(text.Replace("\r\n","\n").Replace('\r','\n'),name);
    }

    static int Count(string text)
    {
        int count = 0;
        foreach (char c in text) if (!char.IsWhiteSpace(c) && !char.IsLowSurrogate(c)) count++;
        return count;
    }

    // Align on the closest exact common line within a bounded window. Larger
    // replacements advance a window at a time; never allocate an N*M matrix.
    internal static TextComparison Build(Document pc, Document phone, Func<bool> canceled)
    {
        const int maxLines = 100000, maxChanges = 200, window = 128;
        var result = new TextComparison { PcCount = Count(pc.Text), PhoneCount = Count(phone.Text),
            PcEncoding = pc.Encoding, PhoneEncoding = phone.Encoding };
        if (pc.Text == phone.Text) return result;
        string[] Lines(string text)
        {
            if (text == "") return [];
            var lines = new List<string>();
            int start = 0;
            while (lines.Count < maxLines)
            {
                int end = text.IndexOf('\n',start);
                if (end < 0) { lines.Add(text.Substring(start)); return lines.ToArray(); }
                lines.Add(text.Substring(start,end-start)); start = end+1;
            }
            lines.Add(text.Substring(start)); result.Truncated = true;
            return lines.ToArray();
        }
        var a = Lines(pc.Text); var b = Lines(phone.Text);
        var changes = new List<TextChange>();
        int x = 0, y = 0, tailX = a.Length, tailY = b.Length;
        // Preserve a common suffix even when a single insertion exceeds the
        // look-ahead window (e.g. a whole chapter added near the beginning).
        while (tailX > 0 && tailY > 0 && a[tailX-1]==b[tailY-1]) { tailX--; tailY--; }
        while (x < tailX || y < tailY)
        {
            if (canceled()) throw new OperationCanceledException();
            int before = 0;
            while (x < tailX && y < tailY && a[x] == b[y]) { x++; y++; before++; }
            if (x == tailX && y == tailY) break;
            if (changes.Count == maxChanges) { result.Truncated = true; break; }
            int startX = x, startY = y;
            while (x < tailX && y < tailY && a[x] != b[y])
            {
                if (canceled()) throw new OperationCanceledException();
                int ax = Math.Min(x+window,tailX), by = Math.Min(y+window,tailY);
                var indices = new Dictionary<string,int>(StringComparer.Ordinal);
                for (int i = ax-1; i >= x; i--) indices[a[i]] = i;
                int nextX = ax, nextY = by;
                for (int j = y; j < by; j++)
                    if (indices.TryGetValue(b[j],out int i) && i+j < nextX+nextY) { nextX=i; nextY=j; }
                x=nextX; y=nextY;
            }
            if (x == tailX || y == tailY) { x=tailX; y=tailY; }
            int after = 0;
            while (after < 2 && x+after < a.Length && y+after < b.Length && a[x+after]==b[y+after]) after++;
            int skip = 0;
            if (startX < x && startY < y)
            {
                string left = a[startX], right = b[startY];
                int common = 0;
                while (common < left.Length && common < right.Length && left[common]==right[common]) common++;
                if (common >= 4096)
                {
                    skip = common-512;
                    if (char.IsLowSurrogate(left[skip])) skip--;
                    result.Truncated = true;
                }
            }
            changes.Add(new TextChange {
                PcLine = startX+1, PhoneLine = startY+1,
                Before = Snippet(a,startX-Math.Min(before,2),startX,512), After = Snippet(a,x,x+after,512),
                PcText = Snippet(a,startX,x,4096,skip), PhoneText = Snippet(b,startY,y,4096,skip)
            });
        }
        result.Changes = changes.ToArray();
        return result;

        string Snippet(string[] lines, int first, int end, int limit, int skip = 0)
        {
            var text = new StringBuilder();
            for (int i = first; i < end; i++)
            {
                if (i != first) text.Append('\n');
                var line = lines[i] == "" ? "（空行）" : lines[i];
                if (i == first && skip > 0) { text.Append('…'); line = line.Substring(skip); }
                int n = Math.Max(0,limit-text.Length);
                if (line.Length <= n) { text.Append(line); continue; }
                if (n > 0 && char.IsHighSurrogate(line[n-1])) n--;
                result.Truncated = true;
                text.Append(line,0,n).Append('…'); break;
            }
            return text.ToString();
        }
    }
}
