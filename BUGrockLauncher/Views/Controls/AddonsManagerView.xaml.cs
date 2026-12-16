using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BUGrockLauncher.Helpers;
using BUGrockLauncher.Models;
using BUGrockLauncher.Services;
using BUGrockLauncher.Views.Dialogs;
using Newtonsoft.Json.Linq;
using Version = BUGrockLauncher.Models.Version;

namespace BUGrockLauncher.Views.Controls {
    public partial class AddonsManagerView : UserControl {
        private Func<Version?>? _getActiveVersion;
        private VersionList? _versions;
        private Action? _backToPlay;
        private Action<string?, double, double, bool>? _reportBottomProgress;

        public AddonsManagerView() {
            InitializeComponent();
        }

        public void Initialize(Func<Version?> getActiveVersion, VersionList versions, Action backToPlay, Action<string?, double, double, bool>? reportBottomProgress = null) {
            _getActiveVersion = getActiveVersion;
            _versions = versions;
            _backToPlay = backToPlay;
            _reportBottomProgress = reportBottomProgress;
        }

        public void LoadData() {
            LoadAddonsManagerData();
        }

        #region Addon & Content Manager
        private List<DownloadedAddonItem> _allDownloadedAddons = new List<DownloadedAddonItem>();
        private List<TargetMinecraftVersion> _allTargetVersions = new List<TargetMinecraftVersion>();

        private void AddonsBackToPlayBtn_Click(object sender, RoutedEventArgs e) {
            _backToPlay?.Invoke();
        }

        private void AddonsRefreshBtn_Click(object sender, RoutedEventArgs e) {
            LoadAddonsManagerData();
        }

        private void AddonsOpenDdfwFolderBtn_Click(object sender, RoutedEventArgs e) {
            try {
                DDFWManager.EnsureDirectories();
                Process.Start("explorer.exe", $"\"{DDFWManager.RootFolder}\"");
            } catch (Exception ex) {
                ThemedMessageBox.Show($"Could not open DDFW folder: {ex.Message}", "Error");
            }
        }

        private void AddonsImportFileBtn_Click(object sender, RoutedEventArgs e) {
            var ofd = new Microsoft.Win32.OpenFileDialog {
                Filter = "Minecraft Packages (*.mcpack;*.mcaddon;*.mcworld;*.zip)|*.mcpack;*.mcaddon;*.mcworld;*.zip|All Files (*.*)|*.*",
                Title = "Import & Install Minecraft Addon / Pack / World",
                Multiselect = true
            };
            if (ofd.ShowDialog() == true && ofd.FileNames.Length > 0) {
                ImportAndDirectInstallFiles(ofd.FileNames);
            }
        }

