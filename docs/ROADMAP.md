# PC Optimizer 4 build roadmap

Status: 6 December 2026. Most of Phases 0–9 is built; see "Build status" below.

## Build status (6 December 2026)

| Phase | State | Not done or not verified |
|---|---|---|
| 0 Foundation | Built | Native AOT publish fails without the VS C++ workload ("Platform linker not found"). Release uses ReadyToRun (app) and a trimmed single file (broker) instead; `-NativeAot` switches it on. No source control yet. |
| 1 Startup manager | Built | Boot impact tested from the installed copy through UAC. Switching an item off through the broker (all-users items) not yet tested. |
| 2 Storage and deep clean | Built | Windows.old removal and DISM component-store cleanup have not been run. |
| 3 Efficiency and profiles | Built | |
| 4 Health report | Built | Full check through the broker tested from the installed copy. |
| 5 Apps (winget, uninstaller) | Built | winget upgrades not run against the network. Store apps and machine-wide leftovers (HKLM, ProgramData) are not covered. |
| 6 Tray, alerts, maintenance | Built | |
| 7 Process history, GPU | Built | History is kept in memory only, not saved to disk. |
| 8 Advanced | Partly | 8.3 security check is built. 8.1 SRUM history and 8.2 ETW disk and network per app are not built. |
| 9 Shipping | Partly | MSI built (WiX v5). Install and the 4.0.0 → 4.0.1 major upgrade tested on the development PC. Uninstall not tested yet. The version number lives in five places (App and Broker csproj, both app.manifest files, Package.wxs and the wixproj OutputName); bump them together. No code signing, no auto-update. Uninstall does not remove the per-user scheduled task or Run entry. |

Tests: 69 Core tests pass. The Release publish starts, and all 11 pages open (UI Automation smoke test).

## Assumptions

- One developer, working through the phases in order. Sizes are relative (S, M or L), not time estimates.
- Windows 10 1809 or later, x64 only. Windows 11 features such as efficiency mode turn themselves off on Windows 10.
- The app ships to `Program Files` through an installer. The broker's client-path check relies on this.
- Native AOT stays the target. Every new dependency must be checked for AOT compatibility before it is adopted. A dependency that fails the check gets a CsWin32 replacement or is dropped.
- API names in this document come from Microsoft documentation as I remember it. Check each one against current docs when its phase starts. Items marked **(verify)** are the least certain.

## Rules for every phase

1. **The app never runs elevated.** Anything that needs admin rights becomes a new `BrokerOperation`.
2. **Broker operations never take free-form input** (no paths, command lines, registry paths or process names). When an operation acts on one item from a list, follow these steps:
   - The broker builds the list itself and gives each item a stable ID (a hash of where the item lives and what it is).
   - The app sends back only the ID.
   - The broker builds the list again, finds the matching ID and acts on that item. If the ID isn't in the new list, the broker refuses.
3. **Every change can be undone, or the app says up front that it can't.** Changes are written to the change journal (Phase 0) before they are made.
4. **Preview before delete.** Every deletion shows what will be removed and how much space it frees. User files go to the Recycle Bin. Only cache and temp files are deleted permanently.
5. **Data stays on the PC.** No telemetry and no cloud features. Logs must not contain user names or file contents. If personal data appears in a path, the logged path is shortened to start at `%USERPROFILE%`.
6. **Each phase finishes with:**
   - 0 build warnings.
   - Core tests passing.
   - A Release AOT publish that starts.
   - A manual test pass on a clean Windows 11 VM and a Windows 10 VM.
   - README updated.

## Phase overview

| Phase | Theme | Size | Depends on |
|---|---|---|---|
| 0 | Foundation: AOT check, protocol v2, change journal, restore points, safer deletion | L | – |
| 1 | Startup manager with boot impact | L | 0 |
| 2 | Storage analyser and deep clean | L | 0 |
| 3 | Efficiency mode and performance profiles | M | 0 |
| 4 | Health report | M | 0 (the WMI work is shared with 2) |
| 5 | App updates (winget) and uninstaller | M | 0 |
| 6 | Tray mode, alerts, scheduled maintenance | M | 3, 4 |
| 7 | Process history and GPU per app | M | 6 |
| 8 | Advanced: SRUM history, ETW I/O per app, security check | L | 4, 7 |
| 9 | Shipping: installer, signing, updates | M | everything you plan to ship |

