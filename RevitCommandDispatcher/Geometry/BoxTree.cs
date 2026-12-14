using System;
using System.Collections.Generic;

namespace RevitCommandDispatcher.Geometry
{
    /// <summary>
    /// Static bounding-volume hierarchy: finds items whose boxes overlap a query box
    /// without testing every pair. Built once, then queried read-only.
    /// </summary>
    public sealed class BoxTree<T>
    {
        private const int LeafSize = 8;

        private readonly T[] _items;
        private readonly Box3[] _boxes;
        private readonly Node _root;

        public BoxTree(IReadOnlyList<T> items, Func<T, Box3> boxOf)
        {
            _items = new T[items.Count];
            _boxes = new Box3[items.Count];
            for (var i = 0; i < items.Count; i++)
            {
                _items[i] = items[i];
                _boxes[i] = boxOf(items[i]);
            }

            if (_items.Length > 0)
                _root = Build(0, _items.Length);
        }

        public void Query(Box3 search, Action<T> visit)
        {
            if (_root != null)
                Visit(_root, search, visit);
        }

        private void Visit(Node node, Box3 search, Action<T> visit)
        {
            if (!node.Bounds.Overlaps(search))
                return;

            if (node.Left != null)
            {
                Visit(node.Left, search, visit);
                Visit(node.Right, search, visit);
                return;
            }

            for (var i = node.Start; i < node.Start + node.Count; i++)
            {
                if (_boxes[i].Overlaps(search))
                    visit(_items[i]);
            }
        }

        private Node Build(int start, int count)
        {
            var bounds = _boxes[start];
            for (var i = start + 1; i < start + count; i++)
                bounds = bounds.Union(_boxes[i]);

            var node = new Node { Bounds = bounds, Start = start, Count = count };
            if (count <= LeafSize)
                return node;

            var axis = bounds.LongestAxis();
            var keys = new double[count];
            for (var i = 0; i < count; i++)
                keys[i] = _boxes[start + i].Center(axis);

            // Sort boxes and items together by their center along the longest axis.
            var order = new int[count];
            for (var i = 0; i < count; i++)
                order[i] = i;
            Array.Sort(keys, order);

            var items = new T[count];
            var boxes = new Box3[count];
            for (var i = 0; i < count; i++)
            {
                items[i] = _items[start + order[i]];
                boxes[i] = _boxes[start + order[i]];
            }

            Array.Copy(items, 0, _items, start, count);
            Array.Copy(boxes, 0, _boxes, start, count);

            var half = count / 2;
            node.Left = Build(start, half);
            node.Right = Build(start + half, count - half);
            return node;
        }

        private sealed class Node
        {
            public Box3 Bounds;
            public int Start;
            public int Count;
            public Node Left;
            public Node Right;
        }
    }
}
