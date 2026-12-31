using System;
using System.Collections.Generic;
using SkiaSharp;
using SkiaMaps.Shapefiles;

namespace SkiaMaps.Maps
{
    /// <summary>
    /// Dynamic demo layer drawn above all static shapefile layers. Aircraft targets move once
    /// per second; because this layer is not static, MapControl redraws only this pass on each
    /// tick while reusing the cached bitmap of all shapefile layers.
    /// </summary>
    public sealed class AirTargetsLayer : MapLayer
    {
        public const double UpdateIntervalSeconds = 1.0;
        public override bool IsStatic => false;
        public int TargetCount => _targets.Length;

        private sealed class AirTarget
        {
            public string Callsign;
            public double X;
            public double Y;
            public double HeadingDeg;
            public double TurnRateDegPerSec;
            public double SpeedMps;
            public double AltitudeFt;
        }

        private const double WorldHalfX = Projection.MaxMercatorX;
        private const double WorldHalfY = Projection.MaxMercatorY;
        private const double SoftLatitudeLimit = 0.92;

        private readonly AirTarget[] _targets;
        private readonly SKPath _trianglePath;

        private SKPaint _fillPaint;
        private SKPaint _strokePaint;
        private SKPaint _labelFillPaint;
        private SKPaint _labelHaloPaint;
        private SKTypeface _typeface;

        public AirTargetsLayer(MapControl owner, LayerSettings settings) : base(owner, settings)
        {
            _targets = CreateSimulatedTargets(28);
            _trianglePath = BuildTrianglePath();
            ApplySettings();
        }

        private static SKPath BuildTrianglePath()
        {
            // Aircraft-like arrow pointing up (north) before rotation.
            var path = new SKPath();
            path.MoveTo(0f, -8f);
            path.LineTo(5.5f, 6.5f);
            path.LineTo(0f, 3.2f);
            path.LineTo(-5.5f, 6.5f);
            path.Close();
            return path;
        }

        private static AirTarget[] CreateSimulatedTargets(int count)
        {
            var random = new Random(20261227);
            string[] prefixes = { "MSR", "EGY", "SAA", "UAE", "KAC", "ETH", "RJA", "QTR", "SVA", "OMA" };
            var list = new List<AirTarget>(count);

            for (int i = 0; i < count; i++)
            {
                double longitude = -170.0 + random.NextDouble() * 340.0;
                double latitude = -50.0 + random.NextDouble() * 115.0;
                var world = Projection.Wgs84.ToMercator(longitude, latitude);

                list.Add(new AirTarget
                {
                    Callsign = prefixes[i % prefixes.Length] + (100 + i * 7 + random.Next(0, 6)).ToString("000"),
                    X = world.X,
                    Y = world.Y,
                    HeadingDeg = random.NextDouble() * 360.0,
                    TurnRateDegPerSec = (random.NextDouble() - 0.5) * 2.4,
                    SpeedMps = 210.0 + random.NextDouble() * 130.0,
                    AltitudeFt = 24000.0 + random.NextDouble() * 17000.0
                });
            }

            return list.ToArray();
        }

        public override void ApplySettings()
        {
            DisposePaint(ref _fillPaint);
            DisposePaint(ref _strokePaint);
            DisposePaint(ref _labelFillPaint);
            DisposePaint(ref _labelHaloPaint);
            DisposeTypeface(ref _typeface);

            var settings = Settings;
            _typeface = CreateTypeface();

            _fillPaint = CreateFillPaint(settings.FillColor, new SKColor(0xE5, 0x39, 0x35));
            _strokePaint = CreateStrokePaint(settings.BorderColor, new SKColor(0xFF, 0xFF, 0xFF), 1f);

            _labelFillPaint = CreateLabelFillPaint();
            _labelHaloPaint = CreateLabelHaloPaint();
            float fontSize = (float)Math.Max(4.0, MapSettings.FontSize);
            _labelFillPaint.TextSize = fontSize;
            _labelHaloPaint.TextSize = fontSize;
            _labelFillPaint.Typeface = _typeface;
            _labelHaloPaint.Typeface = _typeface;
            _labelFillPaint.TextAlign = SKTextAlign.Left;
            _labelHaloPaint.TextAlign = SKTextAlign.Left;
        }

