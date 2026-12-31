using System;
using System.Collections.Generic;
using System.IO;
using SkiaSharp;
using SkiaMaps.Maps;

namespace SkiaMaps.Shapefiles
{
    public enum ShapeType
    {
        Null = 0,
        Point = 1,
        PolyLine = 3,
        Polygon = 5,
        Multipoint = 8,
        PointZ = 11,
        PolyLineZ = 13,
        PolygonZ = 15,
        MultiPointZ = 18,
        PointM = 21,
        PolyLineM = 23,
        PolygonM = 25,
        MultiPointM = 28,
        MultiPatch = 31
    }

    /// <summary>
    /// One ring (polygon) or path (polyline) with pre-computed level-of-detail point arrays.
    /// Lods[0] is the full-resolution geometry; higher indices are progressively simplified
    /// with Douglas-Peucker tolerances taken from <see cref="LodLevels.Tolerances"/>.
    /// </summary>
    public sealed class ShapeFilePart
    {
        public SKPoint[][] Lods;
        public SKRect Bounds;
        public bool IsHole;
        public SKPoint[] Points => Lods[0];

        public static ShapeFilePart Create(SKPoint[] points, bool isRing)
        {
            var tolerances = LodLevels.Tolerances;
            var lods = new SKPoint[tolerances.Length][];
            lods[0] = points;

            var previous = points;
            int minPoints = isRing ? 3 : 2;

            for (int band = 1; band < tolerances.Length; band++)
            {
                if (previous.Length <= minPoints)
                {
                    lods[band] = previous;
                    continue;
                }

                var simplified = DouglasPeucker.Simplify(previous, tolerances[band]);
                if (simplified.Length < minPoints)
                {
                    // Never let a ring/line collapse into an invalid shape at a coarser LOD.
                    simplified = previous;
                }
                lods[band] = simplified;
                previous = simplified;
            }

            return new ShapeFilePart { Lods = lods };
        }
    }

    /// <summary>Level-of-detail bands shared by all shapefile layers.</summary>
    public static class LodLevels
    {
        /// <summary>Simplification tolerances in Web-Mercator metres (index 0 = no simplification).</summary>
        public static readonly double[] Tolerances = { 0, 500, 2000, 8000, 32000, 128000 };

        /// <summary>How many screen pixels of deviation are allowed when choosing a LOD band.</summary>
        public const double SimplifyPixels = 1.5;

        public static int SelectBand(double desiredTolerance)
        {
            int band = 0;
            for (int i = 1; i < Tolerances.Length; i++)
            {
                if (Tolerances[i] <= desiredTolerance) band = i;
                else break;
            }
            return band;
        }
    }

    /// <summary>A single shape (point, polygon or polyline) plus its spatial bounds.</summary>
    public sealed class ShapeFeature : ISpatialItem
    {
        public int RecordIndex { get; init; }
        public SKRect Bounds { get; init; }
        public bool IsPoint { get; init; }
        public SKPoint Point { get; init; }
        public ShapeFilePart[] Parts { get; init; }
        public SKPoint LabelPoint { get; init; }
    }

    /// <summary>
    /// Loads an ESRI shapefile (.shp + .dbf + .prj) into Web Mercator world coordinates.
    /// Each instance owns its own <see cref="Projection"/>.
    /// </summary>
    public sealed class Shapefile
    {
        public bool Valid { get; private set; }
        public string ErrorMessage { get; private set; }
        public string FilePath { get; private set; }
        public string Name { get; private set; }
        public ShapeType ShapeType { get; private set; }
        public SKRect BoundingBox { get; private set; }
        public ShapeFeature[] Features { get; private set; } = Array.Empty<ShapeFeature>();
        public ShapefileData DataTable { get; private set; } = ShapefileData.Empty;
        public IReadOnlyList<string> Columns => DataTable.Columns;
        public long TotalPoints { get; private set; }
        public long TotalParts { get; private set; }
        public string ProjectionName { get; private set; }

