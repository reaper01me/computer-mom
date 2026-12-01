# Computer Mom

Computer Mom is a lightweight Windows desktop app for sorting files into folders using extension-based rules.

## What it does

- Watches for newly created files on connected local fixed/removable drives by default, only after you press **Start Watching**. An optional one-time sweep sorts existing matching files in the selected scope.
- Lets you switch to **Sort somewhere** and choose a single folder instead.
- Protects Windows, installed-program, and application-data folders from automatic sorting.
- By default, moves only files created after watching starts; restored older files, renamed files, Recycle Bin contents, and application backup files are ignored.
- Offers separate Ignore and Only these location lists; add folders or whole drives, and drop folders from File Explorer into either list.
- Always ignores Recycle Bin and system-volume paths, hidden/system files, application backups, undo restore paths, and incomplete-download files.
- Routes files according to editable extension and destination rules, with optional name, size, and last-modified-age filters.
- Supports **Skip**, **Overwrite**, or **Keep both** collision handling, optional year/month destination subfolders, copy mode, and per-rule enable/disable.
- Keeps a local action history and lets you undo completed moves in reverse order. The dashboard shows the latest five actions with an option to expand or clear history. A one-time existing-file sweep is recorded as a batch and reverted with one undo. When overwriting, the previous destination file is backed up so undo can restore it.
- Accepts a folder dragged from File Explorer into a rule's destination field, or selected with that rule's **Browse…** button.
- Shows muted **File type** and **Destination folder** placeholders in empty rule fields.
- Can launch at sign-in, but launching the app never starts the watcher.
- Lets you enable a one-time existing-file sort beside **Start Watching** on the dashboard.
- Organizes the interface into Overview, Rules, and Settings pages.

## Build and run

Install the .NET 9 SDK on Windows to build the source. Running the framework-dependent app with `dotnet run` also requires the .NET 9 Windows Desktop Runtime:

```powershell
dotnet run --project ComputerMom.App\ComputerMom.App.csproj
```

Run the focused file-operation tests:

```powershell
dotnet run --project ComputerMom.Tests\ComputerMom.Tests.csproj
```

Publish a self-contained, single-file Windows x64 executable:

```powershell
dotnet publish ComputerMom.App\ComputerMom.App.csproj --configuration Release --runtime win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true --output artifacts\windows-x64-v14
```

The executable is written to `artifacts\windows-x64-v14\ComputerMom.exe`.
This published executable is self-contained and does not require the .NET runtime to be installed.

## Local data and safety

Settings, rules, action history, and overwrite backups are stored under `%LOCALAPPDATA%\ComputerMom`. The app does not upload file contents or monitor folders in the background when watching is stopped. Keep this local data folder intact if you want to preserve undo history and overwrite recovery files.

The default broad watcher listens for file-creation notifications on currently connected local fixed and removable drives; it does not enumerate pre-existing files or react to changes/renames of existing files unless **Also sort files already in the folder** is enabled for a one-time sweep. With **Only move brand-new files** enabled, files whose creation time predates the start of watching are ignored by the live watcher. Windows, system, installed-program, application-data, Recycle Bin, and application backup folders are excluded to avoid processing protected or restored files. In **Sort somewhere** mode, the selected folder and its subfolders are watched for newly created files. The optional folder filter is checked before moving or recording activity; listed folders that no longer exist are ignored. Files with no matching rule are left in place. If Windows reports that filesystem events were lost, stop and restart watching.
