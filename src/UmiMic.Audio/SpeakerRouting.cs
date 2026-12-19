using System.Runtime.InteropServices;
using System.Text.Json;
using NAudio.CoreAudioApi;

namespace UmiMic.Audio;

public sealed record SpeakerDevice(string Id, string Name, bool IsDefault, bool Muted);
public sealed record SpeakerDevices(IReadOnlyList<SpeakerDevice> Outputs, string? BridgeId, bool BridgeMuted)
{
    public const string BridgeName = "Steam Streaming Speakers";
    public SpeakerDevice? Preferred(string? savedId) =>
        string.IsNullOrEmpty(savedId) ? Outputs.FirstOrDefault(x => x.IsDefault) ?? Outputs.FirstOrDefault()
        : Outputs.FirstOrDefault(x => x.Id == savedId);

    public static SpeakerDevices Scan()
    {
        using var endpoints = new MMDeviceEnumerator();
        var physical = new List<SpeakerDevice>();
        string? bridge = null;
        bool muted = false;
        string? normal = WindowsOutput.CurrentId(Role.Multimedia);
        foreach (var endpoint in endpoints.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        using (endpoint)
        {
            try
            {
                if (IsBridge(endpoint))
                {
                    bridge = endpoint.ID;
                    muted = AudioDevices.IsMuted(endpoint);
                }
                else if (IsPhysical(endpoint))
                    physical.Add(new(endpoint.ID, endpoint.FriendlyName, endpoint.ID == normal, AudioDevices.IsMuted(endpoint)));
            }
            catch (COMException) { /* An endpoint can vanish while the list is open. */ }
        }
        return new(physical.OrderByDescending(x => x.IsDefault).ThenBy(x => x.Name).ToArray(), bridge, muted);
    }

    internal static bool IsBridge(MMDevice d) => d.DataFlow == DataFlow.Render &&
        d.DeviceFriendlyName.Equals(BridgeName, StringComparison.OrdinalIgnoreCase);
    internal static bool IsPhysical(MMDevice d) => d.DataFlow == DataFlow.Render &&
        !IsBridge(d) && !AudioDevices.IsCable(d) && !AudioDevices.IsVirtual(d.DeviceFriendlyName + " " + d.FriendlyName);
}

internal interface IOutputPolicy
{
    string? Current(Role role);
    bool IsActive(string id, bool bridge);
    void Select(Role role, string id);
}

/// <summary>Only render endpoints are accepted. Windows has no supported public
/// setter for the defaults, so the manual path does not depend on this COM policy.</summary>
internal sealed class WindowsOutput : IOutputPolicy
{
    internal static string? CurrentId(Role role)
    {
        try
        {
            using var e = new MMDeviceEnumerator();
            using var device = e.GetDefaultAudioEndpoint(DataFlow.Render, role);
            return device.ID;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { return null; }
    }
    public string? Current(Role role) => CurrentId(role);

    public bool IsActive(string id, bool bridge)
    {
        try
        {
            using var e = new MMDeviceEnumerator();
            using var d = e.GetDevice(id);
            return d.State == DeviceState.Active && (bridge ? SpeakerDevices.IsBridge(d) : SpeakerDevices.IsPhysical(d));
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException) { return false; }
    }

    public void Select(Role role, string id)
    {
        if (!IsActive(id, true) && !IsActive(id, false)) throw new InvalidOperationException("Loa đã ngắt kết nối.");
        var type = Type.GetTypeFromCLSID(new Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9"), true)!;
        var policy = (IPolicyConfig)Activator.CreateInstance(type)!;
        try { Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(id, role)); }
        finally { Marshal.ReleaseComObject(policy); }
    }

    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        void GetMixFormat(); void GetDeviceFormat(); void ResetDeviceFormat(); void SetDeviceFormat();
        void GetProcessingPeriod(); void SetProcessingPeriod(); void GetShareMode(); void SetShareMode();
        void GetPropertyValue(); void SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string device, Role role);
    }
}

/// <summary>Journal the original render roles before the first change. On release
/// never overwrite a new choice the user made in another app or in Windows.</summary>
internal sealed class OutputLease
{
    internal sealed record Snapshot(string Bridge, Dictionary<Role, string> Original);
    private readonly string _journal;
    private readonly IOutputPolicy _policy;
    private readonly Snapshot _saved;
    private static readonly Role[] Roles = [Role.Console, Role.Multimedia, Role.Communications];
    internal static string Journal => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "UmiMic", "speaker-restore.json");

    private OutputLease(string path, IOutputPolicy policy, Snapshot saved)
    {
        _journal = path; _policy = policy; _saved = saved;
    }

    internal static OutputLease Start(string bridge, string path, IOutputPolicy policy)
    {
        if (File.Exists(path) && !Recover(path, policy))
            throw new InvalidOperationException("Chưa trả được loa cũ. Hãy chọn loa thật trong Windows rồi thử lại.");
        var old = new Dictionary<Role, string>();
        foreach (var role in Roles)
            if (policy.Current(role) is { } id && policy.IsActive(id, false)) old[role] = id;
        if (!old.TryGetValue(Role.Multimedia, out var normal) || !policy.IsActive(bridge, true))
            throw new InvalidOperationException("Chọn loa thật làm mặc định trước hoặc tắt Tự chuyển đầu ra.");
        var saved = new Snapshot(bridge, old);
        var lease = new OutputLease(path, policy, saved);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, saved);
            file.Flush(true);
        }
        try
        {
            // Preserve a separate communications device such as a call headset.
            foreach (var role in Roles)
                if (old.TryGetValue(role, out var id) && id == normal && policy.Current(role) == id)
                    policy.Select(role, bridge);
            if (policy.Current(Role.Multimedia) != bridge) throw new InvalidOperationException();
            return lease;
        }
        catch
        {
            bool restored = lease.Restore();
            throw new InvalidOperationException(restored
                ? "Windows không cho đổi loa. Tắt Tự chuyển đầu ra và chọn loa ảo trong ứng dụng phát."
                : "Chưa trả được loa cũ. Mở Âm thanh Windows và chọn lại loa thật.");
        }
    }

    internal static bool Recover(string path, IOutputPolicy policy)
    {
        if (!File.Exists(path)) return true;
        try
        {
            var saved = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(path));
            if (saved?.Original == null || string.IsNullOrEmpty(saved.Bridge)) return false;
            return new OutputLease(path, policy, saved).Restore();
        }
        catch { return false; }
    }

    internal bool Restore()
    {
        try
        {
            bool complete = true;
            foreach (var role in Roles)
            {
                if (!_saved.Original.TryGetValue(role, out string? original)) continue;
                string? current = _policy.Current(role);
                if (current == null) { complete = false; continue; }
                if (current != _saved.Bridge) continue;
                if (!_policy.IsActive(_saved.Bridge, true) || !_policy.IsActive(original, false))
                { complete = false; continue; }
                try
                {
                    _policy.Select(role, original);
                    if (_policy.Current(role) != original) complete = false;
                }
                catch { complete = false; }
            }
            if (complete) File.Delete(_journal);
            return complete;
        }
        catch { return false; }
    }
}
