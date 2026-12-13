using System.Globalization;
using System.IO;
using System.Windows.Controls;

namespace NaPovtore;

// Keep the low end reachable with a mouse on a short track. Position is a
// screen scale only. Playback, display and saved levels use actual percentages.
public sealed class VolumeSlider : Slider
{
    internal const double Initial = 0.5;

    static double Position(double percent) => percent switch
    {
        <= 0.1 => percent * 100,
        <= 1 => 10 + (percent - 0.1) * 10,
        <= 10 => 19 + (percent - 1),
        <= 100 => 28 + (percent - 10) / 2,
        _ => 73 + (percent - 100) / 5
    };

    static double Level(double pos) => Math.Round(pos switch
    {
        <= 10 => pos / 100,
        <= 19 => 0.1 + (pos - 10) / 10,
        <= 28 => 1 + (pos - 19),
        <= 73 => 10 + (pos - 28) * 2,
        _ => 100 + (pos - 73) * 5
    }, 2);

    internal double Percent
    {
        get => Level(Value);
        set => Value = Math.Clamp(Position(value), Minimum, Maximum);
    }

    internal double Limit
    {
        get => Level(Maximum);
        set => Maximum = Position(value);
    }

    internal void Step(int direction)
    {
        if (direction == 0) return;
        // Below 10%, move by one tick, including across the 1% and 0.1% marks.
        if (Percent < 10 || (Percent == 10 && direction < 0))
            Value = Math.Max(0, Math.Round(Value) + Math.Sign(direction));
        else
            Percent = Math.Max(10, Percent + Math.Sign(direction) * 5);
    }

    const string Settings = "studio-volume-precise.txt";

    internal static double ReadLevel(string directory)
    {
        try
        {
            foreach (string file in new[] { Settings, "studio-volume.txt", "volume.txt" })
            {
                string path = Path.Combine(directory, file);
                if (!File.Exists(path)) continue;
                if (double.TryParse(File.ReadAllText(path), NumberStyles.Float, CultureInfo.InvariantCulture,
                    out double value) && double.IsFinite(value))
                {
                    // Older players only had whole percentages. Start quietly on
                    // migration, preserve mute, then remember the user's exact choice.
                    return Math.Clamp(value, 0, file == Settings ? LoopSource.MaxGain * 100 : Initial);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return Initial;
    }

    internal void SaveLevel(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, Settings), Percent.ToString("0.##", CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
