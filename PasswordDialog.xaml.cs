using System.Windows;

namespace FinancePlanner
{
    public partial class PasswordDialog : Window
    {
        public string PasswordValue => PdfPasswordBox.Password;

        public PasswordDialog()
        {
            InitializeComponent();
            Loaded += PasswordDialog_Loaded;
        }

        private void PasswordDialog_Loaded(object sender, RoutedEventArgs e)
        {
            PdfPasswordBox.Focus();
        }

        private void OpenButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
