using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace UmiMic.Audio;

public readonly record struct Levels(float Input, float Output, bool Limited, bool Speech);

/// <summary>A physical shared-mode input, routed either to VB-CABLE or to a private in-memory test.</summary>
public sealed class MicSession : IDisposable
{
    private readonly float[] _in = new float[VoiceProcessor.Frame], _out = new float[VoiceProcessor.Frame];
    private readonly object _meterLock = new();
    private readonly VoiceProcessor _processor;
    private readonly TrialClip? _trial;
    private MMDevice? _microphone, _cable;
    private IWaveIn? _capture;
    private WasapiOut? _player;
    private LiveBuffer? _queue;
    private int _fill, _channels;
    private float _inputMax, _outputMax;
    private bool _limited, _speech;
    private long _lastCaptureTime, _started;
    private volatile bool _stopping;
    private string? _problem;
    private int _frames;
    private bool _meterOnly;

    public bool FilterAvailable => _processor.FilterAvailable;
    public int Percent { get => _processor.Percent; set => _processor.Percent = value; }
    public bool Denoise { get => _processor.Denoise; set => _processor.Denoise = value; }
    public VoiceTone Tone { get => _processor.Tone; set => _processor.Tone = value; }
    public int FrameCount => Volatile.Read(ref _frames);
    public int Underruns => _queue?.Underruns ?? 0;
    public int Drops => _queue?.Dropped ?? 0;
    public int BufferSamples => _queue?.BufferedSamples ?? 0;
    public string? Problem
    {
        get
        {
            if (_problem != null) return _problem;
            if (_stopping || _started == 0) return null;
            long now = Environment.TickCount64;
            if (now - Math.Max(_started, Volatile.Read(ref _lastCaptureTime)) > 2600) return "Mic không gửi tín hiệu. Hãy kiểm tra kết nối rồi bật lại.";
            if (_queue != null && now - Math.Max(_started, _queue.LastReadTick) > 2600) return "CABLE đã ngừng nhận âm thanh. Hãy bật lại.";
            return null;
        }
    }

    private MicSession(int percent, bool denoise, TrialClip? trial)
    {
        _processor = new VoiceProcessor(percent, denoise);
        _trial = trial;
    }

    public static MicSession Start(Microphone source, int percent, bool denoise, TrialClip? trial = null,
        VoiceTone tone = default) => Open(source, percent, denoise, trial, false, tone: tone);

    // Test harness only. Uses the entire capture and processing path with no output device or clip.
    internal static MicSession MeasureOnly(Microphone source, int percent, bool denoise)
        => Open(source, percent, denoise, null, true);

    internal static MicSession Open(Microphone source, int percent, bool denoise, TrialClip? trial, bool meterOnly,
        Func<MMDevice, IWaveIn>? captureFactory = null, VoiceTone tone = default)
    {
        var session = new MicSession(percent, denoise, trial) { _meterOnly = meterOnly, Tone = tone };
        try { session.Connect(source, captureFactory); return session; }
        catch { session.Dispose(); throw; }
    }

    private void Connect(Microphone source, Func<MMDevice, IWaveIn>? captureFactory)
    {
        using var e = new MMDeviceEnumerator();
        _microphone = e.GetDevice(source.Id);
        if (_microphone.State != DeviceState.Active || !AudioDevices.IsPhysicalSource(_microphone))
            throw new InvalidOperationException("Mic đã ngắt kết nối. Hãy chọn lại mic đầu vào.");
        if (AudioDevices.IsMuted(_microphone)) throw new InvalidOperationException("Mic đang tắt tiếng trong Windows. Hãy bật tiếng mic rồi thử lại.");
        if (_trial == null && !_meterOnly)
        {
            var devices = AudioDevices.Scan();
            if (!devices.HasCable) throw new InvalidOperationException("Thiếu VB-CABLE. Hãy xem hướng dẫn kết nối.");
            if (devices.CableMuted) throw new InvalidOperationException("CABLE đang tắt tiếng. Hãy kiểm tra âm lượng của CABLE Input và CABLE Output.");
            _cable = e.GetDevice(devices.CableInputId!);
            if (_cable.DataFlow != DataFlow.Render || !AudioDevices.IsCable(_cable))
                throw new InvalidOperationException("Không tìm thấy đầu vào VB-CABLE phù hợp.");
            _queue = new LiveBuffer();
            _player = new WasapiOut(_cable, AudioClientShareMode.Shared, true, 20);
            _player.PlaybackStopped += OnStopped;
            _player.Init(_queue);
        }

        _capture = captureFactory != null ? captureFactory(_microphone) : new WasapiCapture(_microphone, true, 30);
        _channels = _capture.WaveFormat.Channels is 2 ? 2 : 1;
        _capture.WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(VoiceProcessor.Rate, _channels);
        _capture.DataAvailable += Collect;
        _capture.RecordingStopped += OnStopped;
        _started = Environment.TickCount64;
        _player?.Play();
        _capture.StartRecording();
    }

