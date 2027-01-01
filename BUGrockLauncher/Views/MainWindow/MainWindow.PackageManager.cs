using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using BUGrockLauncher.Commands;
using BUGrockLauncher.Helpers;
using BUGrockLauncher.Models;
using BUGrockLauncher.Services;
using BUGrockLauncher.Views.Dialogs;
using Windows.ApplicationModel;
using Version = BUGrockLauncher.Models.Version;

namespace BUGrockLauncher
{
    public partial class MainWindow
    {
        public ICommand LaunchCommand => new RelayCommand(p => { if (p is Version v) InvokeLaunch(v); });
        public ICommand RemoveCommand => new RelayCommand(p => { if (p is Version v) InvokeRemove(v); });
        public ICommand DownloadCommand => new RelayCommand(p => { if (p is Version v) InvokeDownload(v); });
        public ICommand ContinueDownloadCommand => new RelayCommand(p => { if (p is Version v) InvokeContinueDownload(v); });
        public ICommand CancelPendingDownloadCommand => new RelayCommand(p => { if (p is Version v) InvokeCancelPendingDownload(v); });
        public ICommand RenameCommand => new RelayCommand(p => { if (p is Version v) InvokeRename(v); });
        public ICommand DuplicateCommand => new RelayCommand(p => { if (p is Version v) InvokeDuplicate(v); });
        public ICommand UpgradeCommand => new RelayCommand(p => { if (p is Version v) InvokeUpgrade(v); });
        public ICommand ExportCommand => new RelayCommand(p => { if (p is Version v) InvokeExport(v); });

        private bool _externalSwitchWarningConfirmed;

        private string GetPackagePath(Package pkg) => WindowsPackageDeploymentService.TryGetPackageInstallPath(pkg);

        private Task UnregisterPackage(string packageFamily, Version? version, bool skipBackup)
        {
            return WindowsPackageDeploymentService.UnregisterFamilyAsync(
                packageFamily,
                skipBackup,
                ConfirmExistingTemporaryWorldBackup,
                pct => UpdateVersionDeploymentProgress(version, pct));
        }

