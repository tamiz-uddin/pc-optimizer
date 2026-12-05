<div align="center">

<h1>⚡ PC Optimizer 4</h1>

<p><strong>A modern, privacy-first Windows 10 &amp; 11 system monitor, cleaner, tuner, and autonomous AI agent — built natively with WinUI 3 &amp; .NET 10.</strong></p>

<p>
  <a href="https://tamiz-uddin.github.io/pc-optimizer/">
    <img alt="Website" src="https://img.shields.io/badge/Website-Landing_Page-7C3AED?style=for-the-badge&logo=githubpages&logoColor=white" />
  </a>
  <a href="https://github.com/tamiz-uddin/pc-optimizer/releases/latest">
    <img alt="Download MSI" src="https://img.shields.io/badge/Download-v4.1.0_MSI_Installer-2563EB?style=for-the-badge&logo=windows11&logoColor=white" />
  </a>
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white" />
  <img alt="WinUI 3" src="https://img.shields.io/badge/WinUI_3-Fluent_Design-0078D4?style=for-the-badge&logo=windows11&logoColor=white" />
  <img alt="Platform" src="https://img.shields.io/badge/Windows-10_%2F_11_x64-0078D6?style=for-the-badge&logo=windows&logoColor=white" />
  <img alt="Privacy" src="https://img.shields.io/badge/Telemetry-Zero-22C55E?style=for-the-badge" />
  <img alt="Tests" src="https://img.shields.io/badge/Core_Tests-85_Passing-10B981?style=for-the-badge" />
</p>

<p>
  <a href="#-key-features">Features</a> •
  <a href="#-autonomous-ai-agent">AI Agent</a> •
  <a href="#-screenshots">Screenshots</a> •
  <a href="#-security-first-architecture">Security</a> •
  <a href="#-quick-start">Quick Start</a> •
  <a href="#-anti-snake-oil-pledge">Philosophy</a>
</p>

<br />

<img src="docs/screenshots/dashboard.png" alt="PC Optimizer 4 Dashboard" width="960" />

</div>

---

## Why PC Optimizer 4?

Most "PC optimizer" tools are bloated, run permanently elevated as Administrator, phone home with telemetry, or break Windows with dangerous registry/RAM cleaners. **PC Optimizer 4** takes the exact opposite approach:

| Pillar | How PC Optimizer 4 Does It |
|---|---|
| **🛡️ Least-Privilege by Design** | The WinUI 3 app runs strictly unprivileged (`asInvoker`). Admin operations run through a tiny isolated `PCOptimizer.Broker` helper over a per-SID named pipe with **no free-form paths or shell inputs**. |
| **🔒 100% Local & Privacy-First** | Zero telemetry, zero analytics, zero accounts. All logs redact `%USERPROFILE%`, and opt-in AI API keys are encrypted with Windows **DPAPI** (`CryptProtectData`). |
| **🤖 Autonomous AI Agent (`Ctrl+K`)** | Inspects live telemetry across **10 read-only tools** and proposes **14 verified, reversible actions** — works with **Built-in Offline Smart Agent**, **Local Ollama**, **Google Gemini**, or **OpenAI-Compatible** servers (LM Studio / OpenRouter). |
| **↩️ Reversible & Transparent** | Every setting change writes to a dual **User / Admin Change Journal** with one-click **Undo**, System Restore points before admin changes, and Recycle Bin safety for user files. |

---

## 📸 Screenshots

