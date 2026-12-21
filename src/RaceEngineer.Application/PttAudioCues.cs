using System.Text;

namespace RaceEngineer.Application;

public enum PttAudioCue
{
    Listening,
    Processing,
    Error
}

/// <summary>Creates short, dependency-free PCM cues for eyes-free PTT feedback.</summary>
public static class PttAudioCueFactory
{
    private const int SampleRate = 16000;
    private const double Volume = .16;

    public static byte[] CreateWave(PttAudioCue cue)
    {
        var pattern = cue switch
        {
            PttAudioCue.Listening => new[] { new Tone(880, 55), new Tone(0, 25) },
            PttAudioCue.Processing => new[] { new Tone(660, 45), new Tone(0, 22), new Tone(440, 65), new Tone(0, 20) },
            PttAudioCue.Error => new[] { new Tone(220, 90), new Tone(0, 45), new Tone(220, 90), new Tone(0, 20) },
            _ => throw new ArgumentOutOfRangeException(nameof(cue))
        };
        var samples = pattern.Sum(item => MillisecondsToSamples(item.DurationMilliseconds));
        using var stream = new MemoryStream(44 + samples * sizeof(short));
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + samples * sizeof(short));
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(SampleRate);
        writer.Write(SampleRate * sizeof(short));
        writer.Write((short)sizeof(short));
        writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(samples * sizeof(short));

        foreach (var tone in pattern) WriteTone(writer, tone);
        writer.Flush();
        return stream.ToArray();
    }

    private static void WriteTone(BinaryWriter writer, Tone tone)
    {
        var count = MillisecondsToSamples(tone.DurationMilliseconds);
        var fade = Math.Min(MillisecondsToSamples(6), count / 2);
        for (var sample = 0; sample < count; sample++)
        {
            var envelope = tone.FrequencyHz <= 0 ? 0 : Math.Min(1d, Math.Min(sample + 1, count - sample) / (double)Math.Max(1, fade));
            var value = tone.FrequencyHz <= 0
                ? 0
                : Math.Sin(2 * Math.PI * tone.FrequencyHz * sample / SampleRate) * Volume * envelope;
            writer.Write((short)Math.Round(value * short.MaxValue));
        }
    }

    private static int MillisecondsToSamples(int milliseconds) =>
        (int)Math.Round(SampleRate * milliseconds / 1000d);

    private readonly record struct Tone(double FrequencyHz, int DurationMilliseconds);
}
