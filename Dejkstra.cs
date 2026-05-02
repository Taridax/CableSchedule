using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.Plumbing;
using System;
using System.Collections.Generic;
using System.Linq;

namespace СableSchedule
{
    public class Dejkstra
    {
        private readonly double mult;
        private readonly View viewActive;
        private readonly Document doc;
        private readonly ElectricalSystem elSystem;
        private readonly List<Element> tracePoints;
        private List<XYZ> circuitPoints = new List<XYZ>();

        public double lengthCircuit;
        public Dictionary<ElementId, int> itemInCircuit = new Dictionary<ElementId, int>();
        public List<XYZ> itemInCircuitOrigin = new List<XYZ>();
        public Dictionary<ElementId, int> wayItemInCircuit = new Dictionary<ElementId, int>();
        public List<XYZ> wayItemInCircuitOrigin = new List<XYZ>();
        public List<ElementId> segmentWayElement = new List<ElementId>();
        public List<double> segmentWayLength = new List<double>();

        public Dejkstra(Document doc, ElectricalSystem elSystem, List<Element> tracePoints, double mult = 2.0)
        {
            this.doc = doc;
            this.viewActive = doc.ActiveView;
            this.elSystem = elSystem;
            this.tracePoints = tracePoints;
            this.mult = mult;
        }

        [Obsolete]
        private double GetWeigth(Vertex fromVertex, Vertex toVertex)
        {
            XYZ c1 = fromVertex.coordinateXYZ;
            XYZ c2 = toVertex.coordinateXYZ;
            double dist = Math.Sqrt(
                Math.Pow(c2.X - c1.X, 2.0) +
                Math.Pow(c2.Y - c1.Y, 2.0) +
                Math.Pow(c2.Z - c1.Z, 2.0));

            if (fromVertex.parentElement == null || toVertex.parentElement == null)
                return dist * mult;

            if (fromVertex.parentElement.Id == toVertex.parentElement.Id)
            {
                if (!(fromVertex.parentElement is Conduit) &&
                    !(fromVertex.parentElement is CableTray) &&
                    !(fromVertex.parentElement is FlexPipe))
                    return 0.016;

                if (fromVertex.parentElement is Conduit || fromVertex.parentElement is CableTray)
                {
                    var pts = ((fromVertex.parentElement.Location as LocationCurve).Curve as Line).Tessellate();
                    double segLen = Math.Sqrt(
                        Math.Pow(pts[1].X - pts[0].X, 2.0) +
                        Math.Pow(pts[1].Y - pts[0].Y, 2.0) +
                        Math.Pow(pts[1].Z - pts[0].Z, 2.0));
                    return 0.016 * (dist / segLen);
                }

                if (fromVertex.parentElement is FlexPipe)
                {
                    bool flag = false;
                    double arcLen = 0.0;
                    int segCount = 0;
                    var spline = (fromVertex.parentElement.Location as LocationCurve).Curve as HermiteSpline;
                    var tessellated = spline.Tessellate();
                    XYZ prev = tessellated[0];
                    foreach (XYZ pt in tessellated)
                    {
                        if (flag)
                        {
                            arcLen += prev.DistanceTo(pt);
                            segCount++;
                        }
                        if (pt.IsAlmostEqualTo(c1) || pt.IsAlmostEqualTo(c2))
                            flag = !flag;
                        prev = pt;
                    }
                    double totalLen = fromVertex.parentElement.get_Parameter(BuiltInParameter.CURVE_ELEM_LENGTH).AsDouble();
                    return 0.016 * (double)segCount / (double)(tessellated.Count - 1) * (arcLen / totalLen);
                }

                return 0.016;
            }

            if (fromVertex.parentElement is MEPCurve && toVertex.parentElement is MEPCurve)
            {
                var connectedIds = new HashSet<ElementId>();
                foreach (Connector c in (fromVertex.parentElement as MEPCurve).ConnectorManager.Connectors)
                {
                    if (c.Origin.IsAlmostEqualTo(fromVertex.coordinateXYZ))
                    {
                        foreach (Connector r in c.AllRefs)
                            connectedIds.Add(r.Owner.Id);
                    }
                }
                if (connectedIds.Count > 0)
                {
                    foreach (Connector c in (toVertex.parentElement as MEPCurve).ConnectorManager.Connectors)
                    {
                        if (c.Origin.IsAlmostEqualTo(toVertex.coordinateXYZ))
                        {
                            foreach (Connector r in c.AllRefs)
                            {
                                if (connectedIds.Contains(r.Owner.Id))
                                    return 0.016;
                            }
                        }
                    }
                }
            }

            return dist * mult;
        }

