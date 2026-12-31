using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using SkiaMaps.Maps;

namespace SkiaMaps.Services
{
    public enum ShapeCategory
    {
        Unknown,
        Point,
        Polyline,
        Polygon
    }

    /// <summary>Metadata about a shapefile folder, discovered before the JSON config is reconciled.</summary>
    public sealed class LayerFolderInfo
    {
        public string FolderName { get; init; } = string.Empty;
        public IReadOnlyList<string> Columns { get; init; } = Array.Empty<string>();
        public string SuggestedLabelField { get; init; } = string.Empty;
        public ShapeCategory Category { get; init; }
    }

    /// <summary>
    /// Loads / creates / saves <c>Maps/maps.config.json</c>. At startup the config is reconciled
    /// against the shapefile folders found on disk: new folders receive default settings which
    /// are immediately written to the JSON file; entries for removed folders are dropped.
    /// </summary>
    public sealed class MapsConfigService
    {
        public const string ConfigFileName = "maps.config.json";

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        // (fill, border) pairs cycled through when a layer gets its default colors.
        private static readonly (string Fill, string Border)[] Palette =
        {
            ("#A8DADC", "#1D3557"), ("#FFE6A7", "#9C6644"), ("#CDEAC0", "#2D6A4F"), ("#F7CAD0", "#9D0208"),
            ("#BDE0FE", "#1D4ED8"), ("#D8C7F0", "#5B21B6"), ("#FDE2C4", "#C2410C"), ("#B8F2E6", "#0F766E"),
            ("#E9C46A", "#8A5A00"), ("#D6D6D6", "#374151"), ("#FFD6A5", "#B45309"), ("#CAFFBF", "#3F6212"),
            ("#9BF6FF", "#0E7490"), ("#FFC6FF", "#86198F"), ("#FFADAD", "#B91C1C"), ("#E2E8F0", "#334155"),
            ("#A0C4FF", "#1E3A8A"), ("#FFD166", "#92400E"), ("#B9FBC0", "#166534"), ("#F4A261", "#7C2D12"),
            ("#84A59D", "#1F3A3D"), ("#E0AAFF", "#6B21A8"), ("#FBC4AB", "#9A3412"), ("#A3D9A5", "#14532D")
        };

        public string MapsRoot { get; }
        public string ConfigPath { get; }
        public MapsConfig Config { get; private set; }

        public MapsConfigService(string mapsRoot)
        {
            MapsRoot = mapsRoot;
            ConfigPath = Path.Combine(mapsRoot, ConfigFileName);
        }

