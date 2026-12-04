using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BUGrockLauncher.Helpers;
using BUGrockLauncher.Models;
using BUGrockLauncher.Views.Dialogs;

namespace BUGrockLauncher.Views.Controls
{
    public partial class SidebarSkinView : UserControl
    {
        private Preferences? _userPrefs;
        private Action? _rewritePrefs;
        private Action? _openDataDir;

        private double _targetYaw = 0;
        private double _targetPitch = 0;
        private bool _isRenderingHooked = false;

        public SidebarSkinView()
        {
            InitializeComponent();
            Unloaded += (_, _) => UnhookHeadRendering();
        }

        public void Initialize(Preferences userPrefs, Action rewritePrefs, Action openDataDir)
        {
            _userPrefs = userPrefs;
            _rewritePrefs = rewritePrefs;
            _openDataDir = openDataDir;

            HookHeadRendering();
            try
            {
                if (_userPrefs.ActiveSkinType == "Custom" &&
                    !string.IsNullOrEmpty(_userPrefs.CustomSkinPath) &&
                    File.Exists(_userPrefs.CustomSkinPath))
                {
                    var bmp = SteveHeadHelper.LoadSkinFromFile(_userPrefs.CustomSkinPath);
                    string name = string.IsNullOrEmpty(_userPrefs.CustomSkinName) ? "Custom Skin" : _userPrefs.CustomSkinName;
                    ApplySkin(bmp, name, isBugrock: false);
                    UpdateSkinSelectionUI(isCustom: true);
                    return;
                }
            }
            catch { }

            LoadDefaultBugrockSkin();
            UpdateSkinSelectionUI(isCustom: false);
        }

        private void HookHeadRendering()
        {
            if (_isRenderingHooked) return;
            _isRenderingHooked = true;
            CompositionTarget.Rendering += OnHeadRenderFrame;
        }

        private void UnhookHeadRendering()
        {
            if (!_isRenderingHooked) return;
            _isRenderingHooked = false;
            CompositionTarget.Rendering -= OnHeadRenderFrame;
        }

        private void OnHeadRenderFrame(object? sender, EventArgs e)
        {
            if (SteveHeadRotationYaw == null || SteveHeadRotationPitch == null) return;
            if (!AnimationHelper.IsActive)
            {
                if (SteveHeadRotationYaw.Angle != 0) SteveHeadRotationYaw.Angle = 0;
                if (SteveHeadRotationPitch.Angle != 0) SteveHeadRotationPitch.Angle = 0;
                _targetYaw = 0;
                _targetPitch = 0;
                return;
            }

            double curYaw = SteveHeadRotationYaw.Angle;
            double curPitch = SteveHeadRotationPitch.Angle;

            double diffYaw = _targetYaw - curYaw;
            double diffPitch = _targetPitch - curPitch;

            if (Math.Abs(diffYaw) < 0.05 && Math.Abs(diffPitch) < 0.05)
            {
                if (curYaw != _targetYaw) SteveHeadRotationYaw.Angle = _targetYaw;
                if (curPitch != _targetPitch) SteveHeadRotationPitch.Angle = _targetPitch;
                return;
            }

            // Smooth fluid lerp (14% per frame)
            SteveHeadRotationYaw.Angle = curYaw + diffYaw * 0.14;
            SteveHeadRotationPitch.Angle = curPitch + diffPitch * 0.14;
        }

        public void ResetHeadToCenter(bool animated = true)
        {
            _targetYaw = 0;
            _targetPitch = 0;
            if (!animated || !AnimationHelper.IsActive)
            {
                if (SteveHeadRotationYaw != null) SteveHeadRotationYaw.Angle = 0;
                if (SteveHeadRotationPitch != null) SteveHeadRotationPitch.Angle = 0;
            }
        }

        public void HandleWindowMouseMove(
            MouseEventArgs e,
            FrameworkElement? browserOverlay,
            FrameworkElement? serversWebView,
            Popup? versionPopup)
        {
            if (!AnimationHelper.IsActive) return;
            if (versionPopup != null && versionPopup.IsOpen) return;
            if (SteveHeadRotationYaw == null || SteveHeadRotationPitch == null || HeadViewport == null) return;

            if (browserOverlay != null && browserOverlay.Visibility == Visibility.Visible)
            {
                try
                {
                    Point ptInOverlay = e.GetPosition(browserOverlay);
                    if (ptInOverlay.X >= 0 && ptInOverlay.X <= browserOverlay.ActualWidth &&
                        ptInOverlay.Y >= 40 && ptInOverlay.Y <= browserOverlay.ActualHeight)
                    {
                        ResetHeadToCenter(animated: true);
                        return;
                    }
                }
                catch { }
            }

            if (serversWebView != null && serversWebView.Visibility == Visibility.Visible && serversWebView.IsVisible)
            {
                try
                {
                    Point ptInServers = e.GetPosition(serversWebView);
                    if (ptInServers.X >= 0 && ptInServers.X <= serversWebView.ActualWidth &&
                        ptInServers.Y >= 0 && ptInServers.Y <= serversWebView.ActualHeight)
                    {
                        ResetHeadToCenter(animated: true);
                        return;
                    }
                }
                catch { }
            }

            try
            {
                Point mousePos = e.GetPosition(HeadViewport);
                double centerX = HeadViewport.ActualWidth / 2.0;
                double centerY = HeadViewport.ActualHeight / 2.0;

                double deltaX = mousePos.X - centerX;
                double deltaY = mousePos.Y - centerY;

                _targetYaw = Math.Clamp(deltaX * 0.12, -48.0, 48.0);
                _targetPitch = Math.Clamp(deltaY * 0.12, -34.0, 34.0);
            }
            catch { }
        }

