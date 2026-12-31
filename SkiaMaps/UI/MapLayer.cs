using System;
using SkiaSharp;

namespace SkiaMaps.Maps
{
    /// <summary>Everything a layer needs to draw one frame.</summary>
    public readonly struct MapRenderContext
    {
        /// <summary>World (Web-Mercator metres) to screen (DIP, control-local) transformation.</summary>
        public SKMatrix WorldToScreen { get; }

        /// <summary>
        /// Base matrix of the target surface: maps screen DIP coordinates to target pixels.
        /// For the on-screen pass this is the canvas matrix supplied by Avalonia; for the static
        /// cache surface it is a pure DPI scale. Used by layers to draw labels / symbols in screen space.
        /// </summary>
        public SKMatrix ScreenBaseMatrix { get; }

        public SKRect VisibleWorld { get; }
        public double MetersPerPixel { get; }
        public float RenderScale { get; }
        public MapSettings MapSettings { get; }
        public bool IsCacheRender { get; }

        public MapRenderContext(
            SKMatrix worldToScreen,
            SKMatrix screenBaseMatrix,
            SKRect visibleWorld,
            double metersPerPixel,
            float renderScale,
            MapSettings mapSettings,
            bool isCacheRender)
        {
            WorldToScreen = worldToScreen;
            ScreenBaseMatrix = screenBaseMatrix;
            VisibleWorld = visibleWorld;
            MetersPerPixel = metersPerPixel;
            RenderScale = renderScale;
            MapSettings = mapSettings;
            IsCacheRender = isCacheRender;
        }
    }

    /// <summary>
    /// Base class for every drawable map layer. MapControl renders layers purely through this
    /// abstraction: static layers are drawn into a cached bitmap, dynamic layers every frame on top.
    /// </summary>
    public abstract class MapLayer : IDisposable
    {
        public MapControl Owner { get; }

        /// <summary>The layer's settings model (shared with the config so live edits apply directly).</summary>
        public LayerSettings Settings { get; }

        /// <summary>True when the layer can be cached in the static bitmap (only changes on pan/zoom/settings).</summary>
        public abstract bool IsStatic { get; }

        public string LayerName => string.IsNullOrWhiteSpace(Settings?.LayerName)
            ? (string.IsNullOrWhiteSpace(Settings?.FolderName) ? GetType().Name : Settings.FolderName)
            : Settings.LayerName;

        public bool Visible => Settings?.ShowLayer ?? true;
        public int Index => Settings?.LayerIndex ?? 0;
        public double Thickness => Settings?.Thickness ?? 1.0;

        protected MapLayer(MapControl owner, LayerSettings settings)
        {
            Owner = owner;
            Settings = settings ?? new LayerSettings();
        }

        /// <summary>Re-reads colors / global map settings and rebuilds paints. Called after any settings change.</summary>
        public virtual void ApplySettings()
        {
        }

        /// <summary>Advance animated layers. Called once per second for dynamic layers.</summary>
        public virtual void Update(double deltaSeconds)
        {
        }

        /// <summary>
        /// Renders the layer. On entry the canvas matrix maps world coordinates to the target
        /// (<see cref="MapRenderContext.ScreenBaseMatrix"/> * <see cref="MapRenderContext.WorldToScreen"/>).
        /// Layers must leave the canvas matrix and save-stack as they found them.
        /// </summary>
        public abstract void Render(SKCanvas canvas, in MapRenderContext context);

        protected MapSettings MapSettings => Owner?.MapSettings ?? new MapSettings();

        protected SKColor GetAdjustedColor(string hex, SKColor fallback)
        {
            return MapColors.ParseAdjusted(hex, MapSettings, fallback);
        }

        protected SKPaint CreateFillPaint(string hex, SKColor fallback)
        {
            return new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
                Color = GetAdjustedColor(hex, fallback),
                StrokeJoin = SKStrokeJoin.Round,
                StrokeCap = SKStrokeCap.Round
            };
        }

        protected SKPaint CreateStrokePaint(string hex, SKColor fallback, float strokeWidth)
        {
            return new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = strokeWidth,
                Color = GetAdjustedColor(hex, fallback),
                StrokeJoin = SKStrokeJoin.Round,
                StrokeCap = SKStrokeCap.Round
            };
        }

        protected SKPaint CreateLabelFillPaint()
        {
            var settings = MapSettings;
            var color = MapColors.Adjust(MapColors.ParseOr(settings.TextColor, new SKColor(0x1F, 0x29, 0x37)), settings);
            return new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
                Color = color,
                TextAlign = SKTextAlign.Left,
                SubpixelText = true
            };
        }

        protected SKPaint CreateLabelHaloPaint()
        {
            var settings = MapSettings;
            var color = MapColors.Adjust(MapColors.ParseOr(settings.BackgroundColor, new SKColor(0xB1, 0xD9, 0xFF)), settings);
            return new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 2.5f,
                StrokeJoin = SKStrokeJoin.Round,
                Color = new SKColor(color.Red, color.Green, color.Blue, 220),
                TextAlign = SKTextAlign.Left,
                SubpixelText = true
            };
        }

        protected SKTypeface CreateTypeface()
        {
            var family = MapSettings.FontFamily;
            if (!string.IsNullOrWhiteSpace(family))
            {
                try
                {
                    var typeface = SKTypeface.FromFamilyName(family.Trim());
                    if (typeface != null) return typeface;
                }
                catch
                {
                    // Fall through to the default typeface.
                }
            }
            return SKTypeface.Default;
        }

        protected static void DisposePaint(ref SKPaint paint)
        {
            if (paint != null)
            {
                try { paint.Dispose(); } catch { }
                paint = null;
            }
        }

        protected static void DisposeTypeface(ref SKTypeface typeface)
        {
            if (typeface != null && !ReferenceEquals(typeface, SKTypeface.Default))
            {
                try { typeface.Dispose(); } catch { }
            }
            typeface = null;
        }

        public virtual void Dispose()
        {
        }
    }

    /// <summary>Shared screen-space text drawing with an optional halo for readability.</summary>
    public static class LabelPainter
    {
        public static void Draw(SKCanvas canvas, string text, float x, float y, SKPaint fillPaint, SKPaint haloPaint)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (haloPaint != null) canvas.DrawText(text, x, y, haloPaint);
            if (fillPaint != null) canvas.DrawText(text, x, y, fillPaint);
        }
    }
}
