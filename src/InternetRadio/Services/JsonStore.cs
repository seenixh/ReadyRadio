using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InternetRadio.Services;

/// <summary>
/// Reads and saves the app's files: the stations, settings, liked songs and so on. A file that can't be read is never lost:
/// it's kept under another name, and its backup from the last time it was fine takes its place.
/// </summary>
public static class JsonStore
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly JsonSerializerOptions IndentedOptions = new(Options) { WriteIndented = true };

    // The copy of a file kept beside it, from the last time it was known to be good
    public const string BackupSuffix = ".bak";

    // A backup older than this is renewed as the file is saved (it's renewed at every start too)
    private static readonly TimeSpan BackupAge = TimeSpan.FromHours(24);

    // How often a file another program is using is tried, and how long apart
    private const int ReadTries = 6;
    private static readonly TimeSpan ReadPause = TimeSpan.FromMilliseconds(150);

    // The files that are there but couldn't be read or set aside: saving mustn't write over them
    private static readonly HashSet<string> Unread = new(StringComparer.OrdinalIgnoreCase);

    private static readonly List<(string Path, bool FromBackup)> Lost = new();

    /// <summary>The files that couldn't be read since the app started, and whether their backup was used instead.</summary>
    public static IReadOnlyList<(string Path, bool FromBackup)> Problems
    {
        get { lock (Lost) return Lost.ToList(); }
    }

    /// <summary>
    /// Reads a file, or returns null when there isn't one. One that another program is using is tried for about a
    /// second. One that still can't be read, or is damaged, is set aside (never written over), and its backup is read.
    /// </summary>
    public static T? Load<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        try
        {
            if (Read<T>(path) is { } data)
            {
                Backup(path);
                return data;
            }
            Log.Error($"Could not read {path}: there's nothing in it");
        }
        catch (Exception ex)
        {
            Log.Error($"Could not read {path}", ex);
        }

        bool aside = SetAside(path);
        T? backup = null;
        try
        {
            if (File.Exists(path + BackupSuffix)) backup = Read<T>(path + BackupSuffix);
        }
        catch (Exception ex)
        {
            Log.Error($"Could not read its backup either", ex);
        }
        if (backup != null)
        {
            Log.Info($"Using the backup of {Path.GetFileName(path)}, from {File.GetLastWriteTime(path + BackupSuffix):yyyy-MM-dd HH:mm}");
            // In its place straight away: the app may be cut off before it saves
            if (aside) try { File.Copy(path + BackupSuffix, path); } catch (Exception ex) { Log.Error("Couldn't put the backup in place", ex); }
        }
        lock (Lost) Lost.Add((path, backup != null));
        return backup;
    }

    private static T? Read<T>(string path) where T : class
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return JsonSerializer.Deserialize<T>(stream, Options);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < ReadTries)
            {
                Thread.Sleep(ReadPause);
            }
        }
    }

    private static void Backup(string path)
    {
        try { File.Copy(path, path + BackupSuffix, true); }
        catch (Exception ex) { Log.Info($"Couldn't keep a backup of {Path.GetFileName(path)}: {ex.Message}"); }
    }

    // Moves a file that couldn't be read out of the way, under a name of its own; one that can't be moved now is moved
    // before it's saved
    private static bool SetAside(string path)
    {
        try
        {
            if (File.Exists(path)) File.Move(path, $"{path}.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}", true);
            lock (Unread) Unread.Remove(path);
            return true;
        }
        catch
        {
            lock (Unread) Unread.Add(path);
            return false;
        }
    }

    /// <summary>
    /// Writes to a temp file first, all the way to the disk, then swaps it in, so a crash or a power cut never leaves a
    /// half-written file.
    /// </summary>
    public static void Save<T>(string path, T data, bool indented = false) =>
        SaveBytes(path, JsonSerializer.SerializeToUtf8Bytes(data, indented ? IndentedOptions : Options));

    /// <summary>What <see cref="Save"/> writes, to be written later (by <see cref="SaveBytes"/>) or on another thread.</summary>
    public static byte[] ToBytes<T>(T data, bool indented = false) => JsonSerializer.SerializeToUtf8Bytes(data, indented ? IndentedOptions : Options);

    public static void SaveBytes(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        bool unread;
        lock (Unread) unread = Unread.Contains(path);
        if (unread && !SetAside(path)) throw new IOException($"{Path.GetFileName(path)} couldn't be read when the app started, and it's still in use, so it wasn't written over.");
        var tmp = path + ".tmp";
        using (var stream = File.Create(tmp))
        {
            stream.Write(data);
            stream.Flush(flushToDisk: true);
        }
        var backup = new FileInfo(path + BackupSuffix);
        if (File.Exists(path) && (!backup.Exists || DateTime.UtcNow - backup.LastWriteTimeUtc > BackupAge)) Backup(path);
        File.Move(tmp, path, true);
        if (!File.Exists(backup.FullName)) Backup(path);
    }
}
