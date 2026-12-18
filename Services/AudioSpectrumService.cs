using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Z407Control.Services;

/// <summary>Fotograma suavizado del espectro de la salida de audio de Windows.</summary>
public sealed record SpectrumFrame(
    float[] Bands,
    float Bass,
    float Mid,
    float High,
    float Energy,
    bool Active);

/// <summary>
/// Captura el audio que Windows está reproduciendo en la salida predeterminada
/// mediante WASAPI loopback (NAudio) y calcula un espectro de 12 bandas con FFT.
/// No graba a disco ni envía nada: solo alimenta el visualizador de la UI.
/// </summary>
public sealed class AudioSpectrumService : IDisposable
{
    public const int BandCount = 12;

    private const int FftSize = 2048;
    private const int HopSize = 1024;
    private const double MinFreq = 42.0;
    private const double MaxFreq = 14000.0;

    private readonly object _gate = new();
    private readonly float[] _window = new float[FftSize];
    private readonly float[] _re = new float[FftSize];
    private readonly float[] _im = new float[FftSize];
    private readonly float[] _work = new float[FftSize];
    private readonly float[] _bandEdges = new float[BandCount + 1];
    private readonly float[] _rawBands = new float[BandCount];
    private readonly float[] _smoothBands = new float[BandCount];
    private readonly List<float> _pending = new(FftSize * 3);

    private WasapiRecorder? _capture;
    private int _fmtChannels = 2;
    private int _fmtBits = 32;
    private DateTime _lastStartAttempt = DateTime.MinValue;
    private DateTime _lastDataAt = DateTime.MinValue;
    private DateTime _lastSampleAt = DateTime.MinValue;
    private float _rawBass, _rawMid, _rawHigh, _rawEnergy;
    private float _smoothBass, _smoothMid, _smoothHigh, _smoothEnergy;
    private int _sampleRate = 48000;
    private bool _disposed;

    public string FormatInfo { get; private set; } = string.Empty;

    public bool IsCapturing
    {
        get { lock (_gate) return _capture is not null; }
    }

    public AudioSpectrumService()
    {
        for (int i = 0; i < FftSize; i++)
            _window[i] = 0.5f * (1f - (float)Math.Cos(2 * Math.PI * i / (FftSize - 1)));
        for (int b = 0; b <= BandCount; b++)
            _bandEdges[b] = (float)(MinFreq * Math.Pow(MaxFreq / MinFreq, b / (double)BandCount));
    }

    /// <summary>Arranca la captura loopback si no está activa (con throttle ante fallos).</summary>
    public void EnsureRunning()
    {
        if (_disposed)
            return;

        lock (_gate)
        {
            if (_capture is not null)
                return;
            if ((DateTime.UtcNow - _lastStartAttempt).TotalMilliseconds < 1200)
                return;
            _lastStartAttempt = DateTime.UtcNow;
        }

        WasapiRecorder? capture = null;
        try
        {
            capture = new WasapiRecorderBuilder()
                .WithLoopbackCapture()
                .Build();
            var fmt = capture.WaveFormat;
            _sampleRate = fmt.SampleRate > 0 ? fmt.SampleRate : 48000;
            _fmtChannels = Math.Max(1, fmt.Channels);
            _fmtBits = fmt.BitsPerSample > 0 ? fmt.BitsPerSample : 32;
            FormatInfo = $"{fmt.Encoding} {fmt.BitsPerSample}bit {fmt.SampleRate}Hz {fmt.Channels}ch";

            capture.DataAvailable += OnDataAvailable;
            capture.RecordingStopped += OnRecordingStopped;
            capture.StartRecording();

            lock (_gate)
            {
                if (_disposed)
                {
                    capture.DataAvailable -= OnDataAvailable;
                    capture.RecordingStopped -= OnRecordingStopped;
                    try { capture.StopRecording(); } catch { }
                    capture.Dispose();
                    return;
                }
                _capture = capture;
                _pending.Clear();
            }
        }
        catch (Exception ex)
        {
            FormatInfo = $"error: {ex.Message}";
            try { capture?.Dispose(); } catch { }
        }
    }

    /// <summary>Reinicia la captura (p. ej. si cambia la salida predeterminada de Windows).</summary>
    public void Restart()
    {
        if (_disposed)
            return;
        StopCapture();
        lock (_gate)
        {
            _pending.Clear();
            Array.Clear(_rawBands, 0, BandCount);
            _rawBass = _rawMid = _rawHigh = _rawEnergy = 0f;
            _lastDataAt = DateTime.MinValue;
        }
        _lastStartAttempt = DateTime.MinValue;
        EnsureRunning();
    }

