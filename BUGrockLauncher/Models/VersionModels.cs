using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using BUGrockLauncher.Helpers;

namespace BUGrockLauncher.Models
{
    public static class MinecraftPackageFamilies
    {
        public const string MINECRAFT = "Microsoft.MinecraftUWP_8wekyb3d8bbwe";
        public const string MINECRAFT_PREVIEW = "Microsoft.MinecraftWindowsBeta_8wekyb3d8bbwe";
    }

    public abstract class NotifyPropertyChangedBase : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    public interface ICommonVersionCommands
    {
        ICommand LaunchCommand { get; }
        ICommand DownloadCommand { get; }
        ICommand RemoveCommand { get; }
        ICommand? ContinueDownloadCommand => null;
        ICommand? CancelPendingDownloadCommand => null;
        ICommand? RenameCommand => null;
        ICommand? DuplicateCommand => null;
        ICommand? UpgradeCommand => null;
        ICommand? ExportCommand => null;
    }

    public enum VersionType
    {
        Release = 0,
        Beta = 1,
        Preview = 2,
        Imported = 100
    }

    public enum PackageType
    {
        UWP,
        GDK
    }

    public enum VersionState
    {
        Initializing,
        Downloading,
        Extracting,
        Registering,
        Launching,
        Unregistering,
        CleaningUp,
        Staging,
        Decrypting,
        Moving,
        MovingData
    }

    public sealed class Version : NotifyPropertyChangedBase
    {
        public const string UNKNOWN_UUID = "UNKNOWN";

        private string _name = string.Empty;
        private string _gameDirectory = string.Empty;
        private bool _isNew;
        private bool _isInstalled;
        private bool _isInstalledCached;
        private int[]? _versionParts;
        private bool _canUpgrade;
        private VersionStateChangeInfo? _stateChangeInfo;

        public Version(
            string uuid,
            string name,
            VersionType versionType,
            bool isNew,
            ICommonVersionCommands commands,
            PackageType packageType,
            List<string>? downloadUrls)
        {
            UUID = uuid;
            _name = name;
            VersionType = versionType;
            _isNew = isNew;
            PackageType = packageType;
            DownloadURLs = downloadUrls ?? new List<string>();
            _gameDirectory = (versionType == VersionType.Preview ? "Minecraft-Preview-" : "Minecraft-") + name;

            DownloadCommand = commands.DownloadCommand;
            LaunchCommand = commands.LaunchCommand;
            RemoveCommand = commands.RemoveCommand;
            ContinueDownloadCommand = commands.ContinueDownloadCommand;
            CancelPendingDownloadCommand = commands.CancelPendingDownloadCommand;
            RenameCommand = commands.RenameCommand;
            DuplicateCommand = commands.DuplicateCommand;
            UpgradeCommand = commands.UpgradeCommand;
            ExportCommand = commands.ExportCommand;
        }

        public Version(string name, string directory, ICommonVersionCommands commands, PackageType packageType)
        {
            UUID = UNKNOWN_UUID;
            _name = name;
            VersionType = VersionType.Imported;
            PackageType = packageType;
            DownloadURLs = new List<string>();
            _gameDirectory = directory;

            DownloadCommand = commands.DownloadCommand;
            LaunchCommand = commands.LaunchCommand;
            RemoveCommand = commands.RemoveCommand;
            ContinueDownloadCommand = commands.ContinueDownloadCommand;
            CancelPendingDownloadCommand = commands.CancelPendingDownloadCommand;
            RenameCommand = commands.RenameCommand;
            DuplicateCommand = commands.DuplicateCommand;
            UpgradeCommand = commands.UpgradeCommand;
            ExportCommand = commands.ExportCommand;
        }

        public string UUID { get; set; }
        public VersionType VersionType { get; set; }
        public PackageType PackageType { get; set; }
        public List<string> DownloadURLs { get; set; }
        public bool IsExternal { get; set; }
        public string? InstanceId { get; set; }
        public string? CustomInstanceName { get; set; }
        public string? DataDirectory { get; set; }
        public string? UpgradeTargetVersion { get; set; }

