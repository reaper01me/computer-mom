namespace ComputerMom.Core;

public static class FileRuleMatcher
{
    private const decimal BytesPerMegabyte = 1024m * 1024m;

    public static bool RuleMatches(FileRule rule, string filePath)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var extension = FileOrganizer.NormalizeExtension(rule.Extension);
        if (!rule.IsEnabled || extension.Length < 2 ||
            !string.Equals(extension, Path.GetExtension(filePath), StringComparison.OrdinalIgnoreCase))
            return false;

        var nameFilter = rule.NameContains?.Trim();
        if (!string.IsNullOrEmpty(nameFilter) &&
            !Path.GetFileName(filePath).Contains(nameFilter, StringComparison.OrdinalIgnoreCase))
            return false;

        if (rule.LargerThanMb is < 0 || rule.SmallerThanMb is < 0 || rule.OlderThanDays is < 0)
            return false;

        if (rule.LargerThanMb is null && rule.SmallerThanMb is null && rule.OlderThanDays is null)
            return true;

        try
        {
            var file = new FileInfo(filePath);
            if (!file.Exists)
                return false;

            var sizeMb = (decimal)file.Length / BytesPerMegabyte;
            if (rule.LargerThanMb is long largerThanMb && sizeMb <= largerThanMb)
                return false;
            if (rule.SmallerThanMb is long smallerThanMb && sizeMb >= smallerThanMb)
                return false;
            if (rule.OlderThanDays is long olderThanDays &&
                (DateTime.UtcNow - file.LastWriteTimeUtc).TotalDays <= olderThanDays)
                return false;

            return true;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }
}