        public List<XYZ> GetPath()
        {
            if (circuitPoints.Count != 0)
                return circuitPoints;

            XYZ startCoord = ((elSystem.BaseEquipment as Element).Location as LocationPoint).Point;
            ElementId startId = (elSystem.BaseEquipment as Element).Id;

            // Collect loads ordered by connector id
            var sortedLoads = new SortedDictionary<int, Element>();
            foreach (Connector c in (elSystem as MEPSystem).ConnectorManager.Connectors)
            {
                foreach (Connector r in c.AllRefs)
                {
                    if (r.Owner.Id != (elSystem.BaseEquipment as Element).Id)
                        sortedLoads[c.Id] = r.Owner;
                }
            }

            foreach (Element load in sortedLoads.Values.ToList())
            {
                // Find the connector origin on the load that belongs to this system
                XYZ endCoord = null;
                foreach (Connector c in (load as FamilyInstance).MEPModel.ConnectorManager.Connectors)
                {
                    foreach (Connector r in c.AllRefs)
                    {
                        if (r.Owner.Id == (elSystem as Element).Id)
                        {
                            endCoord = c.Origin;
                            goto foundEndCoord;
                        }
                    }
                }
                foundEndCoord:

                // Build vertex list from trace elements
                var allVertex = new List<Vertex>();
                var lineArray = new List<Element>();

                if (!ElementId.InvalidElementId.Equals(startId) == false)
                    throw new Exception("Стартовая точка не принадлежит элементу");

                allVertex.Add(new Vertex(startCoord, 0, elSystem.BaseEquipment as Element));
                int num = 1;

                foreach (Element tp in tracePoints)
                {
                    if (tp.Location is LocationPoint)
                    {
                        var levels = new FilteredElementCollector(doc)
                            .OfClass(typeof(Level))
                            .ToElements();
                        BoundingBoxXYZ bb = tp.get_BoundingBox(viewActive);
                        if (bb == null)
                        {
                            allVertex.Add(new Vertex((tp.Location as LocationPoint).Point, num++, tp));
                        }
                        else
                        {
                            bool crossesLevel = false;
                            foreach (Element lvlElem in levels)
                            {
                                Level level = lvlElem as Level;
                                if (bb.Min.Z < level.Elevation && bb.Max.Z > level.Elevation)
                                {
                                    crossesLevel = true;
                                    break;
                                }
                            }
                            double cx = bb.Min.X + (bb.Max.X - bb.Min.X) / 2.0;
                            double cy = bb.Min.Y + (bb.Max.Y - bb.Min.Y) / 2.0;
                            if (crossesLevel)
                            {
                                allVertex.Add(new Vertex(new XYZ(cx, cy, bb.Min.Z), num++, tp));
                                allVertex.Add(new Vertex(new XYZ(cx, cy, bb.Max.Z), num++, tp));
                            }
                            else if (bb.Max.X - bb.Min.X > bb.Max.Y - bb.Min.Y)
                            {
                                double mz = bb.Min.Z + (bb.Max.Z - bb.Min.Z) / 2.0;
                                allVertex.Add(new Vertex(new XYZ(bb.Min.X, cy, mz), num++, tp));
                                allVertex.Add(new Vertex(new XYZ(bb.Max.X, cy, mz), num++, tp));
                            }
                            else
                            {
                                double mz = bb.Min.Z + (bb.Max.Z - bb.Min.Z) / 2.0;
                                allVertex.Add(new Vertex(new XYZ(cx, bb.Min.Y, mz), num++, tp));
                                allVertex.Add(new Vertex(new XYZ(cx, bb.Max.Y, mz), num++, tp));
                            }
                        }
                    }

                    if (tp.Location is LocationCurve && (tp.Location as LocationCurve).Curve is Line)
                    {
                        foreach (XYZ pt in ((tp.Location as LocationCurve).Curve as Line).Tessellate())
                            allVertex.Add(new Vertex(pt, num++, tp));
                        lineArray.Add(tp);
                    }

                    if (tp.Location is LocationCurve && (tp.Location as LocationCurve).Curve is HermiteSpline)
                    {
                        foreach (XYZ pt in ((tp.Location as LocationCurve).Curve as HermiteSpline).Tessellate())
                            allVertex.Add(new Vertex(pt, num++, tp));
                    }
                }

                allVertex.Add(new Vertex(endCoord, num, load));
                allVertex.InsertRange(allVertex.Count - 1, GetProjections(allVertex, lineArray, num));
                allVertex[allVertex.Count - 1].number = allVertex.Count - 1;
                allVertex[0].weigth = 0.0;

                // Run Dijkstra
                List<Vertex> frontier = GetNeighbor(allVertex[0], allVertex);
                while (frontier.Count != 0)
                {
                    foreach (Vertex v in GetNeighbor(frontier[0], allVertex))
                    {
                        bool found = false;
                        foreach (Vertex existing in frontier)
                        {
                            if (existing.number == v.number) { found = true; break; }
                        }
                        if (!found) frontier.Add(v);
                    }
                    frontier.RemoveAt(0);
                }

                // Reconstruct path
                Vertex current = allVertex[allVertex.Count - 1];
                var xyzPath = new List<XYZ>();
                var segElements = new List<ElementId>();
                var segLengths = new List<double>();

                xyzPath.Add(current.coordinateXYZ);
                for (; current.number != 0; current = current.previousVertex)
                {
                    xyzPath.Insert(0, current.previousVertex.coordinateXYZ);
                    if (current.previousVertex != null)
                    {
                        if (current.parentElement.Id == current.previousVertex.parentElement.Id)
                            segElements.Insert(0, current.previousVertex.parentElement.Id);
                        else
                            segElements.Insert(0, ElementId.InvalidElementId);

                        segLengths.Insert(0, RevitCompat.ToMillimeters(
                            current.coordinateXYZ.DistanceTo(current.previousVertex.coordinateXYZ)));

                        if (!wayItemInCircuit.ContainsKey(current.parentElement.Id))
                        {
                            wayItemInCircuit[current.parentElement.Id] = current.parentElement.UniqueId.GetHashCode();
                            if (current.parentElement.Location is LocationPoint)
                            {
                                wayItemInCircuitOrigin.Add((current.parentElement.Location as LocationPoint).Point);
                            }
                            else if ((current.parentElement.Location as LocationCurve).Curve is Line)
                            {
                                wayItemInCircuitOrigin.Add((current.parentElement.Location as LocationCurve).Curve.Tessellate().First());
                                wayItemInCircuitOrigin.Add((current.parentElement.Location as LocationCurve).Curve.Tessellate().Last());
                            }
                            else if ((current.parentElement.Location as LocationCurve).Curve is HermiteSpline)
                            {
                                foreach (XYZ pt in (current.parentElement.Location as LocationCurve).Curve.Tessellate())
                                    wayItemInCircuitOrigin.Add(pt);
                            }
                        }
                    }
                }

                segmentWayElement.AddRange(segElements);
                segmentWayLength.AddRange(segLengths);
                segmentWayElement.Add(load.Id);
                segmentWayLength.Add(-1.0);

                if (!itemInCircuit.ContainsKey(load.Id))
                    itemInCircuit[load.Id] = load.UniqueId.GetHashCode();
                itemInCircuitOrigin.Add((load.Location as LocationPoint).Point);

                if (circuitPoints.Count > 0 && circuitPoints.Last().IsAlmostEqualTo(xyzPath.First()))
                    xyzPath.RemoveAt(0);
                circuitPoints.AddRange(xyzPath);

                startCoord = endCoord;
                startId = load.Id;
            }

            return circuitPoints;
        }

