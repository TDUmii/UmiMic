using System.IO;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UmiMic.App;

namespace UmiMic.Check;

internal static class UpdateChecks
{
    private static void Require(bool expected, string label)
    {
        if (!expected) throw new InvalidOperationException(label);
        Console.WriteLine("OK  " + label);
    }

    private static void Reject(Action action, string label)
    {
        try { action(); }
        catch (Exception e) when (e is InvalidDataException or FormatException or JsonException or CryptographicException)
        { Console.WriteLine("OK  Rejected " + label); return; }
        throw new InvalidOperationException("Unexpected acceptance: " + label);
    }

    internal static int Local(string folder)
    {
        var body = File.ReadAllBytes(Path.Combine(folder, "UmiMic-update.json"));
        var current = UpdateService.Current;
        Require(UpdateService.Edition is "lite" or "standalone", "Embedded build edition");
        foreach (string edition in new[] { "lite", "standalone" })
        {
            var notice = UpdateService.VerifyManifest(body, current, edition);
            var file = Path.Combine(folder, notice.Package.Name);
            UpdateInstaller.CheckPackage(file, notice, null);
            string app = Path.Combine(folder, edition, "UmiMic.exe");
            using var exe = File.OpenRead(app);
            UpdateService.VerifyFile(exe, notice.Package.ExecutableSha256);
            Require(FileVersionInfo.GetVersionInfo(app).ProductVersion == current.ToString(), edition + " version, ZIP, executable and signature");
            var altered = notice with { Package = notice.Package with { Sha256 = new string('0', 64) } };
            Reject(() => UpdateInstaller.CheckPackage(file, altered, null), edition + " SHA-256 mismatch");
        }
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var payload = Convert.FromBase64String(root.GetProperty("payload").GetString()!);
        var signature = Convert.FromBase64String(root.GetProperty("signature").GetString()!);
        byte[] Envelope() => JsonSerializer.SerializeToUtf8Bytes(new { payload, signature });
        payload[12] ^= 1;
        Reject(() => UpdateService.VerifyManifest(Envelope(), current, "lite"), "changed payload");
        payload[12] ^= 1;
        signature[4] ^= 1;
        Reject(() => UpdateService.VerifyManifest(Envelope(), current, "lite"), "changed signature");
        Reject(() => UpdateService.VerifyManifest(body, new Version(99, 1, 1), "lite"), "other release");
        Reject(() => UpdateService.VerifyManifest(body, current, "debug"), "unknown edition");
        Reject(() => UpdateService.VerifyManifest(new byte[32769], current, "lite"), "oversized envelope");
        foreach (string v in new[] { "1.2", "1.02.0", "1.2.3.4", "1.0.0-beta", "v1.0.0", "../1.0.0" })
            Reject(() => UpdateService.ParseVersion(v), "tag " + v);
        byte[] Release(bool draft, bool prerelease) =>
            JsonSerializer.SerializeToUtf8Bytes(new { tag_name = "v" + current, draft, prerelease });
        Require(UpdateService.ParseLatest(Release(false, false)) == current, "Stable release");
        Reject(() => UpdateService.ParseLatest(Release(false, true)), "prerelease");
        Reject(() => UpdateService.ParseLatest(Release(true, false)), "draft");
        Require(new[] { "https://api.github.com/", "https://github.com/", "https://release-assets.githubusercontent.com/" }
            .All(s => UpdateService.Trusted(new Uri(s))), "Approved GitHub download hosts");
        Require(new[] { "http://github.com/", "https://localhost/", "https://github.com.example.org/", "https://example.org@github.com/",
                "https://github.com:8443/", "file:///a.zip" }.All(s => !UpdateService.Trusted(new Uri(s))), "Block foreign or insecure download sources");
        return 0;
    }

    internal static async Task<int> Published(string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (var edition in new[] { "lite", "standalone" })
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(7));
            var notice = await UpdateService.Latest(timeout.Token, edition);
            Require(notice.Version == UpdateService.Current, $"Public signed release {notice.Version} matches this build");
            string path = Path.Combine(folder, notice.Package.Name);
            if (!File.Exists(path)) await UpdateService.Download(notice, path, null, timeout.Token);
            UpdateInstaller.CheckPackage(path, notice, null);
            Console.WriteLine($"OK  {notice.Package.Name}, {notice.Package.Length} bytes, {notice.Package.Sha256}");
        }
        return 0;
    }
}
