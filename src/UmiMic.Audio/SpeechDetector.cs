using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace UmiMic.Audio;

/// <summary>Streaming Silero VAD, 16 kHz. The app ships the MIT-licensed 16 kHz weights
/// only. The inference path has no runtime dependency on Python, ONNX or cloud services.
/// Weight layout, pinned source and reference values are in tools/prepare-vad.py.</summary>
internal sealed class SpeechDetector
{
    private const int Hop = 512, Context = 64, Fft = 256, Features = 129;
    private static readonly Lazy<Weights> Network = new(() => new Weights());
    private static readonly float[] LowPass = MakeDecimator();
    private readonly Weights _net = Network.Value;
    private readonly float[] _decimation = new float[LowPass.Length + VoiceProcessor.Frame];
    private readonly float[] _wave = new float[Hop + Context * 2];
    private readonly float[] _spectrum = new float[Features * 4];
    private readonly float[] _a = new float[4 * 128], _b = new float[2 * 64];
    private readonly float[] _hidden = new float[128], _cell = new float[128], _gates = new float[512];
    private int _fill;
    public float Probability { get; private set; }
    public int Windows { get; private set; }

    private sealed class Weights
    {
        public readonly float[] Fourier, Input, Recurrence, InputBias, RecurrentBias, Readout;
        public readonly float OutputBias;
        public readonly float[][] Kernel = new float[4][], Bias = new float[4][];
        public Weights()
        {
            using var stream = typeof(SpeechDetector).Assembly.GetManifestResourceStream("UmiMic.Silero16")
                ?? throw new InvalidDataException("Missing speech detection resource");
            using var reader = new BinaryReader(stream);
            if (!reader.ReadBytes(8).AsSpan().SequenceEqual("UMSVAD01"u8) || reader.ReadSingle() != 0)
                throw new InvalidDataException("Unsupported VAD format");
            float[] Read(int count)
            {
                var arr = new float[count];
                stream.ReadExactly(MemoryMarshal.AsBytes(arr.AsSpan()));
                return arr;
            }
            Fourier = Read(258 * Fft);
            int[] widths = [Features,128,64,64,128];
            for (int n = 0; n < 4; n++)
            {
                Kernel[n] = Read(3 * widths[n] * widths[n + 1]);
                Bias[n] = Read(widths[n + 1]);
            }
            Input = Read(512 * 128);
            Recurrence = Read(512 * 128);
            InputBias = Read(512);
            RecurrentBias = Read(512);
            Readout = Read(128);
            OutputBias = reader.ReadSingle();
            if (stream.Position != stream.Length) throw new InvalidDataException("Unexpected VAD weight count");
        }
    }

