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
    private readonly string[] _permanentExcludedDirectories;
    private volatile string[] _excludedDirectories = [];
    private string[] _ignoredFolders = [];
    private string[] _onlyTheseFolders = [];
    private FolderFilterMode _folderFilterMode;
    private bool _strictNewFilesOnly = true;
    private DateTime _watchStartedAtUtc;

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
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        _permanentExcludedDirectories =
        [
            _organizer.BackupDirectory,
            string.IsNullOrWhiteSpace(appData) ? string.Empty : Path.Combine(appData, "ComputerMom", "backup")
        ];
        SetExcludedDirectories([]);
    }

    public bool IsWatching => _watchers.Count > 0;
    public bool IsProcessing => !_inFlight.IsEmpty;
    public IReadOnlyList<string> WatchedRoots => _watchers.Select(watcher => watcher.Path).ToArray();

    public void IgnorePath(string path) => _organizer.IgnorePath(path);

    public void Configure(
        bool strictNewFilesOnly,
        FolderFilterMode folderFilterMode,
        IEnumerable<string> folderFilterFolders)
    {
        ArgumentNullException.ThrowIfNull(folderFilterFolders);
        var folders = folderFilterFolders.ToArray();
        Configure(
            strictNewFilesOnly,
            folderFilterMode,
            folderFilterMode == FolderFilterMode.Ignore ? folders : [],
            folderFilterMode == FolderFilterMode.OnlyThese ? folders : []);
    }

    public void Configure(
        bool strictNewFilesOnly,
        FolderFilterMode folderFilterMode,
        IEnumerable<string> ignoredFolders,
        IEnumerable<string> onlyTheseFolders)
    {
        if (IsWatching)
            throw new InvalidOperationException("Stop watching before changing watcher settings.");
        ArgumentNullException.ThrowIfNull(ignoredFolders);
        ArgumentNullException.ThrowIfNull(onlyTheseFolders);
        if (folderFilterMode is not FolderFilterMode.Off and
            not FolderFilterMode.Ignore and not FolderFilterMode.OnlyThese)
            throw new ArgumentOutOfRangeException(nameof(folderFilterMode));

        _strictNewFilesOnly = strictNewFilesOnly;
        _folderFilterMode = folderFilterMode;
        _ignoredFolders = NormalizeFolders(ignoredFolders);
        _onlyTheseFolders = NormalizeFolders(onlyTheseFolders);
    }

    private static string[] NormalizeFolders(IEnumerable<string> folders) =>
        folders
            .Where(folder => !string.IsNullOrWhiteSpace(folder))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public void StartSomewhere(string folder, IEnumerable<string>? additionalFolders = null)
    {
        if (IsWatching)
            throw new InvalidOperationException("The watcher is already running.");
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            throw new DirectoryNotFoundException($"Select an existing folder before starting: {folder}");

        var root = Path.GetFullPath(folder);
        var roots = new[] { root }
            .Concat(additionalFolders ?? [])
            .Where(Directory.Exists)
            .Select(Path.GetFullPath)
            .SelectMany(ExpandNonRootWatchRoots)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (roots.Length == 0)
            throw new IOException("No safe folders are available to watch.");
        ValidateWatcherRoots(roots);
        ValidateFolderFilter();
        StartWatchers(roots, includeSubdirectories: true);
    }

    public void StartEverywhere(IEnumerable<string>? roots = null)
    {
        if (IsWatching)
            throw new InvalidOperationException("The watcher is already running.");
        ValidateFolderFilter();
        var requestedRoots = (_folderFilterMode == FolderFilterMode.OnlyThese
                ? _onlyTheseFolders
                : roots ?? DriveInfo.GetDrives()
                .Where(drive => drive.IsReady &&
                                drive.DriveType is DriveType.Fixed or DriveType.Removable)
                .Select(drive => drive.RootDirectory.FullName))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(Directory.Exists);
        var watchRoots = requestedRoots
            .SelectMany(ExpandNonRootWatchRoots)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(root => !IsExcludedPath(root))
            .ToArray();
        if (watchRoots.Length == 0)
            throw new IOException(
                "No safe folders are available to watch after applying your location filters and protected-folder exclusions.");
        ValidateWatcherRoots(watchRoots);
        StartWatchers(watchRoots, includeSubdirectories: true);
    }

    public void SetExcludedDirectories(IEnumerable<string> directories)
    {
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in _permanentExcludedDirectories.Concat(directories))
        {
            if (string.IsNullOrWhiteSpace(directory))
                continue;
            var fullPath = NormalizePath(directory);
            if (string.Equals(fullPath, Path.GetPathRoot(fullPath), StringComparison.OrdinalIgnoreCase))
                continue;
            excluded.Add(fullPath);
        }
        _excludedDirectories = excluded.ToArray();
    }

    private void StartWatchers(IEnumerable<string> roots, bool includeSubdirectories)
    {
        try
        {
            _watchStartedAtUtc = DateTime.UtcNow;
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
        if (Directory.Exists(path))
            return;
        var fullPath = Path.GetFullPath(path);
        try
        {
            if (_organizer.ShouldIgnore(fullPath) || IsExcludedPath(fullPath) || !PassesFolderFilter(fullPath) ||
                !_inFlight.TryAdd(fullPath, 0))
                return;
            _ = ProcessAsync(fullPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _reportError($"Could not inspect a new file and it was left in place: {exception.Message}");
        }
    }

    private async Task ProcessAsync(string path)
    {
        try
        {
            if (_organizer.ShouldIgnore(path) || IsExcludedPath(path) || !PassesFolderFilter(path))
                return;
            if (!await WaitForStableFileAsync(path))
                return;
            var rule = FindRuleForPath(path);
            if (rule is null)
                return;
            if (_strictNewFilesOnly)
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.CreationTimeUtc < _watchStartedAtUtc.AddSeconds(-2))
                    return;
            }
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

    private void ValidateFolderFilter()
    {
        if (_folderFilterMode == FolderFilterMode.OnlyThese && _onlyTheseFolders.Length == 0)
            throw new InvalidOperationException("Add at least one folder");
    }

    public bool PassesFolderFilter(string filePath)
    {
        if (_folderFilterMode == FolderFilterMode.Off)
            return true;

        var containingFolder = Directory.Exists(filePath) ? filePath : Path.GetDirectoryName(filePath);
        if (containingFolder is null)
            return false;
        var folders = _folderFilterMode == FolderFilterMode.Ignore
            ? _ignoredFolders
            : _onlyTheseFolders;
        var matches = folders
            .Where(Directory.Exists)
            .Any(folder => IsPathWithin(containingFolder, folder));
        return _folderFilterMode == FolderFilterMode.Ignore ? !matches : matches;
    }

    public bool IsExcludedFromProcessing(string filePath) => IsExcludedPath(filePath);

    public FileRule? FindRuleForPath(string path)
    {
        return _getRules().FirstOrDefault(candidate => FileRuleMatcher.RuleMatches(candidate, path));
    }

    private bool IsExcludedPath(string path) =>
        IsRecycleBinPath(path) ||
        _excludedDirectories.Any(directory => IsPathWithin(path, directory));

    private void ValidateWatcherRoots(IEnumerable<string> roots)
    {
        foreach (var root in roots)
        {
            if (IsDriveRoot(root) || IsRecycleBinPath(root) ||
                Directory.Exists(Path.Combine(root, "$Recycle.Bin")) ||
                Directory.Exists(Path.Combine(root, "System Volume Information")) ||
                _permanentExcludedDirectories
                    .Where(directory => !string.IsNullOrWhiteSpace(directory))
                    .Select(NormalizePath)
                    .Any(directory => IsPathWithin(root, directory)))
                throw new InvalidOperationException($"The selected folder cannot be watched: {root}");
        }
    }

    private IEnumerable<string> ExpandNonRootWatchRoots(string root)
    {
        root = Path.GetFullPath(root);
        if (IsExcludedPath(root))
            yield break;
        if (_folderFilterMode == FolderFilterMode.Ignore && !PassesFolderFilter(root))
            yield break;
        if (!TryGetDirectoryAttributes(root, out var rootAttributes) ||
            (rootAttributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0 ||
            _organizer.ShouldIgnore(root))
            yield break;
        var containsRecycleBin = Directory.Exists(Path.Combine(root, "$Recycle.Bin")) ||
                                 Directory.Exists(Path.Combine(root, "System Volume Information"));
        var containsExcludedDirectory = _excludedDirectories.Any(directory =>
            !string.Equals(NormalizePath(directory), NormalizePath(root), StringComparison.OrdinalIgnoreCase) &&
            IsPathWithin(directory, root));
        if (!IsDriveRoot(root) && !containsRecycleBin && !containsExcludedDirectory)
        {
            yield return root;
            yield break;
        }

        IEnumerable<string> directories;
        try
        {
            directories = Directory.EnumerateDirectories(root).ToArray();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            yield break;
        }
        foreach (var directory in directories)
        {
            if (!TryGetDirectoryAttributes(directory, out var attributes) ||
                (attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0 ||
                _organizer.ShouldIgnore(directory))
                continue;
            var name = Path.GetFileName(directory);
            if (!string.Equals(name, "$Recycle.Bin", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(name, "System Volume Information", StringComparison.OrdinalIgnoreCase) &&
                !IsExcludedPath(directory))
            {
                foreach (var safeRoot in ExpandNonRootWatchRoots(directory))
                    yield return safeRoot;
            }
        }
    }

    private static bool TryGetDirectoryAttributes(string path, out FileAttributes attributes)
    {
        try
        {
            attributes = File.GetAttributes(path);
            return (attributes & FileAttributes.Directory) != 0;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            attributes = default;
            return false;
        }
    }

    private static bool IsDriveRoot(string path) =>
        string.Equals(Path.GetFullPath(path), Path.GetPathRoot(Path.GetFullPath(path)), StringComparison.OrdinalIgnoreCase);

    private static bool IsRecycleBinPath(string path) =>
        path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries)
            .Any(segment =>
                string.Equals(segment, "$Recycle.Bin", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(segment, "RECYCLER", StringComparison.OrdinalIgnoreCase));

    private static bool IsPathWithin(string path, string directory)
    {
        var fullPath = Path.GetFullPath(path);
        var fullDirectory = Path.GetFullPath(directory);
        if (string.Equals(fullPath, fullDirectory, StringComparison.OrdinalIgnoreCase))
            return true;
        if (IsDriveRoot(fullDirectory))
            return fullPath.StartsWith(fullDirectory, StringComparison.OrdinalIgnoreCase);

        var normalizedPath = NormalizePath(fullPath);
        var normalizedDirectory = NormalizePath(fullDirectory);
        if (string.Equals(normalizedPath, normalizedDirectory, StringComparison.OrdinalIgnoreCase))
            return true;
        var prefix = Path.EndsInDirectorySeparator(normalizedDirectory)
            ? normalizedDirectory
            : normalizedDirectory + Path.DirectorySeparatorChar;
        return normalizedPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizePath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var root = Path.GetPathRoot(fullPath);
        return string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase)
            ? fullPath
            : Path.TrimEndingDirectorySeparator(fullPath);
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
