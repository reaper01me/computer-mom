using ComputerMom.Core;

var tests = new (string Name, Func<Task> Run)[]
{
    ("overwrite preserves prior file and undo restores both", OverwriteAndUndoAsync),
    ("skip collision leaves both files unchanged", SkipCollisionAsync),
    ("repeated undo reverses moves in order", MultipleUndoAsync),
    ("rules and settings survive reopening local store", StorePersistenceAsync),
    ("watcher processes only newly created files in its selected scope", WatcherOptInAsync),
    ("sort somewhere watches the selected folder and its subfolders", SortSomewhereWatcherAsync),
    ("invalid destination never removes source", InvalidDestinationAsync)
};

var failures = new List<string>();
foreach (var test in tests)
{
    try
    {
        await test.Run();
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception exception)
    {
        failures.Add($"{test.Name}: {exception}");
        Console.Error.WriteLine($"FAIL {test.Name}: {exception.Message}");
    }
}

if (failures.Count > 0)
{
    Console.Error.WriteLine($"{failures.Count} test(s) failed.");
    return 1;
}

Console.WriteLine($"{tests.Length} tests passed.");
return 0;

static async Task OverwriteAndUndoAsync()
{
    using var workspace = new TestWorkspace();
    var source = workspace.Write("watch\\report.txt", "incoming");
    var destination = workspace.Write("sorted\\report.txt", "previous");
    var store = workspace.CreateStore();
    var organizer = new FileOrganizer(store);
    var rule = workspace.Rule(".txt");

    var result = await organizer.MoveAsync(source, rule);
    Assert(!File.Exists(source), "Moved source should no longer exist.");
    Assert(File.ReadAllText(destination) == "incoming", "Destination should contain incoming file.");
    Assert(result.Action?.ReplacedFileBackupPath is not null, "Overwrite should retain a backup.");
    Assert(File.ReadAllText(result.Action!.ReplacedFileBackupPath!) == "previous", "Backup should contain replaced data.");

    await organizer.UndoLastAsync();
    Assert(File.ReadAllText(source) == "incoming", "Undo should restore incoming file at its original path.");
    Assert(File.ReadAllText(destination) == "previous", "Undo should restore prior destination contents.");
    Assert(store.GetHistory().Single().Status == "Undone", "Undo state should persist.");
}

static async Task SkipCollisionAsync()
{
    using var workspace = new TestWorkspace();
    var source = workspace.Write("watch\\draft.txt", "new");
    var destination = workspace.Write("sorted\\draft.txt", "keep");
    var store = workspace.CreateStore();
    var organizer = new FileOrganizer(store);
    var rule = workspace.Rule(".txt", CollisionBehavior.Skip);

    var result = await organizer.MoveAsync(source, rule);
    Assert(result.Skipped, "Collision should be reported as skipped.");
    Assert(File.ReadAllText(source) == "new", "Skipped source should remain untouched.");
    Assert(File.ReadAllText(destination) == "keep", "Skipped destination should remain untouched.");
    Assert(await organizer.UndoLastAsync() is null, "A skipped file should not be undoable.");
}

static async Task MultipleUndoAsync()
{
    using var workspace = new TestWorkspace();
    var store = workspace.CreateStore();
    var organizer = new FileOrganizer(store);
    var rule = workspace.Rule(".txt");
    var first = workspace.Write("watch\\first.txt", "first");
    var second = workspace.Write("watch\\second.txt", "second");

    await organizer.MoveAsync(first, rule);
    await organizer.MoveAsync(second, rule);
    await organizer.UndoLastAsync();
    Assert(File.Exists(second) && !File.Exists(Path.Combine(workspace.Sorted, "second.txt")), "First undo should reverse the latest move.");
    await organizer.UndoLastAsync();
    Assert(File.Exists(first) && !File.Exists(Path.Combine(workspace.Sorted, "first.txt")), "Second undo should reverse the preceding move.");
}

static Task StorePersistenceAsync()
{
    using var workspace = new TestWorkspace();
    var store = workspace.CreateStore();
    Assert(store.GetSettings().WatchScope == WatchScope.Everywhere, "The default watch scope should include new files everywhere.");
    store.SaveSettings(new AppSettings
    {
        WatchScope = WatchScope.SortSomewhere,
        SortFolder = workspace.Watch,
        LaunchOnStartup = true
    });
    store.SaveRules([workspace.Rule(".jpg")]);
    var source = workspace.Write("watch\\image.jpg", "image");
    var action = new FileAction { SourcePath = source, DestinationPath = Path.Combine(workspace.Sorted, "image.jpg"), Status = "Skipped" };
    store.AddAction(action);

    var reopened = workspace.CreateStore();
    Assert(reopened.GetSettings().WatchScope == WatchScope.SortSomewhere, "Watch scope should be durable.");
    Assert(reopened.GetSettings().SortFolder == workspace.Watch, "Sort folder should be durable.");
    Assert(reopened.GetSettings().LaunchOnStartup, "Startup preference should be durable.");
    Assert(reopened.GetRules().Single().Extension == ".jpg", "Rules should be durable.");
    Assert(reopened.GetHistory().Single().Id == action.Id, "Action history should be durable.");
    return Task.CompletedTask;
}