        private void UpdateVersionDeploymentProgress(Version? version, int pct)
        {
            UpdateHeroProgress($"Staging package... {pct}% ({100 - pct}% remaining)", pct, false);
            if (version?.StateChangeInfo != null)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (version.StateChangeInfo != null)
                    {
                        version.StateChangeInfo.MaxProgress = 100;
                        version.StateChangeInfo.Progress = pct;
                    }
                });
            }
        }

        private void InvokeLaunch(Version v)
        {
            if (_hasLaunchTask) return;
            _hasLaunchTask = true;

            Task.Run(async () =>
            {
                try
                {
                    if (UserPrefs.WorldAutoBackupEnabled)
                    {
                        try
                        {
                            string verNum = v.VersionParts.Length > 0 ? string.Join(".", v.VersionParts) : v.Name;
                            string targetName = !string.IsNullOrWhiteSpace(v.CustomInstanceName)
                                ? v.CustomInstanceName
                                : (!string.IsNullOrWhiteSpace(v.Name) ? v.Name : "Minecraft");
                            WorldBackupHelper.BackupWorldsForSpecificVersion(targetName, verNum, v.DataDirectory);
                        }
                        catch (Exception ex)
                        {
                            Trace.WriteLine("World auto-backup error: " + ex.Message);
                        }
                    }

                    if (UserPrefs.FpsUnlockerEnabled)
                    {
                        try { FpsUnlockerHelper.ApplyFpsUnlock(true, UserPrefs.MaxFramerate); } catch { }
                    }

                    if (UserPrefs.DiscordRpcEnabled)
                    {
                        DiscordRpcService.SetActiveVersion(v.Name);
                        DiscordRpcService.UpdatePresence($"Playing Minecraft Bedrock v{v.Name.TrimStart('v', 'V')}", "Launching via BUGrock Launcher...", inGame: true);
                    }

                    bool alreadyConfirmed = _externalSwitchWarningConfirmed;
                    _externalSwitchWarningConfirmed = false;
                    if (!v.IsExternal)
                    {
                        Version? active = GetCurrentlyActiveVersion();
                        if (active != null && active.IsExternal && active != v && !alreadyConfirmed)
                        {
                            bool proceed = Dispatcher.Invoke(() =>
                                ThemedMessageBox.Show(
                                    $"Warning: An externally installed Minecraft ({active.Name}) was detected.\n\n" +
                                    "Switching to this version will unregister your external Microsoft Store installation until you reinstall it from the Store.\n\n" +
                                    "Do you want to proceed?",
                                    "External Minecraft Detected",
                                    MessageBoxButton.YesNo,
                                    MessageBoxImage.Warning) == MessageBoxResult.Yes);

                            if (!proceed) return;
                        }
                    }

                    if (v.IsExternal)
                    {
                        await LaunchExternalInstallationAsync(v);
                        return;
                    }

                    string gameDir = Path.GetFullPath(v.GameDirectory);
                    InstanceManager.Instance.DetachSystemJunctionsForPackageFamily(v.GamePackageFamily);

                    v.StateChangeInfo = new VersionStateChangeInfo(VersionState.Registering);
                    UpdateHeroProgress("Registering package...", 100, isIndeterminate: true);

                    try
                    {
                        await WindowsPackageDeploymentService.RegisterInstanceDirectoryAsync(
                            v.GamePackageFamily,
                            gameDir,
                            v.PackageType,
                            GDK_SHIM_NAME,
                            ConfirmExistingTemporaryWorldBackup,
                            pct => UpdateVersionDeploymentProgress(v, pct));
                    }
                    catch (Exception ex)
                    {
                        Trace.WriteLine("Package registration failed:\n" + ex);
                        ThemedMessageBox.Show("Package registration failed:\n" + ex.Message, "Launch Error", MessageBoxButton.OK, MessageBoxImage.Error);
                        return;
                    }

                    v.StateChangeInfo = new VersionStateChangeInfo(VersionState.MovingData);
                    UpdateHeroProgress("Binding portable game data folder...", 100, isIndeterminate: true);

                    InstanceInfo portable = InstanceManager.Instance.ApplyPortableIsolationForDirectory(
                        gameDir,
                        !string.IsNullOrWhiteSpace(v.CustomInstanceName) ? v.CustomInstanceName : v.Name,
                        v.Name,
                        v.PackageType,
                        v.VersionType,
                        v.GamePackageFamily);
                    v.DataDirectory = portable.DataDirectory;

                    AddonManagerService.EnsureDefaultSkinPacksInstalled(gameDir);

                    if (UserPrefs.FpsUnlockerEnabled)
                    {
                        try { FpsUnlockerHelper.ApplyFpsUnlock(true, UserPrefs.MaxFramerate); } catch { }
                    }

                    v.StateChangeInfo = new VersionStateChangeInfo(VersionState.Launching);
                    UpdateHeroProgress("Launching Minecraft...", 100, isIndeterminate: true);

                    if (v.PackageType == PackageType.GDK)
                    {
                        if (v.VersionParts.Length >= 2 &&
                            (v.VersionParts[0] > 1 || (v.VersionParts[0] == 1 && v.VersionParts[1] >= 26)) &&
                            !WindowsPackageDeploymentService.IsWindowsAppRuntime18Installed(out _))
                        {
                            MessageBoxResult installChoice = Dispatcher.Invoke(() =>
                                ThemedMessageBox.Show(
                                    "Microsoft Windows App Runtime 1.8 (x64) is missing or outdated on this PC.\n\n" +
                                    "Minecraft Bedrock 1.26+ requires Windows App Runtime 1.8 to launch properly.\n\n" +
                                    "Download the official Microsoft installer now?",
                                    "Missing Runtime Requirement",
                                    MessageBoxButton.YesNo,
                                    MessageBoxImage.Warning));

                            if (installChoice == MessageBoxResult.Yes)
                            {
                                try
                                {
                                    Process.Start(new ProcessStartInfo
                                    {
                                        FileName = "https://aka.ms/windowsappsdk/1.8/latest/windowsappruntimeinstall-x64.exe",
                                        UseShellExecute = true
                                    });
                                }
                                catch { }
                                return;
                            }
                        }

                        string exePath = Path.Combine(gameDir, "Minecraft.Windows.exe");
                        if (!WindowsPackageDeploymentService.HasValidPeHeader(exePath))
                        {
                            Trace.WriteLine("Refusing to launch encrypted/corrupted executable: " + exePath);
                            ThemedMessageBox.Show(
                                "Minecraft cannot be launched because Minecraft.Windows.exe is still encrypted.\n\n" +
                                "Please reinstall this version with 'Auto-fetch decryption keys' enabled in Settings.",
                                "Cannot Launch Minecraft",
                                MessageBoxButton.OK,
                                MessageBoxImage.Error);
                            return;
                        }
                    }

                    try
                    {
                        await WindowsPackageDeploymentService.LaunchRegisteredPackageAsync(v.GamePackageFamily);
                        Trace.WriteLine("Minecraft launched successfully.");
                        _selectedQuickPlayVersion = v;
                        UpdateQuickPlayStatus();
                        OnMinecraftLaunched();
                    }
                    catch (Exception ex)
                    {
                        Trace.WriteLine("App launch failed:\n" + ex);
                        ThemedMessageBox.Show("App launch failed:\n" + ex.Message, "Launch Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("InvokeLaunch unexpected error:\n" + ex);
                }
                finally
                {
                    _hasLaunchTask = false;
                    v.StateChangeInfo = null;
                    HideHeroProgress();
                }
            });
        }

        private async Task LaunchExternalInstallationAsync(Version v)
        {
            UpdateHeroProgress("Launching Minecraft...", 100, isIndeterminate: true);
            bool launched = false;
            try
            {
                await WindowsPackageDeploymentService.LaunchRegisteredPackageAsync(v.GamePackageFamily);
                launched = true;
                OnMinecraftLaunched();
            }
            catch (Exception ex)
            {
                Trace.WriteLine("External AppDiagnosticInfo launch failed: " + ex.Message);
            }

            if (!launched)
            {
                try
                {
                    string uri = v.VersionType == VersionType.Preview ? "minecraft-preview://" : "minecraft://";
                    Process.Start(new ProcessStartInfo { FileName = uri, UseShellExecute = true });
                    OnMinecraftLaunched();
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("External URI launch failed: " + ex.Message);
                }
            }

            await Task.Delay(1500);
        }

        private void InvokeDownload(Version v)
        {
            string suggestedName = !string.IsNullOrEmpty(v.CustomInstanceName) ? v.CustomInstanceName : v.Name;
            var dialog = new NewInstanceDialog(v.DisplayName, v.Name, suggestedName);
            ModalDialogHelper.SafeSetOwner(dialog, this);
            if (dialog.ShowDialog() != true) return;

            string chosenName = dialog.InstanceName;
            string chosenDir = dialog.SelectedDirectory;
            string safeCleanName = InstanceManager.SanitizeInstanceName(chosenName);
            string dlExt = v.PackageType == PackageType.UWP ? ".Appx" : ".msixvc";
            string packagesDir = InstanceManager.Instance.PackagesDirectory;
            Directory.CreateDirectory(packagesDir);
            string dlPath = Path.Combine(packagesDir, safeCleanName + dlExt);

            StartVersionDownload(v, chosenName, chosenDir, dlPath);
        }

        private void InvokeContinueDownload(Version v)
        {
            if (string.IsNullOrWhiteSpace(v.PendingDownloadPath))
            {
                InvokeDownload(v);
                return;
            }

            string chosenName = !string.IsNullOrWhiteSpace(v.PendingInstanceName) ? v.PendingInstanceName : v.Name;
            string chosenDir = !string.IsNullOrWhiteSpace(v.PendingGameDirectory)
                ? v.PendingGameDirectory
                : Path.Combine(InstanceManager.Instance.InstancesDirectory, InstanceManager.SanitizeInstanceName(chosenName));

            StartVersionDownload(v, chosenName, chosenDir, v.PendingDownloadPath);
        }

        private void InvokeCancelPendingDownload(Version v)
        {
            if (!string.IsNullOrWhiteSpace(v.PendingDownloadPath))
            {
                PackageDownloadService.DeletePendingDownload(v.PendingDownloadPath);
            }

            v.PendingDownloadPath = null;
            v.PendingInstanceName = null;
            v.PendingGameDirectory = null;
            v.PendingDownloadedBytes = 0;
            v.PendingTotalBytes = 0;
            v.RefreshPendingDownloadState();
            RefreshLists();
        }

        private void StartVersionDownload(Version v, string chosenName, string chosenDir, string dlPath)
        {
            var cancelSource = new CancellationTokenSource();
            v.IsNew = false;
            v.StateChangeInfo = new VersionStateChangeInfo(VersionState.Initializing)
            {
                CancelCommand = new RelayCommand(_ => cancelSource.Cancel())
            };

            Trace.WriteLine("Download started for instance: " + chosenName);
            Task.Run(async () =>
            {
                string? dirParent = Path.GetDirectoryName(dlPath);
                if (!string.IsNullOrEmpty(dirParent)) Directory.CreateDirectory(dirParent);

                var resumeContext = new DownloadResumeContext(
                    v.Name,
                    (int)v.VersionType,
                    (int)v.PackageType,
                    chosenName,
                    chosenDir);

                PackageDownloadService downloader = _anonDownloadService;
                if (v.VersionType == VersionType.Beta)
                {
                    downloader = _userDownloadService;
                    if (Interlocked.CompareExchange(ref _userAuthTaskStarted, 1, 0) == 0)
                    {
                        _userAuthTask.Start();
                    }

                    try
                    {
                        await _userAuthTask;
                    }
                    catch (MicrosoftAccountTokenException ex)
                    {
                        Trace.WriteLine("Beta authentication failed:\n" + ex);
                        ThemedMessageBox.Show("Failed to authenticate: " + ex.Message, "Authentication Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                        v.StateChangeInfo = null;
                        return;
                    }
                    catch (Exception ex)
                    {
                        Trace.WriteLine("Beta authentication failed:\n" + ex);
                        ThemedMessageBox.Show(ex.Message, "Authentication Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                        v.StateChangeInfo = null;
                        return;
                    }
                }

                PackageTransferProgress dlProgress = (current, total) =>
                {
                    var info = v.StateChangeInfo;
                    if (info == null) return;
                    if (info.VersionState != VersionState.Downloading)
                    {
                        info.VersionState = VersionState.Downloading;
                        if (total.HasValue && total.Value > 0) info.MaxProgress = total.Value;
                    }
                    if (info.MaxProgress == 0 && total.HasValue && total.Value > 0)
                    {
                        info.MaxProgress = total.Value;
                    }
                    info.Progress = current;
                };

                try
                {
                    if (v.PackageType == PackageType.UWP)
                    {
                        await downloader.DownloadAppxAsync(v.UUID, "1", dlPath, dlProgress, cancelSource.Token, resumeContext);
                    }
                    else if (v.PackageType == PackageType.GDK)
                    {
                        await downloader.DownloadMsixvcAsync(v.DownloadURLs, dlPath, dlProgress, cancelSource.Token, resumeContext);
                    }
                    else
                    {
                        throw new InvalidOperationException("Unsupported package type.");
                    }

                    if (Directory.Exists(chosenDir)) Directory.Delete(chosenDir, recursive: true);

                    bool extractOk = v.PackageType == PackageType.UWP
                        ? await ExtractAppx(dlPath, chosenDir, v, cancelSource.Token)
                        : await ExtractMsixvc(dlPath, chosenDir, v, isPreview: v.VersionType == VersionType.Preview, cancellationToken: cancelSource.Token);

                    if (extractOk && UserPrefs.DeleteAppxAfterDownload)
                    {
                        try { if (File.Exists(dlPath)) File.Delete(dlPath); } catch { }
                    }

                    if (extractOk)
                    {
                        InstanceInfo inst = InstanceManager.Instance.CreateInstance(
                            chosenName,
                            v.Name,
                            v.PackageType,
                            v.VersionType,
                            chosenDir,
                            File.Exists(dlPath) ? dlPath : null);

                        _ = Dispatcher.BeginInvoke(() =>
                        {
                            var instanceVer = new Version(v.UUID, v.Name, v.VersionType, false, this, v.PackageType, v.DownloadURLs)
                            {
                                InstanceId = inst.Id,
                                CustomInstanceName = inst.Name,
                                GameDirectory = inst.GameDirectory,
                                DataDirectory = inst.DataDirectory,
                                RenameCommand = RenameCommand,
                                DuplicateCommand = DuplicateCommand,
                                UpgradeCommand = UpgradeCommand,
                                ExportCommand = ExportCommand,
                                ContinueDownloadCommand = ContinueDownloadCommand,
                                CancelPendingDownloadCommand = CancelPendingDownloadCommand
                            };
                            instanceVer.CheckCanUpgrade(_versions);
                            _versions.Add(instanceVer);
                            RefreshLists();
                            UpdateQuickPlayStatus();
                        });
                    }
                }
                catch (PackageIdentityException)
                {
                    string msg = v.VersionType == VersionType.Beta
                        ? "Unable to fetch download URL for beta version.\n\nEnsure your Microsoft account is enrolled in the Minecraft Beta program in Xbox Insider Hub."
                        : $"Unable to download {v.DisplayName} ({v.Name}).\n\nMicrosoft has removed this legacy version from Windows Update servers. You can still import an .Appx file manually.";
                    ThemedMessageBox.Show(msg, "Version Unavailable", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                catch (OperationCanceledException)
                {
                    Trace.WriteLine("Download cancelled by user; deleting partial download files.");
                    PackageDownloadService.DeletePendingDownload(dlPath);
                    v.PendingDownloadPath = null;
                    v.PendingInstanceName = null;
                    v.PendingGameDirectory = null;
                    v.PendingDownloadedBytes = 0;
                    v.PendingTotalBytes = 0;
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("Download or extraction failed:\n" + ex);
                    ThemedMessageBox.Show("Operation failed:\n" + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                finally
                {
                    v.StateChangeInfo = null;
                    v.UpdateInstallStatus();
                    v.RefreshPendingDownloadState();
                    _ = Dispatcher.BeginInvoke(RefreshLists);
                }
            });
        }

        private void InvokeRename(Version v)
        {
            string currentName = v.CustomInstanceName ?? v.Name;
            var dialog = new RenameInstanceDialog(currentName);
            ModalDialogHelper.SafeSetOwner(dialog, this);
            if (dialog.ShowDialog() != true) return;

            string newName = dialog.NewName;
            if (!string.IsNullOrEmpty(v.InstanceId))
            {
                if (InstanceManager.Instance.RenameInstance(v.InstanceId, newName))
                {
                    v.CustomInstanceName = newName;
                    v.UpdateInstallStatus();
                    UpdateQuickPlayStatus();
                    RefreshLists();
                }
            }
            else
            {
                InstanceInfo info = InstanceManager.Instance.CreateInstance(newName, v.Name, v.PackageType, v.VersionType, v.GameDirectory);
                v.InstanceId = info.Id;
                v.CustomInstanceName = info.Name;
                v.DataDirectory = info.DataDirectory;
                v.UpdateInstallStatus();
                UpdateQuickPlayStatus();
                RefreshLists();
            }
        }

        private async void InvokeDuplicate(Version v)
        {
            string currentName = v.CustomInstanceName ?? v.Name;
            var dialog = new DuplicateInstanceDialog(currentName, v.Name);
            ModalDialogHelper.SafeSetOwner(dialog, this);
            if (dialog.ShowDialog() != true) return;

            string newName = dialog.NewInstanceName;
            if (string.IsNullOrEmpty(v.InstanceId))
            {
                InstanceInfo info = InstanceManager.Instance.CreateInstance(currentName, v.Name, v.PackageType, v.VersionType, v.GameDirectory);
                v.InstanceId = info.Id;
                v.CustomInstanceName = info.Name;
                v.DataDirectory = info.DataDirectory;
            }

            ShowHeroProgress("CLONING", $"Duplicating \"{currentName}\" to \"{newName}\"...");
            SetBottomStatusProgress($"Cloning \"{currentName}\"...", 0, 100, true);
            try
            {
                InstanceInfo? cloned = await InstanceManager.Instance.DuplicateInstanceAsync(v.InstanceId, newName, (status, pct) =>
                {
                    UpdateHeroProgress(status, pct, false);
                    SetBottomStatusProgress($"Cloning \"{currentName}\": {pct}% — {status}", pct, 100, false);
                });

                if (cloned != null)
                {
                    var clonedVer = new Version(v.UUID, cloned.VersionNumber, cloned.VersionType, false, this, cloned.PackageType, v.DownloadURLs)
                    {
                        InstanceId = cloned.Id,
                        CustomInstanceName = cloned.Name,
                        GameDirectory = cloned.GameDirectory,
                        DataDirectory = cloned.DataDirectory,
                        RenameCommand = RenameCommand,
                        DuplicateCommand = DuplicateCommand,
                        UpgradeCommand = UpgradeCommand,
                        ExportCommand = ExportCommand
                    };
                    clonedVer.CheckCanUpgrade(_versions);
                    _versions.Add(clonedVer);
                    RefreshLists();
                    UpdateQuickPlayStatus();
                    ThemedMessageBox.Show($"Instance \"{newName}\" created successfully!", "Instance Cloned", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    ThemedMessageBox.Show("Failed to duplicate instance.", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            catch (Exception ex)
            {
                ThemedMessageBox.Show("Error duplicating instance: " + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                HideHeroProgress();
                SetBottomStatusProgress(null, 0, 100, false);
            }
        }

        private void InvokeUpgrade(Version v)
        {
            string currentName = v.CustomInstanceName ?? v.Name;
            string targetVersionName = v.UpgradeTargetVersion ?? string.Empty;
            if (string.IsNullOrEmpty(targetVersionName))
            {
                Version? latest = _versions
                    .Where(c => !c.IsInstance && c.VersionType == v.VersionType && c.PackageType == v.PackageType)
                    .OrderByDescending(c => c.Name, Comparer<string>.Create(VersionComparerHelper.CompareVersionStrings))
                    .FirstOrDefault();
                if (latest != null) targetVersionName = latest.Name;
            }

            if (string.IsNullOrEmpty(targetVersionName))
            {
                ThemedMessageBox.Show("No newer upgrade version found for this instance.", "No Upgrade Available", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            Version? targetVer = _versions.FirstOrDefault(c => c.Name == targetVersionName && c.PackageType == v.PackageType);
            if (targetVer == null)
            {
                ThemedMessageBox.Show($"Target version {targetVersionName} was not found in the catalog.", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            var dialog = new UpgradeInstanceDialog(currentName, v.Name, targetVersionName);
            ModalDialogHelper.SafeSetOwner(dialog, this);
            if (dialog.ShowDialog() != true) return;

            bool doBackup = dialog.CreateBackup;
            if (string.IsNullOrEmpty(v.InstanceId))
            {
                InstanceInfo info = InstanceManager.Instance.CreateInstance(currentName, v.Name, v.PackageType, v.VersionType, v.GameDirectory);
                v.InstanceId = info.Id;
                v.CustomInstanceName = info.Name;
                v.DataDirectory = info.DataDirectory;
            }

            var cancelSource = new CancellationTokenSource();
            v.StateChangeInfo = new VersionStateChangeInfo(VersionState.Initializing)
            {
                CancelCommand = new RelayCommand(_ => cancelSource.Cancel())
            };

            ShowHeroProgress("UPGRADING", $"Upgrading {currentName} to {targetVersionName}...");
            SetBottomStatusProgress($"Upgrading {currentName} to {targetVersionName}...", 0, 100, true);

            Task.Run(async () =>
            {
                try
                {
                    if (doBackup)
                    {
                        v.StateChangeInfo = new VersionStateChangeInfo(VersionState.MovingData);
                        UpdateHeroProgress("Creating instance backup (.zip)...", 100, isIndeterminate: true);
                        SetBottomStatusProgress($"Backing up {currentName} before upgrade...", 0, 100, true);
                        string zipPath = await InstanceManager.Instance.CreateBackupZipAsync(v.InstanceId!, v.Name);
                        Trace.WriteLine("Upgrade backup created at: " + zipPath);
                    }

                    v.StateChangeInfo = new VersionStateChangeInfo(VersionState.Downloading);
                    UpdateHeroProgress($"Downloading {targetVersionName}...", 0, isIndeterminate: false);
                    SetBottomStatusProgress($"Downloading {targetVersionName}...", 0, 100, false);

                    string safeInstanceName = InstanceManager.SanitizeInstanceName(v.CustomInstanceName ?? v.Name);
                    string ext = targetVer.PackageType == PackageType.UWP ? ".appx" : ".msixvc";
                    Directory.CreateDirectory(InstanceManager.Instance.PackagesDirectory);
                    string dlPath = Path.Combine(InstanceManager.Instance.PackagesDirectory, $"{safeInstanceName}_{targetVersionName}{ext}");

                    PackageDownloadService downloader = targetVer.VersionType == VersionType.Beta ? _userDownloadService : _anonDownloadService;
                    PackageTransferProgress dlProgress = (cur, tot) =>
                    {
                        if (tot.HasValue && tot.Value > 0)
                        {
                            int pct = (int)((double)cur / tot.Value * 100);
                            UpdateHeroProgress($"Downloading {targetVersionName}... {pct}%", pct, false);
                            SetBottomStatusProgress($"Downloading {targetVersionName}... {pct}%", pct, 100, false);
                            if (v.StateChangeInfo != null)
                            {
                                v.StateChangeInfo.MaxProgress = tot.Value;
                                v.StateChangeInfo.Progress = cur;
                            }
                        }
                    };

                    if (targetVer.PackageType == PackageType.UWP)
                    {
                        await downloader.DownloadAppxAsync(targetVer.UUID, "1", dlPath, dlProgress, cancelSource.Token);
                    }
                    else
                    {
                        await downloader.DownloadMsixvcAsync(targetVer.DownloadURLs, dlPath, dlProgress, cancelSource.Token);
                    }

                    v.StateChangeInfo = new VersionStateChangeInfo(VersionState.Extracting);
                    UpdateHeroProgress("Upgrading game binaries (preserving data)...", 100, isIndeterminate: true);
                    SetBottomStatusProgress($"Extracting {targetVersionName}...", 0, 100, true);

                    InstanceManager.Instance.DetachSystemJunctionsForDirectory(v.GameDirectory);
                    InstanceManager.RemoveInternalJunctions(v.GameDirectory);

                    string localMojangDir = Path.Combine(v.GameDirectory, "data", "com.mojang");
                    string localGdkDir = Path.Combine(v.GameDirectory, "data", "gdk");
                    string tempBackupRoot = Path.Combine(InstanceManager.Instance.BackupsDirectory, ".upgrade_tmp_" + Guid.NewGuid().ToString("N"));
                    string tempBackupMojang = Path.Combine(tempBackupRoot, "com.mojang");
                    string tempBackupGdk = Path.Combine(tempBackupRoot, "gdk");

                    bool hadMojang = Directory.Exists(localMojangDir);
                    bool hadGdk = Directory.Exists(localGdkDir);
                    if (hadMojang || hadGdk)
                    {
                        Directory.CreateDirectory(tempBackupRoot);
                        if (hadMojang) Directory.Move(localMojangDir, tempBackupMojang);
                        if (hadGdk) Directory.Move(localGdkDir, tempBackupGdk);
                    }

                    bool extractOk = targetVer.PackageType == PackageType.UWP
                        ? await ExtractAppx(dlPath, v.GameDirectory, v, cancelSource.Token)
                        : await ExtractMsixvc(dlPath, v.GameDirectory, v, isPreview: targetVer.VersionType == VersionType.Preview, cancellationToken: cancelSource.Token);

                    if (hadMojang || hadGdk)
                    {
                        Directory.CreateDirectory(Path.Combine(v.GameDirectory, "data"));
                        if (hadMojang)
                        {
                            if (Directory.Exists(localMojangDir)) Directory.Delete(localMojangDir, true);
                            Directory.Move(tempBackupMojang, localMojangDir);
                        }
                        if (hadGdk)
                        {
                            if (Directory.Exists(localGdkDir)) Directory.Delete(localGdkDir, true);
                            Directory.Move(tempBackupGdk, localGdkDir);
                            InstanceManager.EnsureInternalGdkJunctions(v.GameDirectory, localMojangDir);
                        }
                        try { if (Directory.Exists(tempBackupRoot)) Directory.Delete(tempBackupRoot, true); } catch { }
                    }

                    if (extractOk)
                    {
                        if (UserPrefs.DeleteAppxAfterDownload)
                        {
                            try { if (File.Exists(dlPath)) File.Delete(dlPath); } catch { }
                        }

                        InstanceInfo? inst = InstanceManager.Instance.GetInstanceById(v.InstanceId!);
                        if (inst != null)
                        {
                            inst.VersionNumber = targetVersionName;
                            InstanceManager.Instance.SaveInstances();
                        }

                        v.Name = targetVersionName;
                        v.CheckCanUpgrade(_versions);
                        v.UpdateInstallStatus();

                        _ = Dispatcher.BeginInvoke(() =>
                        {
                            RefreshLists();
                            UpdateQuickPlayStatus();
                            ThemedMessageBox.Show($"Instance \"{currentName}\" upgraded successfully to v{targetVersionName}!", "Upgrade Complete", MessageBoxButton.OK, MessageBoxImage.Information);
                        });
                    }
                    else
                    {
                        ThemedMessageBox.Show("Upgrade extraction failed.", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
                catch (OperationCanceledException)
                {
                    Trace.WriteLine("Upgrade cancelled by user.");
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("Upgrade error:\n" + ex);
                    ThemedMessageBox.Show("Upgrade failed: " + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                finally
                {
                    v.StateChangeInfo = null;
                    HideHeroProgress();
                    SetBottomStatusProgress(null, 0, 100, false);
                }
            });
        }

        private async Task<bool> Remove(Version v)
        {
            try
            {
                if (v.IsExternal)
                {
                    ThemedMessageBox.Show(
                        "This version was installed outside BUGrock Launcher (Microsoft Store / Windows).\n\n" +
                        "Uninstall it via Windows Settings or Microsoft Store.",
                        "External Minecraft Installation",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return false;
                }

                if (v.IsInstance)
                {
                    bool confirmed = Dispatcher.Invoke(() =>
                        ThemedMessageBox.Show(
                            $"Are you sure you want to uninstall and remove instance \"{v.DisplayName}\"?\n\nAll game files and worlds in this instance will be permanently deleted.",
                            "Confirm Delete Instance",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Warning) == MessageBoxResult.Yes);

                    if (!confirmed) return false;

                    ShowHeroProgress("UNINSTALLING", $"Unregistering {v.DisplayName}...");
                    SetBottomStatusProgress($"Unregistering {v.DisplayName}...", 0, 100, true);

                    InstanceManager.Instance.DetachSystemJunctionsForDirectory(v.GameDirectory);
                    try
                    {
                        foreach (Package pkg in WindowsPackageDeploymentService.FindPackagesForFamily(v.GamePackageFamily))
                        {
                            string loc = GetPackagePath(pkg);
                            if (string.IsNullOrEmpty(loc) || string.Equals(Path.GetFullPath(loc), Path.GetFullPath(v.GameDirectory), StringComparison.OrdinalIgnoreCase))
                            {
                                await WindowsPackageDeploymentService.RemovePackageAsync(pkg, v.GamePackageFamily, skipBackup: true);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Trace.WriteLine("Instance unregister warning: " + ex.Message);
                    }

                    InstanceManager.Instance.DeleteInstance(v.InstanceId!, true, (msg, cur, tot) =>
                    {
                        int pct = tot > 0 ? (int)Math.Round(cur * 100.0 / tot) : 0;
                        UpdateHeroProgress(msg, pct, tot <= 0);
                        SetBottomStatusProgress($"Uninstalling {v.DisplayName} ({pct}%) — {msg}", cur, Math.Max(1, tot), tot <= 0);
                    });

                    Dispatcher.Invoke(() =>
                    {
                        _versions.Remove(v);
                        RefreshLists();
                        UpdateQuickPlayStatus();
                    });
                    return true;
                }

                if (UserPrefs.CustomInstallDirectories.ContainsKey(v.Name))
                {
                    UserPrefs.CustomInstallDirectories.Remove(v.Name);
                    RewritePrefs();
                }

                v.StateChangeInfo = new VersionStateChangeInfo(VersionState.Unregistering);
                ShowHeroProgress("UNINSTALLING", $"Unregistering {v.DisplayName}...");
                SetBottomStatusProgress($"Unregistering {v.DisplayName}...", 0, 100, true);

                try
                {
                    foreach (Package pkg in WindowsPackageDeploymentService.FindPackagesForFamily(v.GamePackageFamily))
                    {
                        string loc = GetPackagePath(pkg);
                        if (string.IsNullOrEmpty(loc) || string.Equals(Path.GetFullPath(loc), Path.GetFullPath(v.GameDirectory), StringComparison.OrdinalIgnoreCase))
                        {
                            await WindowsPackageDeploymentService.RemovePackageAsync(
                                pkg,
                                v.GamePackageFamily,
                                skipBackup: false,
                                ConfirmExistingTemporaryWorldBackup,
                                pct => UpdateVersionDeploymentProgress(v, pct));
                        }
                    }
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("Failed unregistering package:\n" + ex);
                    ThemedMessageBox.Show("Failed unregistering package:\n" + ex.Message, "Uninstall Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    return false;
                }

                v.StateChangeInfo = new VersionStateChangeInfo(VersionState.CleaningUp);
                InstanceManager.Instance.DetachSystemJunctionsForDirectory(v.GameDirectory);
                InstanceManager.RemoveInternalJunctions(v.GameDirectory);

                try
                {
                    InstanceManager.DeleteDirectoryWithProgress(v.GameDirectory, (msg, cur, tot) =>
                    {
                        int pct = tot > 0 ? (int)Math.Round(cur * 100.0 / tot) : 0;
                        UpdateHeroProgress(msg, pct, tot <= 0);
                        SetBottomStatusProgress($"Uninstalling {v.DisplayName} ({pct}%) — {msg}", cur, Math.Max(1, tot), tot <= 0);
                    });
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("Failed deleting game directory:\n" + ex);
                    ThemedMessageBox.Show("Failed deleting game directory:\n" + ex.Message, "Uninstall Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    return false;
                }

                if (v.IsImported)
                {
                    Dispatcher.Invoke(() => _versions.Remove(v));
                }
                else
                {
                    v.GameDirectory = (v.VersionType == VersionType.Preview ? "Minecraft-Preview-" : "Minecraft-") + v.Name;
                    v.UpdateInstallStatus();
                }

                return true;
            }
            finally
            {
                v.StateChangeInfo = null;
                HideHeroProgress();
                SetBottomStatusProgress(null, 0, 100, false);
            }
        }

        private void InvokeRemove(Version v)
        {
            Task.Run(async () => await Remove(v));
        }

        private async void InvokeExport(Version v)
        {
            if (v == null || v.IsExternal || string.IsNullOrWhiteSpace(v.GameDirectory) || !Directory.Exists(v.GameDirectory))
            {
                ThemedMessageBox.Show("Only installed launcher instances can be exported as a profile.", "Export Profile", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string currentName = v.CustomInstanceName ?? v.Name;
            if (string.IsNullOrEmpty(v.InstanceId))
            {
                InstanceInfo info = InstanceManager.Instance.CreateInstance(currentName, v.Name, v.PackageType, v.VersionType, v.GameDirectory);
                v.InstanceId = info.Id;
                v.CustomInstanceName = info.Name;
                v.DataDirectory = info.DataDirectory;
            }

            InstanceInfo? inst = InstanceManager.Instance.GetInstanceById(v.InstanceId!);
            if (inst == null) return;

            MessageBoxResult includeGamePrompt = ThemedMessageBox.Show(
                $"Export profile \"{currentName}\" (v{v.Name}):\n\n" +
                "• Click YES to export Data & Settings only (worlds, resource/behavior packs, servers, options) — small & fast.\n" +
                "• Click NO to export the Full Instance including game files (offline archive).\n" +
                "• Click CANCEL to abort.",
                "Export Instance Profile",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);

            if (includeGamePrompt == MessageBoxResult.Cancel) return;
            bool includeGameFiles = includeGamePrompt == MessageBoxResult.No;

            string safeName = InstanceManager.SanitizeInstanceName(currentName);
            var sfd = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "BUGrock Profile (*.bugrockprofile)|*.bugrockprofile|ZIP Archive (*.zip)|*.zip",
                FileName = $"{safeName}_v{v.Name}.bugrockprofile",
                Title = "Save Instance Profile"
            };
            if (sfd.ShowDialog() != true) return;

            ShowHeroProgress("EXPORTING", $"Exporting \"{currentName}\"...");
            SetBottomStatusProgress($"Exporting \"{currentName}\"...", 0, 100, true);
            try
            {
                var meta = new InstanceProfileManifest
                {
                    ActiveSkinType = UserPrefs.ActiveSkinType,
                    CustomSkinName = UserPrefs.CustomSkinName,
                    FpsUnlockerEnabled = UserPrefs.FpsUnlockerEnabled,
                    MaxFramerate = UserPrefs.MaxFramerate
                };

                string outPath = await InstanceManager.Instance.ExportInstanceProfileAsync(
                    inst,
                    sfd.FileName,
                    includeGameFiles,
                    meta,
                    (status, cur, total) =>
                    {
                        double pct = total > 0 ? (cur * 100.0 / total) : 0;
                        UpdateHeroProgress(status, pct, total <= 0);
                        SetBottomStatusProgress(status, cur, total, total <= 0);
                    });

                long sizeBytes = File.Exists(outPath) ? new FileInfo(outPath).Length : 0;
                ThemedMessageBox.Show(
                    $"Profile exported successfully!\n\nFile: {Path.GetFileName(outPath)}\nSize: {VersionComparerHelper.FormatBytes(sizeBytes)}",
                    "Export Complete",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                ThemedMessageBox.Show("Failed to export profile: " + ex.Message, "Export Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                HideHeroProgress();
                SetBottomStatusProgress(null, 0, 100, false);
            }
        }

        private async void ImportProfileButton_Click(object sender, RoutedEventArgs e)
        {
            var ofd = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "BUGrock Profile (*.bugrockprofile;*.zip)|*.bugrockprofile;*.zip|All Files (*.*)|*.*",
                Title = "Import BUGrock Instance Profile"
            };
            if (ofd.ShowDialog() == true)
            {
                await ImportInstanceProfileFromPathAsync(ofd.FileName);
            }
        }

        public async Task ImportInstanceProfileFromPathAsync(string profilePath)
        {
            if (string.IsNullOrWhiteSpace(profilePath) || !File.Exists(profilePath)) return;

            ShowHeroProgress("IMPORTING", "Importing instance profile...");
            SetBottomStatusProgress("Importing instance profile...", 0, 100, true);
            try
            {
                var (inst, manifest) = await InstanceManager.Instance.ImportInstanceProfileAsync(
                    profilePath,
                    null,
                    (status, cur, total) =>
                    {
                        double pct = total > 0 ? (cur * 100.0 / total) : 0;
                        UpdateHeroProgress(status, pct, total <= 0);
                        SetBottomStatusProgress(status, cur, total, total <= 0);
                    });

                if (manifest.FpsUnlockerEnabled)
                {
                    UserPrefs.FpsUnlockerEnabled = true;
                    UserPrefs.MaxFramerate = manifest.MaxFramerate;
                    RewritePrefs();
                }

                Dispatcher.Invoke(() =>
                {
                    SyncInstalledInstances();
                    RefreshLists();
                    UpdateQuickPlayStatus();
                });

                string note = manifest.IncludesGameFiles
                    ? "All game files, worlds, packs, and settings are ready to play!"
                    : $"Your worlds, packs, and settings were restored for v{manifest.VersionNumber}.\nClick Upgrade or re-download v{manifest.VersionNumber} if game binaries are not yet installed.";

                ThemedMessageBox.Show(
                    $"Imported profile \"{inst.Name}\" successfully!\n\n{note}",
                    "Profile Imported",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                ThemedMessageBox.Show("Failed to import profile: " + ex.Message, "Import Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                HideHeroProgress();
                SetBottomStatusProgress(null, 0, 100, false);
            }
        }
    }
}
