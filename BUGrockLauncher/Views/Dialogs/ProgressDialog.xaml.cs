using System.Windows;
using BUGrockLauncher.Helpers;

namespace BUGrockLauncher.Views.Dialogs
{
    public partial class ProgressDialog : Window
    {
        public ProgressDialog(string? title = null, string? message = null)
        {
            InitializeComponent();
            ModalDialogHelper.AttachCenterLock(this);

            if (!string.IsNullOrWhiteSpace(title))
            {
                TitleLabel.Text = title;
                Title = title;
            }

            if (!string.IsNullOrWhiteSpace(message))
            {
                MessageLabel.Text = message;
            }

            Loaded += (_, _) => (Owner as MainWindow)?.ShowModalDim();
            Closed += (_, _) => (Owner as MainWindow)?.HideModalDim();
        }

        public void SetMessage(string message)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(() => MessageLabel.Text = message);
                return;
            }
            MessageLabel.Text = message;
        }
    }
}
