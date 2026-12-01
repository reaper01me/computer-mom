using System.Diagnostics;
using ComputerMom.Core;

var tests = new (string Name, Func<Task> Run)[]
{
    ("overwrite preserves prior file and undo restores both", OverwriteAndUndoAsync),
    ("one undo restores an entire existing-file batch", ExistingFilesBatchUndoAsync),
    ("skip collision leaves both files unchanged", SkipCollisionAsync),
    ("keep both creates numbered names and undo restores original", KeepBothAndUndoAsync),
    ("copy mode retains original and undo removes copied file", CopyModeUndoAsync),
    ("copy overwrite undo restores the prior destination", CopyOverwriteUndoAsync),
    ("date subfolders use modified date and undo restores original", DateSubfoldersUndoAsync),
    ("rule matching combines optional filters and enabled state", RuleMatchesAsync),
    ("rule test preview shows outcome without changing files or history", RulePreviewAsync),
    ("repeated undo reverses moves in order", MultipleUndoAsync),
    ("rules and settings survive reopening local store", StorePersistenceAsync),
    ("clearing history persists without changing files", ClearHistoryAsync),
    ("older settings files default to strict new-file handling", LegacySettingsDefaultsAsync),
    ("legacy folder filters migrate into separate lists", LegacyFolderFilterMigrationAsync),
    ("legacy rules receive safe option defaults", LegacyRuleDefaultsAsync),
    ("watcher processes only newly created files in its selected scope", WatcherOptInAsync),
    ("watcher applies all configured rule filters", WatcherRuleFiltersAsync),
    ("sort somewhere watches the selected folder and its subfolders", SortSomewhereWatcherAsync),
    ("watchers avoid Recycle Bin parent folders and include external selected folders", SafeAndAdditionalWatcherRootsAsync),
    ("strict watcher ignores old restored and protected files", StrictNewFilesOnlyAsync),
    ("shared ignore filter rejects protected, hidden, backup and temporary files", SharedIgnoreFilterAsync),
    ("folder filters use normalized folder boundaries without logging filtered files", FolderFilterBoundariesAsync),
    ("everywhere watcher prunes ignored folders", EverywhereWatcherIgnoreFilterAsync),
    ("only-these filter requires a configured folder", EmptyOnlyTheseFilterAsync),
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

static async Task CopyOverwriteUndoAsync()
{
    using var workspace = new TestWorkspace();
    var source = workspace.Write("watch\\copy-overwrite.txt", "incoming");
    var destination = workspace.Write("sorted\\copy-overwrite.txt", "previous");
    var rule = workspace.Rule(".txt");
    rule.CopyInsteadOfMove = true;
    rule.CollisionBehavior = CollisionBehavior.Overwrite;
    var organizer = new FileOrganizer(workspace.CreateStore());

    await organizer.MoveAsync(source, rule);
    Assert(File.ReadAllText(source) == "incoming" && File.ReadAllText(destination) == "incoming",
        "Copy with overwrite should preserve the source and replace the destination.");
    await organizer.UndoLastAsync();
    Assert(File.ReadAllText(source) == "incoming" && File.ReadAllText(destination) == "previous",
        "Undo should preserve the original source and restore the overwritten destination.");
}

if (failures.Count > 0)
{
    Console.Error.WriteLine($"{failures.Count} test(s) failed.");
    return 1;
}

static async Task WatcherRuleFiltersAsync()
{
    using var workspace = new TestWorkspace();
    var rule = workspace.Rule(".jpg");
    rule.NameContains = "photo";
    rule.LargerThanMb = 1;
    rule.OlderThanDays = 2;
    var store = workspace.CreateStore();
    var watcher = new FolderWatcher(
        new FileOrganizer(store),
        () => [rule],
        _ => { },
        () => { });
    watcher.Configure(false, FolderFilterMode.Off, [], []);
    watcher.StartSomewhere(workspace.Watch);

    var small = workspace.Write("watch\\photo-small.jpg", new string('s', 128));
    var largeOld = workspace.Write("watch\\photo-large-old.jpg", new string('l', 1024 * 1024 + 1));
    File.SetLastWriteTimeUtc(largeOld, DateTime.UtcNow.AddDays(-4));
    var largeNew = workspace.Write("watch\\photo-large-new.jpg", new string('n', 1024 * 1024 + 1));
    var movedPath = Path.Combine(workspace.Sorted, Path.GetFileName(largeOld));
    await WaitForFileAsync(movedPath);
    await Task.Delay(350);
    Assert(File.Exists(small), "Files below the size filter should remain in place.");
    Assert(File.Exists(largeNew), "Files that do not meet the age filter should remain in place.");
    Assert(!File.Exists(largeOld), "Files that pass all configured filters should be moved.");
    Assert(store.GetHistory().Select(action => action.SourcePath).SequenceEqual([largeOld]),
        "The watcher should log only files matching every rule filter.");

    watcher.Stop();
    await WaitForWatcherIdleAsync(watcher);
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

static async Task ExistingFilesBatchUndoAsync()
{
    using var workspace = new TestWorkspace();
    var store = workspace.CreateStore();
    var organizer = new FileOrganizer(store);
    var batchId = Guid.NewGuid();
    var first = workspace.Write("watch\\first.jpg", "first");
    var second = workspace.Write("watch\\second.jpg", "second");
    var rule = workspace.Rule(".jpg");

    await organizer.MoveAsync(first, rule, batchId: batchId);
    await organizer.MoveAsync(second, rule, batchId: batchId);
    Assert(store.GetHistory().All(action => action.BatchId == batchId),
        "Every action in the sweep should retain its shared batch id.");
    Assert(workspace.CreateStore().GetHistory().All(action => action.BatchId == batchId),
        "The batch id should remain durable in the local action history.");

    var undone = await organizer.UndoLastAsync();
    Assert(undone?.SourcePath == second, "The undo result should identify the last file restored from the batch.");
    Assert(File.Exists(first) && File.Exists(second), "One undo should restore every file from the batch.");
    Assert(!File.Exists(Path.Combine(workspace.Sorted, "first.jpg")) &&
           !File.Exists(Path.Combine(workspace.Sorted, "second.jpg")),
        "One undo should remove the batch's moved files from their destinations.");
    Assert(store.GetHistory().All(action => action.Status == "Undone"),
        "One undo should update every batch action.");
    Assert(organizer.ShouldIgnore(first) && organizer.ShouldIgnore(second),
        "Paths restored by batch undo should stay on the ignore list.");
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

static async Task KeepBothAndUndoAsync()
{
    using var workspace = new TestWorkspace();
    var source = workspace.Write("watch\\report.txt", "incoming");
    workspace.Write("sorted\\report.txt", "first");
    workspace.Write("sorted\\report (1).txt", "second");
    var rule = workspace.Rule(".txt");
    rule.CollisionBehavior = CollisionBehavior.KeepBoth;
    var organizer = new FileOrganizer(workspace.CreateStore());

    var result = await organizer.MoveAsync(source, rule);
    var expected = Path.Combine(workspace.Sorted, "report (2).txt");
    Assert(result.Action?.DestinationPath == expected && File.Exists(expected),
        "Keep both should select the next unused numbered name and record its actual path.");
    Assert(!File.Exists(source), "Keep both should move the incoming source.");
    await organizer.UndoLastAsync();
    Assert(File.Exists(source) && !File.Exists(expected),
        "Undo should restore the original and remove the numbered destination.");
    Assert(File.ReadAllText(Path.Combine(workspace.Sorted, "report.txt")) == "first" &&
           File.ReadAllText(Path.Combine(workspace.Sorted, "report (1).txt")) == "second",
        "Undo must preserve the existing files.");
}

static async Task CopyModeUndoAsync()
{
    using var workspace = new TestWorkspace();
    var source = workspace.Write("watch\\copy.txt", "keep original");
    var rule = workspace.Rule(".txt");
    rule.CopyInsteadOfMove = true;
    var organizer = new FileOrganizer(workspace.CreateStore());
    var destination = Path.Combine(workspace.Sorted, "copy.txt");

    var result = await organizer.MoveAsync(source, rule);
    Assert(result.Action?.IsCopy == true && File.Exists(source) && File.Exists(destination),
        "Copy mode should preserve the original and record a copy action.");
    await organizer.UndoLastAsync();
    Assert(File.Exists(source) && !File.Exists(destination),
        "Undo should remove the copy without removing the original.");
}

static async Task DateSubfoldersUndoAsync()
{
    using var workspace = new TestWorkspace();
    var source = workspace.Write("watch\\dated.jpg", "dated");
    var modified = new DateTime(2021, 7, 9, 12, 0, 0, DateTimeKind.Local);
    File.SetLastWriteTime(source, modified);
    var rule = workspace.Rule(".jpg");
    rule.DateSubfolders = DateSubfolderMode.YearMonth;
    var organizer = new FileOrganizer(workspace.CreateStore());
    var destination = Path.Combine(workspace.Sorted, modified.ToString("yyyy"), modified.ToString("MM"), "dated.jpg");

    var result = await organizer.MoveAsync(source, rule);
    Assert(result.Action?.DestinationPath == destination && File.Exists(destination),
        "Year/Month mode should place the file in last-modified date subfolders and record the final path.");
    await organizer.UndoLastAsync();
    Assert(File.Exists(source) && !File.Exists(destination),
        "Undo should restore the source from its date subfolder.");
}

static Task RuleMatchesAsync()
{
    using var workspace = new TestWorkspace();
    var small = workspace.Write("watch\\sample_photo.jpg", new string('x', 128));
    var large = workspace.Write("watch\\Photo_SAMPLE.jpg", new string('x', 1024 * 1024 + 1));
    File.SetLastWriteTimeUtc(large, DateTime.UtcNow.AddDays(-4));
    var rule = new FileRule
    {
        Extension = ".jpg",
        NameContains = "photo",
        LargerThanMb = 1,
        OlderThanDays = 2,
        IsEnabled = true
    };

    Assert(!FileRuleMatcher.RuleMatches(rule, small), "Files below the larger-than limit should not match.");
    Assert(FileRuleMatcher.RuleMatches(rule, large),
        "Extension, case-insensitive name, size, and age filters should all pass together.");
    rule.SmallerThanMb = 1;
    Assert(!FileRuleMatcher.RuleMatches(rule, large), "All configured size filters must pass.");
    rule.SmallerThanMb = null;
    rule.IsEnabled = false;
    Assert(!FileRuleMatcher.RuleMatches(rule, large), "Disabled rules should never match.");
    return Task.CompletedTask;
}

static Task RulePreviewAsync()
{
    using var workspace = new TestWorkspace();
    var source = workspace.Write("watch\\preview.jpg", new string('x', 256));
    var store = workspace.CreateStore();
    var organizer = new FileOrganizer(store);
    var rule = workspace.Rule(".jpg");
    rule.DateSubfolders = DateSubfolderMode.YearMonth;
    rule.CollisionBehavior = CollisionBehavior.KeepBoth;
    var modified = new DateTime(2023, 5, 14, 12, 0, 0, DateTimeKind.Local);
    File.SetLastWriteTime(source, modified);
    var datedFolder = Path.Combine(workspace.Sorted, modified.ToString("yyyy"), modified.ToString("MM"));

    var initialPreview = organizer.PreviewRule(source, [rule]);
    var expectedDestination = Path.Combine(datedFolder, "preview.jpg");
    Assert(initialPreview.Rule?.Id == rule.Id &&
           initialPreview.DestinationPath == expectedDestination &&
           !initialPreview.DestinationExists &&
           !initialPreview.IsSourceDestination,
        "Preview should identify the matching rule and date-based destination.");
    Assert(File.Exists(source) && !Directory.Exists(datedFolder) && store.GetHistory().Count == 0,
        "A preview must not move files, create destination folders, or write history.");

    Directory.CreateDirectory(datedFolder);
    File.WriteAllText(expectedDestination, "existing");
    var collisionPreview = organizer.PreviewRule(source, [rule]);
    Assert(collisionPreview.DestinationPath == Path.Combine(datedFolder, "preview (1).jpg") &&
           !collisionPreview.DestinationExists,
        "Preview should show the numbered Keep both destination without creating it.");
    Assert(File.Exists(source) && File.ReadAllText(expectedDestination) == "existing" &&
           !File.Exists(collisionPreview.DestinationPath) && store.GetHistory().Count == 0,
        "A collision preview must leave source and destination contents unchanged.");

    var noMatch = organizer.PreviewRule(source, [workspace.Rule(".txt")]);
    Assert(noMatch.Rule is null && noMatch.DestinationPath is null,
        "Preview should clearly return no match when no rule applies.");
    return Task.CompletedTask;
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
    Assert(store.GetSettings().StrictNewFilesOnly, "Strict new-file handling should be enabled by default.");
    Assert(store.GetSettings().FolderFilterMode == FolderFilterMode.Off, "The folder filter should be off by default.");
    store.SaveSettings(new AppSettings
    {
        WatchScope = WatchScope.SortSomewhere,
        SortFolder = workspace.Watch,
        LaunchOnStartup = true,
        StrictNewFilesOnly = false,
        FolderFilterMode = FolderFilterMode.OnlyThese,
        IgnoredFolders = [workspace.Watch],
        OnlyTheseFolders = [workspace.Sorted],
        SortExistingFiles = true
    });
    var savedRule = workspace.Rule(".jpg");
    savedRule.NameContains = "summer";
    savedRule.LargerThanMb = 2;
    savedRule.SmallerThanMb = 30;
    savedRule.OlderThanDays = 7;
    savedRule.DateSubfolders = DateSubfolderMode.YearMonth;
    savedRule.CopyInsteadOfMove = true;
    savedRule.IsEnabled = false;
    store.SaveRules([savedRule]);
    var source = workspace.Write("watch\\image.jpg", "image");
    var action = new FileAction { SourcePath = source, DestinationPath = Path.Combine(workspace.Sorted, "image.jpg"), Status = "Skipped" };
    store.AddAction(action);

    var reopened = workspace.CreateStore();
    Assert(reopened.GetSettings().WatchScope == WatchScope.SortSomewhere, "Watch scope should be durable.");
    Assert(reopened.GetSettings().SortFolder == workspace.Watch, "Sort folder should be durable.");
    Assert(reopened.GetSettings().LaunchOnStartup, "Startup preference should be durable.");
    Assert(!reopened.GetSettings().StrictNewFilesOnly, "Strict new-file preference should be durable.");
    Assert(reopened.GetSettings().FolderFilterMode == FolderFilterMode.OnlyThese, "Folder filter mode should be durable.");
    Assert(reopened.GetSettings().IgnoredFolders.SequenceEqual([workspace.Watch]), "Ignore locations should be durable.");
    Assert(reopened.GetSettings().OnlyTheseFolders.SequenceEqual([workspace.Sorted]), "Only-these locations should be durable.");
    Assert(reopened.GetSettings().SortExistingFiles, "Sort existing files preference should be durable.");
    Assert(reopened.GetRules().Single().Extension == ".jpg", "Rules should be durable.");
    var reopenedRule = reopened.GetRules().Single();
    Assert(reopenedRule.NameContains == "summer" &&
           reopenedRule.LargerThanMb == 2 &&
           reopenedRule.SmallerThanMb == 30 &&
           reopenedRule.OlderThanDays == 7 &&
           reopenedRule.DateSubfolders == DateSubfolderMode.YearMonth &&
           reopenedRule.CopyInsteadOfMove && !reopenedRule.IsEnabled,
        "All rule options should persist when the app is reopened.");
    Assert(reopened.GetHistory().Single().Id == action.Id, "Action history should be durable.");
    return Task.CompletedTask;
}

static Task ClearHistoryAsync()
{
    using var workspace = new TestWorkspace();
    var store = workspace.CreateStore();
    var file = workspace.Write("watch\\kept.txt", "keep");
    store.AddAction(new FileAction
    {
        SourcePath = file,
        DestinationPath = Path.Combine(workspace.Sorted, "kept.txt"),
        Status = "Completed"
    });

    store.ClearHistory();

    Assert(store.GetHistory().Count == 0, "Clearing history should remove the in-memory activity records.");
    Assert(workspace.CreateStore().GetHistory().Count == 0, "Clearing history should persist to disk.");
    Assert(File.ReadAllText(file) == "keep", "Clearing history must not alter files.");
    return Task.CompletedTask;
}

static Task LegacySettingsDefaultsAsync()
{
    using var workspace = new TestWorkspace();
    var dataDirectory = Path.Combine(workspace.Root, "legacy-state");
    Directory.CreateDirectory(dataDirectory);
    File.WriteAllText(
        Path.Combine(dataDirectory, "settings.json"),
        """{"WatchScope":"Everywhere","SortFolder":"","LaunchOnStartup":false}""");

    var settings = new LocalStateStore(dataDirectory).GetSettings();
    Assert(settings.StrictNewFilesOnly, "Older settings files should enable strict new-file handling by default.");
    Assert(settings.FolderFilterMode == FolderFilterMode.Off, "Older settings files should disable folder filtering by default.");
    Assert(settings.FolderFilterFolders.Count == 0, "Older settings files should have no configured filter folders.");
    Assert(settings.IgnoredFolders.Count == 0 && settings.OnlyTheseFolders.Count == 0,
        "Older settings files should have empty separate filter lists.");
    Assert(!settings.SortExistingFiles, "Older settings files should disable existing-file sorting by default.");
    return Task.CompletedTask;
}

static Task LegacyRuleDefaultsAsync()
{
    using var workspace = new TestWorkspace();
    var dataDirectory = Path.Combine(workspace.Root, "legacy-rules");
    Directory.CreateDirectory(dataDirectory);
    File.WriteAllText(
        Path.Combine(dataDirectory, "settings.json.rules"),
        """[{"Extension":".rb","DestinationFolder":"sorted","CollisionBehavior":"Skip"}]""");

    var rule = new LocalStateStore(dataDirectory).GetRules().Single();
    Assert(rule.IsEnabled && !rule.CopyInsteadOfMove &&
           rule.DateSubfolders == DateSubfolderMode.None &&
           rule.NameContains == string.Empty &&
           rule.LargerThanMb is null && rule.SmallerThanMb is null && rule.OlderThanDays is null,
        "Existing rule files should load with safe defaults for all new options.");
    return Task.CompletedTask;
}

static Task LegacyFolderFilterMigrationAsync()
{
    foreach (var (mode, expectedIgnored, expectedOnlyThese) in new[]
             {
                 (FolderFilterMode.Ignore, new[] { "legacy" }, Array.Empty<string>()),
                 (FolderFilterMode.OnlyThese, Array.Empty<string>(), new[] { "legacy" }),
                 (FolderFilterMode.Off, new[] { "legacy" }, new[] { "legacy" })
             })
    {
        using var workspace = new TestWorkspace();
        var dataDirectory = Path.Combine(workspace.Root, $"legacy-{mode}");
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(
            Path.Combine(dataDirectory, "settings.json"),
            $$"""{"FolderFilterMode":"{{mode}}","FolderFilterFolders":["legacy"]}""");

        var migratedStore = new LocalStateStore(dataDirectory);
        var migratedSettings = migratedStore.GetSettings();
        Assert(migratedSettings.IgnoredFolders.SequenceEqual(expectedIgnored),
            $"Legacy {mode} settings should migrate to the ignore list correctly.");
        Assert(migratedSettings.OnlyTheseFolders.SequenceEqual(expectedOnlyThese),
            $"Legacy {mode} settings should migrate to the Only these list correctly.");
        Assert(migratedSettings.FolderFilterFolders.Count == 0,
            "The migrated legacy list should be cleared.");
        Assert(new LocalStateStore(dataDirectory).GetSettings().IgnoredFolders.SequenceEqual(expectedIgnored),
            "The migration should persist to disk.");
    }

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
    await WaitForWatcherIdleAsync(watcher);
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
    await WaitForWatcherIdleAsync(watcher);
    Assert(errors.Count == 0, $"The scoped watcher should not report an error: {string.Join("; ", errors)}");
}

static async Task SafeAndAdditionalWatcherRootsAsync()
{
    using var workspace = new TestWorkspace();
    var container = Directory.CreateDirectory(Path.Combine(workspace.Root, "container")).FullName;
    var safe = Directory.CreateDirectory(Path.Combine(container, "safe")).FullName;
    Directory.CreateDirectory(Path.Combine(container, "$Recycle.Bin"));
    var recovery = Directory.CreateDirectory(Path.Combine(container, "Recovery")).FullName;
    File.SetAttributes(recovery, File.GetAttributes(recovery) | FileAttributes.Hidden | FileAttributes.System);
    var recoveryFile = Path.Combine(recovery, "report.pdf");
    File.WriteAllText(recoveryFile, "recovery data");
    var linkedTarget = Directory.CreateDirectory(Path.Combine(workspace.Root, "linked-target")).FullName;
    var junction = Path.Combine(container, "legacy-junction");
    using (var junctionCommand = Process.Start(new ProcessStartInfo("cmd.exe")
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        ArgumentList = { "/c", "mklink", "/J", junction, linkedTarget }
    }) ?? throw new InvalidOperationException("Could not start the directory-junction test setup."))
    {
        var output = junctionCommand.StandardOutput.ReadToEnd() + junctionCommand.StandardError.ReadToEnd();
        junctionCommand.WaitForExit();
        Assert(junctionCommand.ExitCode == 0, $"Could not create the directory-junction test fixture: {output}");
    }
    var external = Directory.CreateDirectory(Path.Combine(workspace.Root, "external")).FullName;
    var watcher = new FolderWatcher(
        new FileOrganizer(workspace.CreateStore()),
        () => [workspace.Rule(".txt")],
        _ => { },
        () => { });
    try
    {
        watcher.Configure(false, FolderFilterMode.Off, []);
        watcher.StartSomewhere(container, [external]);
        Assert(!watcher.WatchedRoots.Contains(container, StringComparer.OrdinalIgnoreCase),
            "A folder containing the Recycle Bin must not itself be watched.");
        Assert(!watcher.WatchedRoots.Any(root =>
                root.Contains("$Recycle.Bin", StringComparison.OrdinalIgnoreCase) ||
                root.Contains("Recovery", StringComparison.OrdinalIgnoreCase) ||
                root.Equals(junction, StringComparison.OrdinalIgnoreCase)),
            "Recycle Bin, recovery, hidden/system, and junction folders must not be watched.");
        Assert(new FileOrganizer(workspace.CreateStore()).ShouldIgnore(recoveryFile),
            "Files under a hidden/system Recovery directory must be ignored.");
        Assert(watcher.WatchedRoots.Contains(safe, StringComparer.OrdinalIgnoreCase) &&
               watcher.WatchedRoots.Contains(external, StringComparer.OrdinalIgnoreCase),
            "Safe child and additional listed folders should have watchers.");

        var safePath = Path.Combine(safe, "safe.txt");
        var externalPath = Path.Combine(external, "external.txt");
        File.WriteAllText(safePath, "safe");
        File.WriteAllText(externalPath, "external");
        await WaitForFileAsync(Path.Combine(workspace.Sorted, "safe.txt"));
        await WaitForFileAsync(Path.Combine(workspace.Sorted, "external.txt"));
    }
    finally
    {
        watcher.Stop();
        await WaitForWatcherIdleAsync(watcher);
        if (Directory.Exists(junction))
            Directory.Delete(junction);
        if (Directory.Exists(recovery))
            File.SetAttributes(recovery, FileAttributes.Directory);
    }
}

static async Task StrictNewFilesOnlyAsync()
{
    using var workspace = new TestWorkspace();
    var store = workspace.CreateStore();
    var errors = new List<string>();
    var watcher = new FolderWatcher(
        new FileOrganizer(store),
        () => [workspace.Rule(".txt")],
        errors.Add,
        () => { });
    watcher.Configure(strictNewFilesOnly: true, FolderFilterMode.Off, []);
    watcher.StartSomewhere(workspace.Watch);

    var stalePath = Path.Combine(workspace.Watch, "restored-old.txt");
    using (var stream = new FileStream(stalePath, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite))
    {
        await stream.WriteAsync("old file"u8.ToArray());
        await stream.FlushAsync();
        File.SetCreationTimeUtc(stalePath, DateTime.UtcNow.AddSeconds(-30));
    }

    var undoPath = Path.Combine(workspace.Watch, "undo-restored.txt");
    watcher.IgnorePath(undoPath);
    workspace.Write("watch\\undo-restored.txt", "restored by undo");
    var recyclePath = workspace.Write("watch\\$Recycle.Bin\\deleted.txt", "restored from recycle bin");
    var freshPath = workspace.Write("watch\\fresh.txt", "fresh");
    var freshDestination = Path.Combine(workspace.Sorted, "fresh.txt");
    await WaitForFileAsync(freshDestination);
    await Task.Delay(350);

    Assert(File.Exists(stalePath), "A file with an old creation time should remain in the watched folder.");
    Assert(File.Exists(undoPath), "A path on the undo ignore list should remain untouched.");
    Assert(File.Exists(recyclePath), "Recycle Bin files should remain untouched.");
    Assert(store.GetHistory().Select(action => action.SourcePath).SequenceEqual([freshPath]),
        "Only the fresh file should be added to history.");
    Assert(errors.Count == 0, $"Ignored files should not report errors: {string.Join("; ", errors)}");

    watcher.Stop();
    await WaitForWatcherIdleAsync(watcher);

    var backupWatcher = new FolderWatcher(
        new FileOrganizer(store),
        () => [workspace.Rule(".txt")],
        errors.Add,
        () => { });
    backupWatcher.StartSomewhere(workspace.Root);
    Assert(!backupWatcher.WatchedRoots.Any(root =>
            string.Equals(root, store.BackupDirectory, StringComparison.OrdinalIgnoreCase) ||
            store.BackupDirectory.StartsWith(
                Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase)),
        "No watcher root may contain the application's backup directory.");
    var backupPath = Path.Combine(store.BackupDirectory, "internal.txt");
    File.WriteAllText(backupPath, "private backup");
    await Task.Delay(350);
    Assert(File.Exists(backupPath), "Files in the application's own backup directory must not be moved.");
    Assert(store.GetHistory().Count == 1, "Application backup files must not be added to history.");
    backupWatcher.Stop();
    await WaitForWatcherIdleAsync(backupWatcher);
}

static Task SharedIgnoreFilterAsync()
{
    using var workspace = new TestWorkspace();
    var store = workspace.CreateStore();
    var organizer = new FileOrganizer(store);

    var recycleFile = workspace.Write("watch\\$Recycle.Bin\\$IWYJ7A6.png", "recycle");
    var systemVolumeFile = workspace.Write("watch\\System Volume Information\\indexer.dat", "system");
    var hiddenFile = workspace.Write("watch\\hidden.png", "hidden");
    File.SetAttributes(hiddenFile, File.GetAttributes(hiddenFile) | FileAttributes.Hidden);
    var tempFile = workspace.Write("watch\\partial.crdownload", "partial");
    var partFile = workspace.Write("watch\\partial.part", "partial");
    var tmpFile = workspace.Write("watch\\partial.tmp", "partial");
    var downloadFile = workspace.Write("watch\\partial.download", "partial");
    var recoveryFile = workspace.Write("watch\\Recovery\\old-recovery.pdf", "recovery");
    var backupFolderFile = workspace.Write("watch\\Backups\\old-backup.pdf", "backup");
    var backupFile = Path.Combine(store.BackupDirectory, "private.bak");
    File.WriteAllText(backupFile, "backup");
    var undoFile = workspace.Write("watch\\undo.jpg", "undo");
    organizer.IgnorePath(undoFile);

    Assert(organizer.ShouldIgnore(recycleFile), "Recycle Bin paths should be ignored.");
    Assert(organizer.ShouldIgnore(systemVolumeFile), "System Volume Information paths should be ignored.");
    Assert(organizer.ShouldIgnore(hiddenFile), "Hidden files should be ignored.");
    Assert(organizer.ShouldIgnore(tempFile) && organizer.ShouldIgnore(partFile) &&
           organizer.ShouldIgnore(tmpFile) && organizer.ShouldIgnore(downloadFile),
        "Partial-download and temporary extensions should be ignored.");
    Assert(organizer.ShouldIgnore(backupFile), "Application backup files should be ignored.");
    Assert(organizer.ShouldIgnore(recoveryFile) && organizer.ShouldIgnore(backupFolderFile),
        "Recovery and backup folder contents should be ignored.");
    var roamingBackupPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ComputerMom",
        "backup",
        "roaming-backup.dat");
    Assert(organizer.ShouldIgnore(roamingBackupPath), "The roaming application backup folder should be ignored.");
    Assert(organizer.ShouldIgnore(undoFile), "Undo restore paths should be ignored.");
    File.SetAttributes(hiddenFile, File.GetAttributes(hiddenFile) & ~FileAttributes.Hidden);
    return Task.CompletedTask;
}

static async Task FolderFilterBoundariesAsync()
{
    using var workspace = new TestWorkspace();
    var driveRoot = Path.GetPathRoot(workspace.Watch)!;
    var rootFilterWatcher = new FolderWatcher(
        new FileOrganizer(workspace.CreateStore()),
        () => [workspace.Rule(".txt")],
        _ => { },
        () => { });
    rootFilterWatcher.Configure(false, FolderFilterMode.OnlyThese, [], [driveRoot]);
    Assert(rootFilterWatcher.PassesFolderFilter(Path.Combine(workspace.Watch, "drive-root.txt")),
        "A drive root should match files anywhere on that drive.");
    rootFilterWatcher.Configure(false, FolderFilterMode.Ignore, [driveRoot], []);
    Assert(!rootFilterWatcher.PassesFolderFilter(Path.Combine(workspace.Watch, "drive-root.txt")),
        "An ignored drive root should match files anywhere on that drive.");

    var screenshots = Directory.CreateDirectory(Path.Combine(workspace.Watch, "Shots")).FullName;
    var shotsBoundary = Directory.CreateDirectory(Path.Combine(workspace.Watch, "Shots2")).FullName;
    var ignoreStore = workspace.CreateStore();
    var ignoreErrors = new List<string>();
    var ignoredWatcher = new FolderWatcher(
        new FileOrganizer(ignoreStore),
        () => [workspace.Rule(".txt")],
        ignoreErrors.Add,
        () => { });
    ignoredWatcher.Configure(false, FolderFilterMode.Ignore,
        [screenshots.ToUpperInvariant() + Path.DirectorySeparatorChar]);
    ignoredWatcher.StartSomewhere(workspace.Watch);
    Assert(ignoredWatcher.WatchedRoots.Any(root =>
            string.Equals(root, shotsBoundary, StringComparison.OrdinalIgnoreCase) ||
            shotsBoundary.StartsWith(
                Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase)),
        $"Expected a watched root to contain the safe sibling folder, got: {string.Join(", ", ignoredWatcher.WatchedRoots)}");

    var ignored = workspace.Write("watch\\Shots\\ignored.txt", "ignore");
    var boundaryMatch = workspace.Write("watch\\Shots2\\boundary.txt", "boundary");
    var other = workspace.Write("watch\\Other\\other.txt", "other");
    var boundaryDestination = Path.Combine(workspace.Sorted, "boundary.txt");
    var otherDestination = Path.Combine(workspace.Sorted, "other.txt");
    await WaitForFileAsync(boundaryDestination);
    await WaitForFileAsync(otherDestination);
    Assert(File.Exists(ignored), "Ignore mode should leave files inside the exact folder in place.");
    Assert(ignoreStore.GetHistory().Select(action => action.SourcePath).Order()
        .SequenceEqual(new[] { boundaryMatch, other }.Order()),
        "Ignore mode should move and log only files outside the listed folder boundary.");
    ignoredWatcher.Stop();
    await WaitForWatcherIdleAsync(ignoredWatcher);
    Assert(ignoreErrors.Count == 0, $"The ignored-folder watcher should not report an error: {string.Join("; ", ignoreErrors)}");

    using var onlyWorkspace = new TestWorkspace();
    var onlyFolder = Directory.CreateDirectory(Path.Combine(onlyWorkspace.Watch, "Selected")).FullName;
    var selectedStore = onlyWorkspace.CreateStore();
    var onlyWatcher = new FolderWatcher(
        new FileOrganizer(selectedStore),
        () => [onlyWorkspace.Rule(".txt")],
        _ => { },
        () => { });
    onlyWatcher.Configure(false, FolderFilterMode.OnlyThese,
        [onlyFolder, Path.Combine(onlyWorkspace.Watch, "removed-folder")]);
    onlyWatcher.StartSomewhere(onlyWorkspace.Watch);
    var selected = onlyWorkspace.Write("watch\\Selected\\selected.txt", "selected");
    var outside = onlyWorkspace.Write("watch\\Outside\\outside.txt", "outside");
    var selectedDestination = Path.Combine(onlyWorkspace.Sorted, "selected.txt");
    await WaitForFileAsync(selectedDestination);
    await Task.Delay(350);
    Assert(!File.Exists(selected), "OnlyThese mode should move files inside a listed folder.");
    Assert(File.Exists(outside), "OnlyThese mode should leave files outside listed folders untouched.");
    Assert(selectedStore.GetHistory().Single().SourcePath == selected,
        "Filtered files should never be logged to history.");
    onlyWatcher.Stop();
    await WaitForWatcherIdleAsync(onlyWatcher);
}

static Task EverywhereWatcherIgnoreFilterAsync()
{
    using var workspace = new TestWorkspace();
    var ignored = Directory.CreateDirectory(Path.Combine(workspace.Root, "ignored-drive")).FullName;
    var safe = Directory.CreateDirectory(Path.Combine(workspace.Root, "safe-drive")).FullName;
    var watcher = new FolderWatcher(
        new FileOrganizer(workspace.CreateStore()),
        () => [workspace.Rule(".txt")],
        _ => { },
        () => { });
    watcher.Configure(false, FolderFilterMode.Ignore, [ignored], []);
    watcher.StartEverywhere([ignored, safe]);

    Assert(watcher.WatchedRoots.Contains(safe, StringComparer.OrdinalIgnoreCase),
        "Everywhere mode should keep watching safe drives outside ignored locations.");
    Assert(!watcher.WatchedRoots.Contains(ignored, StringComparer.OrdinalIgnoreCase),
        "Everywhere mode should not watch a location that is ignored in full.");
    watcher.Stop();
    return Task.CompletedTask;
}

static Task EmptyOnlyTheseFilterAsync()
{
    using var workspace = new TestWorkspace();
    var watcher = new FolderWatcher(
        new FileOrganizer(workspace.CreateStore()),
        () => [workspace.Rule(".txt")],
        _ => { },
        () => { });
    watcher.Configure(true, FolderFilterMode.OnlyThese, []);
    try
    {
        watcher.StartSomewhere(workspace.Watch);
    }
    catch (InvalidOperationException exception) when (exception.Message == "Add at least one folder")
    {
        Assert(!watcher.IsWatching, "Watching should not start with an empty OnlyThese filter.");
        return Task.CompletedTask;
    }
    throw new InvalidOperationException("An empty OnlyThese folder filter should refuse to start.");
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

static async Task WaitForFileAsync(string path)
{
    for (var attempt = 0; attempt < 60 && !File.Exists(path); attempt++)
        await Task.Delay(100);
    Assert(File.Exists(path), $"Timed out waiting for file: {path}");
}

static async Task WaitForWatcherIdleAsync(FolderWatcher watcher)
{
    for (var attempt = 0; attempt < 100 && watcher.IsProcessing; attempt++)
        await Task.Delay(25);
    Assert(!watcher.IsProcessing, "The watcher should finish processing before the test workspace is removed.");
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
