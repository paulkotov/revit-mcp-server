using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitCommandDispatcher.Exceptions;
using RevitCommandDispatcher.Geometry;

namespace RevitCommandDispatcher.Commands.Builtin
{
    /// <summary>
    /// Finds rebar clashes in the active document.
    /// <para>Rebar vs rebar: every bar is its centerline plus the bar model radius. Two bars of different
    /// rebar sets clash when their centerlines are closer than the sum of the radii (hard clash), or, for
    /// near-parallel bars, when the clear gap is below <c>clearanceMm</c> (soft clash).</para>
    /// <para>Rebar vs elements: the bar centerline is cut with the solids of MEP and other chosen elements,
    /// from the host model and from loaded Revit links; the length inside the solid is the clash depth.</para>
    /// Candidate pairs are found with a bounding-box tree, so the check is not N².
    /// </summary>
    public sealed class FindRebarClashesCommand : IRevitCommand
    {
        private const double DefaultToleranceMm = 1.0;
        private const int DefaultMaxResults = 500;
        private const double ParallelCosine = 0.94; // ~20°: below this angle bars count as parallel for spacing

        private static readonly Dictionary<string, BuiltInCategory[]> CategoryGroups =
            new Dictionary<string, BuiltInCategory[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["pipes"] = new[]
                {
                    BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_PipeFitting,
                    BuiltInCategory.OST_PipeAccessory, BuiltInCategory.OST_FlexPipeCurves
                },
                ["ducts"] = new[]
                {
                    BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_DuctFitting,
                    BuiltInCategory.OST_DuctAccessory, BuiltInCategory.OST_FlexDuctCurves
                },
                ["conduits"] = new[] { BuiltInCategory.OST_Conduit, BuiltInCategory.OST_ConduitFitting },
                ["cableTrays"] = new[] { BuiltInCategory.OST_CableTray, BuiltInCategory.OST_CableTrayFitting },
                ["mechanicalEquipment"] = new[] { BuiltInCategory.OST_MechanicalEquipment },
                ["genericModels"] = new[] { BuiltInCategory.OST_GenericModel },
                ["structuralConnections"] = new[] { BuiltInCategory.OST_StructConnections },
                ["specialtyEquipment"] = new[] { BuiltInCategory.OST_SpecialityEquipment }
            };

        private static readonly string[] DefaultGroups = { "pipes", "ducts", "conduits", "cableTrays" };

        public string Method => "revit.findRebarClashes";
        public bool RequiresTransaction => false;
        public bool RequiresDocument => true;

        public object Execute(UIApplication app, JToken parameters)
        {
            var uiDoc = app.ActiveUIDocument;
            var doc = uiDoc.Document;
            if (doc.IsFamilyDocument)
                throw new InvalidParamsException("Open a project document: rebar clashes cannot be checked in a family.");

            var settings = Settings.Read(parameters as JObject, uiDoc);
            var stats = new Stats();
            var bars = CollectBars(doc, settings, stats);
            var segments = BuildSegments(bars, settings, stats);

            var clashes = new List<Clash>();
            if (settings.CheckRebar)
                clashes.AddRange(FindRebarRebar(segments, settings, stats));
            if (settings.Categories.Length > 0)
                clashes.AddRange(FindRebarElements(app, doc, segments, settings, stats));

            var ordered = clashes
                .OrderBy(clash => clash.Hard ? 0 : 1)
                .ThenByDescending(clash => clash.Hard ? clash.Depth : -clash.Gap)
                .ThenBy(clash => clash.Rebar.Id)
                .ToList();