<table>
  <tr>
    <td width="50%">
      <strong>🤖 Autonomous AI Agent (<code>Ctrl+K</code>)</strong><br />
      <sub>Multi-step tool inspection, collapsible execution traces, autonomy modes, Before → After verification, and inline Undo.</sub><br /><br />
      <img src="docs/screenshots/ai-agent.png" alt="AI Agent" />
    </td>
    <td width="50%">
      <strong>🩺 Health &amp; Security + AI Doctor</strong><br />
      <sub>Instant native Defender/Firewall checks, SMART disk &amp; battery wear, crash diagnostics, HTML export, and AI diagnosis.</sub><br /><br />
      <img src="docs/screenshots/health.png" alt="Health and Security" />
    </td>
  </tr>
  <tr>
    <td width="50%">
      <strong>📊 Processes &amp; Efficiency Mode</strong><br />
      <sub>Live CPU, RAM, and per-app GPU utilization, EcoQoS throttling, offline memory-leak alerts, and 1-click Ask AI.</sub><br /><br />
      <img src="docs/screenshots/processes.png" alt="Processes" />
    </td>
    <td width="50%">
      <strong>🧹 Link-Safe Cleaner</strong><br />
      <sub>Preview-before-delete for Temp, GPU shaders, Chrome/Edge/Brave, 9 developer caches, Windows Update, DISM &amp; DNS flush.</sub><br /><br />
      <img src="docs/screenshots/cleaner.png" alt="Cleaner" />
    </td>
  </tr>
  <tr>
    <td colspan="2" align="center">
      <strong>⚡ Power &amp; Reversible Performance Profiles</strong><br />
      <sub>Game, Focus, and Battery Saver presets with EcoQoS auto-throttling and automatic trigger-app switching.</sub><br /><br />
      <img src="docs/screenshots/performance.png" alt="Power and Profiles" width="840" />
    </td>
  </tr>
</table>

---

## ✨ Key Features

- **Real-Time Dashboard** — 270° radial gauges, gradient sparklines with live dots, commit-charge tracking, system pulse strip, and color-coded drive capacity bars.
- **Health & Security** — Plain-English findings (no arbitrary "health score") covering drives, SMART health/wear/temperature, battery degradation, pending restarts, 7-day crashes, Defender, Firewall, BitLocker, TPM, Secure Boot, SMBv1, and UAC. Exports styled `.html` & `.txt` reports locally.
- **Processes & Offline Leak Detection** — Live CPU, RAM, and PDH GPU % per app, Windows 11 Efficiency Mode (EcoQoS + idle priority), proactive throttling suggestions, and an offline **Memory Leak Detector**.
- **24-Hour Activity Timeline** — Persistent local history ring buffer with clickable **Auto-Detected CPU Spikes** to jump directly to the exact moment and culprit process.
- **Startup Manager** — Scans `HKCU`/`HKLM` Run keys, Startup folders, Scheduled Tasks, and non-Windows Services in parallel with Authenticode signature verification, Windows boot-time history (Event 100/101), and critical Windows service protection.
- **Link-Safe Cleaner** — Handle-based, TOCTOU-safe folder deletion (`FILE_FLAG_OPEN_REPARSE_POINT` without `FILE_SHARE_DELETE`) across user, browser, developer (`npm`, `pnpm`, `Yarn`, `NuGet`, `pip`, `Gradle`, `Maven`, `Cargo`), and elevated Windows targets.
- **Storage Analyzer, Duplicate Finder & Smart Advisor** — Parallel folder scanner with interactive multi-hue **Squarified Treemap**, `XxHash128` duplicate finder, and an offline **Smart Advisor** that flags stale `node_modules`/`.venv`/`target` folders and old large Downloads.
- **Apps & Uninstaller** — Silent `winget` update manager + desktop app uninstaller with safe per-user leftover scanning (Recycle Bin for folders, `.reg` backup + Undo for registry keys).
- **Tray Mode, Proactive Alerts & Sunday Maintenance** — Lightweight tray icon (survives `explorer.exe` restarts, pauses GPU PDH polling while hidden), toast alerts with 6-hour cooldowns, and customizable non-elevated weekly cleanup.

---

## 🤖 Autonomous AI Agent

Press **`Ctrl+K`** from anywhere in the app to open the **AI Agent**:

- **4 Provider Modes** (configured in **Settings → AI Assistant**, with English & Bangla/Banglish language support):
  1. **Built-in Offline Smart Agent** — 100% offline, zero setup, zero internet.
  2. **Local Ollama** — Connects strictly to `localhost` / `127.0.0.1`.
  3. **Google Gemini API (BYOK)** — User API key encrypted via Windows DPAPI, sent via header.
  4. **OpenAI-Compatible** — Works with **LM Studio**, **OpenRouter**, **Groq**, or **OpenAI**.
