using Avalonia.Controls;
using Avalonia.Interactivity;
using SkiaMaps.Maps;
using SkiaMaps.ViewModels;

namespace SkiaMaps
{
    public partial class LayerSettingsWindow : Window
    {
        private readonly SettingsWindowViewModel _viewModel;

        public LayerSettingsWindow()
        {
            InitializeComponent();
        }

        public LayerSettingsWindow(MapControl map) : this()
        {
            _viewModel = new SettingsWindowViewModel(map);
            DataContext = _viewModel;
            Closed += (_, _) => _viewModel?.Flush();
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            _viewModel?.Flush();
            Close();
        }
    }
}