            return new
            {
                projectName = string.IsNullOrWhiteSpace(doc.Title) ? "Untitled" : doc.Title,
                projectPath = doc.PathName ?? string.Empty,
                units = new { depth = "mm", gap = "mm", diameter = "mm", point = "m (internal coordinates)" },
                settings = new
                {
                    checkRebar = settings.CheckRebar,
                    categories = settings.CategoryKeys,
                    includeLinks = settings.IncludeLinks,
                    toleranceMm = settings.ToleranceMm,
                    clearanceMm = settings.ClearanceMm,
                    includeSameSet = settings.IncludeSameSet,
                    scoped = settings.Scope != null,
                    maxResults = settings.MaxResults
                },
                summary = new
                {
                    rebarElements = stats.RebarElements,
                    rebarElementsInScope = stats.RebarInScope,
                    barsChecked = stats.Bars,
                    elementsChecked = stats.Elements,
                    linksChecked = stats.Links,
                    unloadedLinks = stats.UnloadedLinks,
                    candidatePairs = stats.CandidatePairs,
                    clashes = ordered.Count,
                    hard = ordered.Count(clash => clash.Hard),
                    soft = ordered.Count(clash => !clash.Hard),
                    rebarRebar = ordered.Count(clash => clash.Other.IsRebar),
                    rebarElement = ordered.Count(clash => !clash.Other.IsRebar),
                    returned = Math.Min(ordered.Count, settings.MaxResults),
                    truncated = ordered.Count > settings.MaxResults,
                    skipped = new
                    {
                        rebarWithoutGeometry = stats.RebarWithoutGeometry,
                        rebarWithoutDiameter = stats.RebarWithoutDiameter,
                        elementsWithoutSolid = stats.ElementsWithoutSolid,
                        geometryErrors = stats.GeometryErrors
                    }
                },
                clashes = ordered.Take(settings.MaxResults).Select(ToResult).ToArray()
            };
        }

        // ---------------------------------------------------------------- collection

        private static List<Bar> CollectBars(Document doc, Settings settings, Stats stats)
        {
            var bars = new List<Bar>();
            var elements = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_Rebar)
                .WhereElementIsNotElementType();

            foreach (var element in elements)
            {
                var rebar = element as Rebar;
                var inSystem = element as RebarInSystem;
                if (rebar == null && inSystem == null)
                    continue;

                stats.RebarElements++;
                var hostId = rebar != null ? rebar.GetHostId() : inSystem.GetHostId();
                var inScope = settings.Scope == null ||
                              settings.Scope.Contains(element.Id.IntegerValue) ||
                              settings.Scope.Contains(hostId.IntegerValue);
                if (inScope)
                    stats.RebarInScope++;

                // Rebar outside the scope is still needed as the other side of a rebar-rebar clash.
                if (!inScope && !settings.CheckRebar)
                    continue;

                var diameter = BarDiameter(doc, element);
                if (diameter <= 0)
                {
                    stats.RebarWithoutDiameter++;
                    continue;
                }

                var info = DescribeRebar(doc, element, hostId, diameter);
                var positions = rebar != null ? rebar.NumberOfBarPositions : inSystem.NumberOfBarPositions;
                var found = false;
                for (var position = 0; position < Math.Max(positions, 1); position++)
                {
                    try
                    {
                        var exists = rebar != null
                            ? rebar.DoesBarExistAtPosition(position)
                            : inSystem.DoesBarExistAtPosition(position);
                        if (!exists)
                            continue;

                        var curves = rebar != null
                            ? rebar.GetTransformedCenterlineCurves(false, false, false,
                                MultiplanarOption.IncludeAllMultiplanarCurves, position)
                            : inSystem.GetTransformedCenterlineCurves(false, false, false, position);
                        if (curves == null || curves.Count == 0)
                            continue;

                        bars.Add(new Bar(info, position, diameter / 2, inScope, curves));
                        found = true;
                    }
                    catch (Autodesk.Revit.Exceptions.ApplicationException)
                    {
                        stats.GeometryErrors++;
                    }
                }

                if (!found)
                    stats.RebarWithoutGeometry++;
            }

            stats.Bars = bars.Count(bar => bar.InScope);
            return bars;
        }

        private static List<Segment> BuildSegments(List<Bar> bars, Settings settings, Stats stats)
        {
            var segments = new List<Segment>();
            var inflate = settings.Clearance / 2;
            foreach (var bar in bars)
            {
                foreach (var curve in bar.Curves)
                {
                    IList<XYZ> points;
                    try
                    {
                        points = curve.Tessellate();
                    }
                    catch (Autodesk.Revit.Exceptions.ApplicationException)
                    {
                        stats.GeometryErrors++;
                        continue;
                    }

                    for (var i = 0; i + 1 < points.Count; i++)
                    {
                        if (points[i].IsAlmostEqualTo(points[i + 1]))
                            continue;
                        segments.Add(new Segment(segments.Count, bar, points[i], points[i + 1], bar.Radius + inflate));
                    }
                }
            }

            return segments;
        }

        // ---------------------------------------------------------------- rebar vs rebar

