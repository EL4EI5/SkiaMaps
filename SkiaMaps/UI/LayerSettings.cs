using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json.Serialization;
using SkiaSharp;

namespace SkiaMaps.Maps
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum LayerKind
    {
        Shapefile,

        /// <summary>Legacy value kept so older configs still deserialize; reconcile drops these entries.</summary>
        AirTargets
    }

    /// <summary>Per-layer settings persisted in maps.config.json.</summary>
    public sealed class LayerSettings
    {
        public LayerKind Kind { get; set; } = LayerKind.Shapefile;

        /// <summary>Display name (defaults to the folder name).</summary>
        public string LayerName { get; set; } = string.Empty;

        /// <summary>Shapefile folder inside the maps root (empty for built-in layers).</summary>
        public string FolderName { get; set; } = string.Empty;

        /// <summary>Draw order: lower values are drawn first (further back).</summary>
        public int LayerIndex { get; set; }

        public bool ShowLayer { get; set; } = true;
        public bool ShowLabel { get; set; } = true;

        /// <summary>DBF column used for labels; empty means no label field selected.</summary>
        public string LabelField { get; set; } = string.Empty;

        public string FillColor { get; set; } = "#FFFFFF";
        public string BorderColor { get; set; } = "#000000";
        public double Thickness { get; set; } = 1.0;

        public LayerSettings Clone() => (LayerSettings)MemberwiseClone();
    }

    /// <summary>Global map settings persisted in maps.config.json.</summary>
    public sealed class MapSettings
    {
        public string FontFamily { get; set; } = "Segoe UI";
        public double FontSize { get; set; } = 12;

        /// <summary>Additive brightness in [-1, 1]. 0 = unchanged.</summary>
        public double Brightness { get; set; } = 0;

        /// <summary>Contrast multiplier in [0, 2]. 1 = unchanged.</summary>
        public double Contrast { get; set; } = 1;

        public string TextColor { get; set; } = "#1F2937";
        public string BackgroundColor { get; set; } = "#B1D9FF";

        public MapSettings Clone() => (MapSettings)MemberwiseClone();
    }

    public sealed class MapsConfig
    {
        public MapSettings MapSettings { get; set; } = new MapSettings();
        public List<LayerSettings> Layers { get; set; } = new List<LayerSettings>();
    }

    /// <summary>Hex color parsing plus the global brightness / contrast color adjustment.</summary>
    public static class MapColors
    {
        public static bool TryParse(string hex, out SKColor color)
        {
            color = SKColors.Black;
            if (string.IsNullOrWhiteSpace(hex)) return false;

            string s = hex.Trim();
            if (s.StartsWith("#", StringComparison.Ordinal)) s = s.Substring(1);
            if (s.Length == 0) return false;

            // Expand #RGB / #ARGB shorthand.
            if (s.Length == 3)
                s = new string(new[] { s[0], s[0], s[1], s[1], s[2], s[2] });
            else if (s.Length == 4)
                s = new string(new[] { s[0], s[0], s[1], s[1], s[2], s[2], s[3], s[3] });

            if (s.Length != 6 && s.Length != 8) return false;
            if (!uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value)) return false;

            if (s.Length == 6)
            {
                color = new SKColor((byte)(value >> 16), (byte)(value >> 8), (byte)value, 255);
            }
            else
            {
                // AARRGGBB (same convention as SkiaSharp / Android).
                color = new SKColor((byte)((value >> 16) & 0xFF), (byte)((value >> 8) & 0xFF), (byte)(value & 0xFF), (byte)(value >> 24));
            }
            return true;
        }

        public static bool TryNormalize(string hex, out string normalized)
        {
            normalized = null;
            if (!TryParse(hex, out var color)) return false;
            normalized = color.Alpha == 255
                ? $"#{color.Red:X2}{color.Green:X2}{color.Blue:X2}"
                : $"#{color.Alpha:X2}{color.Red:X2}{color.Green:X2}{color.Blue:X2}";
            return true;
        }

        public static SKColor ParseOr(string hex, SKColor fallback)
        {
            return TryParse(hex, out var color) ? color : fallback;
        }

        public static SKColor Adjust(SKColor color, MapSettings settings)
        {
            if (settings == null) return color;
            return Adjust(color, settings.Brightness, settings.Contrast);
        }

        public static SKColor Adjust(SKColor color, double brightness, double contrast)
        {
            if (Math.Abs(brightness) < 1e-9 && Math.Abs(contrast - 1.0) < 1e-9) return color;
            return new SKColor(
                AdjustChannel(color.Red, brightness, contrast),
                AdjustChannel(color.Green, brightness, contrast),
                AdjustChannel(color.Blue, brightness, contrast),
                color.Alpha);
        }

        public static SKColor ParseAdjusted(string hex, MapSettings settings, SKColor fallback)
        {
            return Adjust(ParseOr(hex, fallback), settings);
        }

        private static byte AdjustChannel(byte channel, double brightness, double contrast)
        {
            double n = channel / 255.0;
            n += brightness;
            n = (n - 0.5) * contrast + 0.5;
            if (n < 0) n = 0;
            else if (n > 1) n = 1;
            return (byte)Math.Round(n * 255.0);
        }
    }
}
