<div align="center">
  <img src="assets/keynova.png" alt="Keynova logo" width="112" />
  <h1>Keynova</h1>
  <p><strong>Your keyboard. Your workflow. One launcher.</strong></p>
  <p>A free, open-source Raycast alternative for Windows, Linux, and macOS.<br />A modern application launcher, command palette, and productivity tool built with C# and Avalonia UI.</p>
  <p>
    <a href="https://igorbabayan.github.io/keynova/"><img alt="Official website" src="https://img.shields.io/badge/Website-Keynova-5EA2F7?logo=github" /></a>
    <a href="https://github.com/IgorBabayan/keynova/releases/latest"><img alt="GitHub releases" src="https://img.shields.io/github/v/release/IgorBabayan/keynova?color=5EA2F7&label=Release" /></a>
    <a href="https://github.com/IgorBabayan/keynova/actions/workflows/ci.yml?query=branch%3Adevelopment"><img alt="CI" src="https://img.shields.io/github/actions/workflow/status/IgorBabayan/keynova/ci.yml?branch=development&label=CI" /></a>
    <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white" />
    <img alt="Avalonia UI 12" src="https://img.shields.io/badge/Avalonia_UI-12-8B5CF6" />
    <a href="LICENSE"><img alt="MIT license" src="https://img.shields.io/badge/License-MIT-green.svg" /></a>
    <img alt="Windows, Linux, macOS" src="https://img.shields.io/badge/Platform-Windows%20%7C%20Linux%20%7C%20macOS-5865F2" />
  </p>
  <p><a href="https://igorbabayan.github.io/keynova/">Official Website</a> · <a href="https://github.com/IgorBabayan/keynova/releases/latest">Download</a> · <a href="https://github.com/IgorBabayan/game-dock/releases/latest">Download via GameDock</a> · <a href="#features">Features</a> · <a href="#screenshots">Screenshots</a> · <a href="#build-from-source">Build from source</a> · <a href="https://github.com/IgorBabayan/keynova/issues">Report an issue</a></p>
  <img src="docs/screenshots/launcher.png" alt="Keynova application launcher with favorites and search results" width="760" />
</div>

## Overview

Keynova brings applications, system commands, files, calculations, and everyday shortcuts into a single keyboard-driven interface. Open the launcher with a global shortcut, type what you need, and run an action without interrupting your workflow.

Designed as an open-source, cross-platform Raycast alternative, Keynova combines a minimal interface with customizable themes, application-specific shortcuts, and operating-system integrations. It is an independent project and is not affiliated with Raycast.