        /// <summary>
        /// Reads the JSON config (or creates a default one when missing/corrupt) and makes sure
        /// every discovered shapefile folder has a settings entry plus the built-in Air Targets layer.
        /// </summary>
        public MapsConfig LoadOrCreate(IReadOnlyList<LayerFolderInfo> folders)
        {
            Directory.CreateDirectory(MapsRoot);
            folders ??= Array.Empty<LayerFolderInfo>();

            bool existed = File.Exists(ConfigPath);
            bool dirty = !existed;
            MapsConfig config = null;

            if (existed)
            {
                try
                {
                    config = JsonSerializer.Deserialize<MapsConfig>(File.ReadAllText(ConfigPath), JsonOptions);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("Failed to read maps config, recreating defaults: " + ex.Message);
                    TryBackupCorruptConfig();
                    config = null;
                }
            }

            if (config == null)
            {
                config = new MapsConfig();
                dirty = true;
            }

            if (config.MapSettings == null)
            {
                config.MapSettings = new MapSettings();
                dirty = true;
            }

            if (config.Layers == null)
            {
                config.Layers = new List<LayerSettings>();
                dirty = true;
            }

            // Normalize entries and drop nulls.
            for (int i = config.Layers.Count - 1; i >= 0; i--)
            {
                var layer = config.Layers[i];
                if (layer == null)
                {
                    config.Layers.RemoveAt(i);
                    dirty = true;
                    continue;
                }

                if (string.IsNullOrWhiteSpace(layer.LayerName))
                {
                    layer.LayerName = string.IsNullOrWhiteSpace(layer.FolderName) ? "Layer" : layer.FolderName;
                    dirty = true;
                }

                if (layer.Kind == LayerKind.Shapefile && string.IsNullOrWhiteSpace(layer.FolderName))
                {
                    layer.FolderName = layer.LayerName;
                    dirty = true;
                }

                if (layer.Thickness < 0)
                {
                    layer.Thickness = 1.0;
                    dirty = true;
                }

                if (!MapColors.TryParse(layer.FillColor, out _))
                {
                    layer.FillColor = "#FFFFFF";
                    dirty = true;
                }

                if (!MapColors.TryParse(layer.BorderColor, out _))
                {
                    layer.BorderColor = "#000000";
                    dirty = true;
                }
            }

            // Remove shapefile entries whose folder no longer exists.
            int removed = config.Layers.RemoveAll(l =>
                l.Kind == LayerKind.Shapefile &&
                !folders.Any(f => string.Equals(f.FolderName, l.FolderName, StringComparison.OrdinalIgnoreCase)));
            if (removed > 0) dirty = true;

            // Add default settings for newly discovered folders.
            int nextIndex = config.Layers.Count == 0 ? 0 : config.Layers.Max(l => l.LayerIndex) + 1;
            int paletteSlot = config.Layers.Count(l => l.Kind == LayerKind.Shapefile);

            foreach (var folder in folders.OrderBy(f => f.FolderName, StringComparer.OrdinalIgnoreCase))
            {
                var existing = config.Layers.FirstOrDefault(l =>
                    l.Kind == LayerKind.Shapefile &&
                    string.Equals(l.FolderName, folder.FolderName, StringComparison.OrdinalIgnoreCase));

                if (existing == null)
                {
                    config.Layers.Add(CreateDefaultShapeLayer(folder, nextIndex++, paletteSlot++));
                    dirty = true;
                }
            }

            // The built-in dynamic Air Targets layer always exists.
            var airTargets = config.Layers.FirstOrDefault(l => l.Kind == LayerKind.AirTargets);
            if (airTargets == null)
            {
                airTargets = CreateDefaultAirTargets(config.Layers.Count == 0 ? 0 : config.Layers.Max(l => l.LayerIndex) + 1);
                config.Layers.Add(airTargets);
                dirty = true;
            }

            if (!string.IsNullOrWhiteSpace(config.MapSettings.FontFamily) == false)
            {
                config.MapSettings.FontFamily = "Segoe UI";
                dirty = true;
            }

            if (config.MapSettings.FontSize <= 0)
            {
                config.MapSettings.FontSize = 12;
                dirty = true;
            }

            Config = config;
            if (dirty) Save(config);
            return config;
        }

        private void TryBackupCorruptConfig()
        {
            try
            {
                string backup = ConfigPath + ".corrupt." + DateTime.Now.ToString("yyyyMMddHHmmss");
                File.Move(ConfigPath, backup, overwrite: true);
            }
            catch
            {
                // Ignore backup failures; defaults will overwrite the file.
            }
        }

        private static LayerSettings CreateDefaultShapeLayer(LayerFolderInfo folder, int index, int paletteSlot)
        {
            var (fill, border) = Palette[Math.Abs(paletteSlot) % Palette.Length];
            string labelField = folder.SuggestedLabelField ?? string.Empty;

            // Line layers are usually too cluttered to show labels by default; points and polygons get labels.
            bool defaultShowLabel = !string.IsNullOrEmpty(labelField) &&
                                    (folder.Category == ShapeCategory.Point || folder.Category == ShapeCategory.Polygon);

            return new LayerSettings
            {
                Kind = LayerKind.Shapefile,
                LayerName = folder.FolderName,
                FolderName = folder.FolderName,
                LayerIndex = index,
                ShowLayer = true,
                ShowLabel = defaultShowLabel,
                LabelField = labelField,
                FillColor = fill,
                BorderColor = border,
                Thickness = 1.0
            };
        }

        private static LayerSettings CreateDefaultAirTargets(int index)
        {
            return new LayerSettings
            {
                Kind = LayerKind.AirTargets,
                LayerName = "Air Targets",
                FolderName = string.Empty,
                LayerIndex = index,
                ShowLayer = true,
                ShowLabel = true,
                LabelField = "Callsign",
                FillColor = "#E53935",
                BorderColor = "#FFFFFF",
                Thickness = 1.5
            };
        }

        public void Save()
        {
            if (Config != null) Save(Config);
        }

        public void Save(MapsConfig config)
        {
            if (config == null) return;
            try
            {
                Directory.CreateDirectory(MapsRoot);
                string json = JsonSerializer.Serialize(config, JsonOptions);
                string tempPath = ConfigPath + ".tmp";
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, ConfigPath, overwrite: true);
                Config = config;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Failed to save maps config: " + ex.Message);
            }
        }
    }
}
