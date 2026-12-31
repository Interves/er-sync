using System.ComponentModel;
using System.Windows;

namespace Berry;

internal sealed class FileView : INotifyPropertyChanged
{
    internal Row Row { get; private set; }
    internal DateTime LastProgress;
    public bool Picked { get; private set; }
    public bool IsHeading => false;
    public Visibility PickBox { get; private set; } = Visibility.Collapsed;
    public Visibility PinIcon { get; private set; } = Visibility.Collapsed;
    public Visibility InsertAbove { get; private set; } = Visibility.Collapsed;
    public Visibility InsertBelow { get; private set; } = Visibility.Collapsed;
    internal void MarkInsertion(bool? after)
    {
        InsertAbove = after == false ? Visibility.Visible : Visibility.Collapsed;
        InsertBelow = after == true ? Visibility.Visible : Visibility.Collapsed;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(InsertAbove)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(InsertBelow)));
    }
    public string GroupTag { get; private set; } = "";
    internal void UpdateLabels(Organizer organization, bool picking, bool picked)
    {
        string group = organization.Group(Row.Id);
        string tag = group == "" ? "" : group + "  ·  ";
        var pin = organization.Pinned(Row.Id) ? Visibility.Visible : Visibility.Collapsed;
        var box = picking ? Visibility.Visible : Visibility.Collapsed;
        if (GroupTag == tag && PinIcon == pin && PickBox == box && Picked == picked) return;
        GroupTag = tag;
        PinIcon = pin;
        PickBox = box;
        Picked = picked;
        Change();
    }
    public string Name => Row.LocalBound && Row.PcName.Length != 0 ? Row.PcName : Row.Name;
    public string PathText => Row.LocalBound ? Row.DisplayPath : "来自手机 · " + Row.PhoneName;
    public string Extension
    {
        get
        {
            int index = Name.LastIndexOf('.');
            return index > 0 && Name.Length - index is >= 2 and <= 6 ? Name.Substring(index + 1).ToUpperInvariant() : "FILE";
        }
    }
    public bool CanAuto => Row.Status != Status.Paused;
    public bool Automatic => Row.Auto;
    public double Percent { get; private set; }
    public Visibility Bar => progress == null ? Visibility.Collapsed : Visibility.Visible;
    string? progress;
    string rate = "";
    public string StateText => progress != null ? "传输中 · " + rate : Row.Queued ? "等待同步" : Row.Status switch
    {
        Status.Paused => "已暂停",
        Status.Waiting => Row.LocalBound ? "手机未绑定" : "电脑未绑定",
        Status.Synced => "已同步",
        Status.PcNew => "电脑有更新",
        Status.PhoneNew => "手机有更新",
        Status.Conflict => "双端冲突",
        Status.Missing => Row.LocalMissing ? Row.RemoteMissing ? "两端文件缺失" : "电脑文件缺失" : "手机文件缺失",
        Status.Error => "同步异常",
        _ => "设备离线"
    };
    public string Color => progress != null || Row.Queued ? "#3862E0" : Row.Status switch
    {
        Status.Waiting => "#8754C7", Status.Synced => "#159777", Status.PcNew => "#3862E0", Status.PhoneNew => "#E98B28",
        Status.Conflict or Status.Error or Status.Missing => "#DC4967", _ => "#97A3BB"
    };
    public string Caption => Row.Status == Status.Paused ? "查看详情" : progress != null || Row.Queued ? "查看详情" : !Row.LocalBound ? "下载 / 绑定" : Row.Status switch
    {
        Status.Waiting => "如何绑定",
        Status.PcNew => "发送到手机",
        Status.PhoneNew => "更新到电脑",
        Status.Conflict => "解决冲突",
        Status.Missing => "恢复文件",
        Status.Error => "检查异常",
        _ => "查看详情"
    };
    public string Hint => progress ?? (!string.IsNullOrWhiteSpace(Row.Message) ? Row.Message :
        Row.Queued ? "等待手机连接并执行" : Row.Status switch
        {
            Status.Waiting => Row.LocalBound ? "请在手机端确认" : "选择保存位置或已有文件",
            Status.Conflict => "自动覆盖已暂停",
            Status.Missing => "原文件不会被自动删除",
            Status.Paused => Row.LocalBound ? "仅本机保留" : "等待手机恢复",
            Status.Offline => "手机上线后重新检查",
            _ => Row.Status == Status.PhoneNew || !Row.LocalBound ? Meta(Row.PhoneSize, Row.PhoneTime) : Meta(Row.PcSize, Row.PcTime)
        });
    internal FileView(Row row) => Row = row;
    internal void Refresh(Row row)
    {
        Row = row;
        if (row.Status == Status.Synced && !row.Queued || DateTime.UtcNow - LastProgress > TimeSpan.FromSeconds(8)) progress = null;
        Change();
    }
    internal void Progress(long bytes, long total, long ms)
    {
        LastProgress = DateTime.UtcNow;
        Percent = total <= 0 ? 0 : Math.Min(100, 100d * bytes / total);
        progress = bytes >= total ? null : $"{Size(bytes)} / {Size(total)}";
        if (progress != null) rate = new TransferStats(1,bytes,ms).LiveRate(Size);
        Change();
    }
    internal void Change() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public event PropertyChangedEventHandler? PropertyChanged;
    internal static string Size(long bytes) => bytes switch
    {
        < 0 => "大小未知", < 1024 => $"{bytes} B", < 1048576 => $"{bytes / 1024d:0.#} KB",
        < 1073741824 => $"{bytes / 1048576d:0.##} MB", _ => $"{bytes / 1073741824d:0.##} GB"
    };
    internal static string Meta(long size, long time)
    {
        if (time is <= 0 or > 253402300799999) return Size(size);
        return Size(size) + " · " + DateTimeOffset.FromUnixTimeMilliseconds(time).LocalDateTime.ToString("yyyy-MM-dd HH:mm");
    }
}
