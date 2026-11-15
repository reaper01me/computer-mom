# Computer Mom

Computer Mom is a lightweight Windows desktop app for sorting files into folders using extension-based rules.

## What it does

- Watches for newly created files on connected local fixed/removable drives by default, only after you press **Start Watching**. Existing files are never scanned.
- Lets you switch to **Sort somewhere** and choose a single folder instead.
- Protects Windows, installed-program, and application-data folders from automatic sorting.
- Routes files according to editable extension and destination rules.
- Offers only **Overwrite** and **Skip** when the destination already contains a file with the same name.
- Keeps a local action history and lets you undo completed moves in reverse order. When overwriting, the previous destination file is backed up so undo can restore it.
- Accepts a folder dragged from File Explorer into a rule's destination field, or selected with that rule's **Browse…** button.
- Shows `.exe` as an example placeholder in the **File type** field.
- Can launch at sign-in, but launching the app never starts the watcher.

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
dotnet publish ComputerMom.App\ComputerMom.App.csproj --configuration Release --runtime win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true --output artifacts\windows-x64-v3
```

The executable is written to `artifacts\windows-x64-v3\ComputerMom.exe`.
This published executable is self-contained and does not require the .NET runtime to be installed.

## Local data and safety

Settings, rules, action history, and overwrite backups are stored under `%LOCALAPPDATA%\ComputerMom`. The app does not upload file contents or monitor folders in the background when watching is stopped. Keep this local data folder intact if you want to preserve undo history and overwrite recovery files.

The default broad watcher listens for file-creation notifications on currently connected local fixed and removable drives; it does not enumerate pre-existing files or react to changes/renames of existing files. Windows, system, installed-program, and application-data folders are excluded to avoid disrupting the operating system and running apps. In **Sort somewhere** mode, the selected folder and its subfolders are watched for newly created files. Files with no matching rule are left in place. If Windows reports that filesystem events were lost, stop and restart watching.
