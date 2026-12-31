using System;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using SkiaMaps.Maps;

namespace SkiaMaps
{
    public partial class MainWindow : Window
    {
        private LayerSettingsWindow _settingsWindow;

        public MainWindow()
        {
            InitializeComponent();

            Map.MapLoaded += OnMapLoaded;
            Map.StatusChanged += OnStatusChanged;
            Map.CursorMoved += OnCursorMoved;
            Map.ViewChanged += OnViewChanged;
        }

        private void OnMapLoaded(object sender, EventArgs e)
        {
            SettingsButton.IsEnabled = Map.Config != null;
            UpdateZoomText();
            UpdateLayersText();
        }

        private void OnStatusChanged(string status)
        {
            StatusText.Text = status;
        }

        private void OnCursorMoved(LatLng position)
        {
            CursorText.Text = string.Format(
                CultureInfo.InvariantCulture,
                "Cursor: {0:F5}, {1:F5}  (lat, lon)",
                position.Latitude,
                position.Longitude);
        }

        private void OnViewChanged()
        {
            UpdateZoomText();
            UpdateLayersText();
        }

        private void UpdateZoomText()
        {
            double mpp = Map.MetersPerPixel;
            ZoomText.Text = mpp >= 1000.0
                ? string.Format(CultureInfo.InvariantCulture, "Zoom: {0:0.0} km/px", mpp / 1000.0)
                : string.Format(CultureInfo.InvariantCulture, "Zoom: {0:0.00} m/px", mpp);
        }

        private void UpdateLayersText()
        {
            int visible = 0;
            for (int i = 0; i < Map.Layers.Count; i++)
                if (Map.Layers[i].Visible) visible++;
            LayersText.Text = string.Format(CultureInfo.InvariantCulture, "Layers: {0}/{1} visible", visible, Map.Layers.Count);
        }

        private void OnSettingsClick(object sender, RoutedEventArgs e)
        {
            if (Map.ConfigService == null) return;

            if (_settingsWindow != null)
            {
                _settingsWindow.Activate();
                return;
            }

            _settingsWindow = new LayerSettingsWindow(Map);
            _settingsWindow.Closed += (_, _) =>
            {
                _settingsWindow = null;
                UpdateLayersText();
            };
            _settingsWindow.Show(this);
        }

        private void OnZoomInClick(object sender, RoutedEventArgs e) => Map.ZoomIn();

        private void OnZoomOutClick(object sender, RoutedEventArgs e) => Map.ZoomOut();

        private void OnFitWorldClick(object sender, RoutedEventArgs e) => Map.ZoomToWorldBounds();
    }
}
