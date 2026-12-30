namespace Berry;

// Application versions are not wire versions. Add optional phases behind a new bit;
// never change a legacy frame, or reuse a bit for a different representation.
[Flags]
internal enum Features { None = 0, Sync = 1, Quick = 2, Clipboard = 4, Compare = 8, Categories = 16, All = Sync | Quick | Clipboard | Compare | Categories }

internal static class Wire
{
    internal const int V10 = 0x42535932, V11 = 0x42535933, V12 = 0x42535934, Negotiated = 0x42535935;
    internal const string Incompatible = "同步协议不兼容，请更新较旧的一端，无需解除配对。";
    internal static Features Legacy(int header) => header switch
    {
        V10 => Features.Sync,
        V11 => Features.Sync | Features.Quick,
        V12 => Features.Sync | Features.Quick | Features.Clipboard,
        _ => Features.None
    };

    internal static Features Agree(Features offered) => (offered & Features.Sync) == 0 ? Features.None : offered & Features.All;
}

public sealed partial class Engine
{
    volatile Features features;
    volatile bool incompatible;
    public bool Incompatible => incompatible;
    public string Compatibility => incompatible ? Wire.Incompatible : (features & ~Features.Categories) switch
    {
        Features.None => "",
        Features.Sync => "兼容模式 · 仅文件同步",
        Features.Sync | Features.Quick => "兼容模式 · 文件同步、快传",
        Features.Sync | Features.Clipboard => "兼容模式 · 文件同步、剪贴板",
        Features.Sync | Features.Quick | Features.Clipboard => "兼容模式 · 暂不支持 TXT 对比",
        Features.Sync | Features.Compare => "兼容模式 · 文件同步、TXT 对比",
        Features.Sync | Features.Quick | Features.Compare => "兼容模式 · 暂不支持文字互传",
        Features.Sync | Features.Clipboard | Features.Compare => "兼容模式 · 暂不支持快传",
        _ => ""
    };

    void SetFeatures(Features value, bool mismatch = false)
    {
        features = value;
        incompatible = mismatch;
        string peer = pc ? "手机端" : "电脑端";
        string Reason(Features bit, string name) => mismatch ? Wire.Incompatible :
            value == Features.None || (value & bit) != 0 ? "" : $"请更新{peer}以使用{name}";
        Clips.SetRestriction(Reason(Features.Clipboard, "文字互传"));
        Quick.SetRestriction(Reason(Features.Quick, "快传"));
        Compare.SetRestriction(Reason(Features.Compare, "TXT 对比"));
        if ((value & Features.Categories) == 0) ClearCategoryRemoteState();
        if (value == Features.None) Interlocked.Exchange(ref lastContact, 0);
    }

    IOException Mismatch()
    {
        SetFeatures(Features.None, true);
        return new IOException(Wire.Incompatible);
    }

    // Only a paired, authenticated stream reaches this point. Old phones start with
    // their fixed manifest header and must receive exactly the same format back.
    Features AcceptProtocol(BinaryReader r, BinaryWriter w, out int header)
    {
        header = r.ReadInt32();
        if (header != Wire.Negotiated)
        {
            var legacy = Wire.Legacy(header);
            if (legacy == Features.None) throw Mismatch();
            return legacy;
        }
        var common = Wire.Agree((Features)r.ReadInt32());
        w.Write(Wire.Negotiated); w.Write((int)common); w.Flush();
        if (common == Features.None) throw Mismatch();
        return common;
    }
}
