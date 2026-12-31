using System;
using System.IO;
using ProjNet.CoordinateSystems;
using ProjNet.CoordinateSystems.Transformations;
using ProjNet.IO.CoordinateSystems;
using SkiaSharp;

namespace SkiaMaps.Shapefiles
{
    /// <summary>
    /// Coordinate conversion between a shapefile's source coordinate system and
    /// Web Mercator (EPSG:3857 - WGS 84 / Pseudo-Mercator), which is the map's world CRS.
    /// Every shapefile owns its own instance so different .prj files never interfere.
    /// </summary>
    public sealed class Projection
    {
        // Web Mercator valid latitude range.
        public const double MaxMercatorLatitude = 85.05112878;
        public const double MaxMercatorX = 20037508.342789244;
        public const double MaxMercatorY = 20037508.342789244;

        private readonly MathTransform _forward;  // source -> Web Mercator
        private readonly MathTransform _inverse;  // Web Mercator -> source
        private readonly bool _isWebMercator;
        private readonly bool _isGeographic;

        public string SourceName { get; }

        /// <summary>WGS 84 lon/lat -> Web Mercator shared projection used by the map control.</summary>
        public static Projection Wgs84 { get; } = new Projection(null);

        public Projection(string prjFilePath)
        {
            CoordinateSystem source = null;
            if (!string.IsNullOrWhiteSpace(prjFilePath) && File.Exists(prjFilePath))
            {
                try
                {
                    var wkt = File.ReadAllText(prjFilePath);
                    source = CoordinateSystemWktReader.Parse(wkt) as CoordinateSystem;
                }
                catch
                {
                    source = null;
                }
            }

            if (source == null)
            {
                source = GeographicCoordinateSystem.WGS84;
                SourceName = "WGS 84 (default)";
            }
            else
            {
                SourceName = source.Name ?? "Unknown";
            }

            if (IsWebMercator(source))
            {
                _isWebMercator = true;
                return;
            }

            _isGeographic = source is GeographicCoordinateSystem;
            var factory = new CoordinateTransformationFactory();
            _forward = factory.CreateFromCoordinateSystems(source, ProjectedCoordinateSystem.WebMercator).MathTransform;
            _inverse = factory.CreateFromCoordinateSystems(ProjectedCoordinateSystem.WebMercator, source).MathTransform;
        }

        private static bool IsWebMercator(CoordinateSystem cs)
        {
            var name = (cs.Name ?? string.Empty) + " " + (cs.Authority ?? string.Empty) + " " + cs.AuthorityCode;
            return name.IndexOf("Pseudo-Mercator", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Web_Mercator", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Web Mercator", StringComparison.OrdinalIgnoreCase) >= 0
                || (string.Equals(cs.Authority, "EPSG", StringComparison.OrdinalIgnoreCase) && cs.AuthorityCode == 3857)
                || string.Equals(cs.Authority, "3857", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Projects a source coordinate (x = lon/easting, y = lat/northing) into Web Mercator world units (metres).</summary>
        public SKPoint ToMercator(double x, double y)
        {
            if (_isWebMercator)
                return new SKPoint((float)x, (float)y);

            if (_isGeographic)
            {
                if (y > MaxMercatorLatitude) y = MaxMercatorLatitude;
                else if (y < -MaxMercatorLatitude) y = -MaxMercatorLatitude;
            }

            var (mx, my) = _forward.Transform(x, y);
            return new SKPoint((float)mx, (float)my);
        }

        /// <summary>Inverse of <see cref="ToMercator"/>: Web Mercator world units back to source coordinates.</summary>
        public SKPoint FromMercator(SKPoint mercator)
        {
            if (_isWebMercator)
                return mercator;

            var (sx, sy) = _inverse.Transform(mercator.X, mercator.Y);
            return new SKPoint((float)sx, (float)sy);
        }

        /// <summary>Returns a world Y coordinate clamped to the valid Web Mercator range.</summary>
        public static float ClampWorldY(float y)
        {
            if (y > MaxMercatorY) return (float)MaxMercatorY;
            if (y < -MaxMercatorY) return (float)-MaxMercatorY;
            return y;
        }
    }
}
