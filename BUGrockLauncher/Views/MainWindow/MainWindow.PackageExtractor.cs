using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BUGrockLauncher.Models;
using BUGrockLauncher.Services;
using BUGrockLauncher.Views.Dialogs;
using Version = BUGrockLauncher.Models.Version;

namespace BUGrockLauncher
{
    public partial class MainWindow
    {
        private async void RefreshVersionsOnline_Click(object sender, RoutedEventArgs e)
        {
            if (_isLoadingVersionList) return;
            try
            {
                if (InstallationsRefreshVersionsButton != null)
                {
                    InstallationsRefreshVersionsButton.IsEnabled = false;
                }

                await LoadVersionListAsync();
                ThemedMessageBox.Show(
                    $"Minecraft version catalog has been refreshed!\n\nTotal versions available: {_versions.Count}",
                    "Catalog Refreshed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                ThemedMessageBox.Show(
                    $"Failed to refresh version catalog:\n{ex.Message}",
                    "Refresh Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            finally
            {
                if (InstallationsRefreshVersionsButton != null)
                {
                    InstallationsRefreshVersionsButton.IsEnabled = true;
                }
            }
        }

        private async void ImportButtonClicked(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Minecraft Packages (*.msixvc;*.appx)|*.msixvc;*.appx|APPX Packages (*.appx)|*.appx|MSIXVC Packages (*.msixvc)|*.msixvc|All Files|*.*"
            };

            if (dialog.ShowDialog() != true) return;

            Directory.CreateDirectory(IMPORTED_VERSIONS_PATH);
            string targetDir = Path.Combine(IMPORTED_VERSIONS_PATH, dialog.SafeFileName);

            if (Directory.Exists(targetDir))
            {
                Version? existingImported = null;
                foreach (Version ver in _versions)
                {
                    if (ver.IsImported && string.Equals(ver.GameDirectory, targetDir, StringComparison.OrdinalIgnoreCase))
                    {
                        existingImported = ver;
                        break;
                    }
                }

                if (existingImported == null)
                {
                    ThemedMessageBox.Show(
                        "The destination folder already exists and is not tracked by BUGrock Launcher. Remove it manually to avoid data loss.",
                        "Import Aborted");
                    return;
                }

                if (existingImported.IsStateChanging)
                {
                    ThemedMessageBox.Show(
                        "An imported package with this name is currently busy. Wait for it to finish and try again.",
                        "Import Busy");
                    return;
                }

                MessageBoxResult replaceChoice = ThemedMessageBox.Show(
                    "A package with this name was already imported. Replace it?",
                    "Replace Imported Package",
                    MessageBoxButton.YesNo);

                if (replaceChoice != MessageBoxResult.Yes) return;

                if (!await Remove(existingImported))
                {
                    ThemedMessageBox.Show("Could not remove the previous imported package. Import cancelled.", "Import Error");
                    return;
                }
            }

            string ext = Path.GetExtension(dialog.FileName).ToLowerInvariant();
            PackageType pkgType;
            if (ext == ".msixvc") pkgType = PackageType.GDK;
            else if (ext == ".appx") pkgType = PackageType.UWP;
            else
            {
                ThemedMessageBox.Show("Unsupported package file extension: " + ext, "Import Error");
                return;
            }

            Version importedEntry = _versions.AddEntry(dialog.SafeFileName, targetDir, pkgType);
            VersionTabs.SelectedItem = ImportedTab;

            bool ok = pkgType == PackageType.UWP
                ? await ExtractAppx(dialog.FileName, targetDir, importedEntry)
                : await ExtractMsixvc(dialog.FileName, targetDir, importedEntry, isPreview: false);

            if (ok)
            {
                importedEntry.StateChangeInfo = null;
                importedEntry.UpdateInstallStatus();
            }
            else
            {
                _versions.Remove(importedEntry);
            }
        }

        private void ShowPackageInstallError(string userMessage, string debugContext, string sourceFile, Exception? ex)
        {
            if (ex != null)
            {
                Trace.WriteLine($"{debugContext}: {ex}");
            }
            else
            {
                Trace.WriteLine(debugContext);
            }

            string detail = ex != null ? $"\n\nDetails: {ex.Message}" : string.Empty;
            ThemedMessageBox.Show(
                $"Failed to import package: {sourceFile}\n\n{userMessage}{detail}\n\nCheck Log.txt in Settings & Tools for more information.",
                "Import Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }

        private async Task<bool> ExtractAppx(string archivePath, string destinationDir, Version versionEntry, CancellationToken cancellationToken = default)
        {
            versionEntry.StateChangeInfo = new VersionStateChangeInfo(VersionState.Extracting);
            SetBottomStatusProgress($"Extracting {versionEntry.DisplayName}...", 0, 100, false);

            try
            {
                await WindowsPackageDeploymentService.ExtractAppxArchiveAsync(
                    archivePath,
                    destinationDir,
                    (processed, total) =>
                    {
                        int pct = total > 0 ? (int)((long)processed * 100 / total) : 0;
                        Dispatcher.BeginInvoke(() =>
                        {
                            if (versionEntry.StateChangeInfo != null)
                            {
                                versionEntry.StateChangeInfo.MaxProgress = total;
                                versionEntry.StateChangeInfo.Progress = processed;
                            }
                        });
                        UpdateHeroProgress($"Extracting... {pct}% ({100 - pct}% remaining)", pct, false);
                        SetBottomStatusProgress($"Extracting {versionEntry.DisplayName}: {pct}% ({processed}/{total})", processed, Math.Max(1, total), false);
                    },
                    cancellationToken);

                AddonManagerService.EnsureDefaultSkinPacksInstalled(destinationDir);
                versionEntry.UpdateInstallStatus();
                return true;
            }
            catch (OperationCanceledException)
            {
                Trace.WriteLine("APPX extraction cancelled by user.");
                try { if (Directory.Exists(destinationDir)) Directory.Delete(destinationDir, recursive: true); } catch { }
                return false;
            }
            catch (InvalidDataException ex)
            {
                ShowPackageInstallError("The selected file is corrupted or not a valid APPX package.", "Invalid APPX archive", archivePath, ex);
                return false;
            }
            finally
            {
                versionEntry.StateChangeInfo = null;
                SetBottomStatusProgress(null, 0, 100, false);
            }
        }

        private bool PrepareGdkLicenseKeys()
        {
            if (!UserPrefs.AutoFetchDecryptionKeys)
            {
                MessageBoxResult choice = ThemedMessageBox.Show(
                    "Auto-fetch decryption keys is currently disabled in Settings.\n\n" +
                    "Modern Bedrock GDK versions (1.21+) require Store decryption keys on Windows to run.\n\n" +
                    "Enable Auto-fetch and continue?",
                    "Decryption Keys Required",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Warning);

                if (choice == MessageBoxResult.Yes)
                {
                    UserPrefs.AutoFetchDecryptionKeys = true;
                    SettingsViewGrid?.SetAutoKeysChecked(true);
                    RewritePrefs();
                }
                else if (choice == MessageBoxResult.Cancel)
                {
                    return false;
                }
            }

            return true;
        }

        private async Task<bool> ExtractMsixvc(string msixvcPath, string destinationDir, Version versionEntry, bool isPreview, CancellationToken cancellationToken = default)
        {
            if (_hasGdkExtractTask)
            {
                ShowPackageInstallError(
                    "Another MSIXVC package is currently being staged. Wait until it finishes before starting another.",
                    "Concurrent MSIXVC staging blocked",
                    msixvcPath,
                    null);
                return false;
            }

            _hasGdkExtractTask = true;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!PrepareGdkLicenseKeys())
                {
                    return false;
                }

                versionEntry.StateChangeInfo = new VersionStateChangeInfo(VersionState.Staging)
                {
                    MaxProgress = 100,
                    Progress = 0
                };

                MsixvcExtractionOutcome outcome = await WindowsPackageDeploymentService.StageAndExtractMsixvcAsync(
                    msixvcPath,
                    destinationDir,
                    versionEntry.GamePackageFamily,
                    isPreview,
                    UserPrefs.AutoFetchDecryptionKeys,
                    GDK_DECRYPT_HELPER_NAME,
                    (state, pct, statusText) =>
                    {
                        Dispatcher.BeginInvoke(() =>
                        {
                            if (versionEntry.StateChangeInfo != null)
                            {
                                if (versionEntry.StateChangeInfo.VersionState != state)
                                {
                                    versionEntry.StateChangeInfo.VersionState = state;
                                }
                                if (pct.HasValue)
                                {
                                    versionEntry.StateChangeInfo.MaxProgress = 100;
                                    versionEntry.StateChangeInfo.Progress = pct.Value;
                                }
                            }
                        });

                        bool indet = !pct.HasValue;
                        string label = statusText ?? state.ToString();
                        UpdateHeroProgress(label, pct ?? 100, indet);
                        SetBottomStatusProgress(label, pct ?? 0, 100, indet);
                    },
                    ConfirmExistingTemporaryWorldBackup,
                    PromptOpenMicrosoftStoreForLicense,
                    cancellationToken);

                if (!outcome.Succeeded)
                {
                    if (!string.IsNullOrWhiteSpace(outcome.UserMessage))
                    {
                        ShowPackageInstallError(outcome.UserMessage, outcome.DebugDetail ?? "MSIXVC extraction failed", msixvcPath, outcome.Exception);
                    }
                    return false;
                }

                AddonManagerService.EnsureDefaultSkinPacksInstalled(destinationDir);
                Trace.WriteLine("Completed MSIXVC import: " + msixvcPath);
                return true;
            }
            catch (OperationCanceledException)
            {
                Trace.WriteLine("MSIXVC extraction cancelled by user.");
                try { await UnregisterPackage(versionEntry.GamePackageFamily, versionEntry, skipBackup: true); } catch { }
                try { if (Directory.Exists(destinationDir)) Directory.Delete(destinationDir, recursive: true); } catch { }
                return false;
            }
            finally
            {
                _hasGdkExtractTask = false;
                versionEntry.StateChangeInfo = null;
                SetBottomStatusProgress(null, 0, 100, false);
            }
        }

        private bool ConfirmExistingTemporaryWorldBackup(string backupDir)
        {
            return Dispatcher.Invoke(() =>
            {
                MessageBoxResult choice = ThemedMessageBox.Show(
                    "A previous temporary backup of your Minecraft worlds was found.\n\n" +
                    "Click 'Yes' to keep that backup safely and continue, or 'No' to cancel and open it in File Explorer.",
                    "Saved Worlds Backup Found",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (choice == MessageBoxResult.Yes) return true;
                try { Process.Start("explorer.exe", backupDir); } catch { }
                return false;
            });
        }

        private bool PromptOpenMicrosoftStoreForLicense(bool isPreview)
        {
            return Dispatcher.Invoke(() =>
            {
                MessageBoxResult choice = ThemedMessageBox.Show(
                    "Minecraft.Windows.exe is still encrypted and needs active Microsoft Store license keys on this PC.\n\n" +
                    "Open Microsoft Store now to activate the license?",
                    "Decryption Keys Required",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                return choice == MessageBoxResult.Yes;
            });
        }
    }
}