- **10 Read-Only Inspection Tools**: System Status, Top Processes, Health & Security, Cleanup Scan, Startup Items, 24h Activity Spikes, Smart Storage Advisor, Winget Updates, Installed Apps, Change History.
- **14 Safe Action Tools**: Clean User/System Targets, Flush DNS, Efficiency Mode, End Process, Performance Profiles, Power Plans, Startup Toggle, Recycle Stale Advisor Items (by opaque ID), Winget Upgrade, Undo History Entry, Create Restore Point, Full Hardware Health, Navigate Page.
- **Autonomy & Verification**: Toggle between **Ask before every action** and **Auto-run Safe & Reversible** (`Caution` and `Admin UAC` actions always require explicit confirmation), complete with **Before → After** impact telemetry, **Inline Undo**, and rich native **Markdown** rendering.

---

## 🔐 Security-First Architecture

```mermaid
flowchart LR
    App["PCOptimizer.App.exe\n(WinUI 3 · asInvoker)"]
    Pipe["Per-SID Named Pipe\n(Network Logons Denied)"]
    Broker["PCOptimizer.Broker.exe\n(requireAdministrator · 2m Idle Exit)"]
    Journal["%ProgramData%\\PCOptimizer\n(Admin-Write-Only ACL)"]

    App -->|"Fixed BrokerOperation Enum\n+ Opaque Alphanumeric TargetId"| Pipe
    Pipe -->|"Kernel QueryFullProcessImageNameW\nClient Path Verification"| Broker
    Broker -->|"Handle-Based TOCTOU-Safe Clean\n& Fresh Re-Enumeration"| Journal
```

| Project | Role |
|---|---|
| `src/PCOptimizer.App` | Unpackaged WinUI 3 interface running as standard user (`asInvoker`). |
| `src/PCOptimizer.Core` | UI-free monitoring, cleaning, startup, storage, health, intelligence, AI & broker protocol. |
| `src/PCOptimizer.Broker` | Isolated elevated helper (`requireAdministrator`) accepting only fixed `BrokerOperation` commands. |
| `tests/PCOptimizer.Tests` | 85 xUnit tests covering security boundaries, protocol v2, hardening, intelligence & AI parsing. |

---

## 🚀 Quick Start

### Option 1: Install via MSI (Recommended — No .NET Runtime Required)
Download the latest self-contained Windows x64 installer from [**GitHub Releases**](https://github.com/tamiz-uddin/pc-optimizer/releases/latest) (`PCOptimizer-4.1.0-x64.msi`) and run it. It installs into `Program Files\PC Optimizer` with an admin-only ACL on `%ProgramData%\PCOptimizer` and seamlessly upgrades previous versions.

### Option 2: Build from Source
#### Prerequisites
- Windows 10 (1809+) or Windows 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/)

#### Build & Run
```powershell
# Build Release (ReadyToRun) — also generates root PCOptimizer.exe launcher
dotnet build src\PCOptimizer.App\PCOptimizer.App.csproj -c Release

# Run unit tests (85 tests)
dotnet test tests\PCOptimizer.Tests\PCOptimizer.Tests.csproj

# Launch the app
.\src\PCOptimizer.App\bin\Release\net10.0-windows10.0.19041.0\win-x64\PCOptimizer.App.exe
```

### Build MSI Installer (WiX v5)
```powershell
.\build-installer.ps1
```
Publishes a self-contained Release build to `artifacts\publish` and builds `artifacts\installer\PCOptimizer-4.1.0-x64.msi`, installing per-machine into `Program Files\PC Optimizer` with an admin-only ACL on `%ProgramData%\PCOptimizer`. Pass `-NativeAot` once the Visual Studio C++ workload is installed.

---

## 🚫 Anti-"Snake Oil" Pledge

PC Optimizer 4 will **never** ship harmful or placebo features:
- ❌ RAM "cleaners" (`EmptyWorkingSet` loops)
- ❌ Registry "cleaners"
- ❌ TCP / "Internet booster" hacks
- ❌ Bulk Windows service disablers or "debloat" scripts
- ❌ Clearing the Windows Prefetch folder
- ❌ Vulnerable kernel drivers (e.g., WinRing0 / CVE-2020-14979)

---

## 🗺️ Roadmap

See [docs/ROADMAP.md](docs/ROADMAP.md) for the full phase-by-phase build status and upcoming items (SRUM 30-day usage history, real-time ETW per-app I/O, code signing, and signed auto-updates).
