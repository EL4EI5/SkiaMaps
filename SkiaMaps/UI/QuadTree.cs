using System.Collections.Generic;
using SkiaSharp;

namespace SkiaMaps.Maps
{
    /// <summary>An item that can be indexed spatially by its world-space bounds.</summary>
    public interface ISpatialItem
    {
        SKRect Bounds { get; }
    }

    /// <summary>
    /// Static 2D quad tree used for viewport culling. Items that straddle a child
    /// boundary stay in the parent node, so a query never returns the same item twice.
    /// </summary>
    public sealed class QuadTree<T> where T : class, ISpatialItem
    {
        private const int MaxItemsPerNode = 24;
        private const int MaxDepth = 12;

        private sealed class Node
        {
            public SKRect Bounds;
            public List<T> Items = new List<T>(MaxItemsPerNode);
            public Node[] Children;
        }

        private readonly Node _root;

        public QuadTree(SKRect bounds)
        {
            _root = new Node { Bounds = Normalize(bounds) };
        }

        public void Insert(IEnumerable<T> items)
        {
            foreach (var item in items)
                if (item != null) Insert(_root, item, 0);
        }

        private void Insert(Node node, T item, int depth)
        {
            if (!Intersects(node.Bounds, item.Bounds)) return;

            if (node.Children != null)
            {
                int childIndex = GetContainingChild(node, item.Bounds);
                if (childIndex >= 0)
                {
                    Insert(node.Children[childIndex], item, depth + 1);
                    return;
                }
                node.Items.Add(item);
                return;
            }

            node.Items.Add(item);
            if (node.Items.Count > MaxItemsPerNode && depth < MaxDepth)
                Subdivide(node, depth);
        }

        private static int GetContainingChild(Node node, SKRect bounds)
        {
            var children = node.Children;
            for (int i = 0; i < children.Length; i++)
            {
                var c = children[i].Bounds;
                if (bounds.Left >= c.Left && bounds.Right <= c.Right && bounds.Top >= c.Top && bounds.Bottom <= c.Bottom)
                    return i;
            }
            return -1;
        }

        private void Subdivide(Node node, int depth)
        {
            float midX = (node.Bounds.Left + node.Bounds.Right) * 0.5f;
            float midY = (node.Bounds.Top + node.Bounds.Bottom) * 0.5f;

            node.Children = new[]
            {
                new Node { Bounds = new SKRect(node.Bounds.Left, node.Bounds.Top, midX, midY) },
                new Node { Bounds = new SKRect(midX, node.Bounds.Top, node.Bounds.Right, midY) },
                new Node { Bounds = new SKRect(node.Bounds.Left, midY, midX, node.Bounds.Bottom) },
                new Node { Bounds = new SKRect(midX, midY, node.Bounds.Right, node.Bounds.Bottom) }
            };

            var existing = node.Items;
            node.Items = new List<T>(MaxItemsPerNode);
            for (int i = 0; i < existing.Count; i++)
            {
                var item = existing[i];
                int childIndex = GetContainingChild(node, item.Bounds);
                if (childIndex >= 0) Insert(node.Children[childIndex], item, depth + 1);
                else node.Items.Add(item);
            }
        }

        /// <summary>Appends every item intersecting <paramref name="view"/> to <paramref name="result"/>.</summary>
        public void Query(SKRect view, List<T> result)
        {
            Query(_root, Normalize(view), result);
        }

        private static void Query(Node node, SKRect view, List<T> result)
        {
            if (!Intersects(node.Bounds, view)) return;

            var items = node.Items;
            for (int i = 0; i < items.Count; i++)
            {
                if (Intersects(items[i].Bounds, view))
                    result.Add(items[i]);
            }

            var children = node.Children;
            if (children != null)
            {
                for (int i = 0; i < children.Length; i++)
                    Query(children[i], view, result);
            }
        }

        private static SKRect Normalize(SKRect r)
        {
            float l = r.Left < r.Right ? r.Left : r.Right;
            float rt = r.Left < r.Right ? r.Right : r.Left;
            float t = r.Top < r.Bottom ? r.Top : r.Bottom;
            float b = r.Top < r.Bottom ? r.Bottom : r.Top;
            return new SKRect(l, t, rt, b);
        }

        private static bool Intersects(SKRect a, SKRect b)
        {
            return a.Left < b.Right && a.Right > b.Left && a.Top < b.Bottom && a.Bottom > b.Top;
        }
    }
}