Phases 1–5 depend only on Phase 0, so they can run in any order once it's done. The order above puts the most visible value first.

---

## Phase 0: Foundation

Without this phase, later features would each build their own copy of the same plumbing.

### 0.1 Check the Release AOT publish (S)
- Run `dotnet publish -c Release` on App and Broker.
- Record the exe size, startup time and idle RAM. These are the baseline numbers.
- Fix any trimming or AOT warnings now, while there's still little code.
- Done when both exes start from the publish folder, the broker round trip works, and the warnings list is empty.

### 0.2 Source control (S)
- Install Git, run `git init`, and add a .NET `.gitignore`.
- Commit after each phase.

### 0.3 Settings and logging (S)
- `Core/Settings/AppSettings.cs`: a record serialised with source-generated JSON to `%LocalAppData%\PCOptimizer\settings.json`.
- `Core/Diagnostics/Log.cs`: a small rolling file log at `%LocalAppData%\PCOptimizer\logs`, keeping at most 5 files of 1 MB each. There is no logging package; check whether one is needed later. Paths are shortened as described in rule 5.
- The broker logs to `%ProgramData%\PCOptimizer\logs` with an admin-only ACL.

### 0.4 Broker protocol v2 (M)
- Requests can carry `TargetId`: an opaque ID the broker issued, restricted to `[A-Za-z0-9]` and at most 64 characters, then validated. Nothing else is added.
- A `ProtocolVersion` field. The broker rejects any version it doesn't recognise.
- Responses can carry a typed payload for list results. This is a list of records in the source-generated JSON context, not free text.
- Raise `MaxMessageBytes` for responses only, up to 1 MB, because lists are bigger. Requests stay at 4 KB.
- Tests: an ID outside the allowed characters is rejected, an oversized request is rejected, an unknown version is rejected, and an unknown `TargetId` is refused.

### 0.5 Change journal and undo (M)
- `Core/Journal/ChangeJournal.cs`: entries hold an ID, a timestamp, a description, an undo kind, an undo payload and a "needs elevation" flag.
- Changes the user can make themselves are journaled in `%LocalAppData%\PCOptimizer\journal.json`.
- **Changes that need admin rights are journaled by the broker** in `%ProgramData%\PCOptimizer\journal.json`. That folder's ACL is SYSTEM and Administrators write, Users read.
  - The app can only ask the broker to "undo entry X".
  - The broker reads the payload from its own journal, never from the app.
  - Otherwise, a user-editable journal would let anyone use the broker to make arbitrary changes.
- UI: a "History" page listing the changes, with an Undo button on each one that can be undone.

### 0.6 Restore points (S)
- Broker operation `CreateRestorePoint`, calling `SRSetRestorePointW` (srclient.dll) through CsWin32 **(verify the CsWin32 projection)**.
- Windows limits restore points to roughly one per 24 hours by default. Read that limit and tell the user when a new restore point wasn't created.
- When System Protection is turned off, say so. Don't turn it on silently.

### 0.7 Harden `FolderCleaner` (M)
- Close the documented TOCTOU gap, where a folder could be swapped for a link between the check and the delete.
  - Open each folder with `CreateFile` using `FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT`.
  - Enumerate entries relative to that open handle with `NtQueryDirectoryFile` or `GetFileInformationByHandleEx(FileIdBothDirectoryInfo)`.
  - Delete through `SetFileInformationByHandle(FileDispositionInfoEx)` with `FILE_DISPOSITION_FLAG_POSIX_SEMANTICS`.
- Add a `RecycleBin` mode for user files using `IFileOperation` with `FOFX_RECYCLEONDELETE` **(verify the flags)**.
- Tests: the junction-swap test, plus long paths (over 260 characters), read-only files and files that are in use.

**Phase 0 is done when** the AOT build works, the journal and undo work in both the app and the broker, and the cleaner works through open handles.

---

## Phase 1: Startup manager with boot impact

