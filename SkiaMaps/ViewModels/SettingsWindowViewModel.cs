using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Threading;
using SkiaMaps.Maps;
using SkiaMaps.Services;

namespace SkiaMaps.ViewModels
{
    /// <summary>
    /// Backs the settings window: global map settings plus one view-model per layer.
    /// Every edit is applied to the live map immediately and the JSON config is saved (debounced).
    /// </summary>
    public sealed class SettingsWindowViewModel : ObservableObject
    {
        private readonly MapControl _map;
        private readonly MapsConfig _config;
        private readonly MapsConfigService _configService;
        private readonly DispatcherTimer _saveTimer;
        private bool _dirty;

        public SettingsWindowViewModel(MapControl map)
        {
            _map = map ?? throw new ArgumentNullException(nameof(map));
            _config = map.Config ?? new MapsConfig();
            _configService = map.ConfigService;

            Map = new MapSettingsViewModel(_config.MapSettings ?? new MapSettings(), OnSettingChanged);

            var layers = new List<LayerSettingsViewModel>();
            foreach (var layer in map.Layers
                         .OrderByDescending(l => l.Index)
                         .ThenBy(l => l.LayerName, StringComparer.OrdinalIgnoreCase))
            {
                IEnumerable<string> columns;
                if (layer is ShapeLayer shapeLayer)
                    columns = shapeLayer.Shapefile.Columns;
                else if (layer is AirTargetsLayer)
                    columns = new[] { "Callsign" };
                else
                    columns = Array.Empty<string>();

                layers.Add(new LayerSettingsViewModel(layer.Settings, columns, OnSettingChanged));
            }
            Layers = layers;

            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _saveTimer.Tick += (_, _) =>
            {
                _saveTimer.Stop();
                Flush();
            };
        }

        public MapSettingsViewModel Map { get; }

        public List<LayerSettingsViewModel> Layers { get; }

        private void OnSettingChanged()
        {
            _map.ApplySettings();
            _dirty = true;

            // Debounce disk writes while the user drags sliders or types.
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        /// <summary>Writes any pending change to maps.config.json immediately.</summary>
        public void Flush()
        {
            _saveTimer.Stop();
            if (!_dirty) return;
            _dirty = false;
            _configService?.Save(_config);
        }
    }
}
