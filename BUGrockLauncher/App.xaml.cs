using BUGrockLauncher.Helpers;
using BUGrockLauncher.Services;
using BUGrockLauncher.Views.Dialogs;
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;

namespace BUGrockLauncher {
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application {

        private static bool _isShowingUnhandledError = false;
        private static string _lastUnhandledErrorMessage = "";
        private static DateTime _lastUnhandledErrorTime = DateTime.MinValue;

        protected override async void OnStartup(StartupEventArgs e) {
            base.OnStartup(e);
            try {
                System.IO.Directory.SetCurrentDirectory(AppPaths.RootDirectory);
            } catch { }
            try {
                AppPaths.CleanupLegacyRootBinaries();
            } catch { }
            Trace.Listeners.Add(new SanitizingTraceListener(System.IO.Path.Combine(AppPaths.RootDirectory, "Log.txt")));
            Trace.AutoFlush = true;

            DispatcherUnhandledException += (sender, args) => {
                Trace.WriteLine("Unhandled Dispatcher Exception:\n" + args.Exception);
                args.Handled = true;
                string msg = args.Exception?.Message ?? "";
                DateTime now = DateTime.Now;
                if ((now - _lastUnhandledErrorTime).TotalSeconds < 3 && _lastUnhandledErrorMessage == msg) {
                    return;
                }
                _lastUnhandledErrorMessage = msg;
                _lastUnhandledErrorTime = now;

                if (!_isShowingUnhandledError) {
                    _isShowingUnhandledError = true;
                    try {
                        ThemedMessageBox.Show("An unexpected error occurred:\n" + args.Exception?.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    } catch {
                        try {
                            MessageBox.Show("An unexpected error occurred:\n" + args.Exception?.Message, "BUGrock Launcher - Error", MessageBoxButton.OK, MessageBoxImage.Error);
                        } catch { }
                    }
                    finally {
                        _isShowingUnhandledError = false;
                    }
                }
            };

            AppDomain.CurrentDomain.UnhandledException += (sender, args) => {
                Trace.WriteLine("Unhandled Domain Exception:\n" + args.ExceptionObject);
            };

            var splash = new SplashScreenWindow();
            splash.Show();

            var main = new MainWindow();

            // 0. Optional startup check for BUGrock Launcher updates during splash screen
            if (main.UserPrefs.AutoCheckLauncherUpdates) {
                splash.SetStatus("Checking for launcher updates...");
                try {
                    LauncherUpdateInfo? update = await LauncherUpdateService.CheckForUpdateAsync();
                    if (update != null) {
                        string notesBlock = string.IsNullOrWhiteSpace(update.ReleaseNotesSummary)
                            ? string.Empty
                            : $"\n\nHighlights:\n{update.ReleaseNotesSummary}";

                        string sizeInfo = update.AssetSizeBytes > 0
                            ? $" ({update.AssetSizeBytes / (1024.0 * 1024.0):0.1} MB{(update.IsDeltaPatch ? " quick patch" : "")})"
                            : string.Empty;

                        MessageBoxResult choice = ThemedMessageBox.Show(
                            $"A new version of BUGrock Launcher is available: {update.TagName}{sizeInfo} (Current: v{LauncherUpdateService.GetCurrentVersion()}).{notesBlock}\n\nDo you want to download and install it now?",
                            "Launcher Update Available",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Information,
                            owner: splash,
                            topmost: true);

                        if (choice == MessageBoxResult.Yes) {
                            await LauncherUpdateService.DownloadVerifyAndLaunchUpdaterAsync(
                                update,
                                (status, _) => splash.SetStatus(status));
                            Shutdown();
                            return;
                        }
                    }
                } catch (Exception ex) {
                    Trace.WriteLine("Startup update check skipped: " + ex.Message);
                }
            }

            // 1. Startup check for FPS Unlocker (unclogs 60 FPS / VSync cap)
            if (main.UserPrefs.FpsUnlockerEnabled) {
                await FpsUnlockerHelper.CheckAndApplyOnStartupAsync(splash, true, main.UserPrefs.MaxFramerate);
            }

            // 2. Initialize Discord Rich Presence
            if (main.UserPrefs.DiscordRpcEnabled) {
                DiscordRpcService.Initialize(true, main.UserPrefs.DiscordClientId);
            }

            // 3. Preload Community Servers during splash screen
            splash.SetStatus("Loading community servers...");
            await main.WaitForServersReadyAsync(splash);

            splash.SetStatus("Ready!");
            await Task.Delay(150);

            // Display fully loaded MainWindow and close splash
            Current.MainWindow = main;

            main.Show();

            splash.Close();
        }
    }
}
