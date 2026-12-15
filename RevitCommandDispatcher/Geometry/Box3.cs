using System;
using Autodesk.Revit.DB;

namespace RevitCommandDispatcher.Geometry
{
    /// <summary>Axis-aligned box in host-model internal coordinates (feet).</summary>
    public readonly struct Box3
    {
        public readonly double MinX, MinY, MinZ, MaxX, MaxY, MaxZ;

        public Box3(double minX, double minY, double minZ, double maxX, double maxY, double maxZ)
        {
            MinX = minX;
            MinY = minY;
            MinZ = minZ;
            MaxX = maxX;
            MaxY = maxY;
            MaxZ = maxZ;
        }

        public static Box3 FromSegment(XYZ a, XYZ b, double inflate) =>
            new Box3(
                Math.Min(a.X, b.X) - inflate, Math.Min(a.Y, b.Y) - inflate, Math.Min(a.Z, b.Z) - inflate,
                Math.Max(a.X, b.X) + inflate, Math.Max(a.Y, b.Y) + inflate, Math.Max(a.Z, b.Z) + inflate);

        /// <summary>
        /// World-aligned bounds of a Revit box, after its own transform and then <paramref name="toHost"/>
        /// (identity for host elements, the link transform for linked ones).
        /// </summary>
        public static Box3 FromBoundingBox(BoundingBoxXYZ box, Transform toHost)
        {
            var transform = toHost.Multiply(box.Transform);
            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            for (var corner = 0; corner < 8; corner++)
            {
                var p = transform.OfPoint(new XYZ(
                    (corner & 1) == 0 ? box.Min.X : box.Max.X,
                    (corner & 2) == 0 ? box.Min.Y : box.Max.Y,
                    (corner & 4) == 0 ? box.Min.Z : box.Max.Z));
                minX = Math.Min(minX, p.X);
                minY = Math.Min(minY, p.Y);
                minZ = Math.Min(minZ, p.Z);
                maxX = Math.Max(maxX, p.X);
                maxY = Math.Max(maxY, p.Y);
                maxZ = Math.Max(maxZ, p.Z);
            }

            return new Box3(minX, minY, minZ, maxX, maxY, maxZ);
        }

        public bool Overlaps(Box3 other) =>
            MinX <= other.MaxX && other.MinX <= MaxX &&
            MinY <= other.MaxY && other.MinY <= MaxY &&
            MinZ <= other.MaxZ && other.MinZ <= MaxZ;

        public Box3 Union(Box3 other) =>
            new Box3(
                Math.Min(MinX, other.MinX), Math.Min(MinY, other.MinY), Math.Min(MinZ, other.MinZ),
                Math.Max(MaxX, other.MaxX), Math.Max(MaxY, other.MaxY), Math.Max(MaxZ, other.MaxZ));

        public double Center(int axis) =>
            axis == 0 ? (MinX + MaxX) * 0.5 : axis == 1 ? (MinY + MaxY) * 0.5 : (MinZ + MaxZ) * 0.5;

        public int LongestAxis()
        {
            double x = MaxX - MinX, y = MaxY - MinY, z = MaxZ - MinZ;
            return x >= y && x >= z ? 0 : y >= z ? 1 : 2;
        }
    }
}
