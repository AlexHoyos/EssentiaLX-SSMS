using System.Windows;

namespace EssentiaLX.Vsix.UI
{
    public partial class PromptTextDialog : Window
    {
        public string InputText => (InputTextBox.Text ?? string.Empty).Trim();

        public PromptTextDialog(string title, string prompt, string defaultValue = "")
        {
            InitializeComponent();
            Title = title;
            PromptLabel.Text = prompt;
            InputTextBox.Text = defaultValue ?? string.Empty;

            Loaded += (_, __) =>
            {
                InputTextBox.Focus();
                InputTextBox.SelectAll();
            };
        }

        private void OnAcceptClick(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(InputTextBox.Text))
            {
                MessageBox.Show("Escribe un nombre válido.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            DialogResult = true;
        }
    }
}
