using System.Windows;

namespace ContextTranslateDesktop
{
    public partial class CloseConfirmDialog : Window
    {
        public bool RunInBackground { get; private set; } = true;
        public bool RememberChoice => RememberCheck.IsChecked == true;

        public CloseConfirmDialog()
        {
            InitializeComponent();
        }

        private void Background_Click(object sender, RoutedEventArgs e)
        {
            RunInBackground = true;
            DialogResult = true;
        }

        private void Quit_Click(object sender, RoutedEventArgs e)
        {
            RunInBackground = false;
            DialogResult = true;
        }
    }
}
