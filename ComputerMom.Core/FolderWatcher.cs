using System.Collections.Concurrent;
using System.IO;

namespace ComputerMom.Core;

public sealed class FolderWatcher : IDisposable
{
    private readonly FileOrganizer _organizer;
    private readonly Func<IReadOnlyList<FileRule>> _getRules;
    private readonly Action<string> _reportError;
    private readonly Action _reportChange;
    private readonly ConcurrentDictionary<string, byte> _inFlight = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<FileSystemWatcher> _watchers = [];
    private volatile string[] _excludedDirectories = [];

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

    public bool IsWatching => _watchers.Count > 0;

    public void StartSomewhere(string folder)
    {
        if (IsWatching)
            throw new InvalidOperationException("The watcher is already running.");
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            throw new DirectoryNotFoundException($"Select an existing folder before starting: {folder}");

        StartWatchers([Path.GetFullPath(folder)], includeSubdirectories: true);
    }

    public void StartEverywhere(IEnumerable<string>? roots = null)
    {
        if (IsWatching)
            throw new InvalidOperationException("The watcher is already running.");
        var watchRoots = (roots ?? DriveInfo.GetDrives()
                .Where(drive => drive.IsReady &&
                                drive.DriveType is DriveType.Fixed or DriveType.Removable)
                .Select(drive => drive.RootDirectory.FullName))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(Directory.Exists)
            .ToArray();
        if (watchRoots.Length == 0)
            throw new IOException("No ready local drives are available to watch.");
        StartWatchers(watchRoots, includeSubdirectories: true);
    }

    public void SetExcludedDirectories(IEnumerable<string> directories)
    {
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in directories.Where(Directory.Exists))
        {
            var fullPath = Path.GetFullPath(directory);
            if (string.Equals(fullPath, Path.GetPathRoot(fullPath), StringComparison.OrdinalIgnoreCase))
                continue;
            excluded.Add(fullPath.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar);
        }
        _excludedDirectories = excluded.ToArray();
    }

    private void StartWatchers(IEnumerable<string> roots, bool includeSubdirectories)
    {
        try
        {
            foreach (var root in roots)
            {
                var watcher = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = includeSubdirectories,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
                    Filter = "*",
                    InternalBufferSize = 64 * 1024,
                    EnableRaisingEvents = false
                };
                watcher.Created += OnCreated;
                watcher.Error += OnError;
                _watchers.Add(watcher);
            }

            foreach (var watcher in _watchers)
                watcher.EnableRaisingEvents = true;
        }
        catch
        {
            Stop();
            throw;
        }
    }

    public void Stop()
    {
        foreach (var watcher in _watchers)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Created -= OnCreated;
            watcher.Error -= OnError;
            watcher.Dispose();
        }
        _watchers.Clear();
    }

    public void Dispose() => Stop();

    private void OnCreated(object sender, FileSystemEventArgs e) => Queue(e.FullPath);
    private void OnError(object sender, ErrorEventArgs e)
    {
        _reportError($"The watch-folder monitor may have missed file events. Stop and restart watching to retry. {e.GetException().Message}");
    }

    private void Queue(string path)
    {
        if (Directory.Exists(path) ||
            Path.GetFileName(path).StartsWith(".computermom-", StringComparison.OrdinalIgnoreCase) ||
            _excludedDirectories.Any(directory => path.StartsWith(directory, StringComparison.OrdinalIgnoreCase)) ||
            !_inFlight.TryAdd(path, 0))
            return;
        _ = ProcessAsync(path);
    }

    private async Task ProcessAsync(string path)
    {
        try
        {
            var extension = Path.GetExtension(path);
            var rule = _getRules().FirstOrDefault(candidate =>
                string.Equals(FileOrganizer.NormalizeExtension(candidate.Extension), extension, StringComparison.OrdinalIgnoreCase));
            if (rule is null || !await WaitForStableFileAsync(path))
                return;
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
