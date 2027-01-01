using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BUGrockLauncher.Helpers;
using BUGrockLauncher.Models;
using BUGrockLauncher.Services;
using BUGrockLauncher.Views.Dialogs;

namespace BUGrockLauncher.Views.Controls
{
    public sealed class SettingsHostCallbacks
    {
        public required Preferences UserPrefs { get; init; }
        public required Action RewritePrefs { get; init; }
        public required Action BackToPlay { get; init; }
        public required Action OpenEndpointsDialog { get; init; }
        public required Action RefreshVersions { get; init; }
        public required Action UninstallAllVersions { get; init; }
        public required Action OpenDataDir { get; init; }
        public required Action OpenLogFile { get; init; }
        public required Func<Task> CleanupForStoreInstallAsync { get; init; }
        public required Func<string, Task> ApplyWebPerformanceModeAsync { get; init; }
        public required Action OnLowPerformanceModeEntered { get; init; }
        public Action<string?, double, double, bool>? SetBottomStatusProgress { get; init; }
    }

    public partial class SettingsView : UserControl
    {
        private SettingsHostCallbacks? _host;
        private bool _isLoading;

        public SettingsView()
        {
            InitializeComponent();
        }

        public void Initialize(SettingsHostCallbacks host)
        {
            _host = host;
        }

        public void SetAutoKeysChecked(bool isChecked)
        {
            if (SettingsAutoKeysToggle != null)
            {
                SettingsAutoKeysToggle.IsChecked = isChecked;
                AnimationHelper.UpdatePillState(SettingsAutoKeysToggle, animate: false);
            }
        }

