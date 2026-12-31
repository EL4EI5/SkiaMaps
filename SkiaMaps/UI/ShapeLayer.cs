using System;
using System.Collections.Generic;
using SkiaSharp;
using SkiaMaps.Shapefiles;

namespace SkiaMaps.Maps
{
    /// <summary>
    /// Renders an ESRI shapefile (points, polylines or polygons).
    /// Performance strategy:
    ///  - a per-layer QuadTree limits drawing to features intersecting the viewport;
    ///  - geometry is pre-simplified at load time into Douglas-Peucker LOD bands and the cheapest
    ///    band that still looks smooth at the current zoom is selected;
    ///  - all visible rings/paths of a frame are batched into a single SKPath per draw call;
    ///  - static layers are drawn by MapControl into a cached bitmap, not every frame.
    /// </summary>
    public sealed class ShapeLayer : MapLayer
    {
        private const float PointRadiusDip = 3.5f;
        private const int MaxLabelsPerDraw = 400;

        public Shapefile Shapefile { get; }
        public string FolderName { get; }
        public override bool IsStatic => true;

        private readonly QuadTree<ShapeFeature> _tree;
        private readonly List<ShapeFeature> _queryBuffer = new List<ShapeFeature>(256);
        private readonly List<SKRect> _labelRects = new List<SKRect>(128);
        private readonly SKPath _renderPath = new SKPath();
        private readonly bool _isPoint;
        private readonly bool _isPolygon;

        private SKPaint _fillPaint;
        private SKPaint _strokePaint;
        private SKPaint _labelFillPaint;
        private SKPaint _labelHaloPaint;
        private SKTypeface _typeface;
        private string[] _labels;

        public ShapeLayer(Shapefile shapefile, string folderName, MapControl owner, LayerSettings settings)
            : base(owner, settings)
        {
            Shapefile = shapefile;
            FolderName = folderName;
            _isPoint = shapefile.IsPoint;
            _isPolygon = shapefile.IsPolygon;

            _renderPath.FillType = SKPathFillType.Winding;

            var bounds = shapefile.BoundingBox;
            const float padding = 64f;
            var root = new SKRect(bounds.Left - padding, bounds.Top - padding, bounds.Right + padding, bounds.Bottom + padding);
            _tree = new QuadTree<ShapeFeature>(root);
            _tree.Insert(shapefile.Features);

            ApplySettings();
        }

        public override void ApplySettings()
        {
            DisposePaints();

            var settings = Settings;
            _typeface = CreateTypeface();

            _fillPaint = CreateFillPaint(settings.FillColor, new SKColor(0xA8, 0xDA, 0xDC));
            _strokePaint = CreateStrokePaint(settings.BorderColor, new SKColor(0x1D, 0x35, 0x57), 1f);

            _labelFillPaint = CreateLabelFillPaint();
            _labelHaloPaint = CreateLabelHaloPaint();
            float fontSize = (float)Math.Max(4.0, MapSettings.FontSize);
            _labelFillPaint.TextSize = fontSize;
            _labelHaloPaint.TextSize = fontSize;
            _labelFillPaint.Typeface = _typeface;
            _labelHaloPaint.Typeface = _typeface;

            _labels = Shapefile.GetLabels(settings.LabelField);
        }

        private void DisposePaints()
        {
            DisposePaint(ref _fillPaint);
            DisposePaint(ref _strokePaint);
            DisposePaint(ref _labelFillPaint);
            DisposePaint(ref _labelHaloPaint);
            DisposeTypeface(ref _typeface);
            _labels = null;
        }

        public override void Render(SKCanvas canvas, in MapRenderContext context)
        {
            if (!Visible) return;

            double mpp = Math.Max(1e-6, context.MetersPerPixel);
            float margin = (float)(mpp * 24.0);
            var visible = context.VisibleWorld;
            var query = new SKRect(visible.Left - margin, visible.Top - margin, visible.Right + margin, visible.Bottom + margin);

            _queryBuffer.Clear();
            _tree.Query(query, _queryBuffer);
            if (_queryBuffer.Count == 0) return;

            if (_isPoint)
            {
                RenderPoints(canvas, context);
            }
            else
            {
                RenderGeometry(canvas, context, mpp);
            }

            RenderLabels(canvas, context);
        }

