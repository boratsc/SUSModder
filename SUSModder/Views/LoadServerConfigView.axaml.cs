using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SUSModder.Views
{
    /// <summary>Treść <see cref="LoadServerConfigDialog"/>; przełączniki opcji ustawiają UseManualHash dialogu.</summary>
    public partial class LoadServerConfigView : UserControl
    {
        public LoadServerConfigView()
        {
            InitializeComponent();
        }

        private void OnManualHashRadioChecked(object? sender, RoutedEventArgs e)
        {
            if (DataContext is LoadServerConfigDialog dialog && (sender as RadioButton)?.IsChecked == true)
                dialog.UseManualHash = true;
        }

        private void OnSavedConfigRadioChecked(object? sender, RoutedEventArgs e)
        {
            if (DataContext is LoadServerConfigDialog dialog && (sender as RadioButton)?.IsChecked == true)
                dialog.UseManualHash = false;
        }
    }
}