> **Development status:** Keynova has published its first release and is under active development. Download the [latest release](https://github.com/IgorBabayan/keynova/releases/latest). The latest development source code is available on the [`development`](https://github.com/IgorBabayan/keynova/tree/development) branch. The `release` branch is reserved for published versions. Some integrations vary by operating system and desktop session.

## Features

### Application launcher

- Discover installed applications and display their native icons.
- Find applications and commands using fuzzy search.
- Pin favorites for quick access and use local frequency and recency to rank results.
- Open applications, switch to running windows where supported, or start a new instance.
- Access contextual actions, including running supported applications as administrator on Windows.
- Rebuild the application index and configure additional application directories.

### Keyboard shortcuts

- Open or hide Keynova with a configurable global shortcut (`Alt + Space` by default).
- Assign individual applications their own system-wide shortcuts.
- Launch applications directly without opening the main launcher.
- Navigate search results and access contextual actions using the keyboard.

### Built-in productivity tools

| Tool | Description |
| --- | --- |
| Calculator | Evaluate arithmetic and percentages directly in the search field. |
| Search Files | Find files and folders using the built-in file index. |
| Clipboard History | Access previously copied content on supported desktop sessions. |
| Web Search | Search the web using a configured search engine. |
| Quick Links | Save frequently used URLs and create keyword-driven search templates. |
| Open URLs and Paths | Open a web address, file, or directory directly from search. |
| System Information | View system details and copy individual values. |
| System Commands | Access supported power actions, settings, and application management commands. |

### Appearance and customization

- System, light, dark, and high-contrast themes.
- Built-in color schemes including Keynova, Night Owl, Light Owl, and Catppuccin variants.
- Custom accent colors, interface scaling, and result density.
- Top-center or screen-center placement, adjustable width and height, and configurable vertical offset.
- Monitor selection, animations, opacity, and backdrop blur where supported.
- Reduced-motion and accessibility options.

### Extensions

- Enable or disable built-in commands individually.
- Install extensions from folders containing an `extension.json` manifest.
- Add custom color schemes through declarative theme extensions.
- Review and approve executable command extensions before allowing them to run.

### Desktop integration

- Launch automatically at login and optionally start hidden.
- Show a system tray or menu bar icon where supported.
- Hide the launcher after executing an action or losing focus.
- Configure whether the launcher clears its search when reopened.
- Keep application usage ranking local to the computer.

## Screenshots

<details open>
  <summary><strong>General settings</strong></summary>
  <br />
  Configure startup, tray behavior, search preferences, and application activation.
  <br /><br />
  <img src="docs/screenshots/settings-general.png" alt="Keynova general settings" width="862" />
</details>

<details open>
  <summary><strong>Appearance</strong></summary>
  <br />
  Personalize themes, accent colors, monitor selection, and window placement.
  <br /><br />
  <img src="docs/screenshots/settings-appearance.png" alt="Keynova appearance settings" width="862" />
</details>

<details>
  <summary><strong>Keyboard shortcuts</strong></summary>
  <br />
  Configure the launcher shortcut and assign hotkeys to individual applications.
  <br /><br />
  <img src="docs/screenshots/settings-shortcuts.png" alt="Keynova shortcuts settings" width="862" />
</details>

<details>
  <summary><strong>Extensions and commands</strong></summary>
  <br />
  Manage installed extensions, themes, and built-in commands.
  <br /><br />
  <img src="docs/screenshots/settings-extensions.png" alt="Keynova extensions and command settings" width="862" />
</details>

## Download and installation

Download Keynova from the [official website](https://igorbabayan.github.io/keynova/) or the [latest GitHub release](https://github.com/IgorBabayan/keynova/releases/latest).

<div align="center">
  <a href="https://github.com/IgorBabayan/keynova/releases/latest"><img alt="Download Keynova" src="https://img.shields.io/badge/Download-Keynova-5EA2F7?style=for-the-badge&logo=github&logoColor=white" /></a>
  <a href="https://github.com/IgorBabayan/game-dock/releases/latest"><img alt="Get GameDock" src="https://img.shields.io/badge/Download_via-GameDock-5865F2?style=for-the-badge&logo=github&logoColor=white" /></a>
</div>

Self-contained release packages are available for the following platforms:

| Platform | Architecture | Package formats |
| --- | --- | --- |
| Windows | x64, ARM64 | `.exe` installer, portable `.zip` |
| Linux | x64, ARM64 | `.AppImage`, `.deb`, `.rpm` |
| macOS | Intel, Apple Silicon | `.dmg` |

Packaged releases include the .NET runtime; a separate SDK is only required to build from source. Check the release notes for platform-specific requirements and the `SHA256SUMS.txt` file for package checksums. `SHA256SUMS.txt.sig` is its signature, which Keynova checks before it installs an update.

### Download via GameDock

[GameDock](https://github.com/IgorBabayan/game-dock) is a companion application launcher. You can [download GameDock](https://github.com/IgorBabayan/game-dock/releases/latest) and install Keynova through its catalog if it is listed. Alternatively, download Keynova directly from GitHub Releases.

### Windows

Download the installer for your architecture and follow the setup instructions, or extract the portable ZIP and launch `keynova.exe`. Windows SmartScreen may show a warning for unsigned installers; check the release notes and verify the source before proceeding.

### Linux

Choose the package appropriate for your distribution. For example, after downloading an AppImage:

```bash
chmod +x ./keynova-0.1.0-x86_64.AppImage
./keynova-0.1.0-x86_64.AppImage
```

This example uses the v0.1.0 x64 package. Substitute the actual downloaded filename for your version and architecture. AppImage may require FUSE support on your distribution. Debian/Ubuntu and RPM-based distributions can use their corresponding native package format.

### macOS

Open the downloaded DMG and drag Keynova into Applications. macOS may require approval on first launch if the package is not notarized. Review the release notes and only approve a build you trust.

## Platform compatibility

Keynova uses platform-specific services rather than assuming every desktop environment offers the same capabilities.

- **Windows:** native application discovery, global hotkeys, window activation, and supported elevated launches.
- **Linux (X11):** desktop-entry discovery, global shortcuts, clipboard history, and limited window activation.
- **Linux (Wayland):** application discovery and launching are supported by the platform layer, but native global shortcut registration, clipboard monitoring, automatic paste, and activation of existing windows are not currently implemented for Wayland.
- **macOS:** native application bundle discovery and platform-specific shortcut and desktop integrations. Elevated GUI launches are not supported by the macOS platform layer.

Check **Settings → Advanced** for capabilities available in your current desktop session.

### Wayland shortcuts

Bind the following command in your desktop environment's keyboard shortcut settings (assuming Keynova is installed on your `PATH`):

```bash
keynova --toggle
```

For a compositor such as Hyprland, use your compositor's native keybinding configuration to execute the same command. This opens or hides Keynova without relying on X11 global hotkeys.

## Quick start

1. Start Keynova.
2. Press `Alt + Space` (Option + Space on macOS) where native global shortcuts are available, or use your compositor shortcut on Wayland.
3. Type an application name, command, URL, or calculation.
4. Select a result and press `Enter` to execute its primary action.
5. Open Settings to customize the launcher, shortcuts, themes, and extensions.

| Shortcut | Action |
| --- | --- |
| `Alt + Space` | Toggle the launcher (default, where supported). |
| `↑` / `↓` | Navigate search results. |
| `Enter` | Execute the selected result. |
| `Ctrl + K` | Open the action panel (as shown on Windows). |
| `Alt + 1`, `Alt + 2`, … | Open the corresponding numbered favorite when shown. |

The displayed shortcuts and modifier keys may vary by platform.

### Command-line integration

Use Keynova from scripts or desktop keybindings when the executable is available on your `PATH`:

```bash
keynova --toggle
keynova --command keynova.settings
keynova --command keynova.reindex
keynova --command keynova.toggle-launch-at-login
```

## Build from source

### Requirements

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (see `global.json` for the SDK selection).
- Git.
- A supported desktop environment and any native dependencies required by Avalonia for your operating system.

### Clone and run

```bash
git clone --branch development https://github.com/IgorBabayan/keynova.git
cd keynova
dotnet restore Keynova.sln
dotnet build Keynova.sln -c Release --no-restore
dotnet run --project src/Keynova.Desktop -c Release --no-build
```

### Run tests

```bash
dotnet test Keynova.sln -c Release
```

On Linux, a virtual X server can be used to exercise X11 integrations, as in CI:

```bash
XDG_SESSION_TYPE=x11 xvfb-run -a -s "-screen 0 1280x1024x24 -noreset" dotnet test Keynova.sln -c Release
```

Install Xvfb first if it is not already available.

## Technology stack

| Technology | Purpose |
| --- | --- |
| C# / .NET 10 | Application runtime and core logic |
| Avalonia UI 12 | Cross-platform desktop interface |
| CommunityToolkit.Mvvm | MVVM view models and commands |
| Microsoft.Extensions.Hosting / DependencyInjection | Hosting and service composition |
| Entity Framework Core / SQLite | Persistence |
| Serilog | Structured logging |
| MSTest | Unit, integration, and UI testing |
| GitHub Actions | Cross-platform CI and release packaging |

The project separates domain logic, application services, infrastructure, presentation, extensions, and OS-specific implementations. See the [`src`](https://github.com/IgorBabayan/keynova/tree/development/src) and [`tests`](https://github.com/IgorBabayan/keynova/tree/development/tests) directories on the development branch.

## Contributing

Bug reports, feature suggestions, and pull requests are welcome.

- Report bugs and request features in [GitHub Issues](https://github.com/IgorBabayan/keynova/issues).
- Fork the repository and create a feature branch from `development`.
- Build the project and run the tests before opening a pull request against `development`.
- For platform-specific bugs, include your OS, architecture, and desktop session (for Linux), along with steps to reproduce the issue.

## License

Keynova is distributed under the [MIT License](LICENSE).

Copyright © 2026 Igor Babayan. Third-party notices are available in [`THIRD-PARTY-NOTICES.txt`](https://github.com/IgorBabayan/keynova/blob/development/THIRD-PARTY-NOTICES.txt).

---

<div align="center">
  <strong>Keynova — make your desktop work the way you do.</strong>
  <br />
  <a href="https://igorbabayan.github.io/keynova/">Official Website</a> · <a href="https://github.com/IgorBabayan/keynova/releases/latest">Download</a> · <a href="https://github.com/IgorBabayan/keynova/issues">Issues</a>
  <br />
  If you find Keynova useful, consider giving the project a star on GitHub.
</div>
