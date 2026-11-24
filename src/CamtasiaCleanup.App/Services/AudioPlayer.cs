using CamtasiaCleanup.Engine.Audio;
using NAudio.Wave;

namespace CamtasiaCleanup.App.Services;

/// <summary>Plays a stretch of an in-memory <see cref="AudioBuffer"/> through the default output device.</summary>
public sealed class AudioPlayer : IDisposable
{
    private WaveOutEvent? _out;
    private BufferSource? _source;
    private double _startSeconds;
    private int _sampleRate;
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;

    public bool IsPlaying => _out?.PlaybackState == PlaybackState.Playing;

    /// <summary>Raised on the UI thread when playback reaches the end of its range (not when stopped by the caller).</summary>
    public event EventHandler? Finished;

    /// <summary>Where playback is now, in seconds of the buffer being played.</summary>
    public double PositionSeconds
    {
        get
        {
            if (_out is null || _source is null) return _startSeconds;
            long bytes = _out.GetPosition();
            double played = (double)bytes / (_sampleRate * _source.WaveFormat.Channels * 4);
            return Math.Min(_startSeconds + played, _source.EndSeconds);
        }
    }

    /// <summary>Set CAMTASIA_CLEANUP_NO_AUDIO=1 to make playback a silent no-op (for driving the app on a machine where sound must stay off).</summary>
    private static readonly bool NoAudio = Environment.GetEnvironmentVariable("CAMTASIA_CLEANUP_NO_AUDIO") == "1";

    public void Play(AudioBuffer buffer, double startSeconds, double? endSeconds = null)
    {
        Stop();
        if (NoAudio) { Finished?.Invoke(this, EventArgs.Empty); return; }
        int start = Math.Clamp((int)(startSeconds * buffer.SampleRate), 0, buffer.Length);
        int end = Math.Clamp((int)((endSeconds ?? buffer.DurationSeconds) * buffer.SampleRate), start, buffer.Length);
        if (end - start < 64) { Finished?.Invoke(this, EventArgs.Empty); return; }

        _sampleRate = buffer.SampleRate;
        _startSeconds = start / (double)buffer.SampleRate;
        _source = new BufferSource(buffer, start, end);
        _out = new WaveOutEvent { DesiredLatency = 120, NumberOfBuffers = 3 };
        var stoppedOut = _out;
        _out.PlaybackStopped += (_, _) => _ui?.Post(_ =>
        {
            if (ReferenceEquals(_out, stoppedOut)) { Finished?.Invoke(this, EventArgs.Empty); }
        }, null);
        _out.Init(_source);
        _out.Play();
    }

    public void Stop()
    {
        var old = _out;
        _out = null;
        _source = null;
        if (old is not null)
        {
            try { old.Stop(); } catch (InvalidOperationException) { }
            old.Dispose();
        }
    }

    public void Dispose() => Stop();

    private sealed class BufferSource : ISampleProvider
    {
        private readonly AudioBuffer _buf;
        private int _pos;
        private readonly int _end;

        public BufferSource(AudioBuffer buf, int start, int end)
        {
            _buf = buf; _pos = start; _end = end;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(buf.SampleRate, buf.ChannelCount);
        }

        public WaveFormat WaveFormat { get; }
        public double EndSeconds => (double)_end / _buf.SampleRate;

        public int Read(float[] buffer, int offset, int count)
        {
            int ch = _buf.ChannelCount;
            int frames = Math.Min(count / ch, _end - _pos);
            for (int i = 0; i < frames; i++)
                for (int c = 0; c < ch; c++)
                    buffer[offset + i * ch + c] = _buf.Channels[c][_pos + i];
            _pos += frames;
            return frames * ch;
        }
    }
}