        public bool IsPoint => (int)ShapeType == 1 || (int)ShapeType == 11 || (int)ShapeType == 21;
        public bool IsPolyLine => (int)ShapeType == 3 || (int)ShapeType == 13 || (int)ShapeType == 23;
        public bool IsPolygon => (int)ShapeType == 5 || (int)ShapeType == 15 || (int)ShapeType == 25;

        public Shapefile(string fileName)
        {
            FilePath = fileName;
            Name = Path.GetFileNameWithoutExtension(fileName);
            try
            {
                LoadInternal(fileName);
            }
            catch (Exception ex)
            {
                Valid = false;
                ErrorMessage = ex.Message;
            }
        }

        private void LoadInternal(string fileName)
        {
            DataTable = DataReader.ReadFile(Path.ChangeExtension(fileName, ".dbf"));

            var projection = new Projection(Path.ChangeExtension(fileName, ".prj"));
            ProjectionName = projection.SourceName;

            using var stream = new FileStream(fileName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
            using var reader = new BinaryReader(stream);

            if (stream.Length < 100)
            {
                ErrorMessage = "File is too small to be a shapefile.";
                return;
            }

            int fileCode = ReadBigEndianInt32(reader);
            if (fileCode != 9994)
            {
                ErrorMessage = "Invalid shapefile header.";
                return;
            }

            stream.Position = 28;
            int version = reader.ReadInt32();
            if (version != 1000)
            {
                ErrorMessage = "Unsupported shapefile version.";
                return;
            }

            ShapeType = (ShapeType)reader.ReadInt32();
            bool isPoint = IsPoint, isPolygon = IsPolygon, isPolyline = IsPolyLine;
            if (!isPoint && !isPolygon && !isPolyline)
            {
                ErrorMessage = $"Unsupported shape type: {ShapeType}.";
                ShapeType = ShapeType.Null;
                return;
            }

            stream.Position = 100;
            var features = new List<ShapeFeature>(Math.Max(16, DataTable.Records));
            int recordIndex = 0;
            long totalPoints = 0;
            long totalParts = 0;

            while (stream.Position + 8 <= stream.Length)
            {
                int recordNumber = ReadBigEndianInt32(reader);
                int contentWords = ReadBigEndianInt32(reader);
                if (contentWords < 0) break;

                long nextPosition = stream.Position + (long)contentWords * 2;
                if (nextPosition > stream.Length) nextPosition = stream.Length;

                if (contentWords >= 2)
                {
                    int recordShapeType = reader.ReadInt32();
                    ShapeFeature feature = null;

                    if (isPoint && (recordShapeType == 1 || recordShapeType == 11 || recordShapeType == 21))
                    {
                        feature = ReadPoint(reader, projection, recordIndex);
                    }
                    else if ((isPolygon || isPolyline) &&
                             (recordShapeType == 3 || recordShapeType == 5 || recordShapeType == 13 ||
                              recordShapeType == 15 || recordShapeType == 23 || recordShapeType == 25))
                    {
                        feature = ReadPoly(reader, projection, recordIndex, isPolygon, out int partCount, out int pointCount);
                        totalParts += partCount;
                        totalPoints += pointCount;
                    }

                    if (feature != null) features.Add(feature);
                }

                stream.Position = nextPosition;
                recordIndex++;
            }

            if (features.Count == 0)
            {
                ErrorMessage = "No supported shapes found.";
                return;
            }

            Features = features.ToArray();
            TotalPoints = totalPoints;
            TotalParts = totalParts;

            // Overall bounding box (normalized).
            SKRect first = Features[0].Bounds;
            float minX = first.Left, minY = first.Top, maxX = first.Right, maxY = first.Bottom;
            for (int i = 1; i < Features.Length; i++)
            {
                var b = Features[i].Bounds;
                if (b.Left < minX) minX = b.Left;
                if (b.Top < minY) minY = b.Top;
                if (b.Right > maxX) maxX = b.Right;
                if (b.Bottom > maxY) maxY = b.Bottom;
            }
            BoundingBox = new SKRect(minX, minY, maxX, maxY);
            Valid = true;
        }

        private static ShapeFeature ReadPoint(BinaryReader reader, Projection projection, int recordIndex)
        {
            double x = reader.ReadDouble();
            double y = reader.ReadDouble();
            var p = projection.ToMercator(x, y);
            return new ShapeFeature
            {
                RecordIndex = recordIndex,
                IsPoint = true,
                Point = p,
                LabelPoint = p,
                Bounds = new SKRect(p.X - 1f, p.Y - 1f, p.X + 1f, p.Y + 1f)
            };
        }

        private static ShapeFeature ReadPoly(BinaryReader reader, Projection projection, int recordIndex, bool isPolygon, out int partCount, out int pointCount)
        {
            partCount = 0;
            pointCount = 0;

            // Skip the per-record bounding box (source units); we compute bounds from the projected points.
            reader.ReadDouble();
            reader.ReadDouble();
            reader.ReadDouble();
            reader.ReadDouble();

            int numParts = reader.ReadInt32();
            int numPoints = reader.ReadInt32();
            if (numParts <= 0 || numPoints <= 0) return null;
            if (numParts > numPoints + 1 || numPoints > 50_000_000) return null;

            var partStarts = new int[numParts];
            for (int i = 0; i < numParts; i++) partStarts[i] = reader.ReadInt32();

            var parts = new List<ShapeFilePart>(numParts);
            float fMinX = float.MaxValue, fMinY = float.MaxValue, fMaxX = float.MinValue, fMaxY = float.MinValue;
            int largestPart = 0;
            double largestPartArea = -1;

            for (int j = 0; j < numParts; j++)
            {
                int start = partStarts[j];
                int end = j + 1 < numParts ? partStarts[j + 1] : numPoints;
                if (start < 0) start = 0;
                if (end > numPoints) end = numPoints;
                int count = end - start;
                if (count <= 0) continue;

                var points = new SKPoint[count];
                float pMinX = float.MaxValue, pMinY = float.MaxValue, pMaxX = float.MinValue, pMaxY = float.MinValue;

                for (int k = 0; k < count; k++)
                {
                    double x = reader.ReadDouble();
                    double y = reader.ReadDouble();
                    var p = projection.ToMercator(x, y);
                    points[k] = p;
                    if (p.X < pMinX) pMinX = p.X;
                    if (p.Y < pMinY) pMinY = p.Y;
                    if (p.X > pMaxX) pMaxX = p.X;
                    if (p.Y > pMaxY) pMaxY = p.Y;
                }

                var part = ShapeFilePart.Create(points, isPolygon);
                part.Bounds = new SKRect(pMinX, pMinY, pMaxX, pMaxY);
                if (isPolygon) part.IsHole = IsRingHole(points);

                if (pMinX < fMinX) fMinX = pMinX;
                if (pMinY < fMinY) fMinY = pMinY;
                if (pMaxX > fMaxX) fMaxX = pMaxX;
                if (pMaxY > fMaxY) fMaxY = pMaxY;

                double area = (double)(pMaxX - pMinX) * (pMaxY - pMinY);
                if (area > largestPartArea)
                {
                    largestPartArea = area;
                    largestPart = parts.Count;
                }

                parts.Add(part);
            }

            partCount = parts.Count;
            if (parts.Count == 0) return null;

            var partArray = parts.ToArray();
            pointCount = 0;
            for (int i = 0; i < partArray.Length; i++) pointCount += partArray[i].Points.Length;

            var bounds = new SKRect(fMinX, fMinY, fMaxX, fMaxY);
            var labelPoint = ComputeLabelPoint(partArray[Math.Min(largestPart, partArray.Length - 1)], isPolygon);

            return new ShapeFeature
            {
                RecordIndex = recordIndex,
                IsPoint = false,
                Bounds = bounds,
                Parts = partArray,
                LabelPoint = labelPoint
            };
        }

        private static bool IsRingHole(SKPoint[] points)
        {
            // Positive signed area (counter-clockwise) means a hole in ESRI shapefiles.
            double area = 0;
            int count = points.Length;
            if (count < 3) return false;
            for (int i = 0, j = count - 1; i < count; j = i++)
                area += (double)points[j].X * points[i].Y - (double)points[i].X * points[j].Y;
            return area > 0;
        }

        private static SKPoint ComputeLabelPoint(ShapeFilePart part, bool isPolygon)
        {
            var pts = part.Points;
            if (pts == null || pts.Length == 0)
                return new SKPoint(part.Bounds.MidX, part.Bounds.MidY);

            if (isPolygon && pts.Length >= 3)
            {
                // Area-weighted polygon centroid; falls back to the bounds centre for degenerate rings.
                double area = 0, cx = 0, cy = 0;
                int n = pts.Length;
                for (int i = 0; i < n; i++)
                {
                    var a = pts[i];
                    var b = pts[(i + 1) % n];
                    double cross = (double)a.X * b.Y - (double)b.X * a.Y;
                    area += cross;
                    cx += ((double)a.X + b.X) * cross;
                    cy += ((double)a.Y + b.Y) * cross;
                }

                if (Math.Abs(area) > 1e-3)
                {
                    cx /= 3.0 * area;
                    cy /= 3.0 * area;
                    if (cx >= part.Bounds.Left && cx <= part.Bounds.Right && cy >= part.Bounds.Top && cy <= part.Bounds.Bottom)
                        return new SKPoint((float)cx, (float)cy);
                }
                return new SKPoint(part.Bounds.MidX, part.Bounds.MidY);
            }

            // Polyline: the middle vertex is a good label anchor.
            return pts[pts.Length / 2];
        }

        private static int ReadBigEndianInt32(BinaryReader reader)
        {
            var b = reader.ReadBytes(4);
            if (b.Length < 4) return -1;
            return (b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3];
        }

        /// <summary>
        /// Picks a sensible default text column for labels: prefers common name columns among
        /// character fields, then falls back to the first character field.
        /// </summary>
        public string GetDefaultLabelField()
        {
            if (DataTable == null || DataTable.IsEmpty) return string.Empty;

            string[] preferred = { "NAME", "NAME_EN", "NAME_1", "CLNAME", "TEXT", "FEATURECLA", "TYPE", "CALLSIGN" };
            var columns = DataTable.Columns;
            var types = DataTable.FieldTypes;

            string best = null;
            int bestRank = int.MaxValue;
            for (int i = 0; i < columns.Length; i++)
            {
                bool isText = types == null || i >= types.Length || types[i] == 'C' || types[i] == 'M';
                if (!isText || string.IsNullOrWhiteSpace(columns[i])) continue;

                for (int r = 0; r < preferred.Length; r++)
                {
                    if (string.Equals(columns[i], preferred[r], StringComparison.OrdinalIgnoreCase) && r < bestRank)
                    {
                        bestRank = r;
                        best = columns[i];
                    }
                }
            }

            if (best != null) return best;

            for (int i = 0; i < columns.Length; i++)
                if ((types == null || i >= types.Length || types[i] == 'C') && !string.IsNullOrWhiteSpace(columns[i]))
                    return columns[i];

            return string.Empty;
        }

        /// <summary>Returns one label per DBF record for the given column, or null if the column does not exist.</summary>
        public string[] GetLabels(string columnName)
        {
            if (DataTable == null || DataTable.IsEmpty || string.IsNullOrWhiteSpace(columnName)) return null;
            int column = DataTable.IndexOf(columnName);
            if (column < 0) return null;

            int count = DataTable.Records;
            var labels = new string[count];
            for (int i = 0; i < count; i++)
                labels[i] = DataTable[i, column];
            return labels;
        }
    }
}
