using System.Windows;
using BUGrockLauncher.Helpers;

namespace BUGrockLauncher.Views.Dialogs
{
    public partial class VersionListEndpointDialog : Window
    {
        public delegate void SetEndpointHandler(object sender, string newUwpEndpoint, string newGdkEndpoint);

        public event SetEndpointHandler? OnEndpointChanged;

        public VersionListEndpointDialog(string currentUwpEndpoint, string currentGdkEndpoint = "")
        {
            InitializeComponent();
            ModalDialogHelper.AttachCenterLock(this);

            UwpEndpointInput.Text = currentUwpEndpoint ?? string.Empty;
            GdkEndpointInput.Text = currentGdkEndpoint ?? string.Empty;

            Loaded += (_, _) => (Owner as MainWindow)?.ShowModalDim();
            Closed += (_, _) => (Owner as MainWindow)?.HideModalDim();
        }

        private void ResetDefaultsButton_Click(object sender, RoutedEventArgs e)
        {
            UwpEndpointInput.Text = string.Empty;
            GdkEndpointInput.Text = string.Empty;
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            OnEndpointChanged?.Invoke(this, UwpEndpointInput.Text.Trim(), GdkEndpointInput.Text.Trim());
            Close();
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
