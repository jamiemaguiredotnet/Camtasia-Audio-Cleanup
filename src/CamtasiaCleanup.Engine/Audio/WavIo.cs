using NAudio.Wave;

namespace CamtasiaCleanup.Engine.Audio;

public static class WavIo
{
    /// <summary>Reads a PCM or float WAV into float channels.</summary>
    public static AudioBuffer Read(string path)
    {
        using var reader = new WaveFileReader(path);
        var provider = reader.ToSampleProvider();
        int channels = reader.WaveFormat.Channels;
        long frames = reader.SampleCount;
        var data = new float[channels][];
        for (int c = 0; c < channels; c++) data[c] = new float[frames];

        var block = new float[4096 * channels];
        long pos = 0;
        int read;
        while ((read = provider.Read(block, 0, block.Length)) > 0)
        {
            int n = read / channels;
            for (int i = 0; i < n; i++)
                for (int c = 0; c < channels; c++)
                    data[c][pos + i] = block[i * channels + c];
            pos += n;
        }
        return new AudioBuffer(reader.WaveFormat.SampleRate, data);
    }

    /// <summary>Writes 16-bit PCM. Samples that came from int16 round-trip bit-exactly.</summary>
    public static void Write(string path, AudioBuffer audio)
    {
        using var writer = new WaveFileWriter(path, new WaveFormat(audio.SampleRate, 16, audio.ChannelCount));
        const int chunk = 8192;
        var bytes = new byte[chunk * audio.ChannelCount * 2];
        for (int start = 0; start < audio.Length; start += chunk)
        {
            int n = Math.Min(chunk, audio.Length - start);
            int o = 0;
            for (int i = 0; i < n; i++)
                for (int c = 0; c < audio.ChannelCount; c++)
                {
                    short s = ToInt16(audio.Channels[c][start + i]);
                    bytes[o++] = (byte)(s & 0xFF);
                    bytes[o++] = (byte)((s >> 8) & 0xFF);
                }
            writer.Write(bytes, 0, o);
        }
    }

    public static short ToInt16(float v)
    {
        double scaled = Math.Round(v * 32768.0, MidpointRounding.AwayFromZero);
        return (short)Math.Clamp(scaled, short.MinValue, short.MaxValue);
    }

    /// <summary>Decodes little-endian interleaved int16 bytes (what ffmpeg's <c>-f s16le</c> pipe delivers).</summary>
    public static AudioBuffer FromS16Interleaved(ReadOnlySpan<byte> bytes, int sampleRate, int channels)
    {
        int frames = bytes.Length / (2 * channels);
        var data = new float[channels][];
        for (int c = 0; c < channels; c++) data[c] = new float[frames];
        for (int i = 0, o = 0; i < frames; i++)
            for (int c = 0; c < channels; c++, o += 2)
                data[c][i] = (short)(bytes[o] | (bytes[o + 1] << 8)) / 32768f;
        return new AudioBuffer(sampleRate, data);
    }
}