### Data sources
| Source | Read as | Change through |
|---|---|---|
| `HKCU\...\CurrentVersion\Run`, `RunOnce` | user | `HKCU\...\Explorer\StartupApproved\Run` (user) |
| `HKLM\...\Run`, `WOW6432Node\...\Run` | user (read) | `HKLM\...\StartupApproved\Run` (broker) |
| The user's and all users' Startup folders | user | `StartupApproved\StartupFolder` (user or broker) |
| Scheduled tasks with logon or boot triggers | user (Task Scheduler COM, `ITaskService`) | enable/disable the task (broker for tasks that aren't the user's own) |
| Services set to Automatic, Microsoft services excluded | user (`EnumServicesStatusEx`, `QueryServiceConfig`) | set the start type to Manual or Automatic (broker) |
| Boot impact | Event log `Microsoft-Windows-Diagnostics-Performance/Operational`: event 100 is boot time, event 101 is an app slowing boot | reading this log may need admin rights **(verify)**. If so, add broker operation `ReadBootPerformance` |

### Building it
- `Core/Startup/StartupItem.cs`: the item's ID, source, name, publisher (from the file's digital signature), command, state, impact in ms (or null) and whether it needs elevation.
- `Core/Startup/StartupScanner.cs`, with one provider per data source.
- Check the digital signature with `WinVerifyTrust`. Show publisher and "signed or not signed". Unsigned startup entries are highlighted.
- Broker operations: `ListMachineStartupItems`, `SetStartupItemState(TargetId, enabled)` and `SetServiceStartType(TargetId, manual|automatic)`.
  - The service operation refuses services marked as Microsoft or as critical to Windows. The broker holds the deny list as a built-in constant.
- Every change goes into the journal.
- UI:
  - A list grouped by source, with impact bars and on/off toggles.
  - A "Boot history" chart drawn from event 100 records.
  - Filters for "Not signed" and "High impact".

### Tests
- Run-key parsing for quoted and unquoted paths, arguments and environment variables.
- `StartupApproved` binary value encoding. Byte 0 is 02 for enabled and 03 for disabled. **(Verify against a real machine.)**
- Stable IDs.
- The broker refuses an unknown or changed ID.

---

## Phase 2: Storage analyser and deep clean

### 2.1 Analyser (L)
- A fast scanner using `FindFirstFileExW` with `FindExInfoBasic` and `FIND_FIRST_EX_LARGE_FETCH`.
  - Runs one task per top-level folder, can be cancelled and reports progress.
  - Doesn't follow links.
- Counts "size on disk" separately from the files' nominal size, because compressed and sparse files take less space than their size.
- UI:
  - A squarified treemap drawn with a Win2D `CanvasControl` **(verify Win2D support on WinAppSDK 2.x and with AOT)**. If Win2D doesn't work, fall back to drawing rectangles in XAML.
  - A drill-down breadcrumb and a "largest files" list.
- The app keeps no index between runs. Each scan starts fresh, which keeps memory and privacy simple.

### 2.2 Duplicate finder (M)
- Groups files by size, then hashes the first and last 64 KB, then hashes the whole file with XxHash128 from `System.IO.Hashing`, which works with AOT.
- Never auto-selects files in system or program folders.
- Deleted duplicates go to the Recycle Bin and are journaled.

### 2.3 Deep clean targets
| Target | Runs as | Notes |
|---|---|---|
| Developer caches: npm, pnpm, Yarn, NuGet `global-packages` and `http-cache`, pip, Gradle, Maven `.m2`, Cargo registry cache | user | Detected only if present. Shows a warning that the next build will download again. |
| Docker build cache | user | Run `docker builder prune` only with the user's agreement. It's an external tool, so show the exact command first. |
| Recycle Bin | user | `SHEmptyRecycleBinW` after a confirmation. |
| Windows Update download cache | broker `CleanWindowsUpdateCache` | Stop and restart the `wuauserv` service around the cleanup. |
| Delivery Optimisation cache | broker `CleanDeliveryOptimisation` | Prefer the `Delete-DeliveryOptimizationCache` behaviour over raw deletion **(verify an API equivalent)**. |
| `Windows.old` | broker `RemoveWindowsOld` | Warn that this can't be undone and that it removes the option to roll back. |
| Component store | broker `ComponentStoreCleanup` | Run `dism.exe /Online /Cleanup-Image /StartComponentCleanup` with fixed arguments. It's slow, so show progress. |
| Crash dumps and Windows Error Reporting archives | user and broker | `%LocalAppData%\CrashDumps`, `%ProgramData%\Microsoft\Windows\WER\ReportArchive`. |
| Thumbnail cache | user | Explorer locks the cache files, so skip files in use. |

