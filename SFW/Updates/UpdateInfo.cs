using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using SagerNet;
using SFW.Settings;

namespace SFW.Updates;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(UpdateInfo))]
internal partial class UpdateJson : JsonSerializerContext { }

internal sealed record UpdateInfo(string VersionName, string ReleaseURL, string DownloadURL,
    string ReleaseNotes, bool IsPrerelease, long FileSize, string? Digest = null)
{
    private const string Api = "https://api.github.com/repos/juerson/sing-box-lx-for-sfw/releases";
    private static readonly string Architecture = RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    internal static readonly string CurrentVersion = BuildInfo.Version;
    internal static readonly bool Prerelease = CurrentVersion.Split('+')[0].Contains('-');

    internal bool AppliesTo(bool beta, bool force = false)
    {
        if (IsPrerelease && !beta) return false;
        return force || CompareVersions(VersionName, CurrentVersion) > 0 ||
            (!beta && Prerelease && CompareVersions(CurrentVersion, VersionName) > 0);
    }

    private static int CompareVersions(string left, string right)
    {
        var l = left.Trim().TrimStart('v', 'V');
        var r = right.Trim().TrimStart('v', 'V');
        var lBuild = l.IndexOf('+');
        if (lBuild >= 0) l = l[..lBuild];
        var rBuild = r.IndexOf('+');
        if (rBuild >= 0) r = r[..rBuild];

        var lDash = l.IndexOf('-');
        var rDash = r.IndexOf('-');
        var lMain = lDash >= 0 ? l[..lDash] : l;
        var rMain = rDash >= 0 ? r[..rDash] : r;
        var main = CompareNumericParts(lMain, rMain);
        if (main != 0) return main;

        var lPre = lDash >= 0 ? l[(lDash + 1)..] : "";
        var rPre = rDash >= 0 ? r[(rDash + 1)..] : "";
        if (lPre.Length == 0 && rPre.Length == 0) return 0;
        if (lPre.Length == 0) return 1;
        if (rPre.Length == 0) return -1;

        if (TryParseLxPrerelease(lPre, out var lLine, out var lRc) &&
            TryParseLxPrerelease(rPre, out var rLine, out var rRc))
        {
            var lineCompare = lLine.CompareTo(rLine);
            if (lineCompare != 0) return lineCompare;
            if (lRc is null && rRc is null) return 0;
            if (lRc is null) return 1;
            if (rRc is null) return -1;
            return lRc.Value.CompareTo(rRc.Value);
        }

        return ComparePrerelease(lPre, rPre);
    }

    private static int CompareNumericParts(string left, string right)
    {
        var l = left.Split('.');
        var r = right.Split('.');
        var count = Math.Max(l.Length, r.Length);
        for (var i = 0; i < count; i++)
        {
            var lv = i < l.Length && int.TryParse(l[i], out var a) ? a : 0;
            var rv = i < r.Length && int.TryParse(r[i], out var b) ? b : 0;
            var cmp = lv.CompareTo(rv);
            if (cmp != 0) return cmp;
        }
        return 0;
    }

    private static bool TryParseLxPrerelease(string value, out int line, out int? rc)
    {
        line = 0;
        rc = null;
        if (!value.StartsWith("lx.", StringComparison.OrdinalIgnoreCase)) return false;
        var rest = value[3..];
        var rcIndex = rest.IndexOf("-rc.", StringComparison.OrdinalIgnoreCase);
        var lineText = rcIndex >= 0 ? rest[..rcIndex] : rest;
        if (!int.TryParse(lineText, out line)) return false;
        if (rcIndex < 0) return true;
        if (!int.TryParse(rest[(rcIndex + 4)..], out var rcValue)) return false;
        rc = rcValue;
        return true;
    }

    private static int ComparePrerelease(string left, string right)
    {
        var l = left.Split('.');
        var r = right.Split('.');
        var count = Math.Max(l.Length, r.Length);
        for (var i = 0; i < count; i++)
        {
            if (i >= l.Length) return -1;
            if (i >= r.Length) return 1;
            var lNum = int.TryParse(l[i], out var ln);
            var rNum = int.TryParse(r[i], out var rn);
            if (lNum && rNum)
            {
                var cmp = ln.CompareTo(rn);
                if (cmp != 0) return cmp;
            }
            else if (lNum)
            {
                return -1;
            }
            else if (rNum)
            {
                return 1;
            }
            else
            {
                var cmp = string.CompareOrdinal(l[i], r[i]);
                if (cmp != 0) return cmp;
            }
        }
        return 0;
    }

    private static HttpRequestMessage Request(string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd(App.UserAgent);
        return request;
    }

    internal static async Task<UpdateInfo?> CheckAsync(bool beta, string token, CancellationToken cancellation, bool force = false)
    {
        using var request = Request(Api + (beta ? "?per_page=3" : "/latest"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        if (token.Trim() is { Length: > 0 } bearer)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        using var response = await Http.SendAsync(request, cancellation).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false));
        UpdateInfo? best = null;
        void Consider(JsonElement release)
        {
            if (release.GetProperty("draft").GetBoolean()) return;
            var tag = release.GetProperty("tag_name").GetString()!;
            var version = tag.StartsWith('v') ? tag[1..] : tag;
            if (best != null && CompareVersions(version, best.VersionName) <= 0) return;
            var name = $"SFW-{version}-{Architecture}-setup.exe";
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                if (asset.GetProperty("name").GetString() != name) continue;
                var info = new UpdateInfo(version, release.GetProperty("html_url").GetString()!,
                    asset.GetProperty("browser_download_url").GetString()!,
                    release.TryGetProperty("body", out var notes) ? notes.GetString() ?? "" : "",
                    release.GetProperty("prerelease").GetBoolean(), asset.GetProperty("size").GetInt64(),
                    asset.TryGetProperty("digest", out var digest) ? digest.GetString() : null);
                if (info.AppliesTo(beta, force)) best = info;
                break;
            }
        }
        if (beta)
        {
            foreach (var release in body.RootElement.EnumerateArray()) Consider(release);
        }
        else Consider(body.RootElement);
        return best;
    }

    internal async Task<FileStream> DownloadAsync(IProgress<int> progress, CancellationToken cancellation)
    {
        var directory = Path.Combine(Preferences.CacheDirectory, "updates");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, Path.GetFileName(new Uri(DownloadURL).AbsolutePath));
        if (FileSize > 0 && File.Exists(path) && new FileInfo(path).Length == FileSize) return File.OpenRead(path);
        foreach (var entry in Directory.EnumerateFiles(directory, "SFW-*"))
        {
            if (!entry.EndsWith(".exe", StringComparison.Ordinal) && !entry.EndsWith(".exe.download", StringComparison.Ordinal)) continue;
            try { File.Delete(entry); }
            catch (IOException) { }
        }

        using var request = Request(DownloadURL);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellation);
        var temporary = path + ".download";
        try
        {
            await using (var file = new FileStream(temporary, FileMode.Create, FileAccess.ReadWrite, FileShare.None,
                             81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var bytes = new byte[81920];
                var total = FileSize > 0 ? FileSize : response.Content.Headers.ContentLength ?? 0;
                var percentage = 0;
                int count;
                while ((count = await stream.ReadAsync(bytes, cancellation)) > 0)
                {
                    await file.WriteAsync(bytes.AsMemory(0, count), cancellation);
                    if (total <= 0) continue;
                    var next = (int)Math.Min(100, 100 * file.Position / total);
                    if (next > percentage) progress.Report(percentage = next);
                }
                file.Position = 0;
                if (FileSize > 0 && file.Length != FileSize || Digest != null &&
                    !Digest.Equals("sha256:" + Convert.ToHexString(await SHA256.HashDataAsync(file, cancellation)), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(L.Get("InstallerVerificationFailed"));
            }
            File.Move(temporary, path, true);
            return File.OpenRead(path);
        }
        finally { File.Delete(temporary); }
    }
}