    private void StopCapture()
    {
        WasapiRecorder? cap;
        lock (_gate)
        {
            cap = _capture;
            _capture = null;
            if (cap is not null)
            {
                cap.DataAvailable -= OnDataAvailable;
                cap.RecordingStopped -= OnRecordingStopped;
            }
        }
        if (cap is not null)
        {
            try { cap.StopRecording(); } catch { }
            try { cap.Dispose(); } catch { }
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (sender is not WasapiRecorder cap)
            return;

        cap.DataAvailable -= OnDataAvailable;
        cap.RecordingStopped -= OnRecordingStopped;
        lock (_gate)
        {
            if (ReferenceEquals(_capture, cap))
                _capture = null;
        }
        try { cap.Dispose(); } catch { }
    }

    private void OnDataAvailable(
        ReadOnlySpan<byte> buffer,
        AudioClientBufferFlags flags,
        long devicePosition,
        long qpcPosition)
    {
        if (_disposed || buffer.Length <= 0)
            return;

        int channels = _fmtChannels;
        int bits = _fmtBits;
        int bytesPerSample = bits / 8;
        if (bytesPerSample <= 0)
            return;
        int block = channels * bytesPerSample;
        if (block <= 0)
            return;

        // El loopback de WASAPI entrega el mix de Windows (típicamente float32).
        bool isFloat = bits == 32;

        lock (_gate)
        {
            if (_disposed)
                return;

            _lastDataAt = DateTime.UtcNow;
            int off = 0;
            while (off + block <= buffer.Length)
            {
                float sum = 0f;
                for (int ch = 0; ch < channels; ch++)
                {
                    int o = off + ch * bytesPerSample;
                    float sample;
                    if (isFloat)
                        sample = BitConverter.ToSingle(buffer.Slice(o, 4));
                    else if (bits == 16)
                        sample = BitConverter.ToInt16(buffer.Slice(o, 2)) / 32768f;
                    else if (bits == 24)
                    {
                        int v = buffer[o] | (buffer[o + 1] << 8) | ((sbyte)buffer[o + 2] << 16);
                        sample = v / 8388608f;
                    }
                    else
                        sample = 0f;
                    sum += sample;
                }
                _pending.Add(sum / channels);
                off += block;
            }

            if (_pending.Count > FftSize * 6)
                _pending.RemoveRange(0, _pending.Count - FftSize * 2);

            while (_pending.Count >= FftSize)
            {
                _pending.CopyTo(0, _work, 0, FftSize);
                _pending.RemoveRange(0, HopSize);
                ProcessFrameLocked();
            }
        }
    }

    private void ProcessFrameLocked()
    {
        double sumSq = 0;
        for (int i = 0; i < FftSize; i++)
            sumSq += _work[i] * _work[i];
        float rms = (float)Math.Sqrt(sumSq / FftSize);

        for (int i = 0; i < FftSize; i++)
        {
            _re[i] = _work[i] * _window[i];
            _im[i] = 0f;
        }
        Fft(_re, _im, FftSize);

        int half = FftSize / 2;
        double binHz = _sampleRate / (double)FftSize;
        double scale = 2.0 / FftSize;

        for (int b = 0; b < BandCount; b++)
        {
            int k0 = Math.Max(1, (int)Math.Floor(_bandEdges[b] / binHz));
            int k1 = Math.Min(half - 1, (int)Math.Ceiling(_bandEdges[b + 1] / binHz) - 1);
            if (k1 < k0)
                k1 = k0;

            double peak = 0;
            double sum = 0;
            int count = 0;
            for (int k = k0; k <= k1; k++)
            {
                double mag = Math.Sqrt(_re[k] * _re[k] + _im[k] * _im[k]) * scale;
                if (mag > peak) peak = mag;
                sum += mag;
                count++;
            }

            // 70 % pico + 30 % media: define bien los golpes sin perder cuerpo.
            double magBand = count > 0 ? 0.7 * peak + 0.3 * (sum / count) : 0;
            double db = 20 * Math.Log10(magBand + 1e-9);
            double norm = Math.Clamp((db + 62.0) / 46.0, 0.0, 1.0);
            _rawBands[b] = (float)Math.Pow(norm, 0.75);
        }

        _rawBass = (_rawBands[0] + _rawBands[1] + _rawBands[2]) / 3f;
        _rawMid = (_rawBands[3] + _rawBands[4] + _rawBands[5] + _rawBands[6]) / 4f;
        _rawHigh = (_rawBands[7] + _rawBands[8] + _rawBands[9] + _rawBands[10] + _rawBands[11]) / 5f;

        double rmsDb = 20 * Math.Log10(rms + 1e-9);
        _rawEnergy = (float)Math.Pow(Math.Clamp((rmsDb + 50.0) / 38.0, 0.0, 1.0), 0.8);
    }

    private static void Fft(float[] re, float[] im, int n)
    {
        int j = 0;
        for (int i = 1; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
                j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }

        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = -2 * Math.PI / len;
            float wLenRe = (float)Math.Cos(ang);
            float wLenIm = (float)Math.Sin(ang);
            int halfLen = len >> 1;
            for (int i = 0; i < n; i += len)
            {
                float wRe = 1f, wIm = 0f;
                for (int k = 0; k < halfLen; k++)
                {
                    int u = i + k;
                    int v = u + halfLen;
                    float vr = re[v] * wRe - im[v] * wIm;
                    float vi = re[v] * wIm + im[v] * wRe;
                    re[v] = re[u] - vr;
                    im[v] = im[u] - vi;
                    re[u] += vr;
                    im[u] += vi;
                    float nextRe = wRe * wLenRe - wIm * wLenIm;
                    wIm = wRe * wLenIm + wIm * wLenRe;
                    wRe = nextRe;
                }
            }
        }
    }

