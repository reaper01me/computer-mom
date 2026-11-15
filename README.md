# Computer Mom

Computer Mom is a lightweight Windows desktop app for sorting files into folders using extension-based rules.

## What it does

- Watches one selected folder only after you press **Start Watching**.
- Routes files according to editable extension and destination rules.
- Offers only **Overwrite** and **Skip** when the destination already contains a file with the same name.
- Keeps a local action history and lets you undo completed moves in reverse order. When overwriting, the previous destination file is backed up so undo can restore it.
- Accepts a folder dragged from File Explorer into a rule's destination field.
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
dotnet publish ComputerMom.App\ComputerMom.App.csproj --configuration Release --runtime win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true --output artifacts\windows-x64
```

The executable is written to `artifacts\windows-x64\ComputerMom.exe`.
This published executable is self-contained and does not require the .NET runtime to be installed.

## Local data and safety

Settings, rules, action history, and overwrite backups are stored under `%LOCALAPPDATA%\ComputerMom`. The app does not upload file contents or monitor folders in the background when watching is stopped. Keep this local data folder intact if you want to preserve undo history and overwrite recovery files.

The watcher monitors the selected folder's top level; it does not scan existing files or watch subfolders. Files with no matching rule are left in place.
