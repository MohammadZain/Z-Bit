using System.Text.Json;

namespace Zainypix;

internal sealed record RecoveryEntry(Guid Id, string ProjectName, string? OriginalPath, DateTime SavedAt,
    Guid? SessionId = null);

internal sealed class RecoveryStore(string directory) : IDisposable
{
    private const int CurrentVersion = 1;
    private const long MaximumManifestLength = 4 * 1024 * 1024;
    private readonly string manifestPath = Path.Combine(directory, "recovery.json");
    private List<RecoveryEntry> entries = [];
    private bool loaded;
    private Guid sessionId;
    private FileStream? sessionLock;
    private readonly HashSet<Guid> crashedSessions = [];

    public void StartSession()
    {
        if (sessionLock is not null)
            throw new InvalidOperationException("The recovery session is already running.");
        Directory.CreateDirectory(directory);
        foreach (string path in Directory.EnumerateFiles(directory, "session-*.lock"))
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (!Guid.TryParseExact(name["session-".Length..], "N", out Guid id) || id == Guid.Empty)
                continue;
            try
            {
                using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                crashedSessions.Add(id);
            }
            catch (FileNotFoundException) { }
            catch (IOException exception) when ((exception.HResult & 0xFFFF) is 32 or 33) { }
        }
        sessionId = Guid.NewGuid();
        sessionLock = new FileStream(SessionPath(sessionId), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
    }

    public bool IsFromCrashedSession(RecoveryEntry entry) =>
        entry.SessionId is Guid id && crashedSessions.Contains(id);

    public void EndSession()
    {
        if (sessionLock is null) return;
        sessionLock.Dispose();
        sessionLock = null;
        File.Delete(SessionPath(sessionId));
        foreach (Guid id in crashedSessions)
            File.Delete(SessionPath(id));
        crashedSessions.Clear();
    }

    public void Dispose()
    {
        sessionLock?.Dispose();
        sessionLock = null;
    }

    private string SessionPath(Guid id) => Path.Combine(directory, $"session-{id:N}.lock");

    public List<RecoveryEntry> LoadPending()
    {
        if (!File.Exists(manifestPath))
        {
            entries = [];
            loaded = true;
            return [];
        }

        var file = new FileInfo(manifestPath);
        if (file.Length > MaximumManifestLength)
            throw new InvalidDataException("The recovery list exceeds the supported size.");
        using FileStream stream = new(manifestPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        RecoveryData data = JsonSerializer.Deserialize<RecoveryData>(stream)
            ?? throw new InvalidDataException("The recovery list is empty or invalid.");
        if (data.Version != CurrentVersion || data.Entries is null)
            throw new InvalidDataException("The recovery list has an unsupported format.");

        var ids = new HashSet<Guid>();
        foreach (RecoveryEntry? entry in data.Entries)
        {
            if (entry is null || entry.Id == Guid.Empty || string.IsNullOrWhiteSpace(entry.ProjectName) ||
                entry.ProjectName.Length > 100 ||
                (entry.OriginalPath is not null && !Path.IsPathFullyQualified(entry.OriginalPath)) ||
                entry.SavedAt == default || entry.SessionId == Guid.Empty || !ids.Add(entry.Id))
            {
                throw new InvalidDataException("The recovery list contains an invalid entry.");
            }
        }

        entries = data.Entries.Where(entry => File.Exists(GetSnapshotPath(entry.Id))).ToList();
        loaded = true;
        return entries.ToList();
    }

    public string GetSnapshotPath(Guid id) =>
        Path.Combine(directory, $"{id:N}.zbit");

    public void SaveSnapshot(PixelProject project, Guid id)
    {
        EnsureLoaded();
        Directory.CreateDirectory(directory);
        string snapshotPath = GetSnapshotPath(id);
        PixelProjectFile.SaveRecoverySnapshot(project, snapshotPath, File.Exists(snapshotPath));
        entries.RemoveAll(entry => entry.Id == id);
        entries.Add(new RecoveryEntry(id, project.Name, project.FilePath, DateTime.Now,
            sessionLock is null ? null : sessionId));
        SaveManifest();
    }

    public void Remove(Guid id)
    {
        EnsureLoaded();
        string snapshotPath = GetSnapshotPath(id);
        if (File.Exists(snapshotPath))
            File.Delete(snapshotPath);
        entries.RemoveAll(entry => entry.Id == id);
        SaveManifest();
    }

    private void EnsureLoaded()
    {
        if (!loaded)
            LoadPending();
    }

    private void SaveManifest()
    {
        Directory.CreateDirectory(directory);
        AtomicFile.Write(manifestPath, File.Exists(manifestPath), stream =>
            JsonSerializer.Serialize(stream, new RecoveryData(CurrentVersion, entries)));
    }

    private sealed record RecoveryData(int Version, List<RecoveryEntry> Entries);
}
