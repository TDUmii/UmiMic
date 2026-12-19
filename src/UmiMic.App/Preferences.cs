using System.IO;
using System.Text.Json;
using UmiMic.Audio;

namespace UmiMic.App;

internal sealed record Preferences(int Percent = Boost.Default, bool Denoise = true, string? MicId = null,
    ToneMode Mode = ToneMode.Natural, int Amount = VoiceTone.DefaultAmount,
    int SpeakerPercent = 125, SpeakerMode SpeakerMode = SpeakerMode.Natural,
    bool Leveling = false, int Balance = 0, string? SpeakerId = null, bool AutoRoute = true)
{
    private Preferences Validated()
    {
        var tone = new VoiceTone(Mode, Amount).Validated;
        var speakers = new SpeakerSettings(SpeakerPercent, SpeakerMode, Leveling, Balance).Validated;
        return this with { Percent = Boost.Clamp(Percent), Mode = tone.Mode, Amount = tone.Amount,
            SpeakerPercent = speakers.Percent, SpeakerMode = speakers.Mode, Balance = speakers.Balance };
    }
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UmiMic", "settings.json");

    public static Preferences Load(string? location = null)
    {
        try
        {
            var path = location ?? SettingsPath;
            if (!File.Exists(path)) return new();
            var prefs = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(path)) ?? new();
            return prefs.Validated();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return new(); }
    }

    public bool Save(string? location = null)
    {
        var file = location ?? SettingsPath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(Validated()));
            File.Move(file + ".tmp", file, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
