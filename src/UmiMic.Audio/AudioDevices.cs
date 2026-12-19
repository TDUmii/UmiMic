using NAudio.CoreAudioApi;

namespace UmiMic.Audio;

public sealed record Microphone(string Id, string Name, bool IsDefault, bool InUse, bool Muted, int Level)
{
    public override string ToString() => Name;
}

public sealed record AudioDevices(IReadOnlyList<Microphone> Microphones, string? CableInputId, string? CableOutputId,
    string? CableName, bool CableMuted, bool CableIsDefault)
{
    public bool HasCable => CableInputId != null && CableOutputId != null;

    public Microphone? Preferred(string? savedId)
    {
        // Never transmit a different physical mic if a previously selected one was disconnected.
        if (!string.IsNullOrWhiteSpace(savedId)) return Microphones.FirstOrDefault(x => x.Id == savedId);
        return Microphones.OrderByDescending(x => x.IsDefault)
            .ThenByDescending(x => x.InUse)
            .ThenByDescending(x => x.Name.Contains("USB Microphone", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(x => x.Name.Contains("USB", StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
    }

    public static AudioDevices Scan()
    {
        using var e = new MMDeviceEnumerator();
        var physical = new List<Microphone>();
        string? defaultId = null, input = null, output = null, name = null;
        bool cableMuted = false;
        try { using var def = e.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications); defaultId = def.ID; }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
        foreach (var d in e.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active))
        {
            using (d)
            {
                try
                {
                    if (IsCable(d))
                    {
                        if (d.DataFlow == DataFlow.Render && !d.FriendlyName.Contains("16ch", StringComparison.OrdinalIgnoreCase))
                        {
                            input = d.ID;
                            cableMuted |= IsMuted(d);
                        }
                        if (d.DataFlow == DataFlow.Capture)
                        {
                            output = d.ID;
                            name = d.FriendlyName;
                            cableMuted |= IsMuted(d);
                        }
                    }
                    else if (d.DataFlow == DataFlow.Capture && IsPhysicalSource(d))
                    {
                        int volume = 100;
                        bool muted = false;
                        try { volume = (int)Math.Round(d.AudioEndpointVolume.MasterVolumeLevelScalar * 100); muted = IsMuted(d); }
                        catch (System.Runtime.InteropServices.COMException) { }
                        physical.Add(new(d.ID, d.FriendlyName, defaultId == d.ID, HasActiveStream(d), muted, volume));
                    }
                }
                catch (System.Runtime.InteropServices.COMException) { /* The device can disappear between enumeration and use. */ }
            }
        }
        return new(physical.OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(), input, output, name,
            cableMuted, output != null && defaultId == output);
    }

    internal static bool IsCable(MMDevice d) =>
        d.DeviceFriendlyName.Equals("VB-Audio Virtual Cable", StringComparison.OrdinalIgnoreCase);

    internal static bool IsPhysicalSource(MMDevice d)
    {
        var text = d.DeviceFriendlyName + " " + d.FriendlyName;
        return d.DataFlow == DataFlow.Capture && !IsCable(d) && !IsVirtual(text);
    }

    internal static bool IsVirtual(string text)
    {
        string[] skip = ["VB-Audio", "Virtual Cable", "Steam Streaming", "Voicemeeter", "Stereo Mix", "What U Hear", "Loopback", "CABLE Output", "Voicemod"];
        return skip.Any(key => text.Contains(key, StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsMuted(MMDevice d) => d.AudioEndpointVolume.Mute || d.AudioEndpointVolume.MasterVolumeLevelScalar < .001f;

    // Only ask whether an application has opened the virtual microphone. Do not
    // inspect app names or read any audio from it for the status indicator.
    public static bool? IsCableInUse(string? endpoint)
    {
        if (string.IsNullOrEmpty(endpoint)) return null;
        try
        {
            using var devices = new MMDeviceEnumerator();
            using var d = devices.GetDevice(endpoint);
            if (d.DataFlow != DataFlow.Capture || !IsCable(d) || d.State != DeviceState.Active) return null;
            return HasActiveStream(d, true);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException
            or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    internal static bool HasActiveStream(MMDevice d, bool otherProcessesOnly = false)
    {
        try
        {
            var sessions = d.AudioSessionManager.Sessions;
            for (int i = 0; i < sessions.Count; i++)
            {
                using var session = sessions[i];
                if (session.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateActive
                    && (!otherProcessesOnly || session.GetProcessID != (uint)Environment.ProcessId)) return true;
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        { if (otherProcessesOnly) throw; }
        return false;
    }
}
