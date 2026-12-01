using System.Collections.Concurrent;
using System.Globalization;

namespace ComputerMom.Core;

public sealed class FileOrganizer(LocalStateStore store)
{
    private readonly LocalStateStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly ConcurrentDictionary<string, byte> _undoIgnoredPaths = new(StringComparer.OrdinalIgnoreCase);

    public string BackupDirectory => _store.BackupDirectory;

    public void IgnorePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _undoIgnoredPaths.TryAdd(Path.GetFullPath(path), 0);
    }

    public bool ShouldIgnore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        var appDataDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var roamingBackupDirectory = string.IsNullOrWhiteSpace(appDataDirectory)
            ? null
            : Path.Combine(appDataDirectory, "ComputerMom", "backup");
        if (ContainsProtectedDirectory(fullPath) ||
            _undoIgnoredPaths.ContainsKey(fullPath) ||
            Path.GetExtension(fullPath) is { } extension &&
            (extension.Equals(".crdownload", StringComparison.OrdinalIgnoreCase) ||
             extension.Equals(".part", StringComparison.OrdinalIgnoreCase) ||
             extension.Equals(".tmp", StringComparison.OrdinalIgnoreCase) ||
             extension.Equals(".download", StringComparison.OrdinalIgnoreCase)) ||
            IsWithin(fullPath, BackupDirectory) ||
            (roamingBackupDirectory is not null && IsWithin(fullPath, roamingBackupDirectory)))
            return true;

        if (!File.Exists(fullPath))
        {
            if (Directory.Exists(fullPath) && HasProtectedAttributes(fullPath))
                return true;
        }
        else if (HasProtectedAttributes(fullPath))
        {
            return true;
        }

        return false;
    }

    private static bool ContainsProtectedDirectory(string path) =>
        path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries)
            .Any(segment =>
                segment.Equals("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase) ||
                segment.Equals("RECYCLER", StringComparison.OrdinalIgnoreCase) ||
                segment.Equals("SYSTEM VOLUME INFORMATION", StringComparison.OrdinalIgnoreCase) ||
                segment.Equals("RECOVERY", StringComparison.OrdinalIgnoreCase) ||
                segment.Equals("$WINREAGENT", StringComparison.OrdinalIgnoreCase) ||
                segment.Equals("WINDOWSIMAGEBACKUP", StringComparison.OrdinalIgnoreCase) ||
                segment.Equals("BACKUP", StringComparison.OrdinalIgnoreCase) ||
                segment.Equals("BACKUPS", StringComparison.OrdinalIgnoreCase));

    private static bool HasProtectedAttributes(string path) =>
        (File.GetAttributes(path) &
         (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0;

    public async Task<MoveResult> MoveAsync(
        string sourcePath,
        FileRule rule,
        CancellationToken cancellationToken = default,
        Guid? batchId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentNullException.ThrowIfNull(rule);

        sourcePath = Path.GetFullPath(sourcePath);
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("The incoming file no longer exists.", sourcePath);

        var extension = Path.GetExtension(sourcePath);
        var ruleExtension = NormalizeExtension(rule.Extension);
        if (string.IsNullOrEmpty(ruleExtension) || !string.Equals(extension, ruleExtension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The file extension does not match this rule.");
        if (string.IsNullOrWhiteSpace(rule.DestinationFolder) || !Directory.Exists(rule.DestinationFolder))
            throw new DirectoryNotFoundException($"The destination folder does not exist: {rule.DestinationFolder}");

        var destinationFolder = ResolveDestinationFolder(sourcePath, rule);

        if (rule.DateSubfolders != DateSubfolderMode.None)
            Directory.CreateDirectory(destinationFolder);

        var destinationPath = Path.GetFullPath(Path.Combine(destinationFolder, Path.GetFileName(sourcePath)));
        if (string.Equals(sourcePath, destinationPath, StringComparison.OrdinalIgnoreCase))
            return new MoveResult(null, true, "Source and destination are the same file.");

        var destinationExists = File.Exists(destinationPath);
        if (destinationExists && rule.CollisionBehavior == CollisionBehavior.KeepBoth)
        {
            destinationPath = GetAvailableDestinationPath(destinationPath);
            destinationExists = false;
        }
        if (destinationExists && rule.CollisionBehavior == CollisionBehavior.Skip)
        {
            var skipped = new FileAction
            {
                BatchId = batchId,
                SourcePath = sourcePath,
                DestinationPath = destinationPath,
                Status = "Skipped"
            };
            _store.AddAction(skipped);
            return new MoveResult(skipped, true, "Skipped because a file with that name already exists.");
        }

        var action = new FileAction
        {
            BatchId = batchId,
            IsCopy = rule.CopyInsteadOfMove,
            SourcePath = sourcePath,
            DestinationPath = destinationPath
        };
        _store.AddAction(action);

        string? tempPath = null;
        var incomingInstalled = false;
        try
        {
            if (destinationExists)
            {
                var backupPath = Path.Combine(_store.BackupDirectory, action.Id.ToString("N") + ".bak");
                await CopyDurablyAsync(destinationPath, backupPath, cancellationToken);
                action.ReplacedFileBackupPath = backupPath;
                _store.UpdateAction(action);
            }

            tempPath = Path.Combine(
                Path.GetDirectoryName(destinationPath)!,
                ".computermom-" + Guid.NewGuid().ToString("N") + ".tmp");
            await CopyDurablyAsync(sourcePath, tempPath, cancellationToken);
            File.Move(tempPath, destinationPath, overwrite: destinationExists);
            tempPath = null;
            incomingInstalled = true;
            if (!rule.CopyInsteadOfMove)
                File.Delete(sourcePath);
            action.Status = "Completed";
            _store.UpdateAction(action);
            return new MoveResult(action, false);
        }
        catch (Exception exception)
        {
            var rollbackError = TryRollbackMove(action, destinationExists, incomingInstalled);
            action.Status = "Failed";
            action.Error = rollbackError is null
                ? exception.Message
                : $"{exception.Message} Rollback also failed: {rollbackError}";
            _store.UpdateAction(action);
            throw new IOException(
                rollbackError is null
                    ? $"Could not move '{sourcePath}': {exception.Message}"
                    : $"Could not move '{sourcePath}': {exception.Message} Rollback failed: {rollbackError}",
                exception);
        }
        finally
        {
            if (tempPath is not null && File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    public FileRulePreview PreviewRule(string sourcePath, IEnumerable<FileRule> rules)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentNullException.ThrowIfNull(rules);

        sourcePath = Path.GetFullPath(sourcePath);
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("Choose an existing file to test the rules.", sourcePath);

        var rule = rules.FirstOrDefault(candidate => FileRuleMatcher.RuleMatches(candidate, sourcePath));
        if (rule is null)
            return new FileRulePreview(null, null, false, false);
        if (string.IsNullOrWhiteSpace(rule.DestinationFolder) || !Directory.Exists(rule.DestinationFolder))
            throw new DirectoryNotFoundException(
                $"Choose an existing destination folder for {NormalizeExtension(rule.Extension)} before testing this rule.");

        var destinationFolder = ResolveDestinationFolder(sourcePath, rule);
        var destinationPath = Path.GetFullPath(Path.Combine(destinationFolder, Path.GetFileName(sourcePath)));
        var isSamePath = string.Equals(sourcePath, destinationPath, StringComparison.OrdinalIgnoreCase);
        var destinationExists = File.Exists(destinationPath);
        if (destinationExists && rule.CollisionBehavior == CollisionBehavior.KeepBoth)
        {
            destinationPath = GetAvailableDestinationPath(destinationPath);
            destinationExists = false;
        }

        return new FileRulePreview(rule, destinationPath, destinationExists, isSamePath);
    }

    private static string ResolveDestinationFolder(string sourcePath, FileRule rule)
    {
        var sourceInfo = new FileInfo(sourcePath);
        var destinationFolder = Path.GetFullPath(rule.DestinationFolder);
        switch (rule.DateSubfolders)
        {
            case DateSubfolderMode.None:
                break;
            case DateSubfolderMode.Year:
                destinationFolder = Path.Combine(
                    destinationFolder,
                    sourceInfo.LastWriteTime.ToString("yyyy", CultureInfo.InvariantCulture));
                break;
            case DateSubfolderMode.YearMonth:
                var modified = sourceInfo.LastWriteTime;
                destinationFolder = Path.Combine(
                    destinationFolder,
                    modified.ToString("yyyy", CultureInfo.InvariantCulture),
                    modified.ToString("MM", CultureInfo.InvariantCulture));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(rule.DateSubfolders));
        }
        return destinationFolder;
    }

    public async Task<FileAction?> UndoLastAsync(CancellationToken cancellationToken = default)
    {
        var operation = _store.GetLastUndoableOperation();
        if (operation.Count == 0)
            return null;
        foreach (var action in operation)
        {
            IgnorePath(action.IsCopy ? action.DestinationPath : action.SourcePath);
            await UndoActionAsync(action, cancellationToken);
        }
        return operation[0];
    }

    private async Task UndoActionAsync(FileAction action, CancellationToken cancellationToken)
    {
        if (!File.Exists(action.DestinationPath))
            throw new FileNotFoundException("The moved file is no longer at its recorded destination.", action.DestinationPath);
        if (!action.IsCopy && File.Exists(action.SourcePath))
            throw new IOException($"Cannot undo because the original path is occupied: {action.SourcePath}");
        if (action.ReplacedFileBackupPath is not null && !File.Exists(action.ReplacedFileBackupPath))
            throw new FileNotFoundException("The backup needed to undo an overwrite is missing.", action.ReplacedFileBackupPath);

        if (action.IsCopy)
        {
            await UndoCopyActionAsync(action, cancellationToken);
            return;
        }

        var sourceTemp = Path.Combine(
            Path.GetDirectoryName(action.SourcePath)!,
            ".computermom-" + Guid.NewGuid().ToString("N") + ".tmp");
        var sourceRestored = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(action.SourcePath)!);
            await CopyDurablyAsync(action.DestinationPath, sourceTemp, cancellationToken);
            File.Move(sourceTemp, action.SourcePath);
            sourceRestored = true;
            if (action.ReplacedFileBackupPath is not null)
                await RestoreBackupAsync(action.ReplacedFileBackupPath, action.DestinationPath, cancellationToken);
            else
                File.Delete(action.DestinationPath);

            action.Status = "Undone";
            _store.UpdateAction(action);
        }
        catch (Exception exception)
        {
            var rollbackError = TryRollbackUndo(action, sourceRestored);
            action.Error = rollbackError is null
                ? exception.Message
                : $"{exception.Message} Rollback also failed: {rollbackError}";
            _store.UpdateAction(action);
            throw new IOException(
                rollbackError is null
                    ? $"Could not undo the move of '{action.SourcePath}': {exception.Message}"
                    : $"Could not undo the move of '{action.SourcePath}': {exception.Message} Rollback failed: {rollbackError}",
                exception);
        }
        finally
        {
            if (File.Exists(sourceTemp))
                File.Delete(sourceTemp);
        }
    }

    private async Task UndoCopyActionAsync(FileAction action, CancellationToken cancellationToken)
    {
        var undoTemp = Path.Combine(
            Path.GetDirectoryName(action.DestinationPath)!,
            ".computermom-undo-copy-" + Guid.NewGuid().ToString("N") + ".tmp");
        var destinationRestored = false;
        try
        {
            await CopyDurablyAsync(action.DestinationPath, undoTemp, cancellationToken);
            if (action.ReplacedFileBackupPath is not null)
                await RestoreBackupAsync(action.ReplacedFileBackupPath, action.DestinationPath, cancellationToken);
            else
                File.Delete(action.DestinationPath);

            destinationRestored = true;
            action.Status = "Undone";
            _store.UpdateAction(action);
        }
        catch (Exception exception)
        {
            Exception? rollbackError = null;
            try
            {
                if (destinationRestored && File.Exists(undoTemp))
                    File.Move(undoTemp, action.DestinationPath, overwrite: true);
                action.Status = "Completed";
                action.Error = exception.Message;
                _store.UpdateAction(action);
            }
            catch (Exception rollbackException)
            {
                rollbackError = rollbackException;
            }

            throw new IOException(
                rollbackError is null
                    ? $"Could not undo the copy of '{action.SourcePath}': {exception.Message}"
                    : $"Could not undo the copy of '{action.SourcePath}': {exception.Message} Rollback failed: {rollbackError.Message}",
                exception);
        }
        finally
        {
            if (File.Exists(undoTemp))
                File.Delete(undoTemp);
        }
    }

    private static string GetAvailableDestinationPath(string destinationPath)
    {
        var directory = Path.GetDirectoryName(destinationPath)!;
        var extension = Path.GetExtension(destinationPath);
        var name = Path.GetFileNameWithoutExtension(destinationPath);
        for (var suffix = 1; suffix < int.MaxValue; suffix++)
        {
            var candidate = Path.Combine(directory, $"{name} ({suffix}){extension}");
            if (!File.Exists(candidate))
                return candidate;
        }
        throw new IOException($"Could not find an available name for '{destinationPath}'.");
    }

    private static bool IsWithin(string path, string directory)
    {
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var fullDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (string.Equals(fullPath, fullDirectory, StringComparison.OrdinalIgnoreCase))
            return true;
        return fullPath.StartsWith(
            fullDirectory + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);
    }

    public static string NormalizeExtension(string? extension)
    {
        var value = extension?.Trim() ?? string.Empty;
        if (value.Length == 0)
            return string.Empty;
        return value[0] == '.' ? value : "." + value;
    }

    private static Exception? TryRollbackMove(FileAction action, bool destinationExisted, bool incomingInstalled)
    {
        try
        {
            if (incomingInstalled)
            {
                if (!File.Exists(action.SourcePath) && File.Exists(action.DestinationPath))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(action.SourcePath)!);
                    var sourceTemp = Path.Combine(
                        Path.GetDirectoryName(action.SourcePath)!,
                        ".computermom-rollback-" + Guid.NewGuid().ToString("N") + ".tmp");
                    try
                    {
                        CopyDurablyAsync(action.DestinationPath, sourceTemp, CancellationToken.None)
                            .GetAwaiter().GetResult();
                        File.Move(sourceTemp, action.SourcePath);
                    }
                    finally
                    {
                        if (File.Exists(sourceTemp))
                            File.Delete(sourceTemp);
                    }
                }

                if (!File.Exists(action.SourcePath))
                    return new IOException($"The original file could not be restored: {action.SourcePath}");
                if (destinationExisted && action.ReplacedFileBackupPath is not null &&
                    File.Exists(action.ReplacedFileBackupPath))
                    RestoreBackupAsync(action.ReplacedFileBackupPath, action.DestinationPath, CancellationToken.None)
                        .GetAwaiter().GetResult();
                else if (!destinationExisted && File.Exists(action.DestinationPath))
                    File.Delete(action.DestinationPath);
            }
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    private static Exception? TryRollbackUndo(FileAction action, bool sourceRestored)
    {
        try
        {
            if (sourceRestored && File.Exists(action.SourcePath) && File.Exists(action.DestinationPath))
            {
                var restoreIncomingTemp = Path.Combine(
                    Path.GetDirectoryName(action.DestinationPath)!,
                    ".computermom-rollback-" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    CopyDurablyAsync(action.SourcePath, restoreIncomingTemp, CancellationToken.None)
                        .GetAwaiter().GetResult();
                    File.Move(restoreIncomingTemp, action.DestinationPath, overwrite: true);
                }
                finally
                {
                    if (File.Exists(restoreIncomingTemp))
                        File.Delete(restoreIncomingTemp);
                }
                File.Delete(action.SourcePath);
            }
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    private static async Task RestoreBackupAsync(
        string backupPath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        var tempPath = Path.Combine(
            Path.GetDirectoryName(destinationPath)!,
            ".computermom-restore-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await CopyDurablyAsync(backupPath, tempPath, cancellationToken);
            File.Move(tempPath, destinationPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    private static async Task CopyDurablyAsync(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        await using var source = new FileStream(
            sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var destination = new FileStream(
            destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await source.CopyToAsync(destination, cancellationToken);
        await destination.FlushAsync(cancellationToken);
        destination.Flush(flushToDisk: true);
    }
}
