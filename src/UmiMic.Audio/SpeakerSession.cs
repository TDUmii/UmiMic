using NAudio.CoreAudioApi;
using NAudio.Wave;
using System.Runtime.InteropServices;

namespace UmiMic.Audio;

public interface ISpeakerSession : IDisposable
{
    SpeakerSettings Settings { get; set; }
    SpeakerMeter ReadLevels();
    void TestStereo();
    string? Problem { get; }
    bool Restored { get; }
}

/// <summary>Capture just the virtual render endpoint. Never capture the destination
/// speaker, any physical microphone, or the VB-CABLE used by the microphone.</summary>
public sealed class SpeakerSession : ISpeakerSession
{
    internal sealed class Loopback(MMDevice source) : WasapiCapture(source, true, 30)
    {
        protected override AudioClientStreamFlags GetAudioClientStreamFlags() =>
            base.GetAudioClientStreamFlags() | AudioClientStreamFlags.Loopback;
    }

    private readonly SpeakerProcessor _processor;
    private readonly LiveBuffer _buffer = new(stereo: true);
    private readonly float[] _in = new float[SpeakerProcessor.Samples], _out = new float[SpeakerProcessor.Samples];
    private readonly object _sync = new();
    private int _fill;
    private long _lastPacket, _lastCheck, _started;
    private SpeakerMeter _levels;
    private MMDevice? _source, _dest;
    private string? _sourceId, _destId;
    private Loopback? _capture;
    private WasapiOut? _sink;
    private StereoPreview? _preview;
    private OutputLease? _lease;
    private volatile bool _closing;
    private string? _error;
    private Action<float[]>? _measure;
    public bool Restored { get; private set; } = true;
    public SpeakerSettings Settings { get => _processor.Settings; set => _processor.Settings = value; }
    public static bool RecoverOutput() => OutputLease.Recover(OutputLease.Journal, new WindowsOutput());
    private SpeakerSession(SpeakerSettings settings) => _processor = new(settings);

    public static SpeakerSession Start(SpeakerDevice output, SpeakerSettings settings, bool automatic)
    {
        var s = new SpeakerSession(settings);
        try
        {
            s.Connect(output, automatic);
            return s;
        }
        catch { s.Dispose(); throw; }
    }

    // Tests route the processed stereo blocks to an in-memory meter, never a real speaker.
    internal static SpeakerSession MeasureVirtual(SpeakerSettings settings, Action<float[]> measure)
    {
        var s = new SpeakerSession(settings) { _measure = measure };
        try { s.Connect(null, false); return s; }
        catch { s.Dispose(); throw; }
    }