        private List<Vertex> GetProjections(List<Vertex> allVertex, List<Element> lineArray, int count)
        {
            var seen = new Dictionary<string, ElementId>();
            var result = new List<Vertex>();

            foreach (Vertex v in allVertex)
            {
                foreach (Element line in lineArray)
                {
                    if (v.parentElement.Id == line.Id) continue;

                    var lp = new List<XYZ>();
                    if ((line.Location as LocationCurve).Curve is Line l)
                    {
                        foreach (XYZ pt in l.Tessellate()) lp.Add(pt);
                    }

                    bool isOwner = false;
                    XYZ proj = GetXYZProjection(v.coordinateXYZ, lp, ref isOwner);
                    string key = proj.X.ToString("f6") + proj.Y.ToString("f6") + proj.Z.ToString("f6");

                    if (!seen.ContainsKey(key) && isOwner)
                    {
                        seen[key] = line.Id;
                        result.Add(new Vertex(proj, count++, line));
                    }
                }
            }

            return result;
        }

        private XYZ GetXYZProjection(XYZ p, List<XYZ> lp, ref bool isOwner)
        {
            const double tol = 0.001;
            isOwner = false;
            XYZ a = lp[0];
            XYZ ab = lp[1] - a;
            XYZ proj = a - (Mult(a - p, ab) / Mult(ab, ab)) * ab;
            if (Math.Abs(lp[0].DistanceTo(lp[1]) - lp[0].DistanceTo(proj) - proj.DistanceTo(lp[1])) < tol)
                isOwner = true;
            return proj;
        }

        public static double Mult(XYZ p1, XYZ p2) => p1.X * p2.X + p1.Y * p2.Y + p1.Z * p2.Z;

        private List<Vertex> GetNeighbor(Vertex current, List<Vertex> allVertex)
        {
            var sorted = new SortedDictionary<double, Vertex>();

            if (allVertex.Last().number == current.number)
                return sorted.Values.ToList();

            foreach (Vertex candidate in allVertex)
            {
                if (candidate.number == current.number || candidate.isVisited) continue;

                double w = GetWeigth(current, candidate);
                if (candidate.weigth - (current.weigth + w) > 1e-6)
                {
                    candidate.previousVertex = current;
                    candidate.weigth = current.weigth + w;
                    if (!sorted.ContainsKey(candidate.weigth))
                        sorted[candidate.weigth] = candidate;
                }
            }

            return sorted.Values.ToList();
        }

        public void ResetPath() => circuitPoints = new List<XYZ>();

        private class Vertex
        {
            public int number = -1;
            public double weigth = double.MaxValue;
            public XYZ coordinateXYZ;
            public Element parentElement;
            public Vertex previousVertex;
            public bool isVisited;

            public Vertex()
            {
                coordinateXYZ = new XYZ();
            }

            public Vertex(XYZ coordinate, int number, Element element)
            {
                coordinateXYZ = coordinate;
                parentElement = element;
                this.number = number;
            }
        }
    }
}
