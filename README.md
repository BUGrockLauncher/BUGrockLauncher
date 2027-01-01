# BUGrock Launcher

[![Release: v1.3.4](https://img.shields.io/badge/Release-v1.3.4-10b981?style=for-the-badge&logo=github)](https://github.com/BUGrockLauncher/BUGrockLauncher/releases)
[![Website](https://img.shields.io/badge/Website-bugrocklauncher.github.io-9e1f9e?style=for-the-badge&logo=githubpages)](https://bugrocklauncher.github.io/)
[![Discord](https://img.shields.io/badge/Discord-Join%20Community-5865F2?style=for-the-badge&logo=discord&logoColor=white)](https://discord.gg/wTR5GVSEDV)
[![Platform: Windows x64](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20x64-2b6cb0?style=for-the-badge&logo=windows)](https://github.com/BUGrockLauncher/BUGrockLauncher)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg?style=for-the-badge)](LICENSE.txt)

A modular **Minecraft Bedrock Edition Launcher for Windows 10 & 11 (x64)** focused on version management, multi-instance data isolation, optional world backups, and direct add-on importing across both **GDK (`.msixvc`)** and legacy **UWP (`.appx`)** packages.

---

## Downloads & Editions

Every release is packaged into two distinct distributions available on the [**Releases Page**](https://github.com/BUGrockLauncher/BUGrockLauncher/releases):

| Distribution | Download Size | Runtimes Included | Best For |
| :--- | :--- | :--- | :--- |
| **Full Standalone Edition** (`Full-Standalone-win-x64.zip`) | ~80 MB | **Yes** (.NET 8 Runtime + VC++ 2015–2022 + Pure C# Helpers in `BUGrock_Launcher_Bin\`) | **Immediate Play** — Zero prerequisites required. Clean root folder with smart `~3.5 MB` Delta Auto-Updates. |
| **Lite Edition** (`Lite-win-x64.zip`) | ~10 MB | **No** (Uses system runtimes) | **Minimal Storage** — Fast download for systems with `.NET 8 Desktop Runtime` already installed. |

---

## Core Features

### 1. Version Manager (GDK & UWP)
- **Version Support**: Installs and launches official Bedrock Release, Preview, and Beta versions from a self-hosted version catalog mirror (`catalog/`) with automatic fallback and embedded offline catalogs.
- **4-Worker Work-Stealing Downloader**: Splits large packages across 4 concurrent range workers with persistent **Pause & Resume** (`▶ CONTINUE` / `🗑 Cancel` cards in **Installations**) and cryptographic `FileDigest` + Microsoft Authenticode verification.
- **Dual Package Formats**: Supports modern **GDK (`.msixvc`)** packages (via pure C# `BUGrockStageCopy` & `BUGrockGdkBridge`) and legacy **UWP (`.appx`)** packages.
- **Import Package**: Sideload local `.appx` or `.msixvc` files via file picker or drag-and-drop.

### 2. Multi-Instance Isolation & Profile Portability (`Edit Instances`)
- **Isolated Profiles**: Create, clone, rename, and manage separate game instances in the **Edit Instances** tab, with live progress bars across Clone, Upgrade, and Uninstall.
- **Export & Import (`.bugrockprofile`)**: Export full instances or worlds/data-only profiles with your settings and restore them anytime via **Import Profile**.
- **Data Protection**: Each instance uses its own isolated `com.mojang` folder inside the launcher directory via portable junctions so switching versions does not overwrite or corrupt existing worlds.

### 3. Smart Incremental World Backup
- **Incremental Zip Backups**: Optional pre-launch or manual world backup that skips unchanged worlds and stores clean world folders (`<WorldName>_<FolderId>`) inside version-named `.zip` archives.
- **Local Data Directory**: Quick shortcut in the sidebar to open the active Minecraft saves folder in Windows Explorer.

### 4. Built-in Add-ons, Drag & Drop & Servers Browser
- **Integrated Content Tabs**: Embedded WebView2 tabs for **MCPEDL** and **CurseForge** (`Add-ons & Mods`, `Texture Packs`, `Maps & Worlds`, `Skins & Packs`).
- **Elevated Drag & Drop**: Drop `.mcpack`, `.mcaddon`, `.mcworld`, `.mctemplate`, and `.zip` archives anywhere on the launcher window for automatic background detection and installation.
- **Servers List**: Built-in `minecraftpocket-servers.com` browser with 1-click `minecraft://` quick-join.

### 5. Skin Manager, Discord Rich Presence & Settings
- **3D Skin Preview**: Preview and upload custom `.png` character skins directly from the sidebar.
- **Discord Rich Presence**: Shows your active Minecraft Bedrock version on Discord with **Website** and **Join Discord** quick buttons.
- **Low-Performance Mode**: Toggle in **Settings & Tools** to disable UI animations on lower-end PCs.

### 6. Auto-Updater & System Diagnostics (`BUGrock_Check`)
- **GitHub Auto-Updater & Delta Patches**: Automatically checks for updates on startup (configurable in **Settings & Tools**), verifies `SHA256SUMS.txt`, and downloads lightweight `~3.5 MB` app-only patches when the .NET 8 runtime layout is unchanged.
- **Clean Root Layout**: Stores all .NET 8 runtime DLLs and helper binaries inside `BUGrock_Launcher_Bin\`, leaving only `BUGrock_Launcher.exe` and documentation in the root folder.
- **Dependency Check & Repair**: Bundled utility to check and start required Windows deployment and gaming services (`AppXSvc`, `ClipSvc`, `GamingServices`, `wuauserv`) and verify `Microsoft.WindowsAppRuntime.1.8` for GDK `1.26+`.

---

## System Requirements

| Component | Required For | Notes |
| :--- | :--- | :--- |
| **Operating System** | All Editions | Windows 10 (Build 17763+) or Windows 11 (64-bit) |
| **Windows Developer Mode** | UWP Versions | Required by Windows to sideload `.appx` packages (`Settings > System > For developers`) |
| **.NET 8.0 Desktop Runtime (x64)** | Lite Edition Only | [Download .NET 8](https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe) (Pre-bundled in Full Standalone) |
| **Visual C++ 2015–2022 (x64)** | Lite Edition Only | [Download VC++ Redist](https://aka.ms/vs/17/release/vc_redist.x64.exe) (Pre-bundled in Full Standalone) |
| **Microsoft Edge WebView2** | In-app Browsers | Pre-installed on Windows 10/11; handles mod and server browser tabs |

---

## Quick Setup Guide

1. Download **`BUGrock-Launcher-Full-Standalone-win-x64.zip`** (or **`Lite`**) from [**Releases**](https://github.com/BUGrockLauncher/BUGrockLauncher/releases).
2. Enable **Developer Mode** in Windows (`Settings > System > For developers > Developer Mode: ON`).
3. Extract the ZIP archive to a short path (e.g., `C:\Games\BUGrock` or `D:\BUGrock`) to prevent Windows `MAX_PATH` file path truncation.
4. Run **`BUGrock_Launcher.exe`**.
5. Switch to the **Installations** tab to install your desired Bedrock version, then return to **Play** and launch the game.

---

## Building from Source

### Prerequisites
- **Visual Studio 2022** or **.NET 8.0 SDK** (`net8.0-windows10.0.17763.0`)

### Build Commands
```powershell
# 1. Compile lightweight x64 helper utilities & root bootstrapper (using built-in Windows .NET Framework csc.exe)
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /target:winexe /platform:x64 /optimize+ /win32icon:"BUGrockLauncher\Assets\bugrock.ico" /out:"publish\Helpers\BUGrock_Check.exe" BUGrockCheck\Program.cs
& $csc /nologo /target:winexe /platform:x64 /optimize+ /win32icon:"BUGrockLauncher\Assets\bugrock.ico" /out:"publish\Helpers\BUGrockStageCopy.exe" BUGrockStageCopy\Program.cs
& $csc /nologo /target:winexe /platform:x64 /optimize+ /win32icon:"BUGrockLauncher\Assets\bugrock.ico" /out:"publish\Helpers\BUGrockGdkBridge.exe" BUGrockGdkBridge\Program.cs
& $csc /nologo /target:winexe /platform:x64 /optimize+ /win32icon:"BUGrockLauncher\Assets\bugrock.ico" /win32manifest:"BUGrockLauncher\app.manifest" /out:"publish\Helpers\BUGrock_Launcher_Stub.exe" BUGrockBootstrap\Program.cs

# 2. Publish Lite Edition
dotnet publish BUGrockLauncher/BUGrockLauncher.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish/Lite
Copy-Item publish\Helpers\BUGrock_Check.exe, publish\Helpers\BUGrockStageCopy.exe, publish\Helpers\BUGrockGdkBridge.exe -Destination publish\Lite -Force

# 3. Publish Full Standalone Edition (modular layout inside BUGrock_Launcher_Bin)
dotnet publish BUGrockLauncher/BUGrockLauncher.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o publish/Standalone/BUGrock_Launcher_Bin
Copy-Item publish\Helpers\BUGrock_Check.exe, publish\Helpers\BUGrockStageCopy.exe, publish\Helpers\BUGrockGdkBridge.exe -Destination publish\Standalone\BUGrock_Launcher_Bin -Force
Copy-Item publish\Helpers\BUGrock_Launcher_Stub.exe -Destination publish\Standalone\BUGrock_Launcher.exe -Force
```

---

## Legal & License

- **License**: BUGrock Launcher is free and open-source software licensed under the **GNU General Public License v3.0 (GPL-3.0)**. See [LICENSE.txt](LICENSE.txt) for full terms.
- **Third-Party Libraries**: Uses `Newtonsoft.Json` (MIT), `Microsoft.Web.WebView2` (Microsoft WebView2 SDK License), and `Epilogue` / `Tajawal` fonts (SIL OFL 1.1). See [THIRD-PARTY-LICENSES.md](THIRD-PARTY-LICENSES.md).
- **Project History & Attribution**: Releases prior to `v1.2.0` included code and C++ helpers adapted from [MCLauncher](https://github.com/MCMrARM/mc-w10-version-launcher) (`WUTokenHelper`, `GDKDecryptHelper`, `GDKLaunchShim`, `WUProtocol`, `VersionDownloader`, and `LinkResolver`). Starting with `v1.2.0`, all of those files were removed and rewritten from scratch in pure C# / .NET 8, making the codebase 100% original to BUGrock Launcher.
- **Disclaimer**: **NOT AN OFFICIAL MINECRAFT PRODUCT. NOT APPROVED BY OR ASSOCIATED WITH MOJANG OR MICROSOFT.** *Minecraft* is a registered trademark of Mojang Synergies AB / Microsoft Corporation.