    private void Collect(object? sender, WaveInEventArgs args)
    {
        if (_stopping || args.BytesRecorded == 0) return;
        Volatile.Write(ref _lastCaptureTime, Environment.TickCount64);
        ReadOnlySpan<float> data = MemoryMarshal.Cast<byte, float>(args.Buffer.AsSpan(0, args.BytesRecorded));
        float left = 1, right = 0;
        if (_channels == 2) (left, right) = MixWeights(data);
        for (int i = 0; i + _channels <= data.Length && !_stopping; i += _channels)
        {
            if (_trial?.Complete == true) break;
            _in[_fill++] = _channels == 1 ? data[i] : data[i] * left + data[i + 1] * right;
            if (_fill < VoiceProcessor.Frame) continue;
            _fill = 0;
            var meter = _processor.Process(_in, _out);
            if (_stopping) break;
            _trial?.Append(_in, _out, meter, _processor.FilterAvailable && _processor.Denoise,
                _processor.VoiceBeforeTone, _processor.ToneEngaged);
            _queue?.Write(_out);
            lock (_meterLock)
            {
                _inputMax = MathF.Max(_inputMax, meter.InputPeak);
                _outputMax = MathF.Max(_outputMax, meter.OutputPeak);
                _limited |= meter.AppliedLimit < .90f;
                _speech |= _processor.SpeechOpen;
            }
            Interlocked.Increment(ref _frames);
        }
    }

    internal static (float Left, float Right) MixWeights(ReadOnlySpan<float> stereo)
    {
        // Some USB adapters carry a single mic only on one channel. A blind (L+R)/2
        // would lose 6 dB there, and could null an inverted stereo pair altogether.
        float ll = 0, rr = 0, lr = 0;
        for (int i = 0; i + 1 < stereo.Length; i += 2)
        {
            var l = stereo[i];
            var r = stereo[i + 1];
            ll += l * l;
            rr += r * r;
            lr += l * r;
        }
        if (lr < -.68f * MathF.Sqrt(ll * rr)) return (1f, 0f);
        if (rr < .01f * ll) return (1f, 0f);
        if (ll < .01f * rr) return (0f, 1f);
        return (.5f, .5f);
    }

    public Levels ReadMeters()
    {
        lock (_meterLock)
        {
            var value = new Levels(_inputMax, _outputMax, _limited, _speech);
            _inputMax = _outputMax = 0;
            _limited = _speech = false;
            return value;
        }
    }

    private void OnStopped(object? sender, StoppedEventArgs args)
    {
        if (!_stopping)
            Interlocked.CompareExchange(ref _problem, args.Exception != null ? Describe(args.Exception) :
                "Thiết bị âm thanh đã dừng. Hãy chọn lại mic rồi bật.", null);
    }

    public static string Describe(Exception ex) => ex switch
    {
        UnauthorizedAccessException or { HResult: unchecked((int)0x80070005) } =>
            "Windows đang chặn mic. Hãy cho ứng dụng máy tính quyền dùng mic trong Cài đặt.",
        { HResult: unchecked((int)0x8889000A) } => "Một ứng dụng khác đang giữ độc quyền mic. Hãy tắt chế độ độc quyền rồi thử lại.",
        { HResult: unchecked((int)0x88890004) } => "Thiết bị vừa bị ngắt. Hãy chọn lại mic.",
        InvalidOperationException => ex.Message,
        _ => $"Không mở được thiết bị âm thanh (0x{ex.HResult:X8}). Hãy kiểm tra mic và thử lại."
    };

    public void Dispose()
    {
        if (_stopping) return;
        _stopping = true;
        if (_capture != null)
        {
            _capture.DataAvailable -= Collect;
            _capture.RecordingStopped -= OnStopped;
        }
        if (_player != null) _player.PlaybackStopped -= OnStopped;
        // WasapiCapture.Dispose joins its capture thread before any DSP state is freed.
        try { _player?.Dispose(); } catch (COMException) { }
        try { _capture?.Dispose(); } catch (COMException) { }
        _processor.Dispose();
        _queue?.Clear();
        Array.Clear(_in);
        Array.Clear(_out);
        _microphone?.Dispose();
        _cable?.Dispose();
    }
}
