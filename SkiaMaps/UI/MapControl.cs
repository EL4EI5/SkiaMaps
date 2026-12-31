using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using SkiaSharp;
using SkiaMaps.Services;
using SkiaMaps.Shapefiles;

namespace SkiaMaps.Maps
{
    /// <summary>Geographic coordinate in WGS 84 degrees.</summary>
    public readonly struct LatLng
    {
        public double Latitude { get; }
        public double Longitude { get; }

        public LatLng(double latitude, double longitude)
        {
            Latitude = latitude;
            Longitude = longitude;
        }

        public override string ToString() => string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F5}, {1:F5}", Latitude, Longitude);
    }

    /// <summary>
    /// High-performance SkiaSharp map control.
    ///  - loads every shapefile folder under the maps root and reconciles maps.config.json;
    ///  - draws all static layers into a cached SKImage (rebuilt only on pan / zoom / resize / settings change);
    ///  - draws dynamic layers on top of the cached image every frame;
    ///  - exposes pixel / world / lat-lng conversions for custom MapLayer implementations.
    /// </summary>
    public sealed class MapControl : Control
    {
        private const string DefaultDataPath = "Maps";
        private const double MinMetersPerPixel = 0.25;
        private const double MaxMetersPerPixel = 250000.0;
        private const double ZoomWheelStep = 1.25;
        private const double DragThresholdPixels = 3.0;
        private const double DynamicTickSeconds = 1.0;

        // Avalonia invokes ICustomDrawOperation.Render on its render thread, while layers,
        // paints, settings, the view matrix and animated targets are mutated on the UI thread.
        // Every access to that shared render state is serialized through this lock.
        private readonly object _sync = new object();

        private readonly List<MapLayer> _layers = new List<MapLayer>();
        private List<MapLayer> _staticLayers = new List<MapLayer>();
        private List<MapLayer> _dynamicLayers = new List<MapLayer>();

        private double _metersPerPixel = 40000.0;
        private SKPoint _center = new SKPoint(0f, 0f);
        private SKMatrix _worldToScreen = SKMatrix.Identity;
        private SKMatrix _screenToWorld = SKMatrix.Identity;
        private SKRect _visibleBounds;
        private double _renderWidth;
        private double _renderHeight;
        private float _renderScale = 1f;

        private SKImage _staticCache;
        private readonly SKPaint _blitPaint;
        private bool _staticDirty = true;
        private bool _pendingFit;

        private bool _isLoaded;
        private bool _isLoading;
        private DispatcherTimer _timer;
        private DateTime _lastTickUtc;

        private bool _isPointerDown;
        private bool _isDragging;
        private Point _pointerDownPosition;
        private Point _lastPointerPosition;

        public MapControl()
        {
            ClipToBounds = true;
            Focusable = true;
            DataPath = DefaultDataPath;
            MapSettings = new MapSettings();
            _blitPaint = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.Low };
            PointerCaptureLost += OnPointerCaptureLost;
        }

        #region Events / Properties

        public event EventHandler MapLoaded;
        public event Action<string> StatusChanged;
        public event Action<LatLng> CursorMoved;
        public event Action ViewChanged;

        /// <summary>Maps root folder, relative to the application base directory unless rooted.</summary>
        public string DataPath { get; set; }

        public MapSettings MapSettings { get; private set; }
        public MapsConfig Config { get; private set; }
        public MapsConfigService ConfigService { get; private set; }

        public IReadOnlyList<MapLayer> Layers => _layers;
        public SKRect WorldBounds { get; private set; }
        public SKRect VisibleBounds => _visibleBounds;
        public SKPoint Center => _center;
        public double MetersPerPixel => _metersPerPixel;
        public bool HoldAltKey { get; set; }
        public bool CanDrag { get; set; } = true;
        public bool CanZoom { get; set; } = true;

        #endregion

        #region Lifecycle

        protected override void OnLoaded(RoutedEventArgs e)
        {
            base.OnLoaded(e);
            lock (_sync)
            {
                UpdateRenderScaleFromTopLevel();
                EnsureMatricesForCurrentSize();
            }
            if (!_isLoaded)
            {
                _isLoaded = true;
                _ = LoadMapAsync();
            }
        }

        protected override void OnUnloaded(RoutedEventArgs e)
        {
            base.OnUnloaded(e);
            StopTimer();
        }

        protected override void OnSizeChanged(SizeChangedEventArgs e)
        {
            base.OnSizeChanged(e);
            if (e.NewSize.Width > 0 && e.NewSize.Height > 0)
            {
                lock (_sync)
                {
                    UpdateRenderScaleFromTopLevel();
                    UpdateMatrices((float)e.NewSize.Width, (float)e.NewSize.Height);
                    _staticDirty = true;
                }
                InvalidateVisual();
            }
        }

        private void UpdateRenderScaleFromTopLevel()
        {
            float scale = (float)(TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0);
            if (scale <= 0f || float.IsNaN(scale)) scale = 1f;
            if (Math.Abs(scale - _renderScale) > 0.001f)
            {
                _renderScale = scale;
                _staticDirty = true;
            }
        }

        private void EnsureMatricesForCurrentSize()
        {
            float w = CurrentWidth();
            float h = CurrentHeight();
            if (w > 0 && h > 0) UpdateMatrices(w, h);
        }

        #endregion

        #region Loading & Configuration

        /// <summary>
        /// Resolves the maps root: prefers &lt;app base directory&gt;/Maps (the build output folder),
        /// falling back to an ancestor directory's Maps or bin/Maps folder when the output copy is absent.
        /// </summary>
        public static string ResolveMapsRoot(string dataPath)
        {
            if (string.IsNullOrWhiteSpace(dataPath)) dataPath = DefaultDataPath;
            if (Path.IsPathRooted(dataPath)) return dataPath;

            string baseDirectory = AppContext.BaseDirectory;
            string direct = Path.GetFullPath(Path.Combine(baseDirectory, dataPath));
            if (Directory.Exists(direct)) return direct;

            var dir = new DirectoryInfo(baseDirectory);
            for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, dataPath);
                if (HasSubDirectories(candidate)) return candidate;

                string binCandidate = Path.Combine(dir.FullName, "bin", dataPath);
                if (HasSubDirectories(binCandidate)) return binCandidate;
            }

            return direct;
        }

        private static bool HasSubDirectories(string path)
        {
            try
            {
                return Directory.Exists(path) && Directory.EnumerateDirectories(path).Any();
            }
            catch
            {
                return false;
            }
        }

        private sealed class ShapeLayerLoadResult
        {
            public string FolderPath;
            public Shapefile Shapefile;
            public string Error;
        }

        private static ShapeLayerLoadResult LoadFolder(string folderPath)
        {
            try
            {
                string shp = Directory.GetFiles(folderPath, "*.shp", SearchOption.TopDirectoryOnly)
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();

                if (shp == null)
                    return new ShapeLayerLoadResult { FolderPath = folderPath, Error = "no .shp file" };

                var shapefile = new Shapefile(shp);
                return new ShapeLayerLoadResult
                {
                    FolderPath = folderPath,
                    Shapefile = shapefile,
                    Error = shapefile.Valid ? null : shapefile.ErrorMessage
                };
            }
            catch (Exception ex)
            {
                return new ShapeLayerLoadResult { FolderPath = folderPath, Error = ex.Message };
            }
        }

        public async Task LoadMapAsync()
        {
            if (_isLoading) return;
            _isLoading = true;

            try
            {
                StatusChanged?.Invoke("Loading map layers...");
                var stopwatch = Stopwatch.StartNew();

                string root = ResolveMapsRoot(DataPath);
                Directory.CreateDirectory(root);

                string[] folders = Directory.GetDirectories(root, "*", SearchOption.TopDirectoryOnly)
                    .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                    .ToArray();

                var results = await Task.Run(() =>
                {
                    var loaded = new ShapeLayerLoadResult[folders.Length];
                    var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, 8) };
                    Parallel.For(0, folders.Length, options, i => { loaded[i] = LoadFolder(folders[i]); });
                    return loaded;
                });

                var validResults = new List<ShapeLayerLoadResult>();
                var folderInfos = new List<LayerFolderInfo>();

                foreach (var result in results)
                {
                    if (result?.Shapefile != null && result.Shapefile.Valid)
                    {
                        validResults.Add(result);
                        var sf = result.Shapefile;
                        folderInfos.Add(new LayerFolderInfo
                        {
                            FolderName = Path.GetFileName(result.FolderPath),
                            Columns = sf.Columns,
                            SuggestedLabelField = sf.GetDefaultLabelField(),
                            Category = sf.IsPoint ? ShapeCategory.Point
                                : sf.IsPolygon ? ShapeCategory.Polygon
                                : sf.IsPolyLine ? ShapeCategory.Polyline
                                : ShapeCategory.Unknown
                        });
                    }
                    else
                    {
                        Debug.WriteLine($"Layer folder skipped: {result?.FolderPath} ({result?.Error ?? "invalid shapefile"})");
                    }
                }

                int staticCount;
                int dynamicCount;

                lock (_sync)
                {
                    // Reconcile JSON config with the discovered folders (creates defaults / new entries).
                    ConfigService = new MapsConfigService(root);
                    Config = ConfigService.LoadOrCreate(folderInfos);
                    MapSettings = Config.MapSettings ?? new MapSettings();

                    DisposeLayers();

                    foreach (var result in validResults)
                    {
                        string folderName = Path.GetFileName(result.FolderPath);
                        var settings = Config.Layers.FirstOrDefault(l =>
                            l.Kind == LayerKind.Shapefile &&
                            string.Equals(l.FolderName, folderName, StringComparison.OrdinalIgnoreCase));

                        if (settings == null)
                        {
                            settings = new LayerSettings
                            {
                                Kind = LayerKind.Shapefile,
                                LayerName = folderName,
                                FolderName = folderName
                            };
                            Config.Layers.Add(settings);
                        }

                        _layers.Add(new ShapeLayer(result.Shapefile, folderName, this, settings));
                    }

                    RefreshLayerLists();
                    ComputeWorldBounds();

                    _pendingFit = true;
                    if (Bounds.Width > 1 && Bounds.Height > 1)
                    {
                        FitWorldInternal(CurrentWidth(), CurrentHeight());
                        _pendingFit = false;
                    }

                    _staticDirty = true;
                    staticCount = _staticLayers.Count;
                    dynamicCount = _dynamicLayers.Count;
                }

                StartTimer();

                int skipped = results.Length - validResults.Count;
                string layersText = $"{staticCount} shapefile layer{(staticCount == 1 ? string.Empty : "s")}";
                if (dynamicCount > 0)
                {
                    layersText += $" + {dynamicCount} dynamic layer{(dynamicCount == 1 ? string.Empty : "s")}";
                }

                string message = $"Loaded {layersText} in {stopwatch.ElapsedMilliseconds} ms";
                if (skipped > 0) message += $" ({skipped} folder(s) skipped)";
                StatusChanged?.Invoke(message);

                MapLoaded?.Invoke(this, EventArgs.Empty);
                ViewChanged?.Invoke();
                InvalidateVisual();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Map load failed: " + ex);
                StatusChanged?.Invoke("Map load failed: " + ex.Message);
            }
            finally
            {
                _isLoading = false;
            }
        }

        private void DisposeLayers()
        {
            for (int i = 0; i < _layers.Count; i++)
            {
                try { _layers[i].Dispose(); } catch { }
            }
            _layers.Clear();
            _staticLayers.Clear();
            _dynamicLayers.Clear();
        }

        private void RefreshLayerLists()
        {
            _staticLayers = _layers.Where(l => l.IsStatic)
                .OrderBy(l => l.Index)
                .ThenBy(l => l.LayerName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            _dynamicLayers = _layers.Where(l => !l.IsStatic)
                .OrderBy(l => l.Index)
                .ThenBy(l => l.LayerName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private void ComputeWorldBounds()
        {
            bool hasBounds = false;
            SKRect bounds = new SKRect();
            foreach (var layer in _staticLayers)
            {
                if (layer is ShapeLayer shapeLayer && !shapeLayer.Shapefile.BoundingBox.IsEmpty)
                {
                    if (!hasBounds)
                    {
                        bounds = shapeLayer.Shapefile.BoundingBox;
                        hasBounds = true;
                    }
                    else
                    {
                        bounds = Union(bounds, shapeLayer.Shapefile.BoundingBox);
                    }
                }
            }

            WorldBounds = hasBounds
                ? bounds
                : new SKRect((float)-Projection.MaxMercatorX, (float)-Projection.MaxMercatorY, (float)Projection.MaxMercatorX, (float)Projection.MaxMercatorY);
        }

        /// <summary>Re-applies the (mutated) settings models to every layer and repaints.</summary>
        public void ApplySettings()
        {
            lock (_sync)
            {
                for (int i = 0; i < _layers.Count; i++)
                {
                    try { _layers[i].ApplySettings(); }
                    catch (Exception ex) { Debug.WriteLine("ApplySettings failed: " + ex.Message); }
                }

                RefreshLayerLists();
                _staticDirty = true;
            }

            InvalidateVisual();
            ViewChanged?.Invoke();
        }

        #endregion

        #region Timer / Dynamic Layers

        private void StartTimer()
        {
            if (_timer == null)
            {
                _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(DynamicTickSeconds) };
                _timer.Tick += OnTimerTick;
            }
            _lastTickUtc = DateTime.UtcNow;
            _timer.Start();
        }

        private void StopTimer()
        {
            _timer?.Stop();
        }

        private void OnTimerTick(object sender, EventArgs e)
        {
            var now = DateTime.UtcNow;
            double dt = (now - _lastTickUtc).TotalSeconds;
            _lastTickUtc = now;
            if (dt <= 0) return;
            if (dt > 2.0) dt = DynamicTickSeconds;

            bool anyVisibleDynamic = false;
            lock (_sync)
            {
                for (int i = 0; i < _dynamicLayers.Count; i++)
                {
                    var layer = _dynamicLayers[i];
                    if (!layer.Visible) continue;
                    layer.Update(dt);
                    anyVisibleDynamic = true;
                }
            }

            // Repaint only when a dynamic layer is visible. RenderSkia blits the still-valid
            // static cache bitmap and redraws only the dynamic layers on top of it.
            if (anyVisibleDynamic) InvalidateVisual();
        }

        #endregion

        #region Coordinate Conversions

        private float CurrentWidth() => (float)Math.Max(1.0, Bounds.Width);
        private float CurrentHeight() => (float)Math.Max(1.0, Bounds.Height);

        private void UpdateMatrices(float width, float height)
        {
            if (width <= 0 || height <= 0) return;

            _renderWidth = width;
            _renderHeight = height;

            float scale = (float)(1.0 / _metersPerPixel);
            _worldToScreen = new SKMatrix
            {
                ScaleX = scale,
                SkewX = 0f,
                TransX = width * 0.5f - _center.X * scale,
                SkewY = 0f,
                ScaleY = -scale,
                TransY = height * 0.5f + _center.Y * scale,
                Persp0 = 0f,
                Persp1 = 0f,
                Persp2 = 1f
            };
            _worldToScreen.TryInvert(out _screenToWorld);

            var topLeft = _screenToWorld.MapPoint(new SKPoint(0f, 0f));
            var bottomRight = _screenToWorld.MapPoint(new SKPoint(width, height));
            _visibleBounds = new SKRect(
                Math.Min(topLeft.X, bottomRight.X),
                Math.Min(topLeft.Y, bottomRight.Y),
                Math.Max(topLeft.X, bottomRight.X),
                Math.Max(topLeft.Y, bottomRight.Y));
        }

        private static double ClampMetersPerPixel(double mpp)
        {
            if (mpp < MinMetersPerPixel) return MinMetersPerPixel;
            if (mpp > MaxMetersPerPixel) return MaxMetersPerPixel;
            return mpp;
        }

        /// <summary>Converts a control pixel (DIP) position to Web-Mercator world coordinates.</summary>
        public SKPoint PixelToWorld(Point pixel)
        {
            lock (_sync)
            {
                return _screenToWorld.MapPoint(new SKPoint((float)pixel.X, (float)pixel.Y));
            }
        }

        /// <summary>Converts Web-Mercator world coordinates to a control pixel (DIP) position.</summary>
        public Point WorldToPixel(SKPoint world)
        {
            lock (_sync)
            {
                var p = _worldToScreen.MapPoint(world);
                return new Point(p.X, p.Y);
            }
        }

        /// <summary>Converts a control pixel (DIP) position to WGS 84 latitude / longitude.</summary>
        public LatLng PixelToLatLng(Point pixel)
        {
            SKPoint world;
            lock (_sync)
            {
                world = _screenToWorld.MapPoint(new SKPoint((float)pixel.X, (float)pixel.Y));
            }
            var geo = Projection.Wgs84.FromMercator(world);
            return new LatLng(geo.Y, geo.X);
        }

        /// <summary>Converts WGS 84 latitude / longitude to a control pixel (DIP) position.</summary>
        public Point LatLngToPixel(LatLng coordinate)
        {
            var world = Projection.Wgs84.ToMercator(coordinate.Longitude, coordinate.Latitude);
            return WorldToPixel(world);
        }

        public Point LatLngToPixel(double latitude, double longitude) => LatLngToPixel(new LatLng(latitude, longitude));

        /// <summary>Legacy helper: pixel position to world coordinates as an Avalonia Point.</summary>
        public Point FromPixel(Point point)
        {
            var world = PixelToWorld(point);
            return new Point(world.X, world.Y);
        }

        #endregion

        #region View Navigation

        private void FitWorldInternal(float width, float height)
        {
            if (WorldBounds.IsEmpty || width <= 1 || height <= 1) return;

            const float margin = 16f;
            double boundsWidth = Math.Max(1e-6, WorldBounds.Width);
            double boundsHeight = Math.Max(1e-6, WorldBounds.Height);
            double availableWidth = Math.Max(10.0, width - margin * 2.0);
            double availableHeight = Math.Max(10.0, height - margin * 2.0);
            double scale = Math.Min(availableWidth / boundsWidth, availableHeight / boundsHeight);

            _metersPerPixel = ClampMetersPerPixel(1.0 / Math.Max(scale, 1e-12));
            _center = new SKPoint(WorldBounds.MidX, WorldBounds.MidY);
            UpdateMatrices(width, height);
        }

        /// <summary>Fits the whole map (all static layers) into the viewport.</summary>
        public void ZoomToWorldBounds()
        {
            bool changed = false;
            lock (_sync)
            {
                if (WorldBounds.IsEmpty) return;
                if (Bounds.Width < 2 || Bounds.Height < 2)
                {
                    _pendingFit = true;
                    changed = true;
                }
                else
                {
                    FitWorldInternal(CurrentWidth(), CurrentHeight());
                    _staticDirty = true;
                    changed = true;
                }
            }
            if (!changed) return;
            InvalidateVisual();
            ViewChanged?.Invoke();
        }

        /// <summary>Fits an arbitrary world-space rectangle into the viewport with a small margin.</summary>
        public void ZoomToRect(SKRect bounds, float marginDip = 16f)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            lock (_sync)
            {
                float w = CurrentWidth();
                float h = CurrentHeight();
                double availableWidth = Math.Max(10.0, w - marginDip * 2.0);
                double availableHeight = Math.Max(10.0, h - marginDip * 2.0);
                double scale = Math.Min(availableWidth / bounds.Width, availableHeight / bounds.Height);

                _metersPerPixel = ClampMetersPerPixel(1.0 / Math.Max(scale, 1e-12));
                _center = new SKPoint(bounds.MidX, bounds.MidY);
                UpdateMatrices(w, h);
                _staticDirty = true;
            }
            InvalidateVisual();
            ViewChanged?.Invoke();
        }

        /// <summary>Zooms around a screen anchor (DIP). factor &gt; 1 zooms in, factor &lt; 1 zooms out.</summary>
        public void ZoomAt(Point anchorPixel, double factor)
        {
            if (factor <= 0 || double.IsNaN(factor) || double.IsInfinity(factor)) return;

            lock (_sync)
            {
                double newMpp = ClampMetersPerPixel(_metersPerPixel / factor);
                if (Math.Abs(newMpp - _metersPerPixel) < 1e-12) return;

                double w = CurrentWidth();
                double h = CurrentHeight();
                double oldMpp = _metersPerPixel;

                double anchorWorldX = _center.X + (anchorPixel.X - w * 0.5) * oldMpp;
                double anchorWorldY = _center.Y - (anchorPixel.Y - h * 0.5) * oldMpp;

                _metersPerPixel = newMpp;
                double newCenterX = anchorWorldX - (anchorPixel.X - w * 0.5) * newMpp;
                double newCenterY = anchorWorldY + (anchorPixel.Y - h * 0.5) * newMpp;
                _center = new SKPoint((float)newCenterX, (float)newCenterY);

                UpdateMatrices((float)w, (float)h);
                _staticDirty = true;
            }

            InvalidateVisual();
            ViewChanged?.Invoke();
        }

        public void ZoomIn() => ZoomAt(new Point(CurrentWidth() * 0.5, CurrentHeight() * 0.5), 1.5);
        public void ZoomOut() => ZoomAt(new Point(CurrentWidth() * 0.5, CurrentHeight() * 0.5), 1.0 / 1.5);

        /// <summary>Pans the map content by a pixel (DIP) delta (drag direction).</summary>
        public void PanByPixels(double dx, double dy)
        {
            if (dx == 0 && dy == 0) return;

            lock (_sync)
            {
                _center = new SKPoint(
                    (float)(_center.X - dx * _metersPerPixel),
                    (float)(_center.Y + dy * _metersPerPixel));
                UpdateMatrices(CurrentWidth(), CurrentHeight());
                _staticDirty = true;
            }

            InvalidateVisual();
            ViewChanged?.Invoke();
        }

        public void SetView(SKPoint centerWorld, double metersPerPixel)
        {
            lock (_sync)
            {
                _metersPerPixel = ClampMetersPerPixel(metersPerPixel);
                _center = centerWorld;
                UpdateMatrices(CurrentWidth(), CurrentHeight());
                _staticDirty = true;
            }
            InvalidateVisual();
            ViewChanged?.Invoke();
        }

        #endregion

        #region Rendering

        public override void Render(DrawingContext context)
        {
            var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            context.Custom(new DrawOperation(this, bounds));
        }

        /// <summary>
        /// Called by <see cref="DrawOperation"/> with the leased Skia canvas.
        /// Rebuilds the static bitmap cache only when dirty, blits it, then draws dynamic layers on top.
        /// </summary>
        internal void RenderSkia(SKCanvas canvas, Rect bounds)
        {
            lock (_sync)
            {
                RenderSkiaCore(canvas, bounds);
            }
        }

        private void RenderSkiaCore(SKCanvas canvas, Rect bounds)
        {
            float w = (float)bounds.Width;
            float h = (float)bounds.Height;
            if (w <= 0 || h <= 0) return;

            if (Math.Abs(w - _renderWidth) > 0.01f || Math.Abs(h - _renderHeight) > 0.01f)
            {
                UpdateMatrices(w, h);
                _staticDirty = true;
            }

            if (_pendingFit && !WorldBounds.IsEmpty)
            {
                _pendingFit = false;
                FitWorldInternal(w, h);
                _staticDirty = true;
            }

            float renderScale = _renderScale <= 0f || float.IsNaN(_renderScale) ? 1f : _renderScale;

            SKMatrix baseMatrix = canvas.TotalMatrix;
            canvas.Save();
            canvas.ClipRect(new SKRect(0f, 0f, w, h));

            if (_staticDirty)
            {
                RebuildStaticCache(w, h, _renderScale);
                _staticDirty = false;
            }

            if (_staticCache != null)
            {
                // The cache already contains the background and every visible static layer.
                canvas.DrawImage(_staticCache, new SKRect(0f, 0f, w, h), _blitPaint);
            }

            // Dynamic layers are always drawn on top of the static cache, in world coordinates.
            if (_dynamicLayers.Count > 0)
            {
                var renderContext = new MapRenderContext(_worldToScreen, baseMatrix, _visibleBounds, _metersPerPixel, _renderScale, MapSettings, false);
                canvas.Save();
                SetWorldMatrix(canvas, baseMatrix);

                for (int i = 0; i < _dynamicLayers.Count; i++)
                {
                    var layer = _dynamicLayers[i];
                    if (!layer.Visible) continue;

                    try
                    {
                        layer.Render(canvas, renderContext);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine("Dynamic layer render error: " + ex);
                    }

                    // Guard against a layer leaving the shared canvas matrix modified.
                    SetWorldMatrix(canvas, baseMatrix);
                }

                canvas.Restore();
            }

            canvas.Restore();
        }

        private void SetWorldMatrix(SKCanvas canvas, SKMatrix baseMatrix)
        {
            canvas.SetMatrix(baseMatrix);
            var world = _worldToScreen;
            canvas.Concat(ref world);
        }

        private void RebuildStaticCache(float width, float height, float renderScale)
        {
            int pixelWidth = Math.Max(1, (int)Math.Ceiling(width * renderScale));
            int pixelHeight = Math.Max(1, (int)Math.Ceiling(height * renderScale));

            var info = new SKImageInfo(pixelWidth, pixelHeight, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info);
            if (surface == null) return;

            var cacheCanvas = surface.Canvas;
            SKColor background = MapColors.ParseAdjusted(MapSettings?.BackgroundColor, MapSettings, new SKColor(0xB1, 0xD9, 0xFF));
            cacheCanvas.Clear(background);

            if (_staticLayers.Count > 0)
            {
                // Screen DIP -> cache pixel matrix, then world -> screen.
                var screenBase = new SKMatrix
                {
                    ScaleX = (float)pixelWidth / width,
                    SkewX = 0f,
                    TransX = 0f,
                    SkewY = 0f,
                    ScaleY = (float)pixelHeight / height,
                    TransY = 0f,
                    Persp0 = 0f,
                    Persp1 = 0f,
                    Persp2 = 1f
                };

                cacheCanvas.Save();
                cacheCanvas.SetMatrix(screenBase);
                var world = _worldToScreen;
                cacheCanvas.Concat(ref world);

                var renderContext = new MapRenderContext(_worldToScreen, screenBase, _visibleBounds, _metersPerPixel, renderScale, MapSettings, true);

                for (int i = 0; i < _staticLayers.Count; i++)
                {
                    var layer = _staticLayers[i];
                    if (!layer.Visible) continue;

                    try
                    {
                        layer.Render(cacheCanvas, renderContext);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"Static layer '{layer.LayerName}' render error: " + ex);
                    }

                    // Reset to world matrix for the next layer.
                    cacheCanvas.SetMatrix(screenBase);
                    var wm = _worldToScreen;
                    cacheCanvas.Concat(ref wm);
                }

                cacheCanvas.Restore();
            }

            var newImage = surface.Snapshot();
            var oldImage = _staticCache;
            _staticCache = newImage;
            oldImage?.Dispose();
        }

        #endregion

        #region Pointer / Input

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            var point = e.GetCurrentPoint(this);

            // Left mouse button starts a pan gesture. Actual panning begins after a tiny
            // movement threshold so ordinary clicks do not nudge the map.
            if (CanDrag && point.Properties.IsLeftButtonPressed)
            {
                _isPointerDown = true;
                _isDragging = false;
                _pointerDownPosition = point.Position;
                _lastPointerPosition = point.Position;
                e.Pointer.Capture(this);
                e.Handled = true;
            }
            Focus();
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var position = e.GetPosition(this);

            if (_isPointerDown && CanDrag)
            {
                if (!_isDragging)
                {
                    double totalDx = position.X - _pointerDownPosition.X;
                    double totalDy = position.Y - _pointerDownPosition.Y;
                    if (totalDx * totalDx + totalDy * totalDy >= DragThresholdPixels * DragThresholdPixels)
                    {
                        // Start panning from the button-down position so no movement is lost.
                        _isDragging = true;
                        _lastPointerPosition = _pointerDownPosition;
                    }
                }

                if (_isDragging)
                {
                    double dx = position.X - _lastPointerPosition.X;
                    double dy = position.Y - _lastPointerPosition.Y;
                    if (dx != 0 || dy != 0)
                    {
                        _lastPointerPosition = position;
                        PanByPixels(dx, dy);
                    }
                }
            }

            try
            {
                CursorMoved?.Invoke(PixelToLatLng(position));
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Cursor conversion failed: " + ex.Message);
            }
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (_isPointerDown || _isDragging)
            {
                EndPanGesture();
                e.Pointer.Capture(null);
            }
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            if (!CanZoom) return;

            double delta = e.Delta.Y;
            if (delta == 0) return;

            // Scroll up (positive delta) zooms in around the cursor position; scroll down zooms out.
            // Clamp large touchpad/high-resolution wheel deltas so a single event cannot jump wildly.
            double steps = Math.Clamp(delta, -5.0, 5.0);
            ZoomAt(e.GetPosition(this), Math.Pow(ZoomWheelStep, steps));
            e.Handled = true;
        }

        private void OnPointerCaptureLost(object sender, PointerCaptureLostEventArgs e)
        {
            EndPanGesture();
        }

        private void EndPanGesture()
        {
            _isPointerDown = false;
            _isDragging = false;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Key == Key.LeftAlt || e.Key == Key.RightAlt) HoldAltKey = true;
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (e.Key == Key.LeftAlt || e.Key == Key.RightAlt) HoldAltKey = false;
        }

        protected override void OnLostFocus(RoutedEventArgs e)
        {
            base.OnLostFocus(e);
            HoldAltKey = false;
        }

        #endregion

        private static SKRect Union(SKRect a, SKRect b)
        {
            return new SKRect(
                Math.Min(a.Left, b.Left),
                Math.Min(a.Top, b.Top),
                Math.Max(a.Right, b.Right),
                Math.Max(a.Bottom, b.Bottom));
        }
    }
}