    private static float[] MakeDecimator()
    {
        // Windowed sinc before 3:1 decimation keeps high keyboard transients out of speech bands.
        const int radius = 24;
        const double cutoff = 7100d / VoiceProcessor.Rate;
        var coeff = new float[radius * 2 + 1];
        double sum = 0;
        for (int i = -radius; i <= radius; i++)
        {
            double sinc = i == 0 ? 2 * cutoff : Math.Sin(2 * Math.PI * i * cutoff) / (Math.PI * i);
            double w = .42 + .5 * Math.Cos(Math.PI * i / radius) + .08 * Math.Cos(2 * Math.PI * i / radius);
            sum += coeff[i + radius] = (float)(sinc * w);
        }
        for (int i = 0; i < coeff.Length; i++) coeff[i] /= (float)sum;
        return coeff;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Dot(ReadOnlySpan<float> x, ReadOnlySpan<float> y)
    {
        var sum = Vector<float>.Zero;
        int i = 0;
        ref float px = ref MemoryMarshal.GetReference(x);
        ref float py = ref MemoryMarshal.GetReference(y);
        for (; i <= x.Length - Vector<float>.Count; i += Vector<float>.Count)
        {
            var a = Vector.LoadUnsafe(ref px, (nuint)i);
            var b = Vector.LoadUnsafe(ref py, (nuint)i);
            sum += a * b;
        }
        float value = Vector.Sum(sum);
        for (; i < x.Length; i++) value += x[i] * y[i];
        return value;
    }

    public float Push48k(ReadOnlySpan<float> frame)
    {
        if (frame.Length != VoiceProcessor.Frame) throw new ArgumentException("Expected 10 ms");
        int history = LowPass.Length - 1;
        frame.CopyTo(_decimation.AsSpan(history));
        for (int i = 2; i < frame.Length; i += 3)
        {
            _wave[Context + _fill++] = Dot(LowPass, _decimation.AsSpan(i, LowPass.Length));
            if (_fill == Hop) Evaluate();
        }
        _decimation.AsSpan(frame.Length, history).CopyTo(_decimation);
        return Probability;
    }

    internal float Predict16k(ReadOnlySpan<float> frame)
    {
        if (_fill != 0 || frame.Length != Hop) throw new ArgumentException("Expected 512 samples at 16 kHz");
        frame.CopyTo(_wave.AsSpan(Context));
        Evaluate();
        return Probability;
    }

    private void Evaluate()
    {
        // Four 256-sample windows with a hop of 128, 64 samples of left context and
        // right reflect padding. The model carries its own complex transform basis.
        for (int j = 0; j < Context; j++) _wave[Context + Hop + j] = _wave[Context + Hop - 2 - j];
        for (int t = 0; t < 4; t++)
        {
            var block = _wave.AsSpan(t * 128, Fft);
            for (int bin = 0; bin < Features; bin++)
            {
                var re = Dot(block, _net.Fourier.AsSpan(bin * Fft, Fft));
                var im = Dot(block, _net.Fourier.AsSpan((bin + Features) * Fft, Fft));
                _spectrum[t * Features + bin] = MathF.Sqrt(re * re + im * im);
            }
        }
        _wave.AsSpan(Hop, Context).CopyTo(_wave);
        _fill = 0;
        Convolve(_spectrum, _a, 0, 4, Features, 1);
        Convolve(_a, _b, 1, 4, 128, 2);
        Convolve(_b, _a, 2, 2, 64, 2);
        Convolve(_a, _b, 3, 1, 64, 1);
        for (int u = 0; u < 512; u++)
        {
            var i = _net.InputBias[u] + Dot(_b, _net.Input.AsSpan(u * 128, 128));
            var h = _net.RecurrentBias[u] + Dot(_hidden, _net.Recurrence.AsSpan(u * 128, 128));
            _gates[u] = i + h;
        }
        for (int j = 0; j < 128; j++)
        {
            var cell = Sigmoid(_gates[128 + j]) * _cell[j] + Sigmoid(_gates[j]) * MathF.Tanh(_gates[256 + j]);
            _cell[j] = cell;
            _hidden[j] = Sigmoid(_gates[384 + j]) * MathF.Tanh(cell);
            _a[j] = MathF.Max(0f, _hidden[j]);
        }
        var result = Sigmoid(_net.OutputBias + Dot(_net.Readout, _a.AsSpan(0, 128)));
        Probability = float.IsFinite(result) ? result : 0f;
        Windows++;
    }

    private void Convolve(float[] input, float[] output, int layer, int width, int channels, int stride)
    {
        var kernel = _net.Kernel[layer];
        var bias = _net.Bias[layer];
        int row = 0;
        for (int t = 0; t < width; t += stride)
        {
            int left = t > 0 ? 0 : 1;
            int right = t + 1 < width ? 3 : 2;
            var source = input.AsSpan((t - 1 + left) * channels, (right - left) * channels);
            for (int n = 0; n < bias.Length; n++)
            {
                var w = kernel.AsSpan((n * 3 + left) * channels, source.Length);
                output[row++] = MathF.Max(0, bias[n] + Dot(source, w));
            }
        }
    }

    private static float Sigmoid(float x) => 1f / (1f + MathF.Exp(-x));

    public void Clear()
    {
        Array.Clear(_decimation);
        Array.Clear(_wave);
        Array.Clear(_spectrum);
        Array.Clear(_a);
        Array.Clear(_b);
        Array.Clear(_hidden);
        Array.Clear(_cell);
        Array.Clear(_gates);
        _fill = Windows = 0;
        Probability = 0;
    }
}
