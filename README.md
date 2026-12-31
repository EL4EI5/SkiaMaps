# SkiaMaps

**A high-performance ESRI Shapefile renderer for [Avalonia UI](https://avaloniaui.net/), built on SkiaSharp.**

[![Avalonia](https://img.shields.io/badge/Avalonia-11.3-8B44AC)](https://avaloniaui.net/)
[![.NET](https://img.shields.io/badge/.NET-9.0-512BD4)](https://dotnet.microsoft.com/)
[![SkiaSharp](https://img.shields.io/badge/SkiaSharp-rendering-1E90FF)](https://github.com/mono/SkiaSharp)
[![License](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

SkiaMaps is a reusable map control and desktop viewer for ESRI shapefiles. Drop shapefile folders into a `Maps` directory and it loads them in parallel, projects every layer from its own `.prj` into Web Mercator, indexes and simplifies the geometry, and renders it through SkiaSharp — with a cached static bitmap for the base layers and a per-frame pass for anything dynamic.

It is a general-purpose control: the data is yours, the projection is read from the data, and dynamic content plugs in through a small `MapLayer` API. A built-in `AirTargetsLayer` (simulated aircraft) is included only as a working example of a dynamic layer.

## Features

- **ESRI shapefiles** — reads `.shp`, `.dbf` and `.prj` directly. Supports points, polylines and polygons (including Z/M variants). `.shx` is not required.
- **Per-layer projection** — each shapefile's `.prj` is parsed with [ProjNET](https://github.com/NetTopologySuite/ProjNet4GeoAPI) and transformed into Web Mercator (EPSG:3857). Layers with different source coordinate systems can be shown together; a missing `.prj` defaults to WGS 84.
- **Level of detail** — geometry is simplified at load time with Douglas–Peucker into six LOD bands (500 m to 128 km tolerance in Web Mercator metres); each frame picks the coarsest band that stays within ~1.5 px of error.
- **Viewport culling** — every layer has its own quadtree spatial index, so only features intersecting the view are submitted for drawing.
- **Cached static layers** — all static layers are drawn once into a single `SKImage` cache and blitted while panning/zooming; the cache is rebuilt only on view, size or settings changes.
- **Dynamic layers** — anything that moves draws on top every frame. `MapControl` ticks a 1 s timer for dynamic layers; the bundled `AirTargetsLayer` demo moves 28 simulated targets and shows the minimal `MapLayer` implementation.
- **Labels** — optional per-layer DBF label column, drawn with a halo, using the global font family/size and text/background colors.
- **Interactive** — drag to pan, mouse wheel to zoom around the cursor (1.25× per notch), zoom range 0.25 m/px to 250 km/px. Status bar shows cursor lat/lon, zoom and visible/total layers.
- **Live settings** — a settings window edits global map appearance and per-layer style; every change applies immediately and is saved automatically.
- **Self-healing config** — `maps.config.json` is reconciled against the folders on disk on every load: new folders receive default palette colors, entries for removed folders are dropped, invalid values are normalized.
- **Thread-safe rendering** — Avalonia renders through `ICustomDrawOperation` on its render thread while layers settings are edited on the UI thread; shared render state is synchronized.

## Requirements

- **.NET 9 SDK**
- Windows, Linux or macOS (Avalonia desktop)

## Getting started

```powershell
git clone https://github.com/EL4EI5/SkiaMaps.git
cd SkiaMaps
dotnet run --project SkiaMaps
```

On first run with no map data the app still starts; it shows the built-in demo dynamic layer over an empty world.

### Adding map data

Put shapefile folders under the `Maps` directory next to the executable (`SkiaMaps/bin/<Configuration>/net9.0/Maps/`):

```
Maps/
  Airports/
    Airports.shp
    Airports.dbf
    Airports.prj
  Roads/
    Roads.shp
    Roads.dbf
    Roads.prj
```

- **One folder = one layer.** The first `.shp` inside the folder (alphabetically) is loaded together with the matching `.dbf` and `.prj` from the same folder.
- **`Maps` resolution.** `MapControl.DataPath` defaults to `Maps` relative to the application base directory. If that folder does not exist, the loader also checks ancestor directories for a `Maps` or `bin/Maps` folder, so data can live at the repository root if you prefer.
- **New folders are picked up automatically.** `maps.config.json` is created inside the `Maps` root and kept in sync; missing layers get default styles from a built-in 24-color palette. Folders without a valid shapefile are skipped and reported in the status bar.
- **Map data is not part of this repository.** `.gitignore` excludes `Maps/` and shapefile sidecar extensions.

## Controls

| Input | Action |
|---|---|
| Left-drag on the map | Pan (a small movement threshold distinguishes clicks from drags) |
| Mouse wheel | Zoom in/out around the cursor |
| **Layer Settings…** | Open the live settings window (global map settings + per-layer settings) |
| **Zoom In** / **Zoom Out** | Zoom around the view center |
| **Fit World** | Fit the world bounds |

Zoom is clamped between 0.25 m/px and 250 000 m/px; the status bar shows zoom as m/px or km/px.

## Configuration

All settings live in `Maps/maps.config.json`, created on first run and saved automatically. Example:

```json
{
  "mapSettings": {
    "fontFamily": "Segoe UI",
    "fontSize": 12,
    "brightness": 0,
    "contrast": 1,
    "textColor": "#1F2937",
    "backgroundColor": "#B1D9FF"
  },
  "layers": [
    {
      "kind": "Shapefile",
      "layerName": "Airports",
      "folderName": "Airports",
      "layerIndex": 0,
      "showLayer": true,
      "showLabel": true,
      "labelField": "name",
      "fillColor": "#FFFFFF",
      "borderColor": "#000000",
      "thickness": 1
    },
    {
      "kind": "AirTargets",
      "layerName": "Air Targets",
      "folderName": "",
      "layerIndex": 1,
      "showLayer": true,
      "showLabel": true,
      "labelField": "",
      "fillColor": "#FFFFFF",
      "borderColor": "#000000",
      "thickness": 1
    }
  ]
}
```

| Field | Meaning |
|---|---|
| `mapSettings.fontFamily`, `fontSize` | Label font and size |
| `mapSettings.brightness` (−1…1), `contrast` (0…2) | Global color adjustment applied on top of every layer color |
| `mapSettings.textColor`, `backgroundColor` | Label fill and halo colors |
| `layers[].kind` | `Shapefile` or `AirTargets` (dynamic demo layer) |
| `layers[].layerName`, `folderName` | Display name and folder inside `Maps` |
| `layers[].layerIndex` | Draw order, lower values are drawn first |
| `layers[].showLayer`, `showLabel`, `labelField` | Visibility, label toggle and DBF label column |
| `layers[].fillColor`, `borderColor`, `thickness` | Style (fill, border and stroke width in DIP) |

The **Air Targets** entry is always kept as the built-in dynamic layer; set `showLayer` to `false` to hide it. Everything in this file is also editable live in the settings window.

## Architecture

| Path | Role |
|---|---|
| `UI/MapControl.cs` | The Avalonia `Control`: map loading, Web Mercator ↔ screen math, pan/zoom input, static bitmap cache, dynamic render timer, public API |
| `UI/MapLayer.cs` | `MapLayer` base class and `MapRenderContext` — the single rendering abstraction |
| `UI/ShapeLayer.cs` | Renders one shapefile: quadtree query, LOD selection, batched `SKPath`, labels |
| `UI/AirTargetsLayer.cs` | Built-in dynamic demo layer (28 simulated aircraft, 1 s tick) |
| `UI/QuadTree.cs` | Static 2D spatial index used for viewport culling |
| `UI/DouglasPeucker.cs` | Polyline simplification used to build the LOD bands |
| `UI/DrawOperation.cs` | `ICustomDrawOperation` that gives layers direct `SKCanvas` access in Avalonia's renderer |
| `UI/LayerSettings.cs` | `MapSettings` / `LayerSettings` / `MapsConfig` models and color parsing/adjustment |
| `Shapefiles/Shapefile.cs` | `.shp` reader, features/parts, LOD bands, label lookup |
| `Shapefiles/DataReader.cs` | DBF attribute reader |
| `Shapefiles/Projection.cs` | `.prj` WKT parsing and coordinate transforms to/from Web Mercator |
| `Services/MapsConfigService.cs` | Folder discovery metadata, config load/reconcile/save |
| `ViewModels/` | Settings window view models (compiled bindings) |
| `LayerSettingsWindow.axaml` | Settings window UI |

### Public API sketch

`MapControl` is the entry point:

- `LoadMapAsync()` — loads all folders, reconciles config, creates layers and fits the world (called automatically on first load).
- `ZoomIn()`, `ZoomOut()`, `ZoomToWorldBounds()`, `ZoomAt(Point pixel, double factor)`.
- `PixelToLatLng(Point)`, world/screen conversions, `MetersPerPixel`, `Center`, `VisibleBounds`, `Layers`.
- Events: `MapLoaded`, `StatusChanged`, `CursorMoved`, `ViewChanged`.

### Writing a dynamic layer

Subclass `MapLayer`, return `false` from `IsStatic`, and draw in `Render`:

```csharp
public sealed class MyDynamicLayer : MapLayer
{
    public MyDynamicLayer(MapControl owner, LayerSettings settings) : base(owner, settings) { }

    public override bool IsStatic => false;

    public override void Update(double deltaSeconds)
    {
        // Called once per second for dynamic layers: advance your state here.
    }

    public override void Render(SKCanvas canvas, in MapRenderContext context)
    {
        // On entry the canvas matrix maps world metres (Web Mercator) to the target.
        // Draw in world space, or Save() and switch to context.ScreenBaseMatrix for screen-space
        // symbols, mapping points through context.WorldToScreen. Restore the canvas state before returning.
        int save = canvas.Save();
        canvas.SetMatrix(context.ScreenBaseMatrix);
        SKPoint screen = context.WorldToScreen.MapPoint(worldPoint);
        canvas.DrawCircle(screen, 5f, paint);
        canvas.RestoreToCount(save);
    }
}
```

Register your layer in `MapControl.LoadMapAsync()` next to `ShapeLayer`/`AirTargetsLayer`, or manage it yourself and call `InvalidateVisual()` when its state changes.

## Performance notes

- **Static layers are cached.** Shapefile layers are drawn into one offscreen `SKImage`; panning, zooming and the 1 s dynamic tick only blit that image and redraw the dynamic pass.
- **Geometry is indexed and simplified.** Each layer's quadtree prunes off-screen features, and the LOD band selection keeps vertex counts low at world/regional zoom.
- **Draw calls are batched.** All visible polygons or polylines of a layer are appended to one `SKPath` and drawn with a single fill and a single stroke call.
- **Parallel loading.** Folders are read in parallel (up to 8 workers).
- **Direct Skia access.** Rendering bypasses Avalonia's retained-mode scene graph through `ICustomDrawOperation`.

## License

[MIT](LICENSE) © 2026 Mohamed El-Sheikh

Third-party packages: [Avalonia](https://github.com/AvaloniaUI/Avalonia) (MIT), [SkiaSharp](https://github.com/mono/SkiaSharp) (MIT), [ProjNET](https://github.com/NetTopologySuite/ProjNet4GeoAPI) (MIT).
