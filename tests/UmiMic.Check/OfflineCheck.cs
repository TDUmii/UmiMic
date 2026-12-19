using System.IO;
using System.Runtime.InteropServices;
using UmiMic.Audio;

namespace UmiMic.Check;

/// <summary>Offline measurement interface used by the acoustic tests. No physical device is opened.
/// Header per clip: two little-endian int32 values (frame count and gain), then mono 48 kHz float PCM.
/// Return aligned PCM and speech confidence per 10 ms input block, both float32.</summary>
internal static class OfflineCheck
{
    public static int Run(VoiceTone tone = default)
    {
        using var source = new BinaryReader(new BufferedStream(Console.OpenStandardInput(), 65536));
        using var sink = new BinaryWriter(new BufferedStream(Console.OpenStandardOutput(), 65536));
        while (true)
        {
            int frames = source.ReadInt32();
            if (frames == 0) return 0;
            if (frames is < 0 or > 60000) throw new InvalidDataException("Unexpected offline sample count");
            int gain = source.ReadInt32();
            const int samples = VoiceProcessor.Frame, delay = VoiceProcessor.LatencySamples;
            const int flush = (delay + samples - 1) / samples;
            int count = frames * samples;
            var input = new float[count + samples * flush];
            var output = new float[input.Length];
            var speech = new float[frames];
            try
            {
                source.BaseStream.ReadExactly(MemoryMarshal.AsBytes(input.AsSpan(0, count)));
                using var engine = new VoiceProcessor(Math.Abs(gain), gain > 0) { Tone = tone };
                if (!engine.FilterAvailable) throw new InvalidOperationException("No filter loaded");
                for (var frame = 0; frame < frames + flush; frame++)
                {
                    var m = engine.Process(input.AsSpan(frame * samples, samples), output.AsSpan(frame * samples, samples));
                    if (frame < frames) speech[frame] = m.Speech;
                }
                sink.Write(MemoryMarshal.AsBytes(output.AsSpan(delay, count)));
                sink.Write(MemoryMarshal.AsBytes(speech.AsSpan()));
                sink.Flush();
            }
            finally { Array.Clear(input); Array.Clear(output); Array.Clear(speech); }
        }
    }
}
