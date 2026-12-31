using System.Net.Http;
#if ANDROID
using System.Text.Json;
using System.Text.Json.Serialization;
#else
using System.Runtime.Serialization.Json;
#endif

namespace Berry;

public sealed class ReleaseInfo
{
    public string? tag_name { get; set; }
    public bool? draft { get; set; }
    public bool? prerelease { get; set; }
    public ReleaseAsset[]? assets { get; set; }
}

public sealed class ReleaseAsset
{
    public string? name { get; set; }
    public string? state { get; set; }
    public long size { get; set; }
}

#if ANDROID
[JsonSerializable(typeof(ReleaseInfo[]))]
internal partial class ReleaseJson : JsonSerializerContext { }
#endif

// Only requested from the update sheet. No local device or transfer data is sent.
internal static class Updates
{
    internal const string Releases = "https://github.com/Interves/er-sync/releases";
    const string Api = "https://api.github.com/repos/Interves/er-sync/releases";
    const int PageSize = 20;
    internal static string Asset(bool android) => android ? "ErSync-Android-arm64.apk" : "ErSync-Windows.zip";
    internal static string Download(Version version, bool android) => $"{Releases}/download/v{version}/{Asset(android)}";

    // The newest release may only contain an APK or only contain a ZIP.
    internal static Version? Find(byte[] json, bool android, out bool more)
    {
#if ANDROID
        var releases = JsonSerializer.Deserialize(json, ReleaseJson.Default.ReleaseInfoArray);
#else
        using var input = new MemoryStream(json, false);
        var serializer = new DataContractJsonSerializer(typeof(ReleaseInfo[]));
        var releases = (ReleaseInfo[]?)serializer.ReadObject(input);
#endif
        if (releases == null) throw new InvalidDataException();
        Version? best = null;
        foreach (var release in releases)
        {
            string? tag = release?.tag_name;
            if (release?.draft != false || release.prerelease != false || tag == null ||
                !tag.StartsWith("v", StringComparison.Ordinal) || !Version.TryParse(tag.Substring(1), out var version) ||
                version.Build < 0 || version.Revision >= 0 || tag != "v" + version || (best != null && version <= best)) continue;
            if (release.assets?.Any(a => a?.name == Asset(android) && a.state == "uploaded" && a.size > 0) == true)
                best = version;
        }
        more = releases.Length == PageSize;
        return best;
    }

    internal static async Task<Version> Check(bool android, CancellationToken cancel)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            { MaxResponseContentBufferSize = 2 * 1024 * 1024 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ErSync");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        for (int page = 1; page <= 5; page++)
        {
            using var response = await http.GetAsync($"{Api}?per_page={PageSize}&page={page}", deadline.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            var available = Find(json, android, out bool more);
            if (available != null) return available;
            if (!more) break;
        }
        throw new InvalidDataException("未找到此平台的正式安装包");
    }

    internal static string Message(Version current, Version available) => available > current ?
        $"发现新版本 {available}" : available == current ? "已是最新正式版" : $"当前版本高于已发布的 {available}";
}
