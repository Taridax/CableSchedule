using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.Mechanical;
using System;
using System.Collections.Generic;
using System.Linq;

namespace СableSchedule
{
    /// <summary>
    /// Граф кабеленесущей сети.
    /// Узлы — позиции коннекторов MEP-элементов.
    /// Рёбра — сами элементы: линейные участки и фитинги.
    /// </summary>
    internal class MepGraph
    {
        // Допуск совмещения узлов: точки ближе этого расстояния считаются одним узлом (~6 мм)
        private const double NodeTolerance = 0.02;

        private readonly List<XYZ> _positions = new List<XYZ>();
        private readonly List<List<(int to, double weight, bool isExisting)>> _adj
            = new List<List<(int, double, bool)>>();
        private readonly Dictionary<string, int> _posIndex = new Dictionary<string, int>();

        public int NodeCount => _positions.Count;

        public XYZ GetPosition(int nodeId) => _positions[nodeId];

        /// <summary>
        /// Строит граф из выбранных MEP-элементов кабеленесущей сети.
        /// Для каждого элемента добавляет узлы по коннекторам и рёбра между ними.
        /// </summary>
        public void BuildFromElements(IList<Element> elements)
        {
            foreach (var elem in elements)
            {
                var connectors = GetConnectors(elem);
                if (connectors.Count == 0) continue;

                var nodeIds = connectors.Select(c => AddOrGetNode(c.Origin)).ToList();

                // Для каждой пары коннекторов одного элемента добавляем ребро.
                // У линейного участка (CableTray, Conduit, Duct) всегда 2 коннектора.
                // У фитингов (угол, тройник, крест) — 2, 3 или 4 коннектора.
                for (int i = 0; i < nodeIds.Count; i++)
                    for (int j = i + 1; j < nodeIds.Count; j++)
                    {
                        double weight = _positions[nodeIds[i]].DistanceTo(_positions[nodeIds[j]]);
                        AddEdge(nodeIds[i], nodeIds[j], weight, isExisting: true);
                    }
            }
        }

        /// <summary>
        /// Возвращает соседей узла как список (id соседа, вес ребра).
        /// </summary>
        public IReadOnlyList<(int to, double weight)> GetNeighbors(int node) =>
            _adj[node].Select(e => (e.to, e.weight)).ToList();

        /// <summary>
        /// Ищет все узлы в радиусе proximityRadius от заданной точки.
        /// Используется для подключения приборов к сети.
        /// </summary>
        public List<(int nodeId, double distance)> FindNearby(XYZ point, double proximityRadius)
        {
            var result = new List<(int, double)>();
            for (int i = 0; i < _positions.Count; i++)
            {
                double d = _positions[i].DistanceTo(point);
                if (d <= proximityRadius)
                    result.Add((i, d));
            }
            return result;
        }

        private int AddOrGetNode(XYZ pos)
        {
            string key = PositionKey(pos);
            if (_posIndex.TryGetValue(key, out int id)) return id;

            id = _positions.Count;
            _positions.Add(pos);
            _adj.Add(new List<(int, double, bool)>());
            _posIndex[key] = id;
            return id;
        }

        private void AddEdge(int from, int to, double weight, bool isExisting)
        {
            if (from == to) return;
            if (!_adj[from].Any(e => e.to == to))
                _adj[from].Add((to, weight, isExisting));
            if (!_adj[to].Any(e => e.to == from))
                _adj[to].Add((from, weight, isExisting));
        }

        private string PositionKey(XYZ pos)
        {
            return $"{Math.Round(pos.X / NodeTolerance)}," +
                   $"{Math.Round(pos.Y / NodeTolerance)}," +
                   $"{Math.Round(pos.Z / NodeTolerance)}";
        }

        /// <summary>
        /// Возвращает список коннекторов элемента.
        /// Работает как для MEPCurve (линейные участки), так и для FamilyInstance (фитинги).
        /// </summary>
        private static List<Connector> GetConnectors(Element elem)
        {
            ConnectorManager cm = null;

            if (elem is MEPCurve mepCurve)
                cm = mepCurve.ConnectorManager;
            else if (elem is FamilyInstance fi)
                cm = fi.MEPModel?.ConnectorManager;

            return cm?.Connectors.Cast<Connector>().ToList() ?? new List<Connector>();
        }
    }
}