        private void RenderGeometry(SKCanvas canvas, in MapRenderContext context, double mpp)
        {
            double desiredTolerance = mpp * LodLevels.SimplifyPixels;
            int band = LodLevels.SelectBand(desiredTolerance);
            float worldScale = Math.Max(1e-9f, Math.Abs(context.WorldToScreen.ScaleX));

            var path = _renderPath;
            path.Reset();
            path.FillType = SKPathFillType.Winding;

            int added = 0;
            var features = _queryBuffer;
            for (int i = 0; i < features.Count; i++)
            {
                var feature = features[i];
                if (feature.IsPoint || feature.Parts == null) continue;

                var parts = feature.Parts;
                for (int p = 0; p < parts.Length; p++)
                {
                    var points = parts[p].Lods[band];
                    if (_isPolygon)
                    {
                        if (points.Length >= 3)
                        {
                            path.AddPoly(points, true);
                            added++;
                        }
                    }
                    else
                    {
                        if (points.Length >= 2)
                        {
                            path.AddPoly(points, false);
                            added++;
                        }
                    }
                }
            }

            if (added == 0) return;

            if (_isPolygon && _fillPaint != null)
                canvas.DrawPath(path, _fillPaint);

            double thickness = Settings.Thickness;
            if (_strokePaint != null && thickness > 0)
            {
                _strokePaint.StrokeWidth = (float)(thickness / worldScale);
                canvas.DrawPath(path, _strokePaint);
            }
        }

        private void RenderPoints(SKCanvas canvas, in MapRenderContext context)
        {
            float thickness = (float)Settings.Thickness;
            canvas.Save();
            canvas.SetMatrix(context.ScreenBaseMatrix);

            if (_strokePaint != null) _strokePaint.StrokeWidth = Math.Max(0.1f, thickness);

            var features = _queryBuffer;
            var matrix = context.WorldToScreen;
            for (int i = 0; i < features.Count; i++)
            {
                var feature = features[i];
                if (!feature.IsPoint) continue;

                var screen = matrix.MapPoint(feature.Point);
                if (_fillPaint != null)
                    canvas.DrawCircle(screen, PointRadiusDip, _fillPaint);
                if (_strokePaint != null && thickness > 0)
                    canvas.DrawCircle(screen, PointRadiusDip, _strokePaint);
            }

            canvas.Restore();
        }