        public void LoadData()
        {
            if (_host == null) return;
            var prefs = _host.UserPrefs;
            _isLoading = true;
            try
            {
                // 0. Web & Server Hub Performance
                if (SettingsWebPerfCombo != null)
                {
                    foreach (ComboBoxItem item in SettingsWebPerfCombo.Items)
                    {
                        if (item.Tag?.ToString() == prefs.WebPerformanceMode)
                        {
                            SettingsWebPerfCombo.SelectedItem = item;
                            break;
                        }
                    }
                }

                // 1. FPS Unlocker
                if (SettingsFpsUnlockToggle != null)
                {
                    SettingsFpsUnlockToggle.IsChecked = prefs.FpsUnlockerEnabled;
                    AnimationHelper.UpdatePillState(SettingsFpsUnlockToggle, animate: false);
                }
                UpdateFpsStatusUI();

                if (SettingsFpsCombo != null)
                {
                    foreach (ComboBoxItem item in SettingsFpsCombo.Items)
                    {
                        if (item.Tag?.ToString() == prefs.MaxFramerate.ToString())
                        {
                            SettingsFpsCombo.SelectedItem = item;
                            break;
                        }
                    }
                }

                // 1.5. Smooth Animations
                AnimationHelper.IsLowPerformanceMode = (prefs.WebPerformanceMode == "Low");
                if (AnimationHelper.IsLowPerformanceMode)
                {
                    prefs.SmoothAnimationsEnabled = false;
                }
                if (SettingsSmoothAnimationsToggle != null)
                {
                    SettingsSmoothAnimationsToggle.IsChecked = prefs.SmoothAnimationsEnabled;
                    AnimationHelper.UpdatePillState(SettingsSmoothAnimationsToggle, animate: false);
                }
                AnimationHelper.AreAnimationsEnabled = prefs.SmoothAnimationsEnabled;
                UpdateAnimationStatusUI();

                // 2. World Backups
                if (SettingsAutoBackupToggle != null)
                {
                    SettingsAutoBackupToggle.IsChecked = prefs.WorldAutoBackupEnabled;
                    AnimationHelper.UpdatePillState(SettingsAutoBackupToggle, animate: false);
                }
                UpdateBackupStatusUI();

                // 3. Discord RPC
                if (SettingsDiscordRpcToggle != null)
                {
                    SettingsDiscordRpcToggle.IsChecked = prefs.DiscordRpcEnabled;
                    AnimationHelper.UpdatePillState(SettingsDiscordRpcToggle, animate: false);
                }
                UpdateDiscordStatusUI();

                // 4. General Preferences
                if (SettingsAutoKeysToggle != null)
                {
                    SettingsAutoKeysToggle.IsChecked = prefs.AutoFetchDecryptionKeys;
                    AnimationHelper.UpdatePillState(SettingsAutoKeysToggle, animate: false);
                }
                if (SettingsDeleteAppxToggle != null)
                {
                    SettingsDeleteAppxToggle.IsChecked = prefs.DeleteAppxAfterDownload;
                    AnimationHelper.UpdatePillState(SettingsDeleteAppxToggle, animate: false);
                }
                if (SettingsAutoUpdateToggle != null)
                {
                    SettingsAutoUpdateToggle.IsChecked = prefs.AutoCheckLauncherUpdates;
                    AnimationHelper.UpdatePillState(SettingsAutoUpdateToggle, animate: false);
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine("SettingsView.LoadData error: " + ex.Message);
            }
            finally
            {
                _isLoading = false;
            }
        }

        private void UpdateFpsStatusUI()
        {
            if (_host == null) return;
            try
            {
                FpsUnlockerHelper.CheckCurrentStatus(out bool vsyncOff, out _);
                if (SettingsFpsStatusBadge != null && SettingsFpsStatusText != null)
                {
                    if (vsyncOff && _host.UserPrefs.FpsUnlockerEnabled)
                    {
                        SettingsFpsStatusBadge.Background = new SolidColorBrush(Color.FromRgb(0x1C, 0x2E, 0x22));
                        SettingsFpsStatusBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(0x38, 0xA1, 0x69));
                        SettingsFpsStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x38, 0xA1, 0x69));
                        SettingsFpsStatusText.Text = "FPS UNLOCKED (VSYNC OFF)";
                    }
                    else
                    {
                        SettingsFpsStatusBadge.Background = new SolidColorBrush(Color.FromRgb(0x2E, 0x24, 0x18));
                        SettingsFpsStatusBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(0xD6, 0x9E, 0x2E));
                        SettingsFpsStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xF6, 0xAD, 0x55));
                        SettingsFpsStatusText.Text = "VSYNC ACTIVE / 60 FPS";
                    }
                }
            }
            catch { }
        }

        private void UpdateBackupStatusUI()
        {
            try
            {
                var (_, status) = WorldBackupHelper.GetBackupsStatus();
                if (SettingsBackupStatusText != null)
                {
                    SettingsBackupStatusText.Text = status;
                }
            }
            catch { }
        }

        private void UpdateDiscordStatusUI()
        {
            if (_host == null) return;
            try
            {
                if (SettingsDiscordStatusBadge != null && SettingsDiscordStatusText != null)
                {
                    bool enabled = _host.UserPrefs.DiscordRpcEnabled;
                    SettingsDiscordStatusBadge.Background = enabled
                        ? new SolidColorBrush(Color.FromRgb(0x1C, 0x2E, 0x22))
                        : new SolidColorBrush(Color.FromRgb(0x23, 0x26, 0x36));
                    SettingsDiscordStatusBadge.BorderBrush = enabled
                        ? new SolidColorBrush(Color.FromRgb(0x38, 0xA1, 0x69))
                        : new SolidColorBrush(Color.FromRgb(0x3E, 0x42, 0x59));
                    SettingsDiscordStatusText.Foreground = enabled
                        ? new SolidColorBrush(Color.FromRgb(0x38, 0xA1, 0x69))
                        : new SolidColorBrush(Color.FromRgb(0x8E, 0x92, 0xA4));
                    SettingsDiscordStatusText.Text = enabled ? "ACTIVE" : "DISABLED";
                }
            }
            catch { }
        }

        private void UpdateAnimationStatusUI()
        {
            if (_host == null) return;
            try
            {
                bool isLow = (_host.UserPrefs.WebPerformanceMode == "Low");
                bool enabled = AnimationHelper.IsActive;
                if (SettingsAnimStatusBadge != null && SettingsAnimStatusLabel != null)
                {
                    if (enabled)
                    {
                        SettingsAnimStatusBadge.Background = new SolidColorBrush(Color.FromRgb(0x1C, 0x2E, 0x24));
                        SettingsAnimStatusBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(0x38, 0xA1, 0x69));
                        SettingsAnimStatusLabel.Text = "Smooth 60fps Animations: ACTIVE";
                        SettingsAnimStatusLabel.Foreground = new SolidColorBrush(Color.FromRgb(0x38, 0xA1, 0x69));
                    }
                    else
                    {
                        SettingsAnimStatusBadge.Background = new SolidColorBrush(Color.FromRgb(0x28, 0x1A, 0x1A));
                        SettingsAnimStatusBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(0xE5, 0x3E, 0x3E));
                        SettingsAnimStatusLabel.Text = isLow
                            ? "Disabled in Low Perf Mode (0ms Instant Snap)"
                            : "Instant 0ms Mode (Animations DISABLED)";
                        SettingsAnimStatusLabel.Foreground = new SolidColorBrush(Color.FromRgb(0xFC, 0x81, 0x81));
                    }
                }
            }
            catch { }
        }

        private void SettingsBackToPlay_Click(object sender, RoutedEventArgs e)
        {
            _host?.BackToPlay();
        }

        private void SettingsFpsUnlockToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_host == null) return;
            _host.UserPrefs.FpsUnlockerEnabled = SettingsFpsUnlockToggle.IsChecked ?? false;
            _host.RewritePrefs();
            FpsUnlockerHelper.ApplyFpsUnlock(disableVsync: _host.UserPrefs.FpsUnlockerEnabled, _host.UserPrefs.MaxFramerate);
            UpdateFpsStatusUI();
        }

        private void SettingsFpsCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading || _host == null) return;
            if (SettingsFpsCombo.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out int fps))
            {
                _host.UserPrefs.MaxFramerate = fps;
                _host.RewritePrefs();
                if (_host.UserPrefs.FpsUnlockerEnabled)
                {
                    FpsUnlockerHelper.ApplyFpsUnlock(disableVsync: true, fps);
                }
            }
        }

        private void SettingsApplyFpsBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_host == null) return;
            var prefs = _host.UserPrefs;
            int modified = FpsUnlockerHelper.ApplyFpsUnlock(disableVsync: prefs.FpsUnlockerEnabled, prefs.MaxFramerate);
            UpdateFpsStatusUI();
            ThemedMessageBox.Show(
                $"Performance tweaks applied to {modified} options.txt file(s)!\n\n" +
                $"VSync: {(prefs.FpsUnlockerEnabled ? "Disabled (Unlocked)" : "Enabled")}\n" +
                $"Max Framerate: {(prefs.MaxFramerate == 0 ? "Unlimited" : prefs.MaxFramerate.ToString())}",
                "Performance Tweaks Applied",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private void SettingsOpenOptionsTxtBtn_Click(object sender, RoutedEventArgs e)
        {
            var files = FpsUnlockerHelper.FindAllOptionsFiles();
            if (files.Count > 0)
            {
                Process.Start(new ProcessStartInfo { FileName = files[0], UseShellExecute = true });
            }
            else
            {
                ThemedMessageBox.Show("No options.txt file found. Run Minecraft Bedrock at least once or apply optimizations first.", "Notice");
            }
        }

        private void SettingsSmoothAnimationsToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_host == null) return;
            var prefs = _host.UserPrefs;
            if (prefs.WebPerformanceMode == "Low")
            {
                prefs.SmoothAnimationsEnabled = false;
                AnimationHelper.IsLowPerformanceMode = true;
                AnimationHelper.AreAnimationsEnabled = false;
                if (SettingsSmoothAnimationsToggle != null)
                {
                    SettingsSmoothAnimationsToggle.IsChecked = false;
                    AnimationHelper.UpdatePillState(SettingsSmoothAnimationsToggle, animate: false);
                }
                UpdateAnimationStatusUI();
                _host.RewritePrefs();
                return;
            }
            prefs.SmoothAnimationsEnabled = SettingsSmoothAnimationsToggle.IsChecked ?? true;
            AnimationHelper.AreAnimationsEnabled = prefs.SmoothAnimationsEnabled;
            UpdateAnimationStatusUI();
            _host.RewritePrefs();
            _ = _host.ApplyWebPerformanceModeAsync(prefs.WebPerformanceMode);
        }

        private void SettingsTestAnimationBtn_Click(object sender, RoutedEventArgs e)
        {
            if (AnimationHelper.AreAnimationsEnabled)
            {
                ThemedMessageBox.Show(
                    "✨ Smooth physics & 60fps animations are ACTIVE!\n\nEvery page transition, button press, and dialog flows with fluid Ease-In/Out motion.",
                    "Animation Test",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            else
            {
                ThemedMessageBox.Show(
                    "⚡ Animations are currently turned OFF.\n\nAll views, buttons, and dialogs snap instantly with 0ms delay for maximum performance on any system.",
                    "Animation Test",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }

        private async void SettingsFindWorldsBtn_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            object? prevContent = btn?.Content;
            try
            {
                if (btn != null)
                {
                    btn.IsEnabled = false;
                    btn.Content = "⏳ Scanning worlds...";
                }

                var scanResult = await Task.Run(() =>
                {
                    var groups = WorldBackupHelper.GetDetectedVersionGroups();
                    var dirs = WorldBackupHelper.FindAllWorldsDirectories();
                    var allWorlds = WorldBackupHelper.GetAllDetectedWorldsInfo();

                    var locationEntries = new List<(string category, string path, int count)>();
                    foreach (var g in groups)
                    {
                        foreach (var srcDir in g.SourceDirectories)
                        {
                            if (Directory.Exists(srcDir))
                            {
                                int count = WorldBackupHelper.SafeGetDirectoryCount(srcDir);
                                if (count > 0)
                                {
                                    locationEntries.Add(($"{g.Category} ({g.VersionName})", srcDir, count));
                                }
                            }
                        }
                    }

                    foreach (var d in dirs)
                    {
                        if (!locationEntries.Any(le => le.path.Equals(d, StringComparison.OrdinalIgnoreCase)))
                        {
                            int count = WorldBackupHelper.SafeGetDirectoryCount(d);
                            if (count > 0)
                            {
                                locationEntries.Add(("Detected Minecraft Worlds Folder", d, count));
                            }
                        }
                    }

                    string primaryDir = dirs.FirstOrDefault(d => WorldBackupHelper.SafeGetDirectoryCount(d) > 0)
                                        ?? dirs.FirstOrDefault(Directory.Exists)
                                        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", "Microsoft.MinecraftUWP_8wekyb3d8bbwe", "LocalState", "games", "com.mojang");

                    return (allWorlds, locationEntries, primaryDir);
                });

                var (worlds, locations, primary) = scanResult;

                if (worlds.Count == 0 && locations.Count == 0)
                {
                    string notFoundMsg = "❌ No Minecraft Bedrock worlds were found on your computer.\n\nChecked standard locations:\n• GDK Bedrock Users (%AppData%\\Minecraft Bedrock\\Users)\n• UWP Bedrock LocalState (%LocalAppData%\\Packages\\Microsoft.MinecraftUWP_8wekyb3d8bbwe)\n• Launcher Instances (instances/*)\n\nMake sure you have launched Minecraft Bedrock and created or played a world at least once.";
                    ShowMessageGuaranteed(notFoundMsg, "Find My Worlds", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var sb = new StringBuilder();
                sb.AppendLine($"🔍 Found {worlds.Count} Minecraft Bedrock world(s) across {locations.Count} storage location(s):\n");

                sb.AppendLine("📂 Detected World Storage Paths:");
                foreach (var loc in locations)
                {
                    sb.AppendLine($"• [{loc.category}] ({loc.count} worlds)\n  Path: {loc.path}\n");
                }

                if (worlds.Count > 0)
                {
                    sb.AppendLine("🌍 Recent Worlds Detected:");
                    int displayCount = Math.Min(worlds.Count, 6);
                    for (int i = 0; i < displayCount; i++)
                    {
                        var w = worlds[i];
                        sb.AppendLine($"• {w.DisplayName} ({w.SizeFormatted}) - Last played: {w.LastModified:yyyy-MM-dd}");
                    }
                    if (worlds.Count > displayCount)
                    {
                        sb.AppendLine($"... and {worlds.Count - displayCount} more world(s).");
                    }
                }

                sb.AppendLine("\n📁 Primary Folder:");
                sb.AppendLine(primary);
                sb.AppendLine("\nWould you like to open your primary worlds folder in File Explorer?");

                var result = ShowMessageGuaranteed(sb.ToString(), "Find My Worlds", MessageBoxButton.YesNo, MessageBoxImage.Information);
                if (result == MessageBoxResult.Yes)
                {
                    WorldBackupHelper.OpenPrimaryWorldsFolder();
                }
            }
            catch (Exception ex)
            {
                ShowMessageGuaranteed($"Error locating worlds: {ex.Message}", "Find My Worlds", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                if (btn != null)
                {
                    btn.IsEnabled = true;
                    btn.Content = prevContent ?? "🔍 Find My Worlds";
                }
            }
        }

        private MessageBoxResult ShowMessageGuaranteed(string message, string title, MessageBoxButton buttons, MessageBoxImage icon)
        {
            var owner = Window.GetWindow(this);
            try
            {
                return ThemedMessageBox.Show(message, title, buttons, icon, owner);
            }
            catch
            {
                return owner != null
                    ? MessageBox.Show(owner, message, title, buttons, icon)
                    : MessageBox.Show(message, title, buttons, icon);
            }
        }

        private void SettingsAutoBackupToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_host == null) return;
            _host.UserPrefs.WorldAutoBackupEnabled = SettingsAutoBackupToggle.IsChecked ?? false;
            _host.RewritePrefs();
        }

        private async void SettingsBackupWorldsNowBtn_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            object? prevContent = btn?.Content;
            try
            {
                if (btn != null)
                {
                    btn.IsEnabled = false;
                    btn.Content = "⏳ Scanning worlds...";
                }

                _host?.SetBottomStatusProgress?.Invoke("Backing up worlds: Scanning...", 0, 100, true);

                var progress = new Progress<string>(status =>
                {
                    if (btn != null)
                    {
                        btn.Content = $"⏳ {status}";
                    }
                    _host?.SetBottomStatusProgress?.Invoke($"Backing up worlds: {status}", 0, 100, true);
                });

                var res = await Task.Run(() => WorldBackupHelper.BackupAllVersionsOrganized(progress));
                UpdateBackupStatusUI();
                if (res.TotalWorlds > 0 && res.CreatedArchives.Count > 0)
                {
                    string sizeMb = (res.TotalBytes / 1024.0 / 1024.0).ToString("F2");
                    string archivesList = string.Join("\n", res.CreatedArchives.Select(p => $"• {Path.GetFileName(p)}"));
                    string skippedNote = res.SkippedWorlds > 0
                        ? $"\nSkipped {res.SkippedWorlds} unchanged world(s) (already backed up)."
                        : string.Empty;
                    ThemedMessageBox.Show(
                        $"Backed up / updated {res.TotalWorlds} world(s) across {res.TotalVersions} version(s) successfully!{skippedNote}\n" +
                        $"Archive size: {sizeMb} MB\n\n" +
                        $"Updated Archives:\n{archivesList}\n\n" +
                        $"Saved in:\n{WorldBackupHelper.BackupsDirectory}",
                        "Backup Complete",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);

                    WorldBackupHelper.OpenBackupsFolder();
                }
                else if (res.SkippedWorlds > 0)
                {
                    string archivesList = string.Join("\n", res.UpToDateArchives.Select(p => $"• {Path.GetFileName(p)}"));
                    ThemedMessageBox.Show(
                        $"All {res.SkippedWorlds} world(s) are already backed up and up to date!\n\n" +
                        $"No changes were detected since the last backup, so nothing needed to be re-copied.\n\n" +
                        $"Up-to-date Archives:\n{archivesList}\n\n" +
                        $"Location:\n{WorldBackupHelper.BackupsDirectory}",
                        "Already Up To Date",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                else
                {
                    ThemedMessageBox.Show("No Minecraft worlds found to backup in any version.", "Notice", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                ThemedMessageBox.Show($"Backup failed: {ex.Message}", "Backup Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _host?.SetBottomStatusProgress?.Invoke(null, 0, 100, false);
                if (btn != null)
                {
                    btn.IsEnabled = true;
                    btn.Content = prevContent ?? "💾 Backup All Worlds Now";
                }
            }
        }

        private void SettingsOpenBackupsFolderBtn_Click(object sender, RoutedEventArgs e)
        {
            WorldBackupHelper.OpenBackupsFolder();
        }

        private void SettingsDiscordRpcToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_host == null) return;
            _host.UserPrefs.DiscordRpcEnabled = SettingsDiscordRpcToggle.IsChecked ?? false;
            _host.RewritePrefs();
            DiscordRpcService.SetEnabled(_host.UserPrefs.DiscordRpcEnabled, _host.UserPrefs.DiscordClientId);
            UpdateDiscordStatusUI();
        }

        private void SettingsAutoKeysToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_host == null) return;
            _host.UserPrefs.AutoFetchDecryptionKeys = SettingsAutoKeysToggle.IsChecked ?? false;
            _host.RewritePrefs();
        }

        private void SettingsDeleteAppxToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_host == null) return;
            _host.UserPrefs.DeleteAppxAfterDownload = SettingsDeleteAppxToggle.IsChecked ?? false;
            _host.RewritePrefs();
        }

        private void SettingsAutoUpdateToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_host == null) return;
            _host.UserPrefs.AutoCheckLauncherUpdates = SettingsAutoUpdateToggle.IsChecked ?? false;
            _host.RewritePrefs();
        }

        private async void CheckLauncherUpdates_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn) btn.IsEnabled = false;
            try
            {
                LauncherUpdateInfo? update = await LauncherUpdateService.CheckForUpdateAsync();
                if (update == null)
                {
                    ThemedMessageBox.Show(
                        $"You are already running the latest version (v{LauncherUpdateService.GetCurrentVersion()}).",
                        "Up to Date",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return;
                }

                string notesBlock = string.IsNullOrWhiteSpace(update.ReleaseNotesSummary)
                    ? string.Empty
                    : $"\n\nHighlights:\n{update.ReleaseNotesSummary}";

                string sizeInfo = update.AssetSizeBytes > 0
                    ? $" ({update.AssetSizeBytes / (1024.0 * 1024.0):0.1} MB{(update.IsDeltaPatch ? " quick patch" : "")})"
                    : string.Empty;

                MessageBoxResult choice = ThemedMessageBox.Show(
                    $"A new version of BUGrock Launcher is available: {update.TagName}{sizeInfo} (Current: v{LauncherUpdateService.GetCurrentVersion()}).{notesBlock}\n\nDownload and install this update now?",
                    "Launcher Update Available",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);

                if (choice != MessageBoxResult.Yes) return;

                var progressDialog = new ProgressDialog("Updating BUGrock Launcher", $"Downloading {update.TagName}...")
                {
                    Owner = Window.GetWindow(this)
                };
                progressDialog.Show();
                try
                {
                    await LauncherUpdateService.DownloadVerifyAndLaunchUpdaterAsync(
                        update,
                        (status, _) => progressDialog.SetMessage(status));
                    Application.Current.Shutdown();
                }
                finally
                {
                    progressDialog.Close();
                }
            }
            catch (Exception ex)
            {
                ThemedMessageBox.Show($"Update failed:\n{ex.Message}", "Update Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                if (sender is Button b) b.IsEnabled = true;
            }
        }

        private void SettingsLaunchCheckerBtn_Click(object sender, RoutedEventArgs e)
        {
            string exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BUGrock_Launcher_Bin", "BUGrock_Check.exe");
            if (!File.Exists(exe)) exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BUGrock_Check.exe");
            if (File.Exists(exe))
            {
                Process.Start(new ProcessStartInfo { FileName = exe, UseShellExecute = true });
            }
            else
            {
                ThemedMessageBox.Show("BUGrock_Check.exe utility not found.", "Error");
            }
        }

        private async void SettingsWebPerfCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading || _host == null) return;
            if (SettingsWebPerfCombo?.SelectedItem is ComboBoxItem item && item.Tag != null)
            {
                var prefs = _host.UserPrefs;
                string oldMode = prefs.WebPerformanceMode;
                string newMode = item.Tag.ToString() ?? "High";
                prefs.WebPerformanceMode = newMode;

                if (newMode == "Low")
                {
                    AnimationHelper.IsLowPerformanceMode = true;
                    prefs.SmoothAnimationsEnabled = false;
                    AnimationHelper.AreAnimationsEnabled = false;
                    if (SettingsSmoothAnimationsToggle != null)
                    {
                        SettingsSmoothAnimationsToggle.IsChecked = false;
                        AnimationHelper.UpdatePillState(SettingsSmoothAnimationsToggle, animate: false);
                    }
                    _host.OnLowPerformanceModeEntered();
                }
                else
                {
                    AnimationHelper.IsLowPerformanceMode = false;
                    if (oldMode == "Low")
                    {
                        prefs.SmoothAnimationsEnabled = true;
                        AnimationHelper.AreAnimationsEnabled = true;
                        if (SettingsSmoothAnimationsToggle != null)
                        {
                            SettingsSmoothAnimationsToggle.IsChecked = true;
                            AnimationHelper.UpdatePillState(SettingsSmoothAnimationsToggle, animate: true);
                        }
                    }
                }

                UpdateAnimationStatusUI();
                _host.RewritePrefs();
                await _host.ApplyWebPerformanceModeAsync(newMode);
            }
        }

        private void OpenEndpoints_Click(object sender, RoutedEventArgs e) => _host?.OpenEndpointsDialog();
        private void RefreshVersions_Click(object sender, RoutedEventArgs e) => _host?.RefreshVersions();
        private void UninstallAllVersions_Click(object sender, RoutedEventArgs e) => _host?.UninstallAllVersions();
        private void OpenDataDir_Click(object sender, RoutedEventArgs e) => _host?.OpenDataDir();
        private void OpenLogFile_Click(object sender, RoutedEventArgs e) => _host?.OpenLogFile();
        private async void CleanupForStoreInstall_Click(object sender, RoutedEventArgs e)
        {
            if (_host != null)
            {
                await _host.CleanupForStoreInstallAsync();
            }
        }
    }
}
