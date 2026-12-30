using BUGrockLauncher.Commands;
using BUGrockLauncher.Helpers;
using BUGrockLauncher.Models;
using BUGrockLauncher.Services;
using BUGrockLauncher.Views.Controls;
using BUGrockLauncher.Views.Dialogs;
using Microsoft.Web.WebView2.Core;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using Newtonsoft.Json;
using Version = BUGrockLauncher.Models.Version;

namespace BUGrockLauncher {
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window, ICommonVersionCommands {
        private const string GDK_SHIM_NAME = @"BUGrockGdkBridge.exe";
        private const string GDK_DECRYPT_HELPER_NAME = @"BUGrockStageCopy.exe";
        private static readonly string PREFS_PATH = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "preferences.json");
        private static readonly string IMPORTED_VERSIONS_PATH = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "imported_versions");
        private static string VERSIONS_API_UWP => AppConfig.VersionsApiUwp;
        private static string VERSIONS_API_GDK => AppConfig.VersionsApiGdk;

        private VersionList _versions;
        public Preferences UserPrefs { get; }

        private HashSet<CollectionViewSource> _versionListViews = new HashSet<CollectionViewSource>();

        private readonly PackageDownloadService _anonDownloadService = new PackageDownloadService();
        private readonly PackageDownloadService _userDownloadService = new PackageDownloadService();
        private readonly Task _userAuthTask;
        private volatile int _userAuthTaskStarted;
        private volatile bool _hasLaunchTask = false;
        private volatile bool _hasGdkExtractTask = false;
        private bool _isLoadingVersionList = false;

        public MainWindow() {
            Preferences? userPrefs = null;
            if (File.Exists(PREFS_PATH)) {
                try {
                    userPrefs = JsonConvert.DeserializeObject<Preferences>(File.ReadAllText(PREFS_PATH));
                } catch (Exception ex) {
                    Trace.WriteLine("Failed to parse preferences.json: " + ex.Message);
                }
            }
            if (userPrefs == null) {
                UserPrefs = new Preferences();
                RewritePrefs();
            } else {
                UserPrefs = userPrefs;
            }
            if (UserPrefs.CustomInstallDirectories == null) {
                UserPrefs.CustomInstallDirectories = new Dictionary<string, string>();
            }

            var versionsApiUWP = !string.IsNullOrWhiteSpace(UserPrefs.VersionsApiUWP) ? UserPrefs.VersionsApiUWP : VERSIONS_API_UWP;
            var versionsApiGDK = !string.IsNullOrWhiteSpace(UserPrefs.VersionsApiGDK) ? UserPrefs.VersionsApiGDK : VERSIONS_API_GDK;
            _versions = new VersionList(
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "versions_uwp.json"),
                IMPORTED_VERSIONS_PATH,
                versionsApiUWP,
                this,
                VersionEntryPropertyChanged,
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "versions_gdk.json"),
                versionsApiGDK,
                AppConfig.VersionsApiUwpFallback,
                AppConfig.VersionsApiGdkFallback);

            AnimationHelper.IsLowPerformanceMode = (UserPrefs.WebPerformanceMode == "Low");
            if (AnimationHelper.IsLowPerformanceMode) {
                UserPrefs.SmoothAnimationsEnabled = false;
            }
            AnimationHelper.AreAnimationsEnabled = UserPrefs.SmoothAnimationsEnabled;
            InitializeComponent();
            if (Application.Current != null) { Application.Current.MainWindow = this; }
            StateChanged += MainWindow_StateChanged;

            ShowInstalledVersionsOnlyCheckbox.DataContext = this;

            if (Resources["versionListViewAll"] is CollectionViewSource versionListViewAll) {
                versionListViewAll.Filter += (_, e) => {
                    var v = e.Item as Version;
                    e.Accepted = v != null && (v.IsInstalled || v.IsStateChanging || v.HasPendingDownload || !(ShowInstalledVersionsOnlyCheckbox.IsChecked ?? false));
                };
                versionListViewAll.Source = _versions;
                AllVersionList.DataContext = versionListViewAll;
                _versionListViews.Add(versionListViewAll);
            }

            if (Resources["versionListViewRelease"] is CollectionViewSource versionListViewRelease) {
                versionListViewRelease.Filter += (_, e) => {
                    var v = e.Item as Version;
                    e.Accepted = v != null && v.VersionType == VersionType.Release && (v.IsInstalled || v.IsStateChanging || v.HasPendingDownload || !(ShowInstalledVersionsOnlyCheckbox.IsChecked ?? false));
                };
                versionListViewRelease.Source = _versions;
                ReleaseVersionList.DataContext = versionListViewRelease;
                _versionListViews.Add(versionListViewRelease);
            }

            if (Resources["versionListViewBeta"] is CollectionViewSource versionListViewBeta) {
                versionListViewBeta.Filter += (_, e) => {
                    var v = e.Item as Version;
                    e.Accepted = v != null && v.VersionType == VersionType.Beta && (v.IsInstalled || v.IsStateChanging || v.HasPendingDownload || !(ShowInstalledVersionsOnlyCheckbox.IsChecked ?? false));
                };
                versionListViewBeta.Source = _versions;
                BetaVersionList.DataContext = versionListViewBeta;
                _versionListViews.Add(versionListViewBeta);
            }

            if (Resources["versionListViewPreview"] is CollectionViewSource versionListViewPreview) {
                versionListViewPreview.Filter += (_, e) => {
                    var v = e.Item as Version;
                    e.Accepted = v != null && v.VersionType == VersionType.Preview && (v.IsInstalled || v.IsStateChanging || v.HasPendingDownload || !(ShowInstalledVersionsOnlyCheckbox.IsChecked ?? false));
                };
                versionListViewPreview.Source = _versions;
                PreviewVersionList.DataContext = versionListViewPreview;
                _versionListViews.Add(versionListViewPreview);
            }

            if (Resources["versionListViewImported"] is CollectionViewSource versionListViewImported) {
                versionListViewImported.Filter += (_, e) => {
                    var v = e.Item as Version;
                    e.Accepted = v != null && v.VersionType == VersionType.Imported;
                };
                versionListViewImported.Source = _versions;
                ImportedVersionList.DataContext = versionListViewImported;
                _versionListViews.Add(versionListViewImported);
            }

            _userAuthTask = new Task(() => {
                _userDownloadService.AuthenticateUserSession();
            });

            // Ensure Win32 window handle is created so WebView2 and elevated Drag & Drop can initialize
            try {
                var helper = new WindowInteropHelper(this);
                IntPtr hwnd = helper.EnsureHandle();
                EnableElevatedFileDrop(hwnd);
            } catch { }

            _ = InitializeWebViewsAsync();

            AddonsManagerViewGrid?.Initialize(
                GetCurrentlyActiveVersion,
                _versions,
                () => { if (TabNavPlay != null) TabNavPlay.IsChecked = true; },
                SetBottomStatusProgress);

            SettingsViewGrid?.Initialize(new SettingsHostCallbacks {
                UserPrefs = UserPrefs,
                RewritePrefs = RewritePrefs,
                BackToPlay = () => { if (TabNavPlay != null) TabNavPlay.IsChecked = true; },
                OpenEndpointsDialog = OpenVersionListEndpointsDialog,
                RefreshVersions = () => Dispatcher.Invoke(LoadVersionList),
                UninstallAllVersions = UninstallAllManagedVersions,
                OpenDataDir = OpenDataDirectory,
                OpenLogFile = OpenLogFile,
                CleanupForStoreInstallAsync = CleanupForStoreInstallAsync,
                ApplyWebPerformanceModeAsync = ApplyWebPerformanceModeAsync,
                OnLowPerformanceModeEntered = () => {
                    ResetHeadToCenter(animated: false);
                    SetServerCardHover(false);
                },
                SetBottomStatusProgress = SetBottomStatusProgress
            });

            Loaded += (s, e) => {
                SidebarSkinControl?.Initialize(UserPrefs, RewritePrefs, OpenDataDirectory);
                UpdateQuickPlayStatus();

                if (VersionTabs != null && AllTab != null) VersionTabs.SelectedItem = AllTab;
                _ = LoadVersionListAsync();
                Task.Run(() => AddonManagerService.EnsureDefaultSkinPacksInstalled());
            };
        }

        private void LoadVersionList() {
            _ = LoadVersionListAsync();
        }

        private void ApplySortingToViews() {
            if (!Dispatcher.CheckAccess()) {
                Dispatcher.InvokeAsync(ApplySortingToViews);
                return;
            }
            var versionComparer = new VersionViewComparer();
            foreach (var cvs in _versionListViews) {
                if (cvs.View is ListCollectionView lcv) {
                    lcv.CustomSort = versionComparer;
                }
            }
        }

        public async Task LoadVersionListAsync(SplashScreenWindow? splash = null) {
            if (_isLoadingVersionList) return;
            _isLoadingVersionList = true;
            try {
                // Detach custom sort during reload/populate to prevent O(N^2) sorting overhead while adding items
                foreach (var cvs in _versionListViews) {
                    if (cvs.View is ListCollectionView lcv) {
                        lcv.CustomSort = null;
                    }
                }
                _versions.VersionsApiUWP = !string.IsNullOrWhiteSpace(UserPrefs.VersionsApiUWP) ? UserPrefs.VersionsApiUWP : VERSIONS_API_UWP;
                _versions.VersionsApiGDK = !string.IsNullOrWhiteSpace(UserPrefs.VersionsApiGDK) ? UserPrefs.VersionsApiGDK : VERSIONS_API_GDK;
                _versions.PrepareForReload();

                LoadingProgressGrid.Visibility = Visibility.Visible;

                if (splash != null) splash.SetStatus("Loading GDK versions...");
                LoadingProgressLabel.Content = "Loading GDK versions";
                LoadingProgressBar.Value = 1;
                try {
                    await _versions.DownloadVersionsGDK();
                } catch (Exception e) {
                    Trace.WriteLine("GDK list download failed:\n" + e.ToString());
                    try { await _versions.LoadFromCacheGDK(); } catch { }
                }

                if (splash != null) splash.SetStatus("Loading UWP versions...");
                LoadingProgressLabel.Content = "Loading UWP versions";
                LoadingProgressBar.Value = 2;
                try {
                    await _versions.DownloadVersionsUWP();
                } catch (Exception e) {
                    Trace.WriteLine("UWP list download failed:\n" + e.ToString());
                    try { await _versions.LoadFromCacheUWP(); } catch { }
                }

                if (splash != null) splash.SetStatus("Loading imported versions...");
                LoadingProgressLabel.Content = "Loading imported versions";
                LoadingProgressBar.Value = 3;
                await _versions.LoadImported();

                ApplyCustomInstallDirectories();
                SyncInstalledInstances();
                ApplySortingToViews();
                RefreshLists();

                LoadingProgressGrid.Visibility = Visibility.Collapsed;
                UpdateQuickPlayStatus();
            } finally {
                _isLoadingVersionList = false;
            }
        }

        private void ApplyCustomInstallDirectories() {
            if (UserPrefs?.CustomInstallDirectories == null) return;
            foreach (var v in _versions) {
                if (v.VersionType != VersionType.Imported && UserPrefs.CustomInstallDirectories.TryGetValue(v.Name, out var customDir)) {
                    if (!string.IsNullOrWhiteSpace(customDir) && Directory.Exists(customDir)) {
                        v.GameDirectory = customDir;
                        v.UpdateInstallStatus();
                    }
                }
            }
        }

        public void SyncInstalledInstances() {
            InstanceManager.Instance.LoadInstances();
            var instances = InstanceManager.Instance.GetInstances();
            foreach (var inst in instances) {
                string fullInstDir = !string.IsNullOrWhiteSpace(inst.GameDirectory) ? Path.GetFullPath(inst.GameDirectory) : string.Empty;
                var existing = _versions.FirstOrDefault(v =>
                    v.InstanceId == inst.Id ||
                    (!v.IsExternal && !string.IsNullOrWhiteSpace(fullInstDir) && !string.IsNullOrWhiteSpace(v.GameDirectory) &&
                     string.Equals(Path.GetFullPath(v.GameDirectory), fullInstDir, StringComparison.OrdinalIgnoreCase)));
                if (existing != null) {
                    existing.InstanceId = inst.Id;
                    existing.CustomInstanceName = inst.Name;
                    existing.GameDirectory = inst.GameDirectory;
                    existing.DataDirectory = inst.DataDirectory;
                    existing.RenameCommand = RenameCommand;
                    existing.DuplicateCommand = DuplicateCommand;
                    existing.UpgradeCommand = UpgradeCommand;
                    existing.ExportCommand = ExportCommand;
                    existing.ContinueDownloadCommand = ContinueDownloadCommand;
                    existing.CancelPendingDownloadCommand = CancelPendingDownloadCommand;
                    existing.CheckCanUpgrade(_versions);
                    existing.UpdateInstallStatus();
                } else {
                    var cat = _versions.FirstOrDefault(c => c.Name == inst.VersionNumber && c.PackageType == inst.PackageType);
                    var ver = new Version(cat?.UUID ?? Version.UNKNOWN_UUID, inst.VersionNumber, inst.VersionType, false, this, inst.PackageType, cat?.DownloadURLs) {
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
                    ver.CheckCanUpgrade(_versions);
                    _versions.Add(ver);
                }
            }
            foreach (var v in _versions) {
                v.CheckCanUpgrade(_versions);
                if (v.HasPendingDownload) {
                    v.PendingDownloadPath = null;
                    v.PendingInstanceName = null;
                    v.PendingGameDirectory = null;
                    v.PendingDownloadedBytes = 0;
                    v.PendingTotalBytes = 0;
                    v.RefreshPendingDownloadState();
                }
            }

            foreach (PendingDownloadInfo pending in PackageDownloadService.FindPendingDownloads(InstanceManager.Instance.PackagesDirectory)) {
                Version? target = _versions.FirstOrDefault(v =>
                    !v.IsInstance &&
                    !v.IsInstalled &&
                    string.Equals(v.Name, pending.VersionName, StringComparison.OrdinalIgnoreCase) &&
                    (int)v.VersionType == pending.VersionType &&
                    (int)v.PackageType == pending.PackageType);

                if (target != null) {
                    target.PendingDownloadPath = pending.DestinationPath;
                    target.PendingInstanceName = pending.ChosenInstanceName;
                    target.PendingGameDirectory = pending.ChosenGameDirectory;
                    target.PendingDownloadedBytes = pending.DownloadedBytes;
                    target.PendingTotalBytes = pending.TotalBytes;
                    target.RefreshPendingDownloadState();
                }
            }
        }

        private void VersionEntryPropertyChanged(object? sender, PropertyChangedEventArgs e) {
            if (_isLoadingVersionList) return;
            if (!Dispatcher.CheckAccess()) {
                Dispatcher.InvokeAsync(() => VersionEntryPropertyChanged(sender, e));
                return;
            }
            if (e.PropertyName == "IsInstalled" || e.PropertyName == "IsStateChanging" ||
                e.PropertyName == "HasPendingDownload" || e.PropertyName == "CustomInstanceName" ||
                e.PropertyName == "CanUpgrade" || e.PropertyName == "DisplayName" ||
                string.IsNullOrEmpty(e.PropertyName)) {
                RefreshLists();
                UpdateQuickPlayStatus();
            }
        }

        private object? _lastNavTabClicked = null;
        private DateTime _lastNavTabClickTime = DateTime.MinValue;

        private void TabNav_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) {
            if (sender is not RadioButton tab) return;

            bool isBrowserOpen = (InAppBrowserOverlay != null && InAppBrowserOverlay.Visibility == Visibility.Visible);
            if (!isBrowserOpen) return;

            // When the in-app browser is open, double-clicking (two clicks in rapid succession)
            // is required to close the browser and switch views.
            // On the FIRST click, we set e.Handled = true to completely prevent WPF from toggling IsChecked,
            // so the green indicator line stays firmly on the current active tab until the second click!
            bool isSecondClick = (e.ClickCount >= 2) ||
                                 (_lastNavTabClicked == tab && (DateTime.Now - _lastNavTabClickTime).TotalMilliseconds <= 800);

            if (isSecondClick) {
                _lastNavTabClicked = null;
                _lastNavTabClickTime = DateTime.MinValue;
                e.Handled = true;
                tab.IsChecked = true;
                CloseInAppBrowser();
                TabNav_Checked(tab, new RoutedEventArgs());
            } else {
                _lastNavTabClicked = tab;
                _lastNavTabClickTime = DateTime.Now;
                e.Handled = true;
            }
        }

        private FrameworkElement? _currentVisibleView = null;
        private void TabNav_Checked(object sender, RoutedEventArgs e) {
            if (PlayViewGrid == null || InstallationsViewGrid == null) return;
            bool isPlay = (TabNavPlay?.IsChecked == true);
            bool isInstallations = (TabNavInstallations?.IsChecked == true);
            bool isAddons = (TabNavAddons?.IsChecked == true);
            bool isSettings = (TabNavSettings?.IsChecked == true);
            bool isBrowserOpen = (InAppBrowserOverlay != null && InAppBrowserOverlay.Visibility == Visibility.Visible);
            FrameworkElement? targetView = null;
            if (isPlay && !isBrowserOpen && !isAddons && !isSettings) targetView = PlayViewGrid;
            else if (isInstallations && !isBrowserOpen && !isAddons && !isSettings) targetView = InstallationsViewGrid;
            else if (isAddons && !isBrowserOpen && !isSettings) targetView = AddonsManagerViewGrid;
            else if (isSettings && !isBrowserOpen) targetView = SettingsViewGrid;
            PlayViewGrid.Visibility = (targetView == PlayViewGrid) ? Visibility.Visible : Visibility.Collapsed;
            if (ServerCardBorder != null) ServerCardBorder.Visibility = (isPlay && !isBrowserOpen && !isAddons && !isSettings) ? Visibility.Visible : Visibility.Collapsed;
            if (ServersWebView != null) {
                bool shouldShowServers = (isPlay && !isBrowserOpen && !isAddons && !isSettings);
                ServersWebView.Visibility = shouldShowServers ? Visibility.Visible : Visibility.Collapsed;
                if (!shouldShowServers) {
                    ServersWebView.Margin = new Thickness(-20000, 0, 20000, 0);
                    try {
                        _ = ServersWebView.CoreWebView2.TrySuspendAsync();
                    } catch { }
                }
                try {
                    if (ServersWebView.CoreWebView2 != null) {
                        if (shouldShowServers) {
                            if (_serversRevealed) {
                                ServersWebView.Margin = new Thickness(0);
                                ServersWebView.Visibility = Visibility.Visible;
                                if (ServersLoadingOverlay != null) ServersLoadingOverlay.Visibility = Visibility.Collapsed;
                            }
                            try {
                                ServersWebView.CoreWebView2.Resume();
                                ServersWebView.CoreWebView2.MemoryUsageTargetLevel = (UserPrefs.WebPerformanceMode == "Low")
                                    ? Microsoft.Web.WebView2.Core.CoreWebView2MemoryUsageTargetLevel.Low
                                    : Microsoft.Web.WebView2.Core.CoreWebView2MemoryUsageTargetLevel.Normal;
                            } catch { }
                            if (!_serversInitialNavStarted && (string.IsNullOrEmpty(ServersWebView.Source?.ToString()) || ServersWebView.Source.ToString() == "about:blank")) {
                                _serversInitialNavStarted = true;
                                ServersWebView.CoreWebView2.Navigate(AppConfig.ServersHubUrl);
                            }
                        } else {
                            SetServerCardHover(false);
                        }
                    }
                } catch { }
            }
            InstallationsViewGrid.Visibility = (targetView == InstallationsViewGrid) ? Visibility.Visible : Visibility.Collapsed;
            if (AddonsManagerViewGrid != null) {
                AddonsManagerViewGrid.Visibility = (targetView == AddonsManagerViewGrid) ? Visibility.Visible : Visibility.Collapsed;
                if (targetView == AddonsManagerViewGrid) {
                    AddonsManagerViewGrid.LoadData();
                }
            }
            if (SettingsViewGrid != null) {
                SettingsViewGrid.Visibility = (targetView == SettingsViewGrid) ? Visibility.Visible : Visibility.Collapsed;
                if (targetView == SettingsViewGrid) {
                    SettingsViewGrid.LoadData();
                }
            }
            if (targetView != null && targetView != _currentVisibleView) {
                _currentVisibleView = targetView;
                if (targetView == PlayViewGrid) {
                    // Do NOT apply TranslateTransform on PlayViewGrid itself to prevent Win32 HwndHost (WebView2) airspace desync!
                    PlayViewGrid.RenderTransform = null;
                    PlayViewGrid.Opacity = 1.0;
                    if (AnimationHelper.IsActive) {
                        AnimationHelper.AnimatePageIn(PlayHeroContainer, fromOffsetY: 10, durationMs: 180);
                        AnimationHelper.AnimatePageIn(CardModsAndTexturesBorder, fromOffsetY: 10, durationMs: 180);
                        AnimationHelper.AnimatePageIn(CardMapsAndSkinsBorder, fromOffsetY: 10, durationMs: 180);
                        if (ServerCardHeader != null) {
                            AnimationHelper.AnimateFadeIn(ServerCardHeader, durationMs: 180);
                        }
                        if (_serversRevealed) {
                            AnimateServersWebViewIn();
                        }
                    }
                } else {
                    AnimationHelper.AnimatePageIn(targetView);
                }
            }
        }

        private void SubFilter_Checked(object sender, RoutedEventArgs e) {
            if (VersionTabs == null) return;
            if (SubFilterAll != null && SubFilterAll.IsChecked == true) {
                VersionTabs.SelectedItem = AllTab;
            } else if (SubFilterRelease != null && SubFilterRelease.IsChecked == true) {
                VersionTabs.SelectedItem = ReleaseTab;
            } else if (SubFilterPreview != null && SubFilterPreview.IsChecked == true) {
                VersionTabs.SelectedItem = PreviewTab;
            } else if (SubFilterBeta != null && SubFilterBeta.IsChecked == true) {
                VersionTabs.SelectedItem = BetaTab;
            } else if (SubFilterImported != null && SubFilterImported.IsChecked == true) {
                VersionTabs.SelectedItem = ImportedTab;
            }
        }

        private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e) {
            if (e.ChangedButton == MouseButton.Left) DragMove();
        }

        private void BtnMinimize_Click(object sender, RoutedEventArgs e) {
            WindowState = WindowState.Minimized;
        }

        private void BtnMaximize_Click(object sender, RoutedEventArgs e) {
            WindowState = (WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
        }

        private int _modalDimCount = 0;
        public void ShowModalDim() {
            if (!Dispatcher.CheckAccess()) {
                Dispatcher.Invoke(ShowModalDim);
                return;
            }
            _modalDimCount++;
            if (GlobalModalDimOverlay != null) {
                GlobalModalDimOverlay.Visibility = Visibility.Visible;
            }
            if (ServersWebView != null) {
                ServersWebView.IsHitTestVisible = false;
            }
        }
        public void HideModalDim() {
            if (!Dispatcher.CheckAccess()) {
                Dispatcher.Invoke(HideModalDim);
                return;
            }
            _modalDimCount = Math.Max(0, _modalDimCount - 1);
            if (_modalDimCount == 0) {
                if (GlobalModalDimOverlay != null) {
                    GlobalModalDimOverlay.Visibility = Visibility.Collapsed;
                }
                if (ServersWebView != null) {
                    ServersWebView.IsHitTestVisible = true;
                }
            }
        }
        private void BtnClose_Click(object sender, RoutedEventArgs e) {
            Close();
        }
        private static void OpenExternalUrl(string url, string label) {
            try {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            } catch (Exception ex) {
                Trace.WriteLine($"Failed to open {label} URL ({url}): {ex.Message}");
                ThemedMessageBox.Show($"Could not open {label} link in your default browser.\n{url}", "Open Link Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        private void BtnDiscord_Click(object sender, RoutedEventArgs e) {
            OpenExternalUrl(AppConfig.DiscordInviteUrl, "Discord Server");
        }
        private void BtnDonate_Click(object sender, RoutedEventArgs e) {
            OpenExternalUrl(AppConfig.DonateUrl, "Support & Donate");
        }

        private static bool IsMinecraftRunning() {
            try {
                return Process.GetProcessesByName("Minecraft.Windows").Length > 0 ||
                       Process.GetProcessesByName("Minecraft").Length > 0;
            } catch {
                return false;
            }
        }
        private CancellationTokenSource? _minimizeTrimCts = null;
        private void MainWindow_StateChanged(object? sender, EventArgs e) {
            if (WindowState == WindowState.Minimized) {
                _minimizeTrimCts?.Cancel();
                _minimizeTrimCts = new CancellationTokenSource();
                var token = _minimizeTrimCts.Token;
                _ = Task.Run(async () => {
                    try {
                        // Wait 5 seconds after minimizing as requested
                        await Task.Delay(5000, token);
                        if (token.IsCancellationRequested) return;
                        bool isStillMinimized = false;
                        bool isBrowserOpen = false;
                        Dispatcher.Invoke(() => {
                            isStillMinimized = (WindowState == WindowState.Minimized);
                            isBrowserOpen = (InAppBrowserOverlay != null && InAppBrowserOverlay.Visibility == Visibility.Visible);
                        });
                        if (!isStillMinimized || token.IsCancellationRequested) return;
                        // STRICT RULE: Only zero the cache if Minecraft is actively running and launcher is minimized!
                        bool mcRunning = IsMinecraftRunning();
                        if (mcRunning) {
                            await Dispatcher.InvokeAsync(async () => {
                                // If in-app browser is currently open, DO NOT touch its cache!
                                if (!isBrowserOpen) {
                                    try {
                                        if (BrowserWebView?.CoreWebView2 != null) {
                                            await ClearWebViewCacheAsync(BrowserWebView.CoreWebView2);
                                        }
                                    } catch { }
                                }
                                // Clear ServersWebView cache since Minecraft is playing and launcher is minimized
                                try {
                                    if (ServersWebView?.CoreWebView2 != null) {
                                        await ClearWebViewCacheAsync(ServersWebView.CoreWebView2);
                                    }
                                } catch { }
                            });
                            try {
                                GC.Collect(2, GCCollectionMode.Forced, true, true);
                                GC.WaitForPendingFinalizers();
                                NativeMemoryHelper.TrimWorkingSet();
                            } catch { }
                        }
                    } catch (OperationCanceledException) { }
                    catch { }
                });
            } else {
                _minimizeTrimCts?.Cancel();
                if (TabNavPlay?.IsChecked == true && (InAppBrowserOverlay == null || InAppBrowserOverlay.Visibility != Visibility.Visible)) {
                    if (ServersWebView != null && ServersWebView.Visibility == Visibility.Visible) {
                        try {
                            ServersWebView.CoreWebView2?.Resume();
                        } catch { }
                    }
                }
            }
        }

        // ==============================================================
        // 3D SKIN SIDEBAR DELEGATION & PREFERENCES / MAINTENANCE ACTIONS
        // ==============================================================
        public void ResetHeadToCenter(bool animated = true) {
            SidebarSkinControl?.ResetHeadToCenter(animated);
        }

        private void Window_MouseLeave(object sender, MouseEventArgs e) {
            SidebarSkinControl?.ResetHeadToCenter(animated: true);
        }

        private void Window_MouseMove(object sender, MouseEventArgs e) {
            SidebarSkinControl?.HandleWindowMouseMove(e, InAppBrowserOverlay, ServersWebView, VersionSelectorPopup);
        }

        private static readonly HashSet<string> SupportedAddonDropExtensions = new(StringComparer.OrdinalIgnoreCase) {
            ".mcpack", ".mcaddon", ".mcworld", ".mctemplate", ".zip"
        };

        private const int WM_DROPFILES = 0x0233;
        private const int WM_COPYDATA = 0x004A;
        private const int WM_COPYGLOBALDATA = 0x0049;
        private const uint MSGFLT_ALLOW = 1;

        [DllImport("ole32.dll")]
        private static extern int RevokeDragDrop(IntPtr hwnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool ChangeWindowMessageFilterEx(IntPtr hWnd, uint msg, uint action, IntPtr pChangeFilterStruct);

        [DllImport("shell32.dll")]
        private static extern void DragAcceptFiles(IntPtr hWnd, bool fAccept);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint DragQueryFile(IntPtr hDrop, uint iFile, StringBuilder? lpszFile, uint cch);

        [DllImport("shell32.dll")]
        private static extern void DragFinish(IntPtr hDrop);

        private void EnableElevatedFileDrop(IntPtr hwnd) {
            if (hwnd == IntPtr.Zero) return;
            // Revoke any OLE IDropTarget (blocked by UIPI when elevated) so WM_DROPFILES works from unelevated Explorer
            try { RevokeDragDrop(hwnd); } catch { }
            ChangeWindowMessageFilterEx(hwnd, WM_DROPFILES, MSGFLT_ALLOW, IntPtr.Zero);
            ChangeWindowMessageFilterEx(hwnd, WM_COPYDATA, MSGFLT_ALLOW, IntPtr.Zero);
            ChangeWindowMessageFilterEx(hwnd, WM_COPYGLOBALDATA, MSGFLT_ALLOW, IntPtr.Zero);
            DragAcceptFiles(hwnd, true);
            HwndSource.FromHwnd(hwnd)?.AddHook(WndProcDropHook);
        }

        private IntPtr WndProcDropHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) {
            if (msg == WM_DROPFILES) {
                IntPtr hDrop = wParam;
                try {
                    uint count = DragQueryFile(hDrop, 0xFFFFFFFF, null, 0);
                    var droppedFiles = new List<string>();
                    for (uint i = 0; i < count; i++) {
                        uint len = DragQueryFile(hDrop, i, null, 0);
                        if (len == 0) continue;
                        var sb = new StringBuilder((int)len + 1);
                        if (DragQueryFile(hDrop, i, sb, (uint)sb.Capacity) > 0) {
                            droppedFiles.Add(sb.ToString());
                        }
                    }
                    if (droppedFiles.Count > 0) {
                        Dispatcher.BeginInvoke(() => HandleDroppedFiles(droppedFiles.ToArray()));
                    }
                } finally {
                    DragFinish(hDrop);
                }
                handled = true;
            }
            return IntPtr.Zero;
        }

        public void SetBottomStatusProgress(string? label, double value = 0, double maximum = 100, bool isIndeterminate = false) {
            if (!Dispatcher.CheckAccess()) {
                Dispatcher.BeginInvoke(() => SetBottomStatusProgress(label, value, maximum, isIndeterminate));
                return;
            }
            if (LoadingProgressGrid == null || LoadingProgressLabel == null || LoadingProgressBar == null) return;

            if (string.IsNullOrEmpty(label)) {
                LoadingProgressGrid.Visibility = Visibility.Collapsed;
                LoadingProgressLabel.Content = "";
                LoadingProgressBar.IsIndeterminate = false;
                LoadingProgressBar.Value = 0;
            } else {
                LoadingProgressGrid.Visibility = Visibility.Visible;
                LoadingProgressLabel.Content = label;
                LoadingProgressBar.IsIndeterminate = isIndeterminate;
                if (!isIndeterminate) {
                    LoadingProgressBar.Maximum = maximum > 0 ? maximum : 100;
                    LoadingProgressBar.Value = Math.Clamp(value, 0, LoadingProgressBar.Maximum);
                }
            }
        }

        private void HandleDroppedFiles(string[] files) {
            if (files == null || files.Length == 0) return;

            var profileFile = files.FirstOrDefault(f => File.Exists(f) && string.Equals(Path.GetExtension(f), ".bugrockprofile", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(profileFile)) {
                _ = ImportInstanceProfileFromPathAsync(profileFile);
                return;
            }

            var addonFiles = files.Where(f => File.Exists(f) && SupportedAddonDropExtensions.Contains(Path.GetExtension(f))).ToArray();
            if (addonFiles.Length > 0) {
                if (TabNavAddons != null) {
                    TabNavAddons.IsChecked = true;
                }
                AddonsManagerViewGrid?.ImportAndDirectInstallFiles(addonFiles);
                return;
            }

            ThemedMessageBox.Show(
                "Unsupported file format.\n\nPlease drop .mcpack, .mcaddon, .mcworld, .mctemplate, .zip, or .bugrockprofile files.",
                "Unsupported Drop",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private void ShowInstalledVersionsOnlyCheckbox_Changed(object sender, RoutedEventArgs e) {
            UserPrefs.ShowInstalledOnly = ShowInstalledVersionsOnlyCheckbox.IsChecked ?? false;
            RefreshLists();
            RewritePrefs();
        }

        private void RefreshLists() {
            if (!Dispatcher.CheckAccess()) {
                Dispatcher.InvokeAsync(RefreshLists);
                return;
            }
            foreach (var list in _versionListViews) {
                list.View.Refresh();
            }
        }

        private void RewritePrefs() {
            File.WriteAllText(PREFS_PATH, JsonConvert.SerializeObject(UserPrefs));
        }

        private void OpenLogFile() {
            string logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Log.txt");
            if (!File.Exists(logPath)) {
                ThemedMessageBox.Show("Log file not found", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            } else {
                Process.Start(new ProcessStartInfo {
                    FileName = logPath,
                    UseShellExecute = true
                });
            }
        }

        private void OpenDataDirectory() {
            Process.Start("explorer.exe", $"\"{AppDomain.CurrentDomain.BaseDirectory}\"");
        }

        private void UninstallAllManagedVersions() {
            var result = ThemedMessageBox.Show(
                "All versions of Minecraft managed by the launcher will be unregistered and deleted.\n" +
                    "Your data (worlds, etc.) won't be removed.\n\n" +
                    "Note: If you just want to reinstall Minecraft from the Store, and don't want to delete your launcher-managed versions, you can use the \"Cleanup for Store reinstall\" option instead.\n\n" +
                    "Are you sure you want to continue?",
                "Uninstall all versions",
                MessageBoxButton.OKCancel
            );
            if (result == MessageBoxResult.OK) {
                Trace.WriteLine("Starting uninstall of ALL versions!");
                foreach (var version in _versions) {
                    if (version.IsInstalled) {
                        InvokeRemove(version);
                    }
                }
                Trace.WriteLine("Scheduled uninstall of ALL versions.");
            }
        }

        private void OnEndpointChangedHandler(object sender, string newUwpIdsEndpoint, string newGdkPackageUrlsEndpoint) {
            UserPrefs.VersionsApiUWP = newUwpIdsEndpoint == "" ? VERSIONS_API_UWP : newUwpIdsEndpoint;
            UserPrefs.VersionsApiGDK = newGdkPackageUrlsEndpoint == "" ? VERSIONS_API_GDK : newGdkPackageUrlsEndpoint;
            Dispatcher.Invoke(LoadVersionList);
            RewritePrefs();
        }

        private void OpenVersionListEndpointsDialog() {
            var dialog = new VersionListEndpointDialog(UserPrefs.VersionsApiUWP, UserPrefs.VersionsApiGDK);
            ModalDialogHelper.SafeSetOwner(dialog, this);
            dialog.OnEndpointChanged += OnEndpointChangedHandler;
            dialog.Show();
        }

        private async Task CleanupForStoreInstallAsync() {
            var dialog = new ProgressDialog();
            ModalDialogHelper.SafeSetOwner(dialog, this);
            bool allowClose = false;
            dialog.Closing += (object? sender_, CancelEventArgs e_) => {
                if (!allowClose) {
                    e_.Cancel = true;
                }
            };

            dialog.Show();

            Trace.WriteLine("Cleaning up system");
            try {
                await UnregisterPackage(MinecraftPackageFamilies.MINECRAFT, null, skipBackup: false);
                await UnregisterPackage(MinecraftPackageFamilies.MINECRAFT_PREVIEW, null, skipBackup: false);
            } catch (Exception ex) {
                Trace.WriteLine("Error cleaning up: " + ex.Message);
                ThemedMessageBox.Show("An error occurred while cleaning up. Check the log for details.", "Error");
            }
            Trace.WriteLine("Done cleaning up");
            allowClose = true;
            dialog.Close();
            ThemedMessageBox.Show("Cleanup completed. You should now be able to install Minecraft from Microsoft Store.", "Cleanup completed");
        }

        private async Task ApplyWebPerformanceModeAsync(string mode) {
            try {
                AnimationHelper.IsLowPerformanceMode = (mode == "Low");
                var memTarget = (mode == "Low")
                    ? CoreWebView2MemoryUsageTargetLevel.Low
                    : CoreWebView2MemoryUsageTargetLevel.Normal;

                if (ServersWebView?.CoreWebView2 != null) {
                    ServersWebView.CoreWebView2.MemoryUsageTargetLevel = memTarget;
                    await ApplyPerformanceScriptAsync(ServersWebView.CoreWebView2, mode);
                }
                if (BrowserWebView?.CoreWebView2 != null) {
                    BrowserWebView.CoreWebView2.MemoryUsageTargetLevel = memTarget;
                    await ApplyPerformanceScriptAsync(BrowserWebView.CoreWebView2, mode);
                }
            } catch { }
        }
    }
}