        private void RenderLabels(SKCanvas canvas, in MapRenderContext context)
        {
            if (!Settings.ShowLabel || _labels == null || _labelFillPaint == null || _labelHaloPaint == null)
                return;

            float fontSize = (float)Math.Max(4.0, context.MapSettings.FontSize);
            _labelFillPaint.TextSize = fontSize;
            _labelHaloPaint.TextSize = fontSize;
            _labelFillPaint.Typeface = _typeface;
            _labelHaloPaint.Typeface = _typeface;

            _labelRects.Clear();
            var features = _queryBuffer;
            var matrix = context.WorldToScreen;

            canvas.Save();
            canvas.SetMatrix(context.ScreenBaseMatrix);

            if (_isPoint)
            {
                _labelFillPaint.TextAlign = SKTextAlign.Left;
                _labelHaloPaint.TextAlign = SKTextAlign.Left;

                float baselineOffset = fontSize * 0.35f;
                const float offsetX = PointRadiusDip + 4f;

                for (int i = 0; i < features.Count && _labelRects.Count < MaxLabelsPerDraw; i++)
                {
                    var feature = features[i];
                    if (!feature.IsPoint) continue;
                    if (!TryGetLabel(feature, out string text)) continue;

                    var screen = matrix.MapPoint(feature.Point);
                    float textWidth = _labelFillPaint.MeasureText(text);
                    float left = screen.X + offsetX;
                    float top = screen.Y - fontSize * 0.65f;

                    if (OverlapsLabel(left, top, left + textWidth, top + fontSize)) continue;
                    AddLabelRect(left, top, left + textWidth, top + fontSize);

                    LabelPainter.Draw(canvas, text, left, screen.Y + baselineOffset, _labelFillPaint, _labelHaloPaint);
                }
            }
            else if (_isPolygon)
            {
                _labelFillPaint.TextAlign = SKTextAlign.Center;
                _labelHaloPaint.TextAlign = SKTextAlign.Center;
                float baselineOffset = fontSize * 0.35f;

                for (int i = 0; i < features.Count && _labelRects.Count < MaxLabelsPerDraw; i++)
                {
                    var feature = features[i];
                    if (feature.IsPoint || feature.Parts == null) continue;
                    if (!TryGetLabel(feature, out string text)) continue;

                    // Skip labels that cannot fit inside the polygon at the current zoom.
                    var b = feature.Bounds;
                    var p0 = matrix.MapPoint(new SKPoint(b.Left, b.Top));
                    var p1 = matrix.MapPoint(new SKPoint(b.Right, b.Bottom));
                    float featureWidth = Math.Abs(p1.X - p0.X);
                    float featureHeight = Math.Abs(p1.Y - p0.Y);
                    float textWidth = _labelFillPaint.MeasureText(text);
                    if (featureWidth < textWidth * 1.05f || featureHeight < fontSize * 1.15f) continue;

                    var anchor = matrix.MapPoint(feature.LabelPoint);
                    float left = anchor.X - textWidth * 0.5f;
                    float top = anchor.Y - fontSize * 0.55f;

                    if (OverlapsLabel(left, top, left + textWidth, top + fontSize)) continue;
                    AddLabelRect(left, top, left + textWidth, top + fontSize);

                    LabelPainter.Draw(canvas, text, anchor.X, anchor.Y + baselineOffset, _labelFillPaint, _labelHaloPaint);
                }
            }
            else
            {
                // Polyline labels anchor at the middle vertex of the largest part.
                _labelFillPaint.TextAlign = SKTextAlign.Center;
                _labelHaloPaint.TextAlign = SKTextAlign.Center;

                for (int i = 0; i < features.Count && _labelRects.Count < MaxLabelsPerDraw; i++)
                {
                    var feature = features[i];
                    if (feature.IsPoint || feature.Parts == null) continue;
                    if (!TryGetLabel(feature, out string text)) continue;

                    var anchor = matrix.MapPoint(feature.LabelPoint);
                    float textWidth = _labelFillPaint.MeasureText(text);
                    float left = anchor.X - textWidth * 0.5f;
                    float top = anchor.Y - fontSize * 1.4f;

                    if (OverlapsLabel(left, top, left + textWidth, top + fontSize)) continue;
                    AddLabelRect(left, top, left + textWidth, top + fontSize);

                    LabelPainter.Draw(canvas, text, anchor.X, anchor.Y - fontSize * 0.45f, _labelFillPaint, _labelHaloPaint);
                }
            }

            canvas.Restore();
        }

        private bool TryGetLabel(ShapeFeature feature, out string text)
        {
            text = null;
            int index = feature.RecordIndex;
            if (_labels == null || index < 0 || index >= _labels.Length) return false;
            text = _labels[index];
            return !string.IsNullOrWhiteSpace(text);
        }

        private bool OverlapsLabel(float left, float top, float right, float bottom)
        {
            const float pad = 2f;
            left -= pad; top -= pad; right += pad; bottom += pad;
            for (int i = 0; i < _labelRects.Count; i++)
            {
                var r = _labelRects[i];
                if (left < r.Right && right > r.Left && top < r.Bottom && bottom > r.Top)
                    return true;
            }
            return false;
        }

        private void AddLabelRect(float left, float top, float right, float bottom)
        {
            const float pad = 2f;
            _labelRects.Add(new SKRect(left - pad, top - pad, right + pad, bottom + pad));
        }

        public override void Dispose()
        {
            DisposePaints();
            _renderPath.Dispose();
            base.Dispose();
        }
    }
}