        private static IEnumerable<Clash> FindRebarRebar(List<Segment> segments, Settings settings, Stats stats)
        {
            var tree = new BoxTree<Segment>(segments, segment => segment.Box);
            var clashes = new Dictionary<long, Clash>();

            foreach (var segment in segments)
            {
                if (!segment.Bar.InScope)
                    continue;

                tree.Query(segment.Box, other =>
                {
                    if (other.Bar == segment.Bar)
                        return;
                    // Each pair once: when both sides are in scope only the lower index reports it.
                    if (other.Bar.InScope && other.Index < segment.Index)
                        return;
                    var sameSet = other.Bar.Info == segment.Bar.Info;
                    if (sameSet && !settings.IncludeSameSet)
                        return;

                    stats.CandidatePairs++;
                    var distance = SegmentMath.ClosestDistance(
                        segment.A, segment.B, other.A, other.B, out var onFirst, out var onSecond);
                    var depth = segment.Bar.Radius + other.Bar.Radius - distance;
                    var hard = depth > settings.Tolerance;
                    var soft = !hard && settings.Clearance > 0 && -depth < settings.Clearance &&
                               SegmentMath.AbsCosine(segment.A, segment.B, other.A, other.B) >= ParallelCosine;
                    if (!hard && !soft)
                        return;

                    var first = segment.Bar.Info.Id <= other.Bar.Info.Id ? segment.Bar : other.Bar;
                    var second = first == segment.Bar ? other.Bar : segment.Bar;
                    var key = PairKey(first.Info.Id, second.Info.Id);
                    if (!clashes.TryGetValue(key, out var clash))
                    {
                        clash = new Clash(first.Info, new Target(second.Info));
                        clashes.Add(key, clash);
                    }

                    clash.Record(first.Position, second.Position, hard, depth,
                        (onFirst + onSecond) * 0.5);
                });
            }

            return clashes.Values;
        }

        // ---------------------------------------------------------------- rebar vs elements

