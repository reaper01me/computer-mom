namespace ComputerMom.Core;

public sealed class FileOrganizer(LocalStateStore store)
{
    private readonly LocalStateStore _store = store ?? throw new ArgumentNullException(nameof(store));

    public async Task<MoveResult> MoveAsync(
        string sourcePath,
        FileRule rule,
        CancellationToken cancellationToken = default)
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

        var destinationPath = Path.GetFullPath(Path.Combine(rule.DestinationFolder, Path.GetFileName(sourcePath)));
        if (string.Equals(sourcePath, destinationPath, StringComparison.OrdinalIgnoreCase))
            return new MoveResult(null, true, "Source and destination are the same file.");

        var destinationExists = File.Exists(destinationPath);
        if (destinationExists && rule.CollisionBehavior == CollisionBehavior.Skip)
        {
            var skipped = new FileAction
            {
                SourcePath = sourcePath,
                DestinationPath = destinationPath,
                Status = "Skipped"
            };
            _store.AddAction(skipped);
            return new MoveResult(skipped, true, "Skipped because a file with that name already exists.");
        }

        var action = new FileAction
        {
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

    public async Task<FileAction?> UndoLastAsync(CancellationToken cancellationToken = default)
    {
        var action = _store.GetLastUndoableAction();
        if (action is null)
            return null;
        if (!File.Exists(action.DestinationPath))
            throw new FileNotFoundException("The moved file is no longer at its recorded destination.", action.DestinationPath);
        if (File.Exists(action.SourcePath))
            throw new IOException($"Cannot undo because the original path is occupied: {action.SourcePath}");
        if (action.ReplacedFileBackupPath is not null && !File.Exists(action.ReplacedFileBackupPath))
            throw new FileNotFoundException("The backup needed to undo an overwrite is missing.", action.ReplacedFileBackupPath);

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
            return action;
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