    /// <summary>
    /// Devuelve el fotograma suavizado para la UI: ataque rápido, caída exponencial
    /// y relajación a cero si el audio dejó de sonar.
    /// </summary>
    public SpectrumFrame SampleFrame()
    {
        var bands = new float[BandCount];
        float bass, mid, high, energy;

        lock (_gate)
        {
            var now = DateTime.UtcNow;
            double dt = _lastSampleAt == DateTime.MinValue
                ? 0.033
                : Math.Clamp((now - _lastSampleAt).TotalSeconds, 0.001, 0.2);
            _lastSampleAt = now;

            bool live = !_disposed && (now - _lastDataAt).TotalSeconds < 0.35;
            float attack = (float)(1.0 - Math.Exp(-dt / 0.035));
            float release = (float)Math.Exp(-dt / 0.22);

            for (int i = 0; i < BandCount; i++)
            {
                float target = live ? _rawBands[i] : 0f;
                bands[i] = Smooth(ref _smoothBands[i], target, attack, release);
            }
            bass = Smooth(ref _smoothBass, live ? _rawBass : 0f, attack, release);
            mid = Smooth(ref _smoothMid, live ? _rawMid : 0f, attack, release);
            high = Smooth(ref _smoothHigh, live ? _rawHigh : 0f, attack, release);
            energy = Smooth(ref _smoothEnergy, live ? _rawEnergy : 0f, attack, release);
        }

        return new SpectrumFrame(bands, bass, mid, high, energy, energy > 0.03f);
    }

    private static float Smooth(ref float current, float target, float attack, float release)
    {
        if (target >= current)
            current += (target - current) * attack;
        else
            current = target + (current - target) * release;
        return current;
    }

    /// <summary>Diagnóstico para --spectrum: formato, captura y niveles durante ~2 s.</summary>
    public static async Task<string> ProbeAsync()
    {
        using var service = new AudioSpectrumService();
        service.EnsureRunning();
        await Task.Delay(1100);

        var sb = new StringBuilder();
        sb.AppendLine($"format={service.FormatInfo}");
        sb.AppendLine($"capturing={service.IsCapturing}");

        var max = new float[BandCount];
        float maxBass = 0, maxMid = 0, maxHigh = 0, maxEnergy = 0;
        for (int i = 0; i < 60; i++)
        {
            await Task.Delay(33);
            var frame = service.SampleFrame();
            for (int b = 0; b < BandCount; b++)
                if (frame.Bands[b] > max[b]) max[b] = frame.Bands[b];
            maxBass = Math.Max(maxBass, frame.Bass);
            maxMid = Math.Max(maxMid, frame.Mid);
            maxHigh = Math.Max(maxHigh, frame.High);
            maxEnergy = Math.Max(maxEnergy, frame.Energy);

            if (i == 30 || i == 45 || i == 59)
            {
                sb.AppendLine($"frame{i}: bass={frame.Bass:0.000} mid={frame.Mid:0.000} high={frame.High:0.000} " +
                              $"energy={frame.Energy:0.000} bands=[{string.Join(" ", Array.ConvertAll(frame.Bands, v => v.ToString("0.00")))}]");
            }
        }

        sb.AppendLine($"max: bass={maxBass:0.000} mid={maxMid:0.000} high={maxHigh:0.000} energy={maxEnergy:0.000} " +
                      $"bands=[{string.Join(" ", Array.ConvertAll(max, v => v.ToString("0.00")))}]");
        return sb.ToString();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        lock (_gate)
            _disposed = true;
        StopCapture();
    }
}