        private static IEnumerable<Clash> FindRebarElements(
            UIApplication app, Document doc, List<Segment> segments, Settings settings, Stats stats)
        {
            var categories = settings.Categories;
            var items = new List<Item>();
            CollectItems(doc, null, categories, items, stats);
            if (settings.IncludeLinks)
            {
                foreach (var link in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance))
                             .Cast<RevitLinkInstance>())
                {
                    var linkDoc = link.GetLinkDocument();
                    if (linkDoc == null)
                    {
                        stats.UnloadedLinks.Add(link.Name);
                        continue;
                    }

                    stats.Links++;
                    CollectItems(linkDoc, link, categories, items, stats);
                }
            }

            stats.Elements = items.Count;
            if (items.Count == 0)
                return Enumerable.Empty<Clash>();

            var tree = new BoxTree<Item>(items, item => item.Box);
            var clashes = new Dictionary<string, Clash>(StringComparer.Ordinal);
            var options = new SolidCurveIntersectionOptions
            {
                ResultType = SolidCurveIntersectionMode.CurveSegmentsInside
            };
            var shortCurve = app.Application.ShortCurveTolerance;

            foreach (var segment in segments)
            {
                if (!segment.Bar.InScope || segment.A.DistanceTo(segment.B) <= shortCurve)
                    continue;

                var segmentBox = Box3.FromSegment(segment.A, segment.B, segment.Bar.Radius);
                Line line = null;
                tree.Query(segmentBox, item =>
                {
                    stats.CandidatePairs++;
                    item.LoadSolids(stats);
                    foreach (var part in item.Solids)
                    {
                        if (!part.Box.Overlaps(segmentBox))
                            continue;

                        try
                        {
                            line = line ?? Line.CreateBound(segment.A, segment.B);
                            using (var hit = part.Solid.IntersectWithCurve(line, options))
                            {
                                for (var i = 0; i < hit.SegmentCount; i++)
                                {
                                    var inside = hit.GetCurveSegment(i);
                                    var depth = inside.Length;
                                    if (depth <= settings.Tolerance)
                                        continue;

                                    var key = segment.Bar.Info.Id + "|" + item.Key;
                                    if (!clashes.TryGetValue(key, out var clash))
                                    {
                                        clash = new Clash(segment.Bar.Info, item.Target);
                                        clashes.Add(key, clash);
                                    }

                                    clash.Record(segment.Bar.Position, -1, true, depth, inside.Evaluate(0.5, true));
                                }
                            }
                        }
                        catch (Autodesk.Revit.Exceptions.ApplicationException)
                        {
                            stats.GeometryErrors++;
                        }
                    }
                });
            }

            return clashes.Values;
        }

        private static void CollectItems(
            Document source, RevitLinkInstance link, BuiltInCategory[] categories, List<Item> items, Stats stats)
        {
            var toHost = link == null ? Transform.Identity : link.GetTotalTransform();
            var label = link == null ? "Host" : source.Title;
            var linkId = link?.Id.IntegerValue;
            var collector = new FilteredElementCollector(source)
                .WherePasses(new ElementMulticategoryFilter(categories))
                .WhereElementIsNotElementType();

            foreach (var element in collector)
            {
                BoundingBoxXYZ box;
                try
                {
                    box = element.get_BoundingBox(null);
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException)
                {
                    box = null;
                }

                if (box == null)
                {
                    stats.ElementsWithoutSolid++;
                    continue;
                }

                var target = new Target(
                    element.Id.IntegerValue,
                    element.Category?.Name ?? "(no category)",
                    ElementName(element),
                    label,
                    linkId);
                items.Add(new Item(element, toHost, Box3.FromBoundingBox(box, toHost), target));
            }
        }

        // ---------------------------------------------------------------- helpers

        private static double BarDiameter(Document doc, Element element)
        {
            if (doc.GetElement(element.GetTypeId()) is RebarBarType barType)
            {
                try
                {
                    if (barType.BarModelDiameter > 0)
                        return barType.BarModelDiameter;
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException)
                {
                }
            }

            var parameter = element.get_Parameter(BuiltInParameter.REBAR_BAR_DIAMETER);
            return parameter != null && parameter.StorageType == StorageType.Double ? parameter.AsDouble() : 0;
        }

        private static RebarInfo DescribeRebar(Document doc, Element element, ElementId hostId, double diameter)
        {
            var host = hostId == null || hostId == ElementId.InvalidElementId ? null : doc.GetElement(hostId);
            var mark = element.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString();
            return new RebarInfo
            {
                Id = element.Id.IntegerValue,
                Mark = string.IsNullOrWhiteSpace(mark) ? null : mark,
                BarType = doc.GetElement(element.GetTypeId())?.Name ?? element.Name,
                DiameterMm = Round(RevitUnits.ToMillimeters(diameter), 1),
                HostId = host?.Id.IntegerValue,
                HostCategory = host?.Category?.Name,
                HostName = host == null ? null : ElementName(host)
            };
        }

        private static string ElementName(Element element)
        {
            if (element is FamilyInstance instance && instance.Symbol != null)
                return instance.Symbol.FamilyName + ": " + instance.Symbol.Name;
            return element.Name;
        }

        private static long PairKey(int a, int b) => ((long)a << 32) | (uint)b;

        private static double Round(double value, int digits) =>
            Math.Round(value, digits, MidpointRounding.AwayFromZero);

        private static object ToResult(Clash clash)
        {
            return new
            {
                kind = clash.Other.IsRebar ? "rebar-rebar" : "rebar-element",
                severity = clash.Hard ? "hard" : "soft",
                depthMm = clash.Hard ? Round(RevitUnits.ToMillimeters(clash.Depth), 1) : (double?)null,
                gapMm = clash.Hard ? (double?)null : Round(RevitUnits.ToMillimeters(clash.Gap), 1),
                barContacts = clash.Contacts.Count,
                rebar = RebarResult(clash.Rebar, clash.RebarPosition),
                other = clash.Other.IsRebar
                    ? RebarResult(clash.Other.Rebar, clash.OtherPosition)
                    : new
                    {
                        id = clash.Other.Id,
                        category = clash.Other.Category,
                        name = clash.Other.Name,
                        source = clash.Other.Source,
                        linkInstanceId = clash.Other.LinkInstanceId
                    },
                point = new
                {
                    x = Round(RevitUnits.ToMeters(clash.Point.X), 3),
                    y = Round(RevitUnits.ToMeters(clash.Point.Y), 3),
                    z = Round(RevitUnits.ToMeters(clash.Point.Z), 3)
                }
            };
        }

        private static object RebarResult(RebarInfo info, int position) =>
            new
            {
                id = info.Id,
                mark = info.Mark,
                barType = info.BarType,
                diameterMm = info.DiameterMm,
                barIndex = position,
                hostId = info.HostId,
                hostCategory = info.HostCategory,
                hostName = info.HostName,
                source = "Host"
            };

        // ---------------------------------------------------------------- model

        private sealed class Settings
        {
            public bool CheckRebar = true;
            public string[] CategoryKeys = DefaultGroups;
            public BuiltInCategory[] Categories;
            public bool IncludeLinks = true;
            public double ToleranceMm = DefaultToleranceMm;
            public double ClearanceMm;
            public bool IncludeSameSet;
            public int MaxResults = DefaultMaxResults;
            public HashSet<int> Scope;

            public double Tolerance => RevitUnits.FromMillimeters(ToleranceMm);
            public double Clearance => RevitUnits.FromMillimeters(ClearanceMm);

            public static Settings Read(JObject json, UIDocument uiDoc)
            {
                var settings = new Settings();
                if (json != null)
                {
                    settings.CheckRebar = Bool(json, "checkRebar", true);
                    settings.IncludeLinks = Bool(json, "includeLinks", true);
                    settings.IncludeSameSet = Bool(json, "includeSameSet", false);
                    settings.ToleranceMm = Number(json, "toleranceMm", DefaultToleranceMm, 0, 1000);
                    settings.ClearanceMm = Number(json, "clearanceMm", 0, 0, 1000);
                    settings.MaxResults = (int)Number(json, "maxResults", DefaultMaxResults, 1, 5000);

                    if (json["categories"] is JArray categories)
                    {
                        var keys = categories.Values<string>().Where(key => !string.IsNullOrWhiteSpace(key))
                            .Select(key => key.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                        var unknown = keys.Where(key => !CategoryGroups.ContainsKey(key)).ToArray();
                        if (unknown.Length > 0)
                            throw new InvalidParamsException(
                                "Unknown categories: " + string.Join(", ", unknown) +
                                ". Use: " + string.Join(", ", CategoryGroups.Keys) + ".");
                        settings.CategoryKeys = keys;
                    }

                    var scope = new HashSet<int>();
                    if (json["elementIds"] is JArray ids)
                    {
                        foreach (var id in ids)
                        {
                            if (id.Type != JTokenType.Integer)
                                throw new InvalidParamsException("elementIds must be integers.");
                            scope.Add(id.Value<int>());
                        }
                    }

                    if (Bool(json, "useSelection", false))
                    {
                        foreach (var id in uiDoc.Selection.GetElementIds())
                            scope.Add(id.IntegerValue);
                        if (scope.Count == 0)
                            throw new InvalidParamsException("useSelection is true, but nothing is selected in Revit.");
                    }

                    settings.Scope = scope.Count > 0 ? scope : null;
                }

                settings.Categories = settings.CategoryKeys
                    .SelectMany(key => CategoryGroups[key]).Distinct().ToArray();
                if (!settings.CheckRebar && settings.Categories.Length == 0)
                    throw new InvalidParamsException("Nothing to check: checkRebar is false and categories is empty.");
                return settings;
            }

            private static bool Bool(JObject json, string name, bool fallback)
            {
                var token = json[name];
                return token != null && token.Type == JTokenType.Boolean ? token.Value<bool>() : fallback;
            }

            private static double Number(JObject json, string name, double fallback, double min, double max)
            {
                var token = json[name];
                if (token == null || token.Type == JTokenType.Null)
                    return fallback;
                if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)
                    throw new InvalidParamsException(name + " must be a number.");
                var value = token.Value<double>();
                if (value < min || value > max)
                    throw new InvalidParamsException(name + " must be between " + min + " and " + max + ".");
                return value;
            }
        }

        private sealed class Stats
        {
            public int RebarElements, RebarInScope, Bars, Elements, Links, CandidatePairs;
            public int RebarWithoutGeometry, RebarWithoutDiameter, ElementsWithoutSolid, GeometryErrors;
            public readonly List<string> UnloadedLinks = new List<string>();
        }

        private sealed class RebarInfo
        {
            public int Id;
            public string Mark;
            public string BarType;
            public double DiameterMm;
            public int? HostId;
            public string HostCategory;
            public string HostName;
        }

        private sealed class Bar
        {
            public readonly RebarInfo Info;
            public readonly int Position;
            public readonly double Radius;
            public readonly bool InScope;
            public readonly IList<Curve> Curves;

            public Bar(RebarInfo info, int position, double radius, bool inScope, IList<Curve> curves)
            {
                Info = info;
                Position = position;
                Radius = radius;
                InScope = inScope;
                Curves = curves;
            }
        }

        private sealed class Segment
        {
            public readonly int Index;
            public readonly Bar Bar;
            public readonly XYZ A, B;
            public readonly Box3 Box;

            public Segment(int index, Bar bar, XYZ a, XYZ b, double inflate)
            {
                Index = index;
                Bar = bar;
                A = a;
                B = b;
                Box = Box3.FromSegment(a, b, inflate);
            }
        }

        private sealed class Target
        {
            public readonly RebarInfo Rebar;
            public readonly int Id;
            public readonly string Category, Name, Source;
            public readonly int? LinkInstanceId;

            public bool IsRebar => Rebar != null;

            public Target(RebarInfo rebar)
            {
                Rebar = rebar;
                Id = rebar.Id;
            }

            public Target(int id, string category, string name, string source, int? linkInstanceId)
            {
                Id = id;
                Category = category;
                Name = name;
                Source = source;
                LinkInstanceId = linkInstanceId;
            }
        }

        /// <summary>One clash per pair of rebar sets, or per rebar set and element; bar contacts are counted.</summary>
        private sealed class Clash
        {
            public readonly RebarInfo Rebar;
            public readonly Target Other;
            public readonly HashSet<long> Contacts = new HashSet<long>();
            public bool Hard;
            public double Depth = double.MinValue; // penetration, feet (hard clashes)
            public double Gap = double.MaxValue; // clear gap, feet (soft clashes)
            public int RebarPosition, OtherPosition;
            public XYZ Point = XYZ.Zero;

            public Clash(RebarInfo rebar, Target other)
            {
                Rebar = rebar;
                Other = other;
            }

            public void Record(int rebarPosition, int otherPosition, bool hard, double depth, XYZ point)
            {
                Contacts.Add(PairKey(rebarPosition, otherPosition));
                var worse = hard
                    ? !Hard || depth > Depth
                    : !Hard && -depth < Gap;
                if (hard && !Hard)
                    Gap = double.MaxValue;
                Hard |= hard;
                if (!worse)
                    return;

                if (hard)
                    Depth = depth;
                else
                    Gap = -depth;
                RebarPosition = rebarPosition;
                OtherPosition = otherPosition;
                Point = point;
            }
        }

        private sealed class SolidPart
        {
            public Solid Solid;
            public Box3 Box;
        }

        private sealed class Item
        {
            public readonly Element Element;
            public readonly Transform ToHost;
            public readonly Box3 Box;
            public readonly Target Target;
            public readonly string Key;
            public readonly List<SolidPart> Solids = new List<SolidPart>();
            private bool _loaded;

            public Item(Element element, Transform toHost, Box3 box, Target target)
            {
                Element = element;
                ToHost = toHost;
                Box = box;
                Target = target;
                Key = (target.LinkInstanceId ?? 0) + ":" + target.Id;
            }

            public void LoadSolids(Stats stats)
            {
                if (_loaded)
                    return;
                _loaded = true;
                try
                {
                    var options = new Options { DetailLevel = ViewDetailLevel.Fine };
                    Read(Element.get_Geometry(options), stats);
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException)
                {
                    stats.GeometryErrors++;
                }

                if (Solids.Count == 0)
                    stats.ElementsWithoutSolid++;
            }

            private void Read(GeometryElement geometry, Stats stats)
            {
                if (geometry == null)
                    return;

                foreach (var piece in geometry)
                {
                    if (piece is GeometryInstance instance)
                    {
                        Read(instance.GetInstanceGeometry(), stats);
                    }
                    else if (piece is Solid solid && solid.Faces.Size > 0 && Math.Abs(solid.Volume) > 0)
                    {
                        try
                        {
                            var placed = ToHost.IsIdentity ? solid : SolidUtils.CreateTransformed(solid, ToHost);
                            Solids.Add(new SolidPart
                            {
                                Solid = placed,
                                Box = Box3.FromBoundingBox(placed.GetBoundingBox(), Transform.Identity)
                            });
                        }
                        catch (Autodesk.Revit.Exceptions.ApplicationException)
                        {
                            stats.GeometryErrors++;
                        }
                    }
                }
            }
        }
    }
}
