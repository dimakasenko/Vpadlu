using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace NaPovtore;

public partial class MainWindow
{
    string SavedFilesPath => Path.Combine(folder, "local-tracks.json");

    static SongItem LocalTrack(string path) => new()
    {
        Link = path,
        FilePath = path,
        Name = Path.GetFileNameWithoutExtension(path),
        Artist = Path.GetFileName(Path.GetDirectoryName(path)) ?? "На компьютере"
    };

    static readonly StringComparer FilePathComparer = StringComparer.OrdinalIgnoreCase;

    List<string> ReadSavedFiles()
    {
        try
        {
            return (JsonSerializer.Deserialize<string[]>(File.ReadAllText(SavedFilesPath)) ?? [])
                .Where(path => !string.IsNullOrWhiteSpace(path) &&
                    Path.IsPathFullyQualified(path) && Supported(path))
                .Distinct(FilePathComparer)
                .ToList();
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
    }

    static bool StorageError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or JsonException or TimeoutException;

    void RestoreFiles()
    {
        try { files.AddRange(ReadSavedFiles().Select(LocalTrack)); }
        catch (Exception ex) when (StorageError(ex))
        {
            Loaded += (_, _) => Notify("Не удалось прочитать сохранённый список файлов.");
        }
    }

    void UpdateSavedFiles(IEnumerable<string> additions, string? removal = null)
    {
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(SavedFilesPath.ToUpperInvariant())));
        using var access = new Mutex(false, $"Local\\NaPovtoreFiles-{key}");
        try
        {
            if (!access.WaitOne(TimeSpan.FromMilliseconds(350))) throw new TimeoutException();
        }
        catch (AbandonedMutexException) { }
        string temporary = SavedFilesPath + ".tmp";
        try
        {
            var saved = ReadSavedFiles();
            if (removal != null) saved.RemoveAll(path => FilePathComparer.Equals(path, removal));
            saved = saved.Concat(additions).Distinct(FilePathComparer).ToList();
            Directory.CreateDirectory(folder);
            File.WriteAllText(temporary, JsonSerializer.Serialize(saved));
            File.Move(temporary, SavedFilesPath, overwrite: true);
        }
        finally { access.ReleaseMutex(); }
    }

    internal void RemoveLocalTrack(SongItem item)
    {
        if (item.FilePath == null) return;
        try { UpdateSavedFiles([], item.FilePath); }
        catch (Exception ex) when (StorageError(ex))
        {
            Notify("Не удалось обновить сохранённый список файлов.");
            return;
        }
        files.Remove(item);
        queue.Remove(item);
        if (tab == "Queue") ShowQueue();
        if (tab == "Files") SetRows(files, keepPosition: true);
        UpdateButtons();
    }

    void SavedFileMenuOpening(object sender, ContextMenuEventArgs e)
    {
        e.Handled = sender is not FrameworkElement { DataContext: SongItem { FilePath: not null } };
    }

    void RemoveSavedFile(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { PlacementTarget: FrameworkElement row } }
            && row.DataContext is SongItem item)
            RemoveLocalTrack(item);
    }
}