    private void Connect(SpeakerDevice? output, bool automatic)
    {
        var devices = SpeakerDevices.Scan();
        if (devices.BridgeId == null) throw new InvalidOperationException("Thiếu Steam Streaming Speakers. Xem cách kết nối loa.");
        if (devices.BridgeMuted) throw new InvalidOperationException("Steam Streaming Speakers đang tắt tiếng trong Windows.");
        using var e = new MMDeviceEnumerator();
        _source = e.GetDevice(devices.BridgeId);
        if (!SpeakerDevices.IsBridge(_source)) throw new InvalidOperationException("Không tìm thấy đầu vào loa ảo.");
        _sourceId = _source.ID;
        if ((automatic || _measure != null) && AudioDevices.HasActiveStream(_source, true))
            throw new InvalidOperationException("Loa ảo đang được dùng. Hãy dừng phát qua Steam Remote Play trước.");
        if (output != null)
        {
            _dest = e.GetDevice(output.Id);
            _destId = _dest.ID;
            if (!SpeakerDevices.IsPhysical(_dest) || _dest.ID == _source.ID || _dest.State != DeviceState.Active)
                throw new InvalidOperationException("Hãy chọn loa hoặc tai nghe thật để phát.");
            if (AudioDevices.IsMuted(_dest)) throw new InvalidOperationException("Loa đã tắt tiếng. Mở âm lượng Windows trước.");
            _sink = new WasapiOut(_dest, AudioClientShareMode.Shared, true, 20);
            _sink.Init(_buffer);
            _sink.PlaybackStopped += Stopped;
        }
        _capture = new Loopback(_source) { WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2) };
        _capture.DataAvailable += Receive;
        _capture.RecordingStopped += Stopped;
        _started = Environment.TickCount64;
        _sink?.Play();
        _capture.StartRecording();
        if (automatic && output != null)
            _lease = OutputLease.Start(_source.ID, OutputLease.Journal, new WindowsOutput());
    }

    private void Receive(object? sender, WaveInEventArgs packet)
    {
        if (_closing || packet.BytesRecorded == 0) return;
        long now = Environment.TickCount64;
        if (_lastPacket > 0 && now - _lastPacket > 160)
        {
            // WASAPI loopback stops sending data while no app is playing.
            _fill = 0;
            _buffer.Clear();
            _processor.Clear();
        }
        _lastPacket = now;
        var data = MemoryMarshal.Cast<byte, float>(packet.Buffer.AsSpan(0, packet.BytesRecorded));
        while (!data.IsEmpty && !_closing)
        {
            int chunk = Math.Min(_in.Length - _fill, data.Length);
            data[..chunk].CopyTo(_in.AsSpan(_fill));
            _fill += chunk;
            data = data[chunk..];
            if (_fill < _in.Length) break;
            _fill = 0;
            var v = _processor.Process(_in, _out);
            if (_measure != null) _measure(_out);
            else _buffer.Write(_out);
            lock (_sync) _levels = new(Math.Max(_levels.Left, v.Left), Math.Max(_levels.Right, v.Right),
                _levels.Limited || v.Limited);
        }
    }

    private void Stopped(object? sender, StoppedEventArgs args)
    {
        if (!_closing) Interlocked.CompareExchange(ref _error, "Đường loa đã dừng. Kiểm tra thiết bị rồi bật lại.", null);
    }

    public SpeakerMeter ReadLevels()
    {
        lock (_sync) { var r = _levels; _levels = default; return r; }
    }

    public void TestStereo()
    {
        if (_closing || _sourceId == null || _sink == null) throw new InvalidOperationException("Hãy bật tăng loa trước.");
        _preview?.Dispose();
        _preview = new();
        try { _preview.Play(_sourceId); }
        catch { _preview.Dispose(); _preview = null; throw; }
    }

    public string? Problem
    {
        get
        {
            long now = Environment.TickCount64;
            if (_error != null || _closing) return _error;
            if (_sink != null && now - Math.Max(_started, _buffer.LastReadTick) > 3000)
                return "Loa không nhận được âm thanh. Kiểm tra lại kết nối.";
            if (now - _lastCheck >= 1300)
            {
                _lastCheck = now;
                try
                {
                    // The WASAPI streams are created in the MTA. Query fresh endpoint
                    // wrappers on the caller's apartment, never marshal the streams to WPF.
                    var devices = new WindowsOutput();
                    if (_sourceId == null || !devices.IsActive(_sourceId, true) ||
                        (_destId != null && !devices.IsActive(_destId, false)))
                        return "Loa đã bị ngắt kết nối.";
                    if (_lease != null && devices.Current(Role.Multimedia) != _sourceId)
                        return "Bạn đã đổi đầu ra Windows. Umi Mic đã dừng tăng loa.";
                }
                catch (Exception ex) when (ex is COMException or InvalidCastException or InvalidOperationException)
                { return "Không còn kết nối với loa."; }
            }
            return null;
        }
    }

    public void Dispose()
    {
        if (_closing) return;
        _closing = true;
        if (_lease != null) Restored = _lease.Restore();
        _preview?.Dispose();
        if (_capture != null)
        {
            _capture.DataAvailable -= Receive;
            _capture.RecordingStopped -= Stopped;
        }
        if (_sink != null) _sink.PlaybackStopped -= Stopped;
        try { _capture?.Dispose(); } catch (COMException) { }
        try { _sink?.Dispose(); } catch (COMException) { }
        _source?.Dispose(); _dest?.Dispose();
        _buffer.Clear(); _processor.Clear();
        Array.Clear(_in); Array.Clear(_out);
        _measure = null;
    }
}
