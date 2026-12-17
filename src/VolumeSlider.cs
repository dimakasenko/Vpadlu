using System.Globalization;
using System.IO;
using System.Windows.Controls;

namespace NaPovtore;

// Keep the low end reachable with a mouse on a short track. Position is a
// screen scale only. Playback, display and saved levels use actual percentages.
public sealed class VolumeSlider : Slider
{
    internal const double Initial = 0.5;

    internal double Percent
    {
        get => RustCore.VolumePercent(Value);
        set => Value = Math.Clamp(RustCore.VolumePosition(value), Minimum, Maximum);
    }

    internal double Limit
    {
        get => RustCore.VolumePercent(Maximum);
        set => Maximum = RustCore.VolumePosition(value);
    }

    internal void Step(int direction)
    {
        if (direction != 0) Value = Math.Clamp(RustCore.VolumeStep(Value,direction),Minimum,Maximum);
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
            RustCore.SaveText(Path.Combine(directory, Settings), Percent.ToString("0.##", CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