        /// <summary>Moves the simulated aircraft forward by <paramref name="deltaSeconds"/>.</summary>
        public override void Update(double deltaSeconds)
        {
            if (deltaSeconds <= 0) return;

            double yLimit = WorldHalfY * SoftLatitudeLimit;
            for (int i = 0; i < _targets.Length; i++)
            {
                var t = _targets[i];
                t.HeadingDeg = (t.HeadingDeg + t.TurnRateDegPerSec * deltaSeconds) % 360.0;
                if (t.HeadingDeg < 0) t.HeadingDeg += 360.0;

                double radians = t.HeadingDeg * Math.PI / 180.0;
                // Heading 0 = north (+Y), 90 = east (+X).
                t.X += Math.Sin(radians) * t.SpeedMps * deltaSeconds;
                t.Y += Math.Cos(radians) * t.SpeedMps * deltaSeconds;

                if (t.X > WorldHalfX) t.X -= WorldHalfX * 2.0;
                else if (t.X < -WorldHalfX) t.X += WorldHalfX * 2.0;

                // Reflect off the soft latitude limits so targets stay in the Web-Mercator range.
                if (t.Y > yLimit)
                {
                    t.Y = yLimit - (t.Y - yLimit);
                    t.HeadingDeg = NormalizeDegrees(180.0 - t.HeadingDeg);
                }
                else if (t.Y < -yLimit)
                {
                    t.Y = -yLimit - (t.Y + yLimit);
                    t.HeadingDeg = NormalizeDegrees(180.0 - t.HeadingDeg);
                }
            }
        }

        private static double NormalizeDegrees(double degrees)
        {
            degrees %= 360.0;
            if (degrees < 0) degrees += 360.0;
            return degrees;
        }

        public override void Render(SKCanvas canvas, in MapRenderContext context)
        {
            if (!Visible || _targets.Length == 0) return;

            float thickness = (float)Math.Max(0.5, Settings.Thickness);
            float fontSize = (float)Math.Max(4.0, context.MapSettings.FontSize);
            _strokePaint.StrokeWidth = thickness;
            _labelFillPaint.TextSize = fontSize;
            _labelHaloPaint.TextSize = fontSize;
            _labelFillPaint.Typeface = _typeface;
            _labelHaloPaint.Typeface = _typeface;
            _labelFillPaint.TextAlign = SKTextAlign.Left;
            _labelHaloPaint.TextAlign = SKTextAlign.Left;

            var visible = context.VisibleWorld;
            float margin = (float)(context.MetersPerPixel * 60.0);
            float minX = visible.Left - margin;
            float maxX = visible.Right + margin;
            float minY = visible.Top - margin;
            float maxY = visible.Bottom + margin;

            var matrix = context.WorldToScreen;
            bool showLabel = Settings.ShowLabel;

            canvas.Save();
            canvas.SetMatrix(context.ScreenBaseMatrix);

            for (int i = 0; i < _targets.Length; i++)
            {
                var t = _targets[i];
                if (t.X < minX || t.X > maxX || t.Y < minY || t.Y > maxY) continue;

                var screen = matrix.MapPoint(new SKPoint((float)t.X, (float)t.Y));

                canvas.Save();
                canvas.Translate(screen.X, screen.Y);
                canvas.RotateDegrees((float)t.HeadingDeg);
                if (_fillPaint != null) canvas.DrawPath(_trianglePath, _fillPaint);
                if (_strokePaint != null) canvas.DrawPath(_trianglePath, _strokePaint);
                canvas.Restore();

                if (showLabel)
                {
                    string label = t.Callsign;
                    LabelPainter.Draw(canvas, label, screen.X + 9f, screen.Y - 7f, _labelFillPaint, _labelHaloPaint);
                }
            }

            canvas.Restore();
        }

        public override void Dispose()
        {
            DisposePaint(ref _fillPaint);
            DisposePaint(ref _strokePaint);
            DisposePaint(ref _labelFillPaint);
            DisposePaint(ref _labelHaloPaint);
            DisposeTypeface(ref _typeface);
            _trianglePath?.Dispose();
            base.Dispose();
        }
    }
}
