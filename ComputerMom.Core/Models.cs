namespace ComputerMom.Core;

public sealed class AppSettings
{
    public WatchScope WatchScope { get; set; } = WatchScope.Everywhere;
    public string SortFolder { get; set; } = string.Empty;
    public bool LaunchOnStartup { get; set; }
    public bool StrictNewFilesOnly { get; set; } = true;
    public FolderFilterMode FolderFilterMode { get; set; } = FolderFilterMode.Off;
    public List<string> FolderFilterFolders { get; set; } = [];
    public List<string> IgnoredFolders { get; set; } = [];
    public List<string> OnlyTheseFolders { get; set; } = [];
    public bool SortExistingFiles { get; set; }
}

public enum WatchScope
{
    Everywhere,
    SortSomewhere
}

public enum FolderFilterMode
{
    Off,
    Ignore,
    OnlyThese
}

public sealed class FileRule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Extension { get; set; } = string.Empty;
    public string DestinationFolder { get; set; } = string.Empty;
    public CollisionBehavior CollisionBehavior { get; set; } = CollisionBehavior.Skip;
    public string NameContains { get; set; } = string.Empty;
    public long? LargerThanMb { get; set; }
    public long? SmallerThanMb { get; set; }
    public long? OlderThanDays { get; set; }
    public DateSubfolderMode DateSubfolders { get; set; } = DateSubfolderMode.None;
    public bool CopyInsteadOfMove { get; set; }
    public bool IsEnabled { get; set; } = true;
}

public enum CollisionBehavior
{
    Overwrite = 0,
    Skip = 1,
    KeepBoth = 2
}

public enum DateSubfolderMode
{
    None,
    Year,
    YearMonth
}

public sealed class FileAction
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? BatchId { get; set; }
    public bool IsCopy { get; set; }
    public string SourcePath { get; set; } = string.Empty;
    public string DestinationPath { get; set; } = string.Empty;
    public string? ReplacedFileBackupPath { get; set; }
    public string Status { get; set; } = "Pending";
    public string? Error { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed record MoveResult(FileAction? Action, bool Skipped, string? Message = null);

public sealed record FileRulePreview(
    FileRule? Rule,
    string? DestinationPath,
    bool DestinationExists,
    bool IsSourceDestination);