        private void UpdateSkinSelectionUI(bool isCustom)
        {
            try
            {
                if (PresetCustomRing != null)
                {
                    PresetCustomRing.BorderBrush = isCustom
                        ? new SolidColorBrush(Color.FromRgb(0x38, 0xA1, 0x69))
                        : Brushes.Transparent;
                }
                if (PresetGlitchedRing != null)
                {
                    PresetGlitchedRing.BorderBrush = !isCustom
                        ? new SolidColorBrush(Color.FromRgb(0xD0, 0x5C, 0xE3))
                        : Brushes.Transparent;
                }
            }
            catch { }
        }

        private void LoadDefaultBugrockSkin()
        {
            try
            {
                LoadSkinByPath("pack://application:,,,/BUGrock_Launcher;component/Assets/bugrock_skin.png", "BUGrock (Glitched)", isBugrock: true);
            }
            catch
            {
                try
                {
                    string localSkin = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "bugrock_skin.png");
                    if (File.Exists(localSkin))
                    {
                        LoadSkinByPath(localSkin, "BUGrock (Glitched)", isBugrock: true);
                    }
                }
                catch { }
            }
        }

        private void LoadSkinByPath(string uriOrPath, string displayName, bool isBugrock = false)
        {
            try
            {
                BitmapImage bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri(uriOrPath, UriKind.RelativeOrAbsolute);
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();

                ApplySkin(bmp, displayName, isBugrock);
            }
            catch { }
        }

        private void ApplySkin(BitmapSource skinImage, string displayName, bool isBugrock = false)
        {
            try
            {
                if (HeadModelGroup == null || skinImage == null) return;
                HeadModelGroup.Children.Clear();
                var headModel = SteveHeadHelper.CreateHeadModel(skinImage);
                HeadModelGroup.Children.Add(headModel);
                if (SkinNameLabel != null)
                {
                    SkinNameLabel.Text = displayName;
                    var magenta = TryFindResource("AccentMagenta") as SolidColorBrush ?? new SolidColorBrush(Color.FromRgb(0xD0, 0x5C, 0xE3));
                    var green = TryFindResource("AccentGreen") as SolidColorBrush ?? new SolidColorBrush(Color.FromRgb(0x38, 0xA1, 0x69));
                    SkinNameLabel.Foreground = isBugrock ? magenta : green;
                }
            }
            catch { }
        }

        private void PresetCustom_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_userPrefs != null && !string.IsNullOrEmpty(_userPrefs.CustomSkinPath) && File.Exists(_userPrefs.CustomSkinPath))
                {
                    _userPrefs.ActiveSkinType = "Custom";
                    _rewritePrefs?.Invoke();
                    var bmp = SteveHeadHelper.LoadSkinFromFile(_userPrefs.CustomSkinPath);
                    string name = string.IsNullOrEmpty(_userPrefs.CustomSkinName) ? "Custom Skin" : _userPrefs.CustomSkinName;
                    ApplySkin(bmp, name, isBugrock: false);
                    UpdateSkinSelectionUI(isCustom: true);
                }
                else
                {
                    UploadSkinButton_Click(sender, e);
                }
            }
            catch (Exception ex)
            {
                ThemedMessageBox.Show("Failed to switch skin: " + ex.Message, "Skin Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void PresetGlitched_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_userPrefs != null)
                {
                    _userPrefs.ActiveSkinType = "BUGrock";
                    _rewritePrefs?.Invoke();
                }
                LoadDefaultBugrockSkin();
                UpdateSkinSelectionUI(isCustom: false);
            }
            catch { }
        }

        private void UploadSkinButton_Click(object sender, RoutedEventArgs e)
        {
            var ofd = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Minecraft Skin (*.png)|*.png|All Files (*.*)|*.*",
                Title = "Select Minecraft Skin"
            };
            if (ofd.ShowDialog() == true)
            {
                try
                {
                    var newSkin = SteveHeadHelper.LoadSkinFromFile(ofd.FileName);

                    string cacheDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "skin_cache");
                    if (!Directory.Exists(cacheDir))
                    {
                        Directory.CreateDirectory(cacheDir);
                    }
                    string cachedFile = Path.Combine(cacheDir, "cached_skin.png");
                    byte[] skinBytes = File.ReadAllBytes(ofd.FileName);
                    File.WriteAllBytes(cachedFile, skinBytes);

                    string skinName = Path.GetFileNameWithoutExtension(ofd.FileName);
                    if (string.IsNullOrWhiteSpace(skinName)) skinName = "Custom Skin";

                    if (_userPrefs != null)
                    {
                        _userPrefs.ActiveSkinType = "Custom";
                        _userPrefs.CustomSkinPath = cachedFile;
                        _userPrefs.CustomSkinName = skinName;
                        _rewritePrefs?.Invoke();
                    }

                    ApplySkin(newSkin, skinName, isBugrock: false);
                    UpdateSkinSelectionUI(isCustom: true);
                }
                catch (Exception ex)
                {
                    ThemedMessageBox.Show("Failed to load skin image: " + ex.Message, "Skin Upload", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        }

        public void SetLocalDataButtonEnabled(bool enabled)
        {
            if (SidebarLocalDataDirButton != null)
            {
                SidebarLocalDataDirButton.IsEnabled = enabled;
                SidebarLocalDataDirButton.Opacity = enabled ? 1.0 : 0.45;
            }
        }

        private void LocalDataDir_Click(object sender, RoutedEventArgs e)
        {
            _openDataDir?.Invoke();
        }
    }
}