        public ICommand LaunchCommand { get; set; }
        public ICommand DownloadCommand { get; set; }
        public ICommand RemoveCommand { get; set; }
        public ICommand? ContinueDownloadCommand { get; set; }
        public ICommand? CancelPendingDownloadCommand { get; set; }
        public ICommand? RenameCommand { get; set; }
        public ICommand? DuplicateCommand { get; set; }
        public ICommand? UpgradeCommand { get; set; }
        public ICommand? ExportCommand { get; set; }

        public string? PendingDownloadPath { get; set; }
        public string? PendingInstanceName { get; set; }
        public string? PendingGameDirectory { get; set; }
        public long PendingDownloadedBytes { get; set; }
        public long PendingTotalBytes { get; set; }

        public bool HasPendingDownload =>
            !IsInstalled &&
            !IsStateChanging &&
            !string.IsNullOrEmpty(PendingDownloadPath) &&
            File.Exists(PendingDownloadPath + ".download.part");

        public double PendingDownloadPercent =>
            PendingTotalBytes > 0
                ? Math.Clamp(PendingDownloadedBytes * 100.0 / PendingTotalBytes, 0, 100)
                : 0;

        public string DisplayPendingDownloadStatus
        {
            get
            {
                if (!HasPendingDownload) return string.Empty;
                double dlMb = PendingDownloadedBytes / (1024.0 * 1024.0);
                double totMb = PendingTotalBytes / (1024.0 * 1024.0);
                int pct = (int)Math.Round(PendingDownloadPercent);
                return $"Paused download • {dlMb:0.0} MB / {totMb:0.0} MB ({pct}%)";
            }
        }

        public void RefreshPendingDownloadState()
        {
            OnPropertyChanged(nameof(HasPendingDownload));
            OnPropertyChanged(nameof(PendingDownloadPercent));
            OnPropertyChanged(nameof(DisplayPendingDownloadStatus));
        }

        public bool IsImported => VersionType == VersionType.Imported;
        public bool IsInstance => !string.IsNullOrEmpty(InstanceId);
        public bool IsStateChanging => _stateChangeInfo != null;

        public string GamePackageFamily =>
            VersionType == VersionType.Preview ? MinecraftPackageFamilies.MINECRAFT_PREVIEW : MinecraftPackageFamilies.MINECRAFT;

        public string DisplayVersionType => IsExternal
            ? "EXTERNAL"
            : VersionType switch
            {
                VersionType.Preview => "PREVIEW",
                VersionType.Beta => "BETA",
                VersionType.Imported => "IMPORTED",
                _ => "RELEASE"
            };

        public string Name
        {
            get => _name;
            set
            {
                if (_name == value) return;
                _name = value;
                _versionParts = null;
                OnPropertyChanged();
            }
        }

        public bool IsNew
        {
            get => _isNew;
            set
            {
                if (_isNew == value) return;
                _isNew = value;
                OnPropertyChanged();
            }
        }

        public string GameDirectory
        {
            get => _gameDirectory;
            set
            {
                if (_gameDirectory == value) return;
                _gameDirectory = value;
                _isInstalledCached = false;
                OnPropertyChanged();
            }
        }

        public bool IsInstalled
        {
            get
            {
                if (!_isInstalledCached)
                {
                    _isInstalled = !string.IsNullOrEmpty(GameDirectory) && Directory.Exists(GameDirectory);
                    _isInstalledCached = true;
                }
                return _isInstalled;
            }
            set
            {
                _isInstalled = value;
                _isInstalledCached = true;
                OnPropertyChanged();
            }
        }

        public bool CanUpgrade
        {
            get => _canUpgrade;
            set
            {
                if (_canUpgrade == value) return;
                _canUpgrade = value;
                OnPropertyChanged();
            }
        }

