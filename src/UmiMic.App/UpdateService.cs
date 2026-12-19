using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace UmiMic.App;

internal sealed record UpdatePackage(string Name, long Length, string Sha256, string ExecutableSha256);
internal sealed record UpdateNotice(Version Version, UpdatePackage Package, byte[] Manifest);

/// <summary>Explicit checks only. Both distributions share one signed, version-bound
/// manifest. URLs are derived locally, never taken from the body of a release.</summary>
internal static class UpdateService
{
    internal const string Repo = "TDUmii/UmiMic";
    internal const string Releases = "https://github.com/" + Repo + "/releases";
    private const string Api = "https://api.github.com/repos/" + Repo + "/releases/latest";
    private static readonly Assembly AppAssembly = typeof(UpdateService).Assembly;
    public static readonly Version Current = Version.Parse(AppAssembly.GetName().Version!.ToString(3));
    public static readonly string Edition = AppAssembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(x => x.Key == "UmiMic.Edition").Value!;
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(30) };
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed record Envelope(string Payload, string Signature);
    private sealed record Contents(string Application, string Version, Dictionary<string, UpdatePackage> Packages);

    internal static Version ParseVersion(string? value)
    {
        if (!Version.TryParse(value, out var v) || v.Build < 0 || v.Revision >= 0 ||
            v.ToString(3) != value || v.Major < 1)
            throw new InvalidDataException("Phiên bản không hợp lệ.");
        return v;
    }

    internal static Version ParseLatest(byte[] document)
    {
        using var parsed = JsonDocument.Parse(document);
        var root = parsed.RootElement;
        var tag = root.GetProperty("tag_name").GetString();
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean() ||
            tag == null || !tag.StartsWith('v')) throw new InvalidDataException("Bản phát hành chưa ổn định.");
        return ParseVersion(tag[1..]);
    }

    internal static UpdateNotice VerifyManifest(byte[] envelope, Version? expected, string edition)
    {
        if (envelope.Length is < 80 or > 32768 || edition is not ("lite" or "standalone"))
            throw new InvalidDataException("Gói cập nhật không hợp lệ.");
        var signed = JsonSerializer.Deserialize<Envelope>(envelope, Json)
            ?? throw new InvalidDataException("Không đọc được chữ ký.");
        var data = Convert.FromBase64String(signed.Payload);
        var signature = Convert.FromBase64String(signed.Signature);
        using var stream = AppAssembly.GetManifestResourceStream("UmiMic.UpdatePublicKey")!;
        using var reader = new StreamReader(stream);
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(Convert.FromBase64String(reader.ReadToEnd().Trim()), out _);
        if (!verifier.VerifyData(data, signature, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new InvalidDataException("Sai chữ ký cập nhật. Đã dừng cài đặt.");
        var payload = JsonSerializer.Deserialize<Contents>(data, Json) ?? throw new InvalidDataException();
        var version = ParseVersion(payload.Version);
        if (payload.Application != Repo || (expected != null && expected != version) ||
            !payload.Packages.TryGetValue(edition, out var package) ||
            package.Name != $"UmiMic-{version}-{edition}-win-x64.zip" ||
            package.Length is < 100000 or > 167772160 ||
            Convert.FromHexString(package.Sha256).Length != 32 || Convert.FromHexString(package.ExecutableSha256).Length != 32)
            throw new InvalidDataException("Gói không khớp phiên bản hoặc loại ứng dụng.");
        return new(version, package, envelope);
    }

    internal static bool Trusted(Uri address) => address.IsAbsoluteUri && address.Scheme == Uri.UriSchemeHttps &&
        address.IsDefaultPort && address.UserInfo == "" && address.IdnHost is "api.github.com" or
        "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com";

    private static async Task<HttpResponseMessage> Request(string url, CancellationToken token)
    {
        var address = new Uri(url);
        for (int i = 0; i < 5 && Trusted(address); i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.UserAgent.ParseAdd($"UmiMic/{Current}");
            request.Headers.CacheControl = new() { NoCache = true };
            var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            using (response)
            {
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } next)
                    address = new Uri(address, next);
                else throw new HttpRequestException("GitHub chưa phản hồi.", null, response.StatusCode);
            }
        }
        throw new InvalidDataException("Đường dẫn tải xuống không hợp lệ.");
    }

    private static async Task CopyLimited(string url, Stream target, long max, CancellationToken token,
        IProgress<int>? progress = null)
    {
        using var response = await Request(url, token).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength > max) throw new InvalidDataException("Tệp lớn hơn dự kiến.");
        await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var buffer = new byte[65536];
        int read, last = -1;
        long total = 0;
        while ((read = await source.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            total += read;
            if (total > max) throw new InvalidDataException("Quá kích thước cho phép.");
            await target.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            int percent = (int)(total * 100 / max);
            if (progress != null && percent != last) { progress.Report(percent); last = percent; }
        }
    }

    internal static async Task<UpdateNotice> Latest(CancellationToken token, string? edition = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        using var release = new MemoryStream();
        await CopyLimited(Api, release, 1048576, timeout.Token).ConfigureAwait(false);
        var version = ParseLatest(release.ToArray());
        using var manifest = new MemoryStream();
        await CopyLimited($"{Releases}/download/v{version}/UmiMic-update.json", manifest, 32768, timeout.Token)
            .ConfigureAwait(false);
        return VerifyManifest(manifest.ToArray(), version, edition ?? Edition);
    }

    internal static void VerifyFile(Stream file, string hex)
    {
        file.Position = 0;
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(file), Convert.FromHexString(hex)))
            throw new InvalidDataException("Mã SHA-256 không khớp. Đã dừng cập nhật.");
        file.Position = 0;
    }

    internal static async Task Download(UpdateNotice notice, string destination, IProgress<int>? progress, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(6));
        var a = notice.Package;
        await using var zip = new FileStream(destination, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, true);
        await CopyLimited($"{Releases}/download/v{notice.Version}/{a.Name}", zip, a.Length, timeout.Token, progress)
            .ConfigureAwait(false);
        if (zip.Length != a.Length) throw new InvalidDataException("Tải chưa đủ dữ liệu.");
        VerifyFile(zip, a.Sha256);
    }
}
