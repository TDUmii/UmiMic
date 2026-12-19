using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Windows;

namespace UmiMic.App;

/// <summary>Run a verified copy of the currently installed app beside the target.
/// Only the original UmiMic.exe, its help and the bundled license files are managed.</summary>
internal static class UpdateInstaller
{
    private const string Prefix = ".umimic-update-";
    private const string FileName = "UmiMic.exe";
    private static readonly string[] Files = ["HUONG-DAN.txt", "licenses/Dotnet-third-party.txt",
        "licenses/Dotnet.txt", "licenses/NAudio.txt", "licenses/RNNoise.txt", "licenses/Silero-VAD.txt",
        "licenses/WindowsDesktop.txt", FileName];
    private static string ThisExe => Environment.ProcessPath ?? throw new InvalidOperationException();
    private static string Folder => Path.GetDirectoryName(ThisExe)!;
    private static string Signal(string id) => @"Local\UmiMic.updated." + id;
    private static string Work(string id) => Path.Combine(Folder, Prefix + id);

    internal static void CheckPackage(string archive, UpdateNotice notice, string? extractTo)
    {
        using var file = File.Open(archive, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length != notice.Package.Length) throw new InvalidDataException("Kích thước gói không đúng.");
        UpdateService.VerifyFile(file, notice.Package.Sha256);
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        if (zip.Entries.Count != Files.Length || zip.Entries.Any(x => !Files.Contains(x.FullName)))
            throw new InvalidDataException("Gói chứa tệp ngoài danh sách cho phép.");
        foreach (var name in Files)
        {
            var entry = zip.GetEntry(name) ?? throw new InvalidDataException("Gói bị thiếu tệp.");
            if (entry.Length <= 0 || entry.Length > (name == FileName ? 210_000_000 : 2_000_000))
                throw new InvalidDataException("Tệp trong gói có kích thước không hợp lệ.");
            using var input = entry.Open();
            if (extractTo == null)
            {
                if (name == FileName && !CryptographicOperations.FixedTimeEquals(SHA256.HashData(input),
                    Convert.FromHexString(notice.Package.ExecutableSha256))) throw new InvalidDataException("Sai mã ứng dụng.");
                continue;
            }
            string path = Path.Combine(extractTo, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            input.CopyTo(output);
            output.Flush(true);
            if (output.Length != entry.Length) throw new InvalidDataException("Giải nén không đầy đủ.");
            if (name == FileName) UpdateService.VerifyFile(output, notice.Package.ExecutableSha256);
        }
    }

    internal static async Task<string> Prepare(UpdateNotice notice, IProgress<int> progress, CancellationToken token)
    {
        if (notice.Version <= UpdateService.Current ||
            !Path.GetFileName(ThisExe).Equals(FileName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Hãy mở bản phát hành có tên UmiMic.exe để cập nhật.");
        if (IsLink(Folder) || IsLink(ThisExe) || IsLink(Path.Combine(Folder, "licenses")) ||
            Files.Any(name => IsLink(Path.Combine(Folder, name))))
            throw new InvalidOperationException("Thư mục có liên kết đặc biệt. Hãy giải nén bản ZIP mới vào một thư mục riêng.");
        var id = Guid.NewGuid().ToString("N");
        string work = Work(id);
        Directory.CreateDirectory(work);
        try
        {
            string zip = Path.Combine(work, "package.zip");
            await UpdateService.Download(notice, zip, progress, token).ConfigureAwait(false);
            await Task.Run(() => CheckPackage(zip, notice, null), token).ConfigureAwait(false);
            await File.WriteAllBytesAsync(Path.Combine(work, "manifest.json"), notice.Manifest, token).ConfigureAwait(false);
            File.Copy(ThisExe, Path.Combine(work, FileName));
            token.ThrowIfCancellationRequested();
            return id;
        }
        catch { Cleanup(id); throw; }
    }

    internal static void Start(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new ArgumentException(nameof(id));
        var start = new ProcessStartInfo(Path.Combine(Work(id), FileName))
            { UseShellExecute = false, WorkingDirectory = Work(id) };
        start.ArgumentList.Add("--apply-update");
        start.ArgumentList.Add(Environment.ProcessId.ToString());
        using var helper = Process.Start(start) ?? throw new InvalidOperationException("Không mở được trình cập nhật.");
    }

    private static bool IsLink(string path) =>
        (Directory.Exists(path) || File.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    internal static void Apply(int parentId)
    {
        var here = new DirectoryInfo(Folder);
        if (!here.Name.StartsWith(Prefix, StringComparison.Ordinal) || here.Parent == null || IsLink(here.FullName) ||
            !Guid.TryParseExact(here.Name[Prefix.Length..], "N", out _)) return;
        string id = here.Name[Prefix.Length..], root = here.Parent.FullName;
        string target = Path.Combine(root, FileName), next = Path.Combine(Folder, "next"), previous = Path.Combine(Folder, "previous");
        var changed = new List<string>();
        bool originalVerified = false;
        try
        {
            if (IsLink(root) || IsLink(Path.Combine(root, "licenses")) || IsLink(target) ||
                Directory.Exists(next) || Directory.Exists(previous)) throw new InvalidDataException();
            using (var orig = File.OpenRead(target))
            using (var copy = File.OpenRead(ThisExe))
                if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(orig), SHA256.HashData(copy))) return;
            originalVerified = true;
            try
            {
                using var parent = Process.GetProcessById(parentId);
                if (!parent.HasExited && !parent.WaitForExit(20000)) return;
            }
            catch (ArgumentException) { /* Already exited. */ }
            var notice = UpdateService.VerifyManifest(File.ReadAllBytes(Path.Combine(Folder, "manifest.json")),
                null, UpdateService.Edition);
            if (notice.Version <= UpdateService.Current) throw new InvalidDataException("Phiên bản cũ.");
            CheckPackage(Path.Combine(Folder, "package.zip"), notice, next);
            if (FileVersionInfo.GetVersionInfo(Path.Combine(next, FileName)).ProductVersion != notice.Version.ToString())
                throw new InvalidDataException("Phiên bản tệp không khớp.");
            Directory.CreateDirectory(Path.Combine(previous, "licenses"));
            Directory.CreateDirectory(Path.Combine(root, "licenses"));
            foreach (var name in Files)
            {
                string dest = Path.Combine(root, name), from = Path.Combine(next, name);
                if (IsLink(dest)) throw new InvalidDataException();
                if (File.Exists(dest)) File.Replace(from, dest, Path.Combine(previous, name));
                else File.Move(from, dest);
                changed.Add(name);
            }
            Relaunch(root, id);
        }
        catch
        {
            if (!originalVerified) return;
            bool restored = true;
            foreach (string name in changed.AsEnumerable().Reverse())
            {
                string backup = Path.Combine(previous, name), dest = Path.Combine(root, name);
                try
                {
                    if (File.Exists(backup)) File.Move(backup, dest, true);
                    else File.Delete(dest);
                }
                catch { restored = false; }
            }
            MessageBox.Show(restored ? "Không thể cập nhật. Umi Mic sẽ mở lại bản trước." :
                "Chưa thể khôi phục đầy đủ. Hãy tải lại Umi Mic từ GitHub Releases.",
                "Umi Mic", MessageBoxButton.OK, MessageBoxImage.Warning);
            if (restored)
            {
                // Only a complete rollback may discard the work folder and any backups.
                try { Relaunch(root, id); }
                catch { /* An OS policy may block relaunch. */ }
            }
        }
    }

    private static void Relaunch(string root, string id)
    {
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, Signal(id));
        var launch = new ProcessStartInfo(Path.Combine(root, FileName)) { UseShellExecute = false, WorkingDirectory = root };
        launch.ArgumentList.Add("--updated"); launch.ArgumentList.Add(id);
        using var app = Process.Start(launch) ?? throw new IOException("Không thể mở ứng dụng.");
        for (int i = 0; i < 150; i++)
        {
            if (ready.WaitOne(200)) return;
            if (app.HasExited) throw new IOException("Ứng dụng không khởi động được.");
        }
        // A still-running app may just be slow. Never terminate it or replace its files.
    }

    internal static async Task Confirm(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return;
        try
        {
            using var ready = EventWaitHandle.OpenExisting(Signal(id));
            ready.Set();
        }
        catch (WaitHandleCannotBeOpenedException) { return; }
        for (int i = 0; i < 12 && Directory.Exists(Work(id)); i++)
        {
            await Task.Delay(500);
            Cleanup(id);
        }
    }

    internal static void Cleanup(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return;
        try
        {
            var dir = Work(id);
            if (IsLink(dir) || !Directory.Exists(dir)) return;
            // Delete only the updater's exact files and empty folders, never an arbitrary tree.
            foreach (var sub in new[] { "previous", "next" })
            {
                var loose = Path.Combine(dir, sub);
                if (!Directory.Exists(loose) || IsLink(loose) || IsLink(Path.Combine(loose, "licenses"))) continue;
                foreach (var name in Files) File.Delete(Path.Combine(loose, name));
                if (Directory.Exists(Path.Combine(loose, "licenses"))) Directory.Delete(Path.Combine(loose, "licenses"));
                Directory.Delete(loose);
            }
            foreach (var f in new[] { "manifest.json", "package.zip", FileName }) File.Delete(Path.Combine(dir, f));
            Directory.Delete(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