        public VersionStateChangeInfo? StateChangeInfo
        {
            get => _stateChangeInfo;
            set
            {
                _stateChangeInfo = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsStateChanging));
                OnPropertyChanged(nameof(HasPendingDownload));
            }
        }

        public int[] VersionParts => _versionParts ??= VersionComparerHelper.ParseVersionParts(Name);

        public static int[] ParseVersionParts(string? value) => VersionComparerHelper.ParseVersionParts(value);

        public string DisplayName
        {
            get
            {
                if (!string.IsNullOrEmpty(CustomInstanceName)) return CustomInstanceName;
                if (IsExternal) return $"{Name} (External)";

                string pkgTag = PackageType == PackageType.GDK ? "GDK" : "UWP";
                string channelTag = VersionType switch
                {
                    VersionType.Beta => " (beta)",
                    VersionType.Preview => " (preview)",
                    _ => string.Empty
                };
                string newBadge = IsNew ? " (NEW!)" : string.Empty;
                return $"{Name} - {pkgTag}{channelTag}{newBadge}";
            }
        }

        public string DisplayInstallStatus
        {
            get
            {
                if (IsExternal) return "External Installation (Microsoft Store / Windows)";
                if (!IsInstalled) return "Not installed";

                return !string.IsNullOrEmpty(CustomInstanceName)
                    ? $"Version {Name} • Installed in instances\\{Path.GetFileName(GameDirectory)}"
                    : "Installed";
            }
        }

        public void UpdateInstallStatus()
        {
            _isInstalled = !string.IsNullOrEmpty(GameDirectory) && Directory.Exists(GameDirectory);
            _isInstalledCached = true;
            OnPropertyChanged(nameof(IsInstalled));
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(DisplayInstallStatus));
        }

        public void CheckCanUpgrade(IEnumerable<Version> catalog)
        {
            if (!IsInstalled || IsExternal)
            {
                CanUpgrade = false;
                UpgradeTargetVersion = null;
                return;
            }

            Version? newest = catalog
                .Where(c => !c.IsInstance && c.VersionType == VersionType && c.PackageType == PackageType)
                .Where(c => VersionComparerHelper.CompareVersionStrings(c.Name, Name) > 0)
                .OrderByDescending(c => c.Name, Comparer<string>.Create(VersionComparerHelper.CompareVersionStrings))
                .FirstOrDefault();

            CanUpgrade = newest != null;
            UpgradeTargetVersion = newest?.Name;
        }
    }

    public sealed class VersionStateChangeInfo : NotifyPropertyChangedBase
    {
        private static readonly SolidColorBrush EmeraldAccent = CreateFrozenBrush(0x38, 0xA1, 0x69);
        private static readonly SolidColorBrush EmeraldBadgeBg = CreateFrozenBrush(0x1C, 0x2E, 0x22);
        private static readonly SolidColorBrush MagentaAccent = CreateFrozenBrush(0xD0, 0x5C, 0xE3);
        private static readonly SolidColorBrush MagentaBadgeBg = CreateFrozenBrush(0x2B, 0x15, 0x30);

        private readonly ChromeSpeedCalculator _speedTracker = new(windowSizeSeconds: 5);
        private VersionState _state;
        private long _progress;
        private long _maxProgress;
        private string _downloadSpeedText = string.Empty;
        private ICommand? _cancelCommand;

        public VersionStateChangeInfo(VersionState initialState)
        {
            _state = initialState;
            if (_state == VersionState.Downloading) _speedTracker.Start();
        }

        private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        public VersionState VersionState
        {
            get => _state;
            set
            {
                _state = value;
                _progress = 0;
                _maxProgress = 0;
                if (_state == VersionState.Downloading) _speedTracker.Start();
                else _speedTracker.Reset();
                _downloadSpeedText = string.Empty;

                OnPropertyChanged(nameof(Progress));
                OnPropertyChanged(nameof(MaxProgress));
                OnPropertyChanged(nameof(DownloadSpeedText));
                OnPropertyChanged(nameof(SpeedVisibility));
                OnPropertyChanged(nameof(IsProgressIndeterminate));
                OnPropertyChanged(nameof(DisplayStatus));
                OnPropertyChanged(nameof(StateAccentBrush));
                OnPropertyChanged(nameof(StateBadgeBackgroundBrush));
            }
        }

        public bool IsProgressIndeterminate => _maxProgress == 0;

        public string DownloadSpeedText
        {
            get => _downloadSpeedText;
            private set
            {
                if (_downloadSpeedText == value) return;
                _downloadSpeedText = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SpeedVisibility));
            }
        }

        public Visibility SpeedVisibility =>
            _state == VersionState.Downloading && !string.IsNullOrEmpty(_downloadSpeedText)
                ? Visibility.Visible
                : Visibility.Collapsed;

        public long Progress
        {
            get => _progress;
            set
            {
                _progress = value;
                if (_state == VersionState.Downloading)
                {
                    DownloadSpeedText = _speedTracker.UpdateProgress(value);
                }
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayStatus));
            }
        }

        public long MaxProgress
        {
            get => _maxProgress;
            set
            {
                _maxProgress = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayStatus));
                OnPropertyChanged(nameof(IsProgressIndeterminate));
            }
        }

        public ICommand? CancelCommand
        {
            get => _cancelCommand;
            set
            {
                _cancelCommand = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasCancelCommand));
            }
        }

        public bool HasCancelCommand => _cancelCommand != null;

        public string DisplayStatus
        {
            get
            {
                switch (_state)
                {
                    case VersionState.Initializing: return "Preparing...";
                    case VersionState.Downloading:
                        if (MaxProgress > 0)
                        {
                            double currentMb = Progress / (1024.0 * 1024.0);
                            double totalMb = MaxProgress / (1024.0 * 1024.0);
                            int pct = (int)Math.Clamp(Progress * 100.0 / MaxProgress, 0, 100);
                            return $"Downloading... {currentMb:0.0} MB / {totalMb:0.0} MB ({pct}%)";
                        }
                        return $"Downloading... {Progress / (1024.0 * 1024.0):0.0} MB";
                    case VersionState.Extracting:
                        if (MaxProgress > 0)
                        {
                            int pct = (int)Math.Clamp(Progress * 100.0 / MaxProgress, 0, 100);
                            return $"Extracting... {pct}% ({100 - pct}% remaining)";
                        }
                        return "Extracting...";
                    case VersionState.Staging:
                        if (MaxProgress > 0)
                        {
                            int pct = (int)Math.Clamp(Progress * 100.0 / MaxProgress, 0, 100);
                            return $"Staging package... {pct}% ({100 - pct}% remaining)";
                        }
                        return "Staging package...";
                    case VersionState.Registering: return "Registering package...";
                    case VersionState.Launching: return "Launching...";
                    case VersionState.Unregistering: return "Unregistering package...";
                    case VersionState.CleaningUp: return "Cleaning up...";
                    case VersionState.Decrypting: return "Extracting Minecraft.Windows.exe...";
                    case VersionState.Moving: return "Finalizing instance files...";
                    case VersionState.MovingData: return "Binding portable data...";
                    default: return "Processing...";
                }
            }
        }

        public Brush StateAccentBrush => _state switch
        {
            VersionState.Extracting or VersionState.Staging or VersionState.Decrypting
                or VersionState.Moving or VersionState.Registering or VersionState.Launching => EmeraldAccent,
            _ => MagentaAccent
        };

        public Brush StateBadgeBackgroundBrush => _state switch
        {
            VersionState.Extracting or VersionState.Staging or VersionState.Decrypting
                or VersionState.Moving or VersionState.Registering or VersionState.Launching => EmeraldBadgeBg,
            _ => MagentaBadgeBg
        };
    }

    public sealed class VersionViewComparer : IComparer
    {
        public int Compare(object? x, object? y)
        {
            if (x is not Version left || y is not Version right) return 0;

            bool leftActive = left.IsInstalled || left.IsStateChanging || left.HasPendingDownload;
            bool rightActive = right.IsInstalled || right.IsStateChanging || right.HasPendingDownload;
            if (leftActive != rightActive) return leftActive ? -1 : 1;

            if (left.IsStateChanging != right.IsStateChanging) return left.IsStateChanging ? -1 : 1;
            if (left.HasPendingDownload != right.HasPendingDownload) return left.HasPendingDownload ? -1 : 1;
            if (left.IsInstalled != right.IsInstalled) return left.IsInstalled ? -1 : 1;

            int verOrder = VersionComparerHelper.CompareVersionParts(right.VersionParts, left.VersionParts);
            if (verOrder != 0) return verOrder;

            int nameOrder = string.Compare(left.DisplayName, right.DisplayName, StringComparison.OrdinalIgnoreCase);
            if (nameOrder != 0) return nameOrder;

            return left.PackageType.CompareTo(right.PackageType);
        }

        public static int CompareVersionParts(int[] left, int[] right) => VersionComparerHelper.CompareVersionParts(left, right);
        public static int CompareVersionStrings(string? left, string? right) => VersionComparerHelper.CompareVersionStrings(left, right);
    }
}
