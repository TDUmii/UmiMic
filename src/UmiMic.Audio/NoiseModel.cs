using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace UmiMic.Audio;

/// <summary>Loads only the copy of RNNoise built into this assembly. No downloads at runtime.</summary>
internal sealed unsafe class NoiseModel : IDisposable
{
    private sealed class Native
    {
        public readonly delegate* unmanaged[Cdecl]<IntPtr, IntPtr> Create;
        public readonly delegate* unmanaged[Cdecl]<IntPtr, void> Destroy;
        public readonly delegate* unmanaged[Cdecl]<IntPtr, float*, float*, float> ProcessFrame;

        public Native()
        {
            using var payload = typeof(NoiseModel).Assembly.GetManifestResourceStream("UmiMic.NoiseNative")
                ?? throw new IOException("RNNoise resource missing");
            var digest = SHA256.HashData(payload);
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "UmiMic", "lib", Convert.ToHexString(digest)[..20]);
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "umimic-rnnoise.dll");
            if (!File.Exists(path) || !SHA256.HashData(File.ReadAllBytes(path)).AsSpan().SequenceEqual(digest))
            {
                var temp = Path.Combine(folder, Path.GetRandomFileName());
                try
                {
                    payload.Position = 0;
                    using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) payload.CopyTo(file);
                    try { File.Move(temp, path, true); }
                    catch (IOException) when (File.Exists(path)) { /* Another process already extracted it. Verify below. */ }
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            using var verified = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!CryptographicOperations.FixedTimeEquals(digest, SHA256.HashData(verified)))
                throw new InvalidDataException("RNNoise checksum mismatch");
            var module = NativeLibrary.Load(path);
            var frameSize = (delegate* unmanaged[Cdecl]<int>)NativeLibrary.GetExport(module, "rnnoise_get_frame_size");
            if (frameSize() != VoiceProcessor.Frame) throw new InvalidDataException("RNNoise frame size mismatch");
            Create = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)NativeLibrary.GetExport(module, "rnnoise_create");
            Destroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)NativeLibrary.GetExport(module, "rnnoise_destroy");
            ProcessFrame = (delegate* unmanaged[Cdecl]<IntPtr, float*, float*, float>)NativeLibrary.GetExport(module, "rnnoise_process_frame");
        }
    }

    private static readonly Lazy<Native> Library = new(() => new Native());
    private readonly Native _native;
    private IntPtr _state;

    private NoiseModel()
    {
        _native = Library.Value;
        _state = _native.Create(IntPtr.Zero);
        if (_state == IntPtr.Zero) throw new InvalidOperationException("RNNoise initialization failed.");
    }

    public static NoiseModel? TryCreate()
    {
        try { return new NoiseModel(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException
            or BadImageFormatException or EntryPointNotFoundException or InvalidOperationException
            or InvalidDataException or System.Security.SecurityException) { return null; }
    }

    public float Process(float[] input, float[] output)
    {
        fixed (float* i = input, o = output)
        {
            float voice = _native.ProcessFrame(_state, o, i);
            return float.IsFinite(voice) ? Math.Clamp(voice, 0, 1) : 0;
        }
    }

    public void Dispose()
    {
        var state = Interlocked.Exchange(ref _state, IntPtr.Zero);
        if (state != IntPtr.Zero) _native.Destroy(state);
        GC.SuppressFinalize(this);
    }

    ~NoiseModel() { if (_state != IntPtr.Zero) _native.Destroy(_state); }
}