Each new broker operation is a single enum value with a fixed path or command inside the broker. Nothing is configurable.

---

## Phase 3: Efficiency mode and performance profiles

- `Core/Performance/ProcessThrottler.cs`:
  - `SetProcessInformation(ProcessPowerThrottling)` with `PROCESS_POWER_THROTTLING_EXECUTION_SPEED`, plus `IDLE_PRIORITY_CLASS`. This matches Task Manager's efficiency mode **(verify)**.
  - Works only on the user's own processes. Never touches protected or system processes.
- **Auto-efficiency rule**: a background app (one without a visible window) using more than X% CPU for more than Y seconds is offered for efficiency mode. It is never applied automatically unless the user turns that on.
- **Profiles** (Game, Focus, Battery saver):
  - Each profile sets a power scheme (`PowerGetActiveScheme`/`PowerSetActiveScheme`, which don't need admin rights), puts a chosen list of apps into efficiency mode, and can turn on Windows Do Not Disturb if a supported API exists **(verify)**.
  - Turning a profile off restores the exact previous state, using the journal.
- Optional automatic switching: turn on Game when a chosen exe starts, using a WMI process-start event or polling every 5 s, whichever works with AOT.

---

## Phase 4: Health report

- WMI access without `System.Management`, which as far as I know doesn't work with AOT **(verify)**. Use the native MI API (`mi.dll`) or `IWbemServices` through CsWin32. Build a small `Core/Wmi` wrapper once, and share it with Phase 2 and Phase 8.
- **Checks**: each one returns a finding with a severity, a plain-English explanation and an action ("Open Storage Sense" or "Go to Cleaner").
  - Drive free space and drive health from `MSFT_PhysicalDisk` and `MSFT_StorageReliabilityCounter` (wear, temperature, read errors).
  - Crashes and app hangs in the last 7 days, from `Win32_ReliabilityRecords` or the event log.
  - A pending restart: the `RebootPending` registry keys (Component Based Servicing, Windows Update), `PendingFileRenameOperations`.
  - Memory pressure: committed memory versus the limit, and page faults per second over a 60 s sample.
  - The power plan when running on mains power. Battery health (design capacity versus full charge capacity) from the battery WMI classes **(verify the class names)**.
  - Uptime longer than 14 days.
- No overall "score". Findings are sorted by severity.
- Export: a local HTML file the user saves. Nothing is uploaded.

---

## Phase 5: App updates and uninstaller

- **winget**:
  - Use the COM API `Microsoft.Management.Deployment` (`PackageManager`, `FindPackagesAsync`, `UpgradePackageAsync`) **(verify that the COM projection works with CsWinRT and AOT, and that it's available unpackaged)**.
  - Fallback: run `winget.exe` with fixed arguments and `--output json` if that's supported **(verify)**.
  - UI: a list of available updates with Update and Update all buttons, a progress bar for each app, and the option to skip a version.
  - Updates that install for all users may show the app's own UAC prompt. That's fine, because they don't go through the broker.
- **Uninstaller**:
  - Lists installed apps from the Uninstall registry keys (HKLM, HKLM WOW6432Node, HKCU) and the user's Store apps through `PackageManager.FindPackagesForUser`.
  - Runs the app's own uninstaller.
  - Afterwards, scans for leftovers: the app's folders in `%AppData%`, `%LocalAppData%` and `%ProgramData%`, and registry keys under `HKCU\Software\<Publisher>\<App>`. Show what was found, move it to the Recycle Bin, and journal it.
  - Leftovers in `%ProgramData%` or HKLM need a broker operation that uses IDs. The broker builds the leftover list itself (rule 2).

---

## Phase 6: Tray mode, alerts and scheduled maintenance

- **Tray**:
  - A notification-area icon through `Shell_NotifyIconW` (CsWin32).
  - Closing the window hides it, and the XAML window is destroyed so memory is released.
  - While the window is hidden, the app keeps only monitoring and samples every 5 s.
  - Target: under 40 MB of memory while in the tray after an AOT publish. Measure this. It's a target, not a promise.
- **Alerts** use Windows App SDK `AppNotificationManager` for unpackaged apps **(verify that registration works unpackaged)**. Rules, each of which can be turned on or off:
  - Drive below 10% free.
  - One process using more than 80% CPU for more than 2 minutes.
  - Memory more than 90% committed.
  - A pending restart older than 3 days.
- **Scheduled maintenance**:
  - A per-user Task Scheduler task that runs `PCOptimizer.App.exe --maintenance` with no window.
  - The task runs only the cleanup targets the user chose that don't need admin rights.
  - The app writes a summary to the journal and shows a toast notification.
- **Start with Windows**: optional, through the HKCU Run key. It's turned off by default.

---

## Phase 7: Process history and GPU per app

- **History**:
  - A ring buffer that keeps the top 20 processes by CPU and memory every 5 s for the last 24 hours, in memory.
  - Optionally, data is saved to `%LocalAppData%` as a compact binary file when the app exits. It's off by default.
  - UI: a timeline. Selecting a moment shows which processes were the heaviest then.
- **GPU per app**:
  - PDH counters `\GPU Engine(*)\Utilization Percentage` and `\GPU Process Memory(*)\Dedicated Usage`.
  - Parse the `pid_XXXX` part of the counter instance name to match the counter to its process.
- **Extra process details**:
  - Command line, parent process, signature, and when the process started.
  - "Open file location" and "Search online". The search action opens the user's browser with the process name only, after asking.

---

## Phase 8: Advanced

### 8.1 SRUM usage history (L)
- Reads `C:\Windows\System32\sru\SRUDB.dat`, an ESE database, which needs admin rights. Gives 30 days of network bytes and energy use per app.
- **This is personal data.** The feature is off by default. The app explains what it reads, and the user must opt in.
- Broker operation `ReadSrumSummary`:
  - Copies the database with `esentutl /y /vss` or opens it read-only through `esent.dll` (CsWin32) **(verify)**.
  - Returns only totals per app for the period. No raw records leave the broker.

### 8.2 Disk and network activity per app in real time (L)
- ETW kernel providers through a real-time session, which needs admin rights, so the broker runs it.
- TraceEvent probably won't work with AOT **(verify)**. If it doesn't, use `StartTrace`/`OpenTrace`/`ProcessTrace` through CsWin32. That adds a lot of code, so do it last.
- Broker operation `StartIoMonitor` returns totals per process every 1 s while the Processes page is open. The broker stops on its own when the app disconnects.

### 8.3 Security check (M, read-only)
- Checks:
  - Defender real-time protection and signature age (`MSFT_MpComputerStatus`, namespace `root\Microsoft\Windows\Defender`).
  - Firewall profiles (`INetFwPolicy2`).
  - BitLocker status (`Win32_EncryptableVolume`, which may need admin rights).
  - Secure Boot (`GetFirmwareEnvironmentVariable` or a registry key).
  - TPM present.
  - SMBv1 turned on.
  - UAC level.
  - Automatic Windows updates turned on.
- Only checks and links to the right `ms-settings:` page. The app never changes security settings itself.

---

## Phase 9: Shipping

- **Installer**: WiX v5 MSI, or Inno Setup, installing into `Program Files\PCOptimizer` **(decide and verify)**.
  - Writes the `%ProgramData%\PCOptimizer` ACLs.
  - Uninstalling removes the scheduled task and the Run entry.
- **Code signing**:
  - Sign the App, Broker and the MSI.
  - The broker could also check the client's signature, not only its path. That's stronger than the path check.
  - Certificate options: Azure Trusted Signing or an OV/EV certificate. **Compare current prices before choosing.**
- **Updates**: the app checks a signed version manifest you host. The download is checked against the signature before it runs. You must choose where it's hosted, because this is the only network call the app makes, and the app must let users turn it off.
- **Crash handling**: a local crash log only. Nothing is sent automatically.
- **Release checklist**: AOT publish, signed files, test on a clean VM for Windows 10 and Windows 11, upgrade from the previous version, and an uninstall that leaves nothing behind.

---

## Never build

- RAM "cleaners" (`EmptyWorkingSet` on every process).
- Registry cleaners.
- TCP or "internet booster" tweaks.
- Turning off services in bulk.
- "Debloat" scripts.
- Clearing the Prefetch folder.
- Kernel drivers for temperatures, including WinRing0 (CVE-2020-14979).

These cause harm or give no measurable benefit, and they would undermine trust in the features above.
