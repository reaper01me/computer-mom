using System.Text.Json;
using System.Text.Json.Serialization;

namespace ComputerMom.Core;

public sealed class LocalStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _gate = new();
    private readonly string _settingsPath;
    private readonly string _historyPath;
    private readonly string _backupDirectory;
    private AppSettings _settings;
    private List<FileRule> _rules;
    private List<FileAction> _history;

    public LocalStateStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        DataDirectory = Path.GetFullPath(dataDirectory);
        Directory.CreateDirectory(DataDirectory);
        _backupDirectory = Path.Combine(DataDirectory, "replaced-files");
        Directory.CreateDirectory(_backupDirectory);
        _settingsPath = Path.Combine(DataDirectory, "settings.json");
        _historyPath = Path.Combine(DataDirectory, "history.json");
        _settings = ReadOrCreate(_settingsPath, () => new AppSettings());
        _rules = ReadOrCreate(_settingsPath + ".rules", () => new List<FileRule>());
        _history = ReadOrCreate(_historyPath, () => new List<FileAction>());
    }

    public string DataDirectory { get; }
    public string BackupDirectory => _backupDirectory;

    public AppSettings GetSettings()
    {
        lock (_gate)
            return Clone(_settings);
    }

    public void SaveSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_gate)
        {
            _settings = Clone(settings);
            WriteAtomically(_settingsPath, _settings);
        }
    }

    public IReadOnlyList<FileRule> GetRules()
    {
        lock (_gate)
            return _rules.Select(Clone).ToArray();
    }

    public void SaveRules(IEnumerable<FileRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var copy = rules.Select(Clone).ToList();
        lock (_gate)
        {
            _rules = copy;
            WriteAtomically(_settingsPath + ".rules", _rules);
        }
    }

    public IReadOnlyList<FileAction> GetHistory()
    {
        lock (_gate)
            return _history.Select(Clone).ToArray();
    }

    public FileAction? GetLastUndoableAction()
    {
        lock (_gate)
            return _history.LastOrDefault(action => action.Status == "Completed");
    }

    public void AddAction(FileAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_gate)
        {
            _history.Add(Clone(action));
            WriteAtomically(_historyPath, _history);
        }
    }

    public void UpdateAction(FileAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_gate)
        {
            var index = _history.FindIndex(existing => existing.Id == action.Id);
            if (index < 0)
                throw new InvalidOperationException($"Action {action.Id} is not in the local history.");
            _history[index] = Clone(action);
            WriteAtomically(_historyPath, _history);
        }
    }

    private static T ReadOrCreate<T>(string path, Func<T> create)
    {
        if (!File.Exists(path))
            return create();
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<T>(json, JsonOptions)
            ?? throw new InvalidDataException($"The local data file '{path}' is empty or invalid.");
    }

    private static void WriteAtomically<T>(string path, T value)
    {
        var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(json);
                stream.Flush(flushToDisk: true);
            }
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    private static AppSettings Clone(AppSettings value) => new()
    {
        WatchScope = value.WatchScope,
        SortFolder = value.SortFolder,
        LaunchOnStartup = value.LaunchOnStartup
    };

    private static FileRule Clone(FileRule value) => new()
    {
        Id = value.Id,
        Extension = value.Extension,
        DestinationFolder = value.DestinationFolder,
        CollisionBehavior = value.CollisionBehavior
    };

    private static FileAction Clone(FileAction value) => new()
    {
        Id = value.Id,
        SourcePath = value.SourcePath,
        DestinationPath = value.DestinationPath,
        ReplacedFileBackupPath = value.ReplacedFileBackupPath,
        Status = value.Status,
        Error = value.Error,
        CreatedAt = value.CreatedAt
    };
}
