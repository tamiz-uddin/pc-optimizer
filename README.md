# PC Optimizer 4 (preview)

C# on .NET 10 with a WinUI 3 interface (Windows App SDK, unpackaged). Planned for Native AOT publishing.

| Project | Purpose |
|---|---|
| `src/PCOptimizer.App` | WinUI 3 interface. Runs as the signed-in user (`asInvoker`). |
| `src/PCOptimizer.Core` | Monitoring, process sampling, cleaning, and the broker protocol. Has no UI code. |
| `src/PCOptimizer.Broker` | Small elevated helper (`requireAdministrator`). It accepts only the operations in `BrokerOperation`. |
| `tests/PCOptimizer.Tests` | xUnit tests for Core. |

## Build and run

```powershell
dotnet build PCOptimizer.slnx
dotnet test tests\PCOptimizer.Tests
.\src\PCOptimizer.App\bin\Debug\net10.0-windows10.0.19041.0\win-x64\PCOptimizer.App.exe
```

The broker is built into `<app output>\broker\`. It only accepts connections from `PCOptimizer.App.exe` in the parent folder.

## Installer

```powershell
.\build-installer.ps1
```

This publishes a self-contained Release build to `artifacts\publish` and builds `artifacts\installer\PCOptimizer-4.0.1-x64.msi` with WiX v5. The MSI installs per machine into `Program Files\PC Optimizer`, adds a Start menu shortcut, and creates `%ProgramData%\PCOptimizer` with administrator-only write access for the broker's journal. Add `-NativeAot` once the Visual Studio "Desktop development with C++" workload is installed.

The MSI is not signed, so SmartScreen will warn on other PCs.

## Security rules

- Never make the app itself elevated. Add a `BrokerOperation` value and a handler instead.
- Broker operations take no free-form input such as paths, process names or command lines.
- `FolderCleaner` never follows junctions or symlinks. It works on handles opened with `FILE_FLAG_OPEN_REPARSE_POINT` and without `FILE_SHARE_DELETE`, so a folder can't be swapped for a junction mid-clean.
- Ship the app only into an administrator-only folder such as `Program Files`. The broker's client-path check depends on this.

## Roadmap

See [docs/ROADMAP.md](docs/ROADMAP.md) for the full build plan (Phases 0–9).

## Not done yet

See "Build status" in [docs/ROADMAP.md](docs/ROADMAP.md). In short: SRUM history, live ETW disk and network per app, code signing, auto-update and Native AOT (needs the C++ linker) are not done. The installer and the elevated (UAC) features have not been tested end to end yet.
