using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;

namespace SkiaMaps.Maps
{
    /// <summary>
    /// Bridges Avalonia's render pipeline to SkiaSharp: MapControl does all drawing through the
    /// leased SKCanvas inside <see cref="Render"/>.
    /// </summary>
    internal sealed class DrawOperation : ICustomDrawOperation
    {
        private readonly MapControl _owner;

        public Rect Bounds { get; }

        public DrawOperation(MapControl owner, Rect bounds)
        {
            _owner = owner;
            Bounds = bounds;
        }

        public void Render(ImmediateDrawingContext context)
        {
            var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (leaseFeature == null) return;

            using var lease = leaseFeature.Lease();
            if (lease == null) return;

            try
            {
                _owner.RenderSkia(lease.SkCanvas, Bounds);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("MapControl render error: " + ex);
            }
        }

        // The custom Skia drawing covers the whole control (background + map), so it must
        // report hits; otherwise Avalonia treats the MapControl as non-interactive and
        // pointer pressed/moved/released/wheel events never reach it.
        public bool HitTest(Point point) => Bounds.Contains(point);

        public bool Equals(ICustomDrawOperation other) => false;

        public void Dispose()
        {
        }
    }
}