static async Task WatcherOptInAsync()
{
    using var workspace = new TestWorkspace();
    var beforeStart = workspace.Write("watch\\before.txt", "before");
    var errors = new List<string>();
    var watcher = new FolderWatcher(
        new FileOrganizer(workspace.CreateStore()),
        () => [workspace.Rule(".txt")],
        errors.Add,
        () => { });
    Assert(!watcher.IsWatching, "A new watcher must be stopped by default.");
    await Task.Delay(350);
    Assert(File.Exists(beforeStart), "Files must remain untouched until the watcher is explicitly started.");

    watcher.StartEverywhere([workspace.Watch]);
    Assert(watcher.IsWatching, "The watcher should start only when requested.");
    var renamedExisting = Path.Combine(workspace.Watch, "renamed-existing.txt");
    File.AppendAllText(beforeStart, " updated");
    File.Move(beforeStart, renamedExisting);
    await Task.Delay(350);
    Assert(File.Exists(renamedExisting), "Existing or renamed files must not be sorted.");
    Assert(!File.Exists(Path.Combine(workspace.Sorted, "renamed-existing.txt")), "Only newly created files should be considered.");

    workspace.Write("watch\\nested\\after-start.txt", "after start");
    var watchedDestination = Path.Combine(workspace.Sorted, "after-start.txt");
    for (var attempt = 0; attempt < 40 && !File.Exists(watchedDestination); attempt++)
        await Task.Delay(125);
    Assert(File.Exists(watchedDestination), "The watcher should organize new files after it starts.");

    watcher.Stop();
    Assert(!watcher.IsWatching, "The watcher should stop when requested.");
    var afterStop = workspace.Write("watch\\after-stop.txt", "after stop");
    await Task.Delay(350);
    Assert(File.Exists(afterStop), "Files must remain untouched after the watcher stops.");
    Assert(errors.Count == 0, $"The watcher should not report an error: {string.Join("; ", errors)}");
}

static async Task SortSomewhereWatcherAsync()
{
    using var workspace = new TestWorkspace();
    var errors = new List<string>();
    var watcher = new FolderWatcher(
        new FileOrganizer(workspace.CreateStore()),
        () => [workspace.Rule(".txt")],
        errors.Add,
        () => { });
    watcher.StartSomewhere(workspace.Watch);
    workspace.Write("watch\\nested\\selected.txt", "selected");
    var destination = Path.Combine(workspace.Sorted, "selected.txt");
    for (var attempt = 0; attempt < 40 && !File.Exists(destination); attempt++)
        await Task.Delay(125);
    Assert(File.Exists(destination), "The selected folder's subfolders should also be watched.");
    watcher.Stop();
    Assert(errors.Count == 0, $"The scoped watcher should not report an error: {string.Join("; ", errors)}");
}

static async Task InvalidDestinationAsync()
{
    using var workspace = new TestWorkspace();
    var source = workspace.Write("watch\\safe.txt", "safe");
    var organizer = new FileOrganizer(workspace.CreateStore());
    var rule = new FileRule { Extension = ".txt", DestinationFolder = Path.Combine(workspace.Root, "missing") };
    await AssertThrowsAsync<DirectoryNotFoundException>(() => organizer.MoveAsync(source, rule));
    Assert(File.ReadAllText(source) == "safe", "Failed move should leave source data untouched.");
}

static async Task AssertThrowsAsync<TException>(Func<Task> action) where TException : Exception
{
    try
    {
        await action();
    }
    catch (TException)
    {
        return;
    }
    throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
}

static void Assert(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

sealed class TestWorkspace : IDisposable
{
    public TestWorkspace()
    {
        Root = Path.Combine(Path.GetTempPath(), "ComputerMomTests-" + Guid.NewGuid().ToString("N"));
        Watch = Path.Combine(Root, "watch");
        Sorted = Path.Combine(Root, "sorted");
        Directory.CreateDirectory(Watch);
        Directory.CreateDirectory(Sorted);
    }

    public string Root { get; }
    public string Watch { get; }
    public string Sorted { get; }

    public string Write(string relativePath, string content)
    {
        var path = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public LocalStateStore CreateStore() => new(Path.Combine(Root, "state"));
    public FileRule Rule(string extension, CollisionBehavior behavior = CollisionBehavior.Overwrite) =>
        new() { Extension = extension, DestinationFolder = Sorted, CollisionBehavior = behavior };

    public void Dispose()
    {
        if (Directory.Exists(Root))
            Directory.Delete(Root, recursive: true);
    }
}
