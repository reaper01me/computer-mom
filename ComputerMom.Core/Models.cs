namespace ComputerMom.Core;

public sealed class AppSettings
{
    public WatchScope WatchScope { get; set; } = WatchScope.Everywhere;
    public string SortFolder { get; set; } = string.Empty;
    public bool LaunchOnStartup { get; set; }
}

public enum WatchScope
{
    Everywhere,
    SortSomewhere
}

public sealed class FileRule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Extension { get; set; } = string.Empty;
    public string DestinationFolder { get; set; } = string.Empty;
    public CollisionBehavior CollisionBehavior { get; set; } = CollisionBehavior.Skip;
}

public enum CollisionBehavior
{
    Overwrite,
    Skip
}

public sealed class FileAction
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string SourcePath { get; set; } = string.Empty;
    public string DestinationPath { get; set; } = string.Empty;
    public string? ReplacedFileBackupPath { get; set; }
    public string Status { get; set; } = "Pending";
    public string? Error { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed record MoveResult(FileAction? Action, bool Skipped, string? Message = null);
