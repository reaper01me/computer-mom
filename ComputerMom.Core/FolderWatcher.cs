using System.Collections.Concurrent;

namespace ComputerMom.Core;

public sealed class FolderWatcher : IDisposable
{
    private readonly FileOrganizer _organizer;
    private readonly Func<IReadOnlyList<FileRule>> _getRules;
    private readonly Action<string> _reportError;
    private readonly Action _reportChange;
    private readonly ConcurrentDictionary<string, byte> _inFlight = new(StringComparer.OrdinalIgnoreCase);
    private FileSystemWatcher? _watcher;

    public FolderWatcher(
        FileOrganizer organizer,
        Func<IReadOnlyList<FileRule>> getRules,
        Action<string> reportError,
        Action reportChange)
    {
        _organizer = organizer;
        _getRules = getRules;
        _reportError = reportError;
        _reportChange = reportChange;
    }

    public bool IsWatching => _watcher is not null;

    public void Start(string folder)
    {
        if (_watcher is not null)
            throw new InvalidOperationException("The watcher is already running.");
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            throw new DirectoryNotFoundException($"Select an existing watch folder before starting: {folder}");

        var watcher = new FileSystemWatcher(folder)
        {
            IncludeSubdirectories = false,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
            Filter = "*",
            EnableRaisingEvents = false
        };
        watcher.Created += OnCreated;
        watcher.Changed += OnCreated;
        watcher.Renamed += OnRenamed;
        watcher.Error += OnError;
        watcher.EnableRaisingEvents = true;
        _watcher = watcher;
    }

    public void Stop()
    {
        var watcher = _watcher;
        _watcher = null;
        if (watcher is null)
            return;
        watcher.EnableRaisingEvents = false;
        watcher.Created -= OnCreated;
        watcher.Changed -= OnCreated;
        watcher.Renamed -= OnRenamed;
        watcher.Error -= OnError;
        watcher.Dispose();
    }

    public void Dispose() => Stop();

    private void OnCreated(object sender, FileSystemEventArgs e) => Queue(e.FullPath);
    private void OnRenamed(object sender, RenamedEventArgs e) => Queue(e.FullPath);

    private void OnError(object sender, ErrorEventArgs e)
    {
        _reportError($"The watch-folder monitor may have missed file events. Stop and restart watching to retry. {e.GetException().Message}");
    }

    private void Queue(string path)
    {
        if (Directory.Exists(path) ||
            Path.GetFileName(path).StartsWith(".computermom-", StringComparison.OrdinalIgnoreCase) ||
            !_inFlight.TryAdd(path, 0))
            return;
        _ = ProcessAsync(path);
    }

    private async Task ProcessAsync(string path)
    {
        try
        {
            if (!await WaitForStableFileAsync(path))
                return;
            var extension = Path.GetExtension(path);
            var rule = _getRules().FirstOrDefault(candidate =>
                string.Equals(FileOrganizer.NormalizeExtension(candidate.Extension), extension, StringComparison.OrdinalIgnoreCase));
            if (rule is not null)
                await _organizer.MoveAsync(path, rule);
            _reportChange();
        }
        catch (FileNotFoundException)
        {
        }
        catch (Exception exception)
        {
            _reportError(exception.Message);
        }
        finally
        {
            _inFlight.TryRemove(path, out _);
        }
    }

    private static async Task<bool> WaitForStableFileAsync(string path)
    {
        long previousLength = -1;
        for (var attempt = 0; attempt < 480; attempt++)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                    return false;
                var length = info.Length;
                if (length == previousLength)
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
                    return true;
                }
                previousLength = length;
            }
            catch (IOException)
            {
            }
            await Task.Delay(250);
        }
        throw new IOException($"The file remained busy or kept changing and was not moved: {path}");
    }
}