        public async void ImportAndDirectInstallFiles(string[] filePaths) {
            if (filePaths == null || filePaths.Length == 0) return;

            try {
                _reportBottomProgress?.Invoke($"Inspecting {filePaths.Length} file(s)...", 0, filePaths.Length, true);

                var (importedItems, importedSummary, allTargets) = await Task.Run(() => {
                    DDFWManager.EnsureDirectories();
                    var items = new List<DownloadedAddonItem>();
                    var summary = new List<string>();

                    for (int idx = 0; idx < filePaths.Length; idx++) {
                        string srcPath = filePaths[idx];
                        if (string.IsNullOrWhiteSpace(srcPath) || !File.Exists(srcPath)) continue;

                        string fileName = System.IO.Path.GetFileName(srcPath);
                        _reportBottomProgress?.Invoke($"Checking {fileName} ({idx + 1}/{filePaths.Length})...", idx, filePaths.Length, false);

                        string targetFolder = DDFWManager.DetermineTargetFolder(string.Empty, fileName, srcPath);
                        string destFile = System.IO.Path.Combine(targetFolder, fileName);
                        if (!string.Equals(System.IO.Path.GetFullPath(srcPath), System.IO.Path.GetFullPath(destFile), StringComparison.OrdinalIgnoreCase)) {
                            File.Copy(srcPath, destFile, overwrite: true);
                        }

                        var parsed = AddonManagerService.ParseAddonFile(destFile);
                        if (parsed != null) {
                            items.Add(parsed);
                            string catDisplay = DDFWManager.GetCategoryDisplayName(targetFolder);
                            summary.Add($"• {parsed.DisplayName} → DDFW\\{System.IO.Path.GetFileName(targetFolder)} ({catDisplay})");
                        }
                        _reportBottomProgress?.Invoke($"Sorted {fileName} ({idx + 1}/{filePaths.Length})", idx + 1, filePaths.Length, false);
                    }

                    var activeVer = _getActiveVersion?.Invoke();
                    var scannedTargets = AddonManagerService.ScanTargetVersions(activeVer, _versions);
                    return (items, summary, scannedTargets);
                });

                _reportBottomProgress?.Invoke(null, 0, 100, false);
                LoadAddonsManagerData();

                if (importedItems.Count == 0) {
                    ThemedMessageBox.Show("No valid Minecraft add-on, texture pack, shader, or world files were found.", "Import Notice", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var selectedTargets = GetEffectiveSelectedVersions();
                if (selectedTargets.Count == 0) {
                    var preferred = allTargets.FirstOrDefault(t => !t.IsDataFolderOnly);
                    if (preferred != null) {
                        selectedTargets.Add(preferred);
                    }
                }

                string sortedDetails = string.Join("\n", importedSummary);
                if (selectedTargets.Count > 0) {
                    string namesPreview = importedItems.Count == 1
                        ? $"'{importedItems[0].DisplayName}'"
                        : $"{importedItems.Count} packs/worlds";
                    string targetsPreview = string.Join(", ", selectedTargets.Select(t => t.Name));

                    var confirm = ThemedMessageBox.Show(
                        $"Sorted & saved into DDFW:\n{sortedDetails}\n\nWould you like to install directly into:\n{targetsPreview}?",
                        "Direct Install Ready",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);

                    if (confirm == MessageBoxResult.Yes) {
                        int totalSteps = importedItems.Count * selectedTargets.Count;
                        _reportBottomProgress?.Invoke($"Preparing install for {namesPreview}...", 0, 100, true);

                        var (okCount, errors) = await Task.Run(() => {
                            int ok = 0;
                            var errs = new List<string>();
                            int stepIndex = 0;

                            foreach (var item in importedItems) {
                                foreach (var target in selectedTargets) {
                                    stepIndex++;
                                    _reportBottomProgress?.Invoke($"Installing {item.DisplayName} ({stepIndex}/{totalSteps})...", 0, 100, true);

                                    var (success, msg) = AddonManagerService.InstallAddon(item, target, (cur, max, _) => {
                                        if (max > 0) {
                                            _reportBottomProgress?.Invoke($"Installing {item.DisplayName} ({cur}/{max})...", cur, max, false);
                                        }
                                    });

                                    if (success) ok++;
                                    else errs.Add($"{item.DisplayName} -> {target.Name}: {msg}");
                                }
                            }
                            return (ok, errs);
                        });

                        _reportBottomProgress?.Invoke(null, 0, 100, false);

                        if (errors.Count == 0) {
                            ThemedMessageBox.Show($"Installed {namesPreview} directly into {targetsPreview}!", "Direct Install Complete", MessageBoxButton.OK, MessageBoxImage.Information);
                        } else {
                            ThemedMessageBox.Show($"Completed with {okCount} succeeded and {errors.Count} failed:\n" + string.Join("\n", errors), "Direct Install Notice", MessageBoxButton.OK, MessageBoxImage.Warning);
                        }
                        LoadAddonsManagerData();
                    }
                } else {
                    ThemedMessageBox.Show($"Imported {importedItems.Count} file(s) into DDFW repository! Install a Minecraft version to deploy them.", "Import Complete", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            } catch (Exception ex) {
                _reportBottomProgress?.Invoke(null, 0, 100, false);
                ThemedMessageBox.Show($"Failed to import file(s): {ex.Message}", "Import Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void LoadAddonsManagerData() {
            try {
                if (AddonsCountStatusLabel != null) AddonsCountStatusLabel.Text = "Scanning downloaded addons...";
                _allDownloadedAddons = await Task.Run(() => AddonManagerService.ScanDownloadedAddons());

                var active = _getActiveVersion?.Invoke();
                _allTargetVersions = await Task.Run(() => AddonManagerService.ScanTargetVersions(active, _versions));

                ApplyAddonsFilter();

                if (TargetVersionsListBox != null) {
                    TargetVersionsListBox.ItemsSource = _allTargetVersions;
                }
            } catch (Exception ex) {
                Trace.WriteLine($"LoadAddonsManagerData error: {ex.Message}");
            }
        }

        private void AddonsSearchBox_TextChanged(object sender, TextChangedEventArgs e) {
            if (AddonCatFilterVersionManager?.IsChecked == true) {
                ApplyVersionManagerFilter();
            } else {
                ApplyAddonsFilter();
            }
        }

        private void AddonCatFilter_Checked(object sender, RoutedEventArgs e) {
            if (AddonCatFilterVersionManager?.IsChecked == true) {
                // Collapse right side panel and divider
                if (AddonsContentDividerCol != null) AddonsContentDividerCol.Width = new GridLength(0);
                if (AddonsTargetPanelCol != null) AddonsTargetPanelCol.Width = new GridLength(0);
                if (AddonsTargetPanelBorder != null) AddonsTargetPanelBorder.Visibility = Visibility.Collapsed;

                // Toggle views
                if (DdfwAddonsContainerGrid != null) DdfwAddonsContainerGrid.Visibility = Visibility.Collapsed;
                if (VersionManagerContainerGrid != null) VersionManagerContainerGrid.Visibility = Visibility.Visible;

                LoadVersionManagerData();
            } else {
                // Restore right side panel and divider
                if (AddonsContentDividerCol != null) AddonsContentDividerCol.Width = new GridLength(14);
                if (AddonsTargetPanelCol != null) AddonsTargetPanelCol.Width = new GridLength(360);
                if (AddonsTargetPanelBorder != null) AddonsTargetPanelBorder.Visibility = Visibility.Visible;

                // Toggle views
                if (DdfwAddonsContainerGrid != null) DdfwAddonsContainerGrid.Visibility = Visibility.Visible;
                if (VersionManagerContainerGrid != null) VersionManagerContainerGrid.Visibility = Visibility.Collapsed;

                ApplyAddonsFilter();
            }
        }

        private List<ManagedVersionItem> _allManagedVersions = new List<ManagedVersionItem>();
        private ManagedVersionItem? _currentModalVersion;

        private async void LoadVersionManagerData() {
            try {
                if (VersionManagerLoadingOverlay != null) VersionManagerLoadingOverlay.Visibility = Visibility.Visible;
                if (ManagedVersionsItemsControl != null) ManagedVersionsItemsControl.Visibility = Visibility.Collapsed;

                var active = _getActiveVersion?.Invoke();
                _allManagedVersions = await Task.Run(() => AddonManagerService.ScanManagedVersions(active, _versions));
                ApplyVersionManagerFilter();
            } catch (Exception ex) {
                Trace.WriteLine($"LoadVersionManagerData error: {ex.Message}");
            } finally {
                if (VersionManagerLoadingOverlay != null) VersionManagerLoadingOverlay.Visibility = Visibility.Collapsed;
                if (ManagedVersionsItemsControl != null) ManagedVersionsItemsControl.Visibility = Visibility.Visible;
            }
        }

        private void ApplyVersionManagerFilter() {
            if (ManagedVersionsItemsControl == null) return;
            string query = (AddonsSearchBox?.Text ?? string.Empty).Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(query)) {
                ManagedVersionsItemsControl.ItemsSource = _allManagedVersions;
            } else {
                ManagedVersionsItemsControl.ItemsSource = _allManagedVersions.Where(v =>
                    v.Name.ToLowerInvariant().Contains(query) ||
                    v.VersionString.ToLowerInvariant().Contains(query) ||
                    v.DirectoryPath.ToLowerInvariant().Contains(query)).ToList();
            }
        }

        private void RefreshVersionManager_Click(object sender, RoutedEventArgs e) {
            LoadVersionManagerData();
        }

        private void ToggleVersionExpand_Click(object sender, RoutedEventArgs e) {
            if (sender is FrameworkElement fe && fe.Tag is ManagedVersionItem item) {
                item.IsExpanded = !item.IsExpanded;
            }
        }

        private void OpenVersionFolder_Click(object sender, RoutedEventArgs e) {
            if (sender is FrameworkElement fe && fe.Tag is ManagedVersionItem item) {
                if (Directory.Exists(item.DirectoryPath)) {
                    Process.Start("explorer.exe", $"\"{item.DirectoryPath}\"");
                } else {
                    ThemedMessageBox.Show($"Directory not found:\n{item.DirectoryPath}", "Folder Not Found", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        }

        private void DeleteInstalledPack_Click(object sender, RoutedEventArgs e) {
            if (sender is FrameworkElement fe && fe.Tag is InstalledItemInfo item) {
                var res = ThemedMessageBox.Show(
                    $"Are you sure you want to delete '{item.Name}'?\n\nFolder: {item.FolderName}\nPath: {item.ItemPath}",
                    "Delete Installed Pack",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning
                );
                if (res == MessageBoxResult.Yes) {
                    bool deleted = AddonManagerService.DeleteInstalledItem(item);
                    if (deleted) {
                        if (item.OwnerVersion != null) {
                            if (item.ItemType == "ResourcePack") item.OwnerVersion.ResourcePacks.Remove(item);
                            else if (item.ItemType == "BehaviorPack") item.OwnerVersion.BehaviorPacks.Remove(item);
                            else if (item.ItemType == "SkinPack") item.OwnerVersion.SkinPacks.Remove(item);
                            item.OwnerVersion.NotifyCounts();
                        }
                    } else {
                        ThemedMessageBox.Show("Could not delete pack folder. If Minecraft is open, please close it first.", "Delete Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
            }
        }

        private void OpenSkinPackFolder_Click(object sender, RoutedEventArgs e) {
            if (sender is FrameworkElement fe && fe.Tag is InstalledItemInfo item) {
                if (!string.IsNullOrEmpty(item.ItemPath) && Directory.Exists(item.ItemPath)) {
                    try {
                        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{item.ItemPath}\"") { UseShellExecute = true });
                    } catch { }
                }
            }
        }

        private void OpenVersionSkinPacksDirectory_Click(object sender, RoutedEventArgs e) {
            if (sender is FrameworkElement fe && fe.Tag is ManagedVersionItem ver) {
                string spPath = ver.GetSkinPacksDirectoryPath();
                if (!string.IsNullOrEmpty(spPath)) {
                    try {
                        Directory.CreateDirectory(spPath);
                        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{spPath}\"") { UseShellExecute = true });
                    } catch { }
                }
            }
        }

        private void DeleteInstalledWorld_Click(object sender, RoutedEventArgs e) {
            if (sender is FrameworkElement fe && fe.Tag is InstalledItemInfo item) {
                var res = ThemedMessageBox.Show(
                    $"Are you sure you want to permanently delete world '{item.Name}'?\n\nFolder: {item.FolderName}",
                    "Delete Saved World",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning
                );
                if (res == MessageBoxResult.Yes) {
                    bool deleted = AddonManagerService.DeleteInstalledItem(item);
                    if (deleted) {
                        if (item.OwnerVersion != null) {
                            item.OwnerVersion.Worlds.Remove(item);
                            item.OwnerVersion.NotifyCounts();
                        }
                    } else {
                        ThemedMessageBox.Show("Could not delete world folder. If Minecraft is open, please close it first.", "Delete Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
            }
        }

        private void DeleteInstalledServer_Click(object sender, RoutedEventArgs e) {
            if (sender is FrameworkElement fe && fe.Tag is InstalledServerInfo server) {
                var res = ThemedMessageBox.Show(
                    $"Are you sure you want to delete server '{server.ServerName}' ({server.ServerAddress}:{server.Port})?",
                    "Delete Multiplayer Server",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question
                );
                if (res == MessageBoxResult.Yes) {
                    bool deleted = AddonManagerService.DeleteInstalledServer(server);
                    if (deleted) {
                        if (server.OwnerVersion != null) {
                            server.OwnerVersion.Servers.Remove(server);
                            server.OwnerVersion.NotifyCounts();
                        }
                    } else {
                        ThemedMessageBox.Show("Could not delete server entry from external_servers.txt.", "Delete Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
            }
        }

        private void OpenAddServerModal_Click(object sender, RoutedEventArgs e) {
            if (sender is FrameworkElement fe && fe.Tag is ManagedVersionItem version) {
                _currentModalVersion = version;
                if (AddServerTargetVersionLabel != null) {
                    AddServerTargetVersionLabel.Text = $"Target Version: {version.Name}";
                }
                if (NewServerNameBox != null) NewServerNameBox.Text = string.Empty;
                if (NewServerAddressBox != null) NewServerAddressBox.Text = string.Empty;
                if (NewServerPortBox != null) NewServerPortBox.Text = "19132";
                if (AddServerModalOverlay != null) AddServerModalOverlay.Visibility = Visibility.Visible;
            }
        }

        private void CancelAddServer_Click(object sender, RoutedEventArgs e) {
            if (AddServerModalOverlay != null) AddServerModalOverlay.Visibility = Visibility.Collapsed;
            _currentModalVersion = null;
        }

        private void ConfirmAddServer_Click(object sender, RoutedEventArgs e) {
            if (_currentModalVersion == null) return;
            string sName = (NewServerNameBox?.Text ?? string.Empty).Trim();
            string sAddr = (NewServerAddressBox?.Text ?? string.Empty).Trim();
            string sPortStr = (NewServerPortBox?.Text ?? "19132").Trim();

            if (string.IsNullOrEmpty(sName) || string.IsNullOrEmpty(sAddr)) {
                ThemedMessageBox.Show("Please enter both server name and address.", "Missing Information", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            int port = 19132;
            int.TryParse(sPortStr, out port);
            if (port <= 0 || port > 65535) port = 19132;

            bool success = AddonManagerService.AddInstalledServer(_currentModalVersion, sName, sAddr, port);
            if (success) {
                _currentModalVersion.LoadDetails();
                if (AddServerModalOverlay != null) AddServerModalOverlay.Visibility = Visibility.Collapsed;
                _currentModalVersion = null;
            } else {
                ThemedMessageBox.Show("Failed to save server entry to external_servers.txt.", "Save Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ApplyAddonsFilter() {
            if (DownloadedAddonsListBox == null) return;

            string query = (AddonsSearchBox?.Text ?? string.Empty).Trim().ToLowerInvariant();
            var filtered = _allDownloadedAddons.AsEnumerable();

            if (AddonCatFilterBehavior?.IsChecked == true) {
                filtered = filtered.Where(x => x.Category.IndexOf("Behavior", StringComparison.OrdinalIgnoreCase) != -1 || x.Category.IndexOf("Addon", StringComparison.OrdinalIgnoreCase) != -1);
            } else if (AddonCatFilterResource?.IsChecked == true) {
                filtered = filtered.Where(x => x.Category.IndexOf("Resource", StringComparison.OrdinalIgnoreCase) != -1 || x.Category.IndexOf("Texture", StringComparison.OrdinalIgnoreCase) != -1);
            } else if (AddonCatFilterWorlds?.IsChecked == true) {
                filtered = filtered.Where(x => x.Category.IndexOf("World", StringComparison.OrdinalIgnoreCase) != -1 || x.Category.IndexOf("Map", StringComparison.OrdinalIgnoreCase) != -1);
            } else if (AddonCatFilterSkins?.IsChecked == true) {
                filtered = filtered.Where(x => x.Category.IndexOf("Skin", StringComparison.OrdinalIgnoreCase) != -1);
            }

            if (!string.IsNullOrEmpty(query)) {
                filtered = filtered.Where(x => x.DisplayName.ToLowerInvariant().Contains(query) || x.FileName.ToLowerInvariant().Contains(query));
            }

            var list = filtered.ToList();
            DownloadedAddonsListBox.ItemsSource = list;

            if (AddonsCountStatusLabel != null) {
                AddonsCountStatusLabel.Text = $"{list.Count} item(s) found in DDFW repository";
            }

            UpdateCompatibilityAndDetailsUI();
        }

        private void DownloadedAddonsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e) {
            if (DownloadedAddonsListBox != null && DownloadedAddonsListBox.SelectedIndex != -1) {
                DownloadedAddonsListBox.SelectedIndex = -1;
            }
            UpdateCompatibilityAndDetailsUI();
        }

        private void TargetVersionsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e) {
            if (TargetVersionsListBox != null && TargetVersionsListBox.SelectedIndex != -1) {
                TargetVersionsListBox.SelectedIndex = -1;
            }
            UpdateCompatibilityAndDetailsUI();
        }

        private void AddonCheckbox_Changed(object sender, RoutedEventArgs e) {
            UpdateCompatibilityAndDetailsUI();
        }

        private void VersionCheckbox_Changed(object sender, RoutedEventArgs e) {
            UpdateCompatibilityAndDetailsUI();
        }

        private void AddonsSelectAll_Click(object sender, RoutedEventArgs e) {
            if (DownloadedAddonsListBox?.ItemsSource is IEnumerable<DownloadedAddonItem> visibleItems) {
                foreach (var addon in visibleItems) {
                    addon.IsSelected = true;
                }
            } else {
                foreach (var addon in _allDownloadedAddons) {
                    addon.IsSelected = true;
                }
            }
            UpdateCompatibilityAndDetailsUI();
        }

        private void AddonsClearAll_Click(object sender, RoutedEventArgs e) {
            foreach (var addon in _allDownloadedAddons) {
                addon.IsSelected = false;
            }
            UpdateCompatibilityAndDetailsUI();
        }

        private void VersionsSelectAll_Click(object sender, RoutedEventArgs e) {
            foreach (var ver in _allTargetVersions) {
                ver.IsSelected = true;
            }
            UpdateCompatibilityAndDetailsUI();
        }

        private void VersionsClearAll_Click(object sender, RoutedEventArgs e) {
            foreach (var ver in _allTargetVersions) {
                ver.IsSelected = false;
            }
            UpdateCompatibilityAndDetailsUI();
        }

        private List<DownloadedAddonItem> GetEffectiveSelectedAddons() {
            return _allDownloadedAddons.Where(a => a.IsSelected).ToList();
        }

        private List<TargetMinecraftVersion> GetEffectiveSelectedVersions() {
            return _allTargetVersions.Where(v => v.IsSelected).ToList();
        }

        private void UpdateCompatibilityAndDetailsUI() {
            var selectedPacks = GetEffectiveSelectedAddons();
            var selectedTargets = GetEffectiveSelectedVersions();

            if (AddonTargetPathText != null) {
                if (selectedTargets.Count == 1) {
                    AddonTargetPathText.Text = selectedTargets[0].DirectoryPath;
                    AddonTargetPathText.ToolTip = selectedTargets[0].DirectoryPath;
                } else if (selectedTargets.Count > 1) {
                    AddonTargetPathText.Text = $"{selectedTargets.Count} target versions selected";
                    AddonTargetPathText.ToolTip = string.Join("\n", selectedTargets.Select(t => $"{t.Name}: {t.DirectoryPath}"));
                } else {
                    AddonTargetPathText.Text = "None selected";
                    AddonTargetPathText.ToolTip = null;
                }
            }

            if (InstallAddonActionButton != null) {
                if (selectedPacks.Count > 1 || selectedTargets.Count > 1) {
                    int packsCount = selectedPacks.Count;
                    int targetsCount = selectedTargets.Count;
                    InstallAddonActionButton.Content = $"📥 INSTALL ({packsCount}) TO ({targetsCount}) VERSION{(targetsCount > 1 ? "S" : "")}";
                } else {
                    InstallAddonActionButton.Content = "📥 INSTALL TO SELECTED VERSION";
                }
            }

            if (AddonCompatibilityBadge == null || AddonCompatibilityText == null) return;

            if (selectedPacks.Count == 0 || selectedTargets.Count == 0) {
                AddonCompatibilityBadge.Background = new SolidColorBrush(Color.FromRgb(0x1C, 0x1E, 0x2A));
                AddonCompatibilityBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(0x2D, 0x30, 0x42));
                AddonCompatibilityText.Text = "Select pack(s) and target version(s) to inspect compatibility";
                AddonCompatibilityText.Foreground = new SolidColorBrush(Color.FromRgb(0x8E, 0x92, 0xA4));
                return;
            }

            var warnings = new List<string>();
            foreach (var pack in selectedPacks) {
                foreach (var target in selectedTargets) {
                    var (isComp, tVer, mVer) = AddonManagerService.CheckCompatibility(target, pack);
                    if (!isComp) {
                        warnings.Add($"'{pack.DisplayName}' requires v{mVer}+ (target '{target.Name}' is v{tVer})");
                    }
                }
            }

            if (warnings.Count == 0) {
                AddonCompatibilityBadge.Background = new SolidColorBrush(Color.FromRgb(0x1C, 0x2E, 0x22));
                AddonCompatibilityBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(0x38, 0xA1, 0x69));
                AddonCompatibilityText.Foreground = new SolidColorBrush(Color.FromRgb(0x38, 0xA1, 0x69));
                if (selectedPacks.Count == 1 && selectedTargets.Count == 1) {
                    var (isComp, tVer, mVer) = AddonManagerService.CheckCompatibility(selectedTargets[0], selectedPacks[0]);
                    AddonCompatibilityText.Text = mVer == "Unknown"
                        ? $"✔ Compatible: Target is v{tVer} (No minimum engine version specified)"
                        : $"✔ Compatible: Target v{tVer} meets required v{mVer}";
                } else {
                    AddonCompatibilityText.Text = $"✔ All {selectedPacks.Count} selected pack(s) are compatible with {selectedTargets.Count} target version(s)";
                }
            } else {
                AddonCompatibilityBadge.Background = new SolidColorBrush(Color.FromRgb(0x2D, 0x25, 0x18));
                AddonCompatibilityBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(0xD6, 0x9E, 0x2E));
                AddonCompatibilityText.Foreground = new SolidColorBrush(Color.FromRgb(0xF6, 0xAD, 0x55));
                AddonCompatibilityText.Text = $"⚠ Warning: {warnings.Count} compatibility warning(s) detected. Packs may not load properly.";
            }
        }

        private void AddonToggleExpand_Click(object sender, RoutedEventArgs e) {
            e.Handled = true;
            if (sender is FrameworkElement fe && fe.Tag is DownloadedAddonItem item) {
                item.IsExpanded = !item.IsExpanded;
            }
        }

        private void AddonRevealExplorer_Click(object sender, RoutedEventArgs e) {
            if (sender is FrameworkElement fe && fe.Tag is DownloadedAddonItem item) {
                if (File.Exists(item.FilePath)) {
                    Process.Start("explorer.exe", $"/select,\"{item.FilePath}\"");
                }
            }
        }

        private void AddonDeleteFile_Click(object sender, RoutedEventArgs e) {
            if (sender is FrameworkElement fe && fe.Tag is DownloadedAddonItem item) {
                var res = ThemedMessageBox.Show(
                    $"Are you sure you want to delete '{item.DisplayName}' from your downloaded addons?\n\nFile: {item.FileName}",
                    "Delete Addon",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning
                );
                if (res == MessageBoxResult.Yes) {
                    try {
                        if (File.Exists(item.FilePath)) {
                            File.Delete(item.FilePath);
                        }
                        LoadAddonsManagerData();
                    } catch (Exception ex) {
                        ThemedMessageBox.Show($"Failed to delete file: {ex.Message}", "Delete Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
            }
        }

        private async void InstallAddonActionButton_Click(object sender, RoutedEventArgs e) {
            var selectedPacks = GetEffectiveSelectedAddons();
            if (selectedPacks.Count == 0) {
                ThemedMessageBox.Show("Please check the checkbox of at least one addon, texture pack, or world from the left list.", "No Pack Selected", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var selectedTargets = GetEffectiveSelectedVersions();
            if (selectedTargets.Count == 0) {
                ThemedMessageBox.Show("Please check the checkbox of at least one target Minecraft version from the right list.", "No Target Selected", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // Compatibility check across all pairs
            var warnings = new List<string>();
            foreach (var pack in selectedPacks) {
                foreach (var target in selectedTargets) {
                    var (isComp, tVer, mVer) = AddonManagerService.CheckCompatibility(target, pack);
                    if (!isComp) {
                        warnings.Add($"• '{pack.DisplayName}' requires v{mVer}+ (target '{target.Name}' is v{tVer})");
                    }
                }
            }

            if (warnings.Count > 0) {
                string warningSummary = string.Join("\n", warnings.Take(5));
                if (warnings.Count > 5) warningSummary += $"\n...and {warnings.Count - 5} more warnings.";

                var warnRes = ThemedMessageBox.Show(
                    $"Compatibility Warning:\n\n" +
                    $"Some selected packs require a higher Minecraft version than their targets:\n\n" +
                    $"{warningSummary}\n\n" +
                    "They may not load properly or could cause crashes in-game.\n\n" +
                    "Do you want to proceed and install anyway at your own risk?",
                    "Compatibility Warning",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning
                );

                if (warnRes != MessageBoxResult.Yes) {
                    return;
                }
            }

            if (InstallAddonActionButton != null) InstallAddonActionButton.IsEnabled = false;
            if (AddonInstallProgressBar != null) {
                AddonInstallProgressBar.Value = 0;
                AddonInstallProgressBar.Visibility = Visibility.Visible;
            }

            int totalOperations = selectedPacks.Count * selectedTargets.Count;
            int opIndex = 0;
            int successful = 0;
            var failureDetails = new List<string>();

            if (AddonInstallFeedbackText != null) {
                AddonInstallFeedbackText.Text = $"Installing 0/{totalOperations}...";
                AddonInstallFeedbackText.Foreground = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
            }

            try {
                foreach (var pack in selectedPacks) {
                    foreach (var target in selectedTargets) {
                        opIndex++;
                        string prefix = totalOperations > 1 ? $"[{opIndex}/{totalOperations}] " : "";

                        var (ok, msg) = await Task.Run(() => AddonManagerService.InstallAddon(pack, target, (curr, tot, fileName) => {
                            double pct = tot > 0 ? ((double)curr / tot) * 100.0 : 0;
                            Dispatcher.InvokeAsync(() => {
                                if (AddonInstallProgressBar != null) {
                                    AddonInstallProgressBar.Value = pct;
                                }
                                if (AddonInstallFeedbackText != null) {
                                    AddonInstallFeedbackText.Text = $"{prefix}Extracting '{pack.DisplayName}': {curr}/{tot} ({pct:F0}%)";
                                    AddonInstallFeedbackText.Foreground = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
                                }
                            });
                        }));

                        if (ok) {
                            successful++;
                        } else {
                            failureDetails.Add($"• '{pack.DisplayName}' to '{target.Name}': {msg}");
                        }
                    }
                }

                if (failureDetails.Count == 0) {
                    string successMsg = totalOperations == 1
                        ? $"Pack '{selectedPacks[0].DisplayName}' installed successfully into '{selectedTargets[0].Name}'!"
                        : $"Successfully installed {selectedPacks.Count} pack(s) into {selectedTargets.Count} version(s)! ({successful}/{totalOperations} operations succeeded)";

                    if (AddonInstallProgressBar != null) {
                        AddonInstallProgressBar.Value = 100;
                    }
                    if (AddonInstallFeedbackText != null) {
                        AddonInstallFeedbackText.Text = $"✔ {successMsg}";
                        AddonInstallFeedbackText.Foreground = new SolidColorBrush(Color.FromRgb(0x38, 0xA1, 0x69));
                    }
                    ThemedMessageBox.Show(successMsg, "Installation Complete", MessageBoxButton.OK, MessageBoxImage.Information);
                } else {
                    string failMsg = $"{successful}/{totalOperations} installed successfully.\n\nFailed:\n" + string.Join("\n", failureDetails);
                    if (AddonInstallFeedbackText != null) {
                        AddonInstallFeedbackText.Text = $"⚠ {successful}/{totalOperations} completed, {failureDetails.Count} failed";
                        AddonInstallFeedbackText.Foreground = new SolidColorBrush(Color.FromRgb(0xE5, 0x3E, 0x3E));
                    }
                    ThemedMessageBox.Show(failMsg, "Batch Installation Result", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            } finally {
                if (InstallAddonActionButton != null) InstallAddonActionButton.IsEnabled = true;
            }
        }
        #endregion

        // ==============================================================
                // ==============================================================
        // WORLD ADDONS & SUBPACKS MANAGER MODAL
        // ==============================================================
        private InstalledItemInfo? _currentManagingWorld;
        private ObservableCollection<WorldPackItem> _activeWorldResourcePacks = new ObservableCollection<WorldPackItem>();
        private ObservableCollection<WorldPackItem> _availableWorldResourcePacks = new ObservableCollection<WorldPackItem>();
        private ObservableCollection<WorldPackItem> _activeWorldBehaviorPacks = new ObservableCollection<WorldPackItem>();
        private ObservableCollection<WorldPackItem> _availableWorldBehaviorPacks = new ObservableCollection<WorldPackItem>();

        private void ManageWorldPacks_Click(object sender, RoutedEventArgs e) {
            if (sender is not FrameworkElement fe || fe.Tag is not InstalledItemInfo worldItem) return;
            _currentManagingWorld = worldItem;

            if (WorldPacksModalTitle != null) {
                WorldPacksModalTitle.Text = $"World Addons: {worldItem.Name}";
            }
            if (WorldPacksModalSubtitle != null) {
                WorldPacksModalSubtitle.Text = $"Directory: {worldItem.FolderName} • Version: {worldItem.OwnerVersion?.Name ?? "Active Bedrock"}";
            }

            LoadWorldPacksData(worldItem);

            if (WorldTabRP != null) WorldTabRP.IsChecked = true;
            UpdateWorldPacksListBinding();

            if (WorldPacksModalOverlay != null) {
                WorldPacksModalOverlay.Visibility = Visibility.Visible;
            }
        }

        private void CloseWorldPacksModal_Click(object sender, RoutedEventArgs e) {
            if (WorldPacksModalOverlay != null) {
                WorldPacksModalOverlay.Visibility = Visibility.Collapsed;
            }
            _currentManagingWorld = null;
        }

        private void WorldPackTab_Checked(object sender, RoutedEventArgs e) {
            UpdateWorldPacksListBinding();
        }

        private void UpdateWorldPacksListBinding() {
            bool isRP = (WorldTabRP?.IsChecked == true);
            var activeList = isRP ? _activeWorldResourcePacks : _activeWorldBehaviorPacks;
            var availList = isRP ? _availableWorldResourcePacks : _availableWorldBehaviorPacks;

            if (WorldActivePacksList != null) {
                WorldActivePacksList.ItemsSource = activeList;
            }
            if (WorldAvailablePacksList != null) {
                WorldAvailablePacksList.ItemsSource = availList;
            }

            if (WorldNoActivePacksText != null) {
                WorldNoActivePacksText.Visibility = (activeList.Count == 0) ? Visibility.Visible : Visibility.Collapsed;
            }
            if (WorldNoAvailablePacksText != null) {
                WorldNoAvailablePacksText.Visibility = (availList.Count == 0) ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void LoadWorldPacksData(InstalledItemInfo worldItem) {
            _activeWorldResourcePacks.Clear();
            _availableWorldResourcePacks.Clear();
            _activeWorldBehaviorPacks.Clear();
            _availableWorldBehaviorPacks.Clear();

            string worldDir = worldItem.ItemPath;
            if (!Directory.Exists(worldDir)) return;

            var owner = worldItem.OwnerVersion;
            var installedRPs = owner?.ResourcePacks ?? new ObservableCollection<InstalledItemInfo>();
            var installedBPs = owner?.BehaviorPacks ?? new ObservableCollection<InstalledItemInfo>();

            // 1. Load active world_resource_packs.json
            string wrpPath = System.IO.Path.Combine(worldDir, "world_resource_packs.json");
            var activeRpEntries = new List<(string packId, int[] version, string subpack)>();
            if (File.Exists(wrpPath)) {
                try {
                    var arr = JArray.Parse(File.ReadAllText(wrpPath));
                    foreach (var item in arr) {
                        string pid = item["pack_id"]?.ToString() ?? "";
                        string sp = item["subpack"]?.ToString() ?? "";
                        int[] ver = new int[] { 1, 0, 0 };
                        if (item["version"] is JArray va && va.Count >= 3) {
                            ver = new int[] { (int)va[0], (int)va[1], (int)va[2] };
                        }
                        if (!string.IsNullOrEmpty(pid)) activeRpEntries.Add((pid, ver, sp));
                    }
                } catch { }
            }

            // Populate Active RPs in priority order
            var usedRpIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in activeRpEntries) {
                var matched = installedRPs.FirstOrDefault(p => string.Equals(p.PackId, entry.packId, StringComparison.OrdinalIgnoreCase));
                var wp = new WorldPackItem {
                    PackId = entry.packId,
                    Version = entry.version,
                    PackType = "ResourcePack",
                    Name = matched?.Name ?? entry.packId,
                    FolderName = matched?.FolderName ?? "",
                    Icon = matched?.Icon,
                    Subpacks = matched?.Subpacks ?? new List<SubpackInfo>()
                };
                if (wp.HasSubpacks && !string.IsNullOrEmpty(entry.subpack)) {
                    wp.SelectedSubpackItem = wp.Subpacks.FirstOrDefault(s => string.Equals(s.FolderName, entry.subpack, StringComparison.OrdinalIgnoreCase)) ?? wp.Subpacks.FirstOrDefault();
                } else if (wp.HasSubpacks) {
                    wp.SelectedSubpackItem = wp.Subpacks.FirstOrDefault();
                }
                _activeWorldResourcePacks.Add(wp);
                usedRpIds.Add(entry.packId);
            }

            // Populate Available RPs (installed but not active on this world)
            foreach (var rp in installedRPs) {
                if (string.IsNullOrEmpty(rp.PackId) || usedRpIds.Contains(rp.PackId)) continue;
                var wp = new WorldPackItem {
                    PackId = rp.PackId,
                    Version = rp.PackVersion,
                    PackType = "ResourcePack",
                    Name = rp.Name,
                    FolderName = rp.FolderName,
                    Icon = rp.Icon,
                    Subpacks = rp.Subpacks
                };
                if (wp.HasSubpacks) wp.SelectedSubpackItem = wp.Subpacks.FirstOrDefault();
                _availableWorldResourcePacks.Add(wp);
            }

            // 2. Load active world_behavior_packs.json
            string wbpPath = System.IO.Path.Combine(worldDir, "world_behavior_packs.json");
            var activeBpEntries = new List<(string packId, int[] version)>();
            if (File.Exists(wbpPath)) {
                try {
                    var arr = JArray.Parse(File.ReadAllText(wbpPath));
                    foreach (var item in arr) {
                        string pid = item["pack_id"]?.ToString() ?? "";
                        int[] ver = new int[] { 1, 0, 0 };
                        if (item["version"] is JArray va && va.Count >= 3) {
                            ver = new int[] { (int)va[0], (int)va[1], (int)va[2] };
                        }
                        if (!string.IsNullOrEmpty(pid)) activeBpEntries.Add((pid, ver));
                    }
                } catch { }
            }

            // Populate Active BPs
            var usedBpIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in activeBpEntries) {
                var matched = installedBPs.FirstOrDefault(p => string.Equals(p.PackId, entry.packId, StringComparison.OrdinalIgnoreCase));
                var wp = new WorldPackItem {
                    PackId = entry.packId,
                    Version = entry.version,
                    PackType = "BehaviorPack",
                    Name = matched?.Name ?? entry.packId,
                    FolderName = matched?.FolderName ?? "",
                    Icon = matched?.Icon
                };
                _activeWorldBehaviorPacks.Add(wp);
                usedBpIds.Add(entry.packId);
            }

            // Populate Available BPs
            foreach (var bp in installedBPs) {
                if (string.IsNullOrEmpty(bp.PackId) || usedBpIds.Contains(bp.PackId)) continue;
                var wp = new WorldPackItem {
                    PackId = bp.PackId,
                    Version = bp.PackVersion,
                    PackType = "BehaviorPack",
                    Name = bp.Name,
                    FolderName = bp.FolderName,
                    Icon = bp.Icon
                };
                _availableWorldBehaviorPacks.Add(wp);
            }
        }

        private void MoveWorldPackUp_Click(object sender, RoutedEventArgs e) {
            if (sender is FrameworkElement fe && fe.Tag is WorldPackItem item) {
                var list = (item.PackType == "BehaviorPack") ? _activeWorldBehaviorPacks : _activeWorldResourcePacks;
                int idx = list.IndexOf(item);
                if (idx > 0) {
                    list.Move(idx, idx - 1);
                }
            }
        }

        private void MoveWorldPackDown_Click(object sender, RoutedEventArgs e) {
            if (sender is FrameworkElement fe && fe.Tag is WorldPackItem item) {
                var list = (item.PackType == "BehaviorPack") ? _activeWorldBehaviorPacks : _activeWorldResourcePacks;
                int idx = list.IndexOf(item);
                if (idx >= 0 && idx < list.Count - 1) {
                    list.Move(idx, idx + 1);
                }
            }
        }

        private void DeactivateWorldPack_Click(object sender, RoutedEventArgs e) {
            if (sender is FrameworkElement fe && fe.Tag is WorldPackItem item) {
                var activeList = (item.PackType == "BehaviorPack") ? _activeWorldBehaviorPacks : _activeWorldResourcePacks;
                var availList = (item.PackType == "BehaviorPack") ? _availableWorldBehaviorPacks : _availableWorldResourcePacks;
                activeList.Remove(item);
                availList.Add(item);
                UpdateWorldPacksListBinding();
            }
        }

        private void ActivateWorldPack_Click(object sender, RoutedEventArgs e) {
            if (sender is FrameworkElement fe && fe.Tag is WorldPackItem item) {
                var activeList = (item.PackType == "BehaviorPack") ? _activeWorldBehaviorPacks : _activeWorldResourcePacks;
                var availList = (item.PackType == "BehaviorPack") ? _availableWorldBehaviorPacks : _availableWorldResourcePacks;
                availList.Remove(item);
                activeList.Add(item);
                UpdateWorldPacksListBinding();
            }
        }

        private void SaveWorldPacks_Click(object sender, RoutedEventArgs e) {
            if (_currentManagingWorld == null || !Directory.Exists(_currentManagingWorld.ItemPath)) {
                ThemedMessageBox.Show("World directory not found.", "Error");
                return;
            }

            try {
                string worldDir = _currentManagingWorld.ItemPath;

                // 1. Save world_resource_packs.json
                var wrpArr = new JArray();
                foreach (var wp in _activeWorldResourcePacks) {
                    if (string.IsNullOrEmpty(wp.PackId)) continue;
                    var entry = new JObject {
                        ["pack_id"] = wp.PackId,
                        ["version"] = new JArray(wp.Version)
                    };
                    if (wp.HasSubpacks && wp.SelectedSubpackItem != null && !string.IsNullOrEmpty(wp.SelectedSubpackItem.FolderName)) {
                        entry["subpack"] = wp.SelectedSubpackItem.FolderName;
                    }
                    wrpArr.Add(entry);
                }
                string wrpPath = System.IO.Path.Combine(worldDir, "world_resource_packs.json");
                File.WriteAllText(wrpPath, wrpArr.ToString(Newtonsoft.Json.Formatting.Indented));

                // 2. Save world_behavior_packs.json
                var wbpArr = new JArray();
                foreach (var wp in _activeWorldBehaviorPacks) {
                    if (string.IsNullOrEmpty(wp.PackId)) continue;
                    var entry = new JObject {
                        ["pack_id"] = wp.PackId,
                        ["version"] = new JArray(wp.Version)
                    };
                    wbpArr.Add(entry);
                }
                string wbpPath = System.IO.Path.Combine(worldDir, "world_behavior_packs.json");
                File.WriteAllText(wbpPath, wbpArr.ToString(Newtonsoft.Json.Formatting.Indented));

                ThemedMessageBox.Show(
                    $"Successfully updated world addons for '{_currentManagingWorld.Name}'!\n\n" +
                    $"• Resource Packs: {_activeWorldResourcePacks.Count} active\n" +
                    $"• Behavior Packs: {_activeWorldBehaviorPacks.Count} active",
                    "Packs Updated",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information
                );

                CloseWorldPacksModal_Click(sender, e);
            } catch (Exception ex) {
                ThemedMessageBox.Show($"Could not save world packs: {ex.Message}", "Save Error");
            }
        }
    }
}
