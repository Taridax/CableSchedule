using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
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

        // Шаг разбиения линейных элементов (лотков, коробов) на промежуточные узлы.
        // ~300 мм — гарантирует что прибор в радиусе 1.5м всегда найдёт ближайший узел.
        private const double SampleInterval = 1.0; // футы

        private readonly List<XYZ> _positions = new List<XYZ>();
        private readonly List<List<(int to, double weight, bool isExisting)>> _adj
            = new List<List<(int, double, bool)>>();
        private readonly Dictionary<string, int> _posIndex = new Dictionary<string, int>();

        public int NodeCount => _positions.Count;

        public XYZ GetPosition(int nodeId) => _positions[nodeId];

        /// <summary>
        /// Строит граф из выбранных MEP-элементов кабеленесущей сети.
        ///
        /// Линейные элементы (CableTray, Conduit, Duct) разбиваются на промежуточные
        /// узлы через каждые SampleInterval футов — это позволяет найти ближайший узел
        /// даже если прибор стоит рядом с серединой длинного лотка, а не у его конца.
        ///
        /// Фитинги добавляются по коннекторам, как раньше.
        /// </summary>
        public void BuildFromElements(IList<Element> elements)
        {
            foreach (var elem in elements)
            {
                if (elem is MEPCurve)
                {
                    // Линейный элемент — разбиваем по геометрии кривой
                    var locationCurve = (elem.Location as LocationCurve)?.Curve;
                    if (locationCurve is Line line)
                    {
                        double length = line.Length;
                        int numSamples = Math.Max(2, (int)Math.Ceiling(length / SampleInterval) + 1);

                        var sampleNodes = new List<int>();
                        for (int s = 0; s < numSamples; s++)
                        {
                            // Нормализованный параметр от 0 до 1 вдоль линии
                            double t = s / (double)(numSamples - 1);
                            XYZ pt = line.Evaluate(t, normalized: true);
                            sampleNodes.Add(AddOrGetNode(pt));
                        }

                        // Соединяем соседние точки вдоль лотка
                        for (int s = 0; s < sampleNodes.Count - 1; s++)
                        {
                            double w = _positions[sampleNodes[s]].DistanceTo(_positions[sampleNodes[s + 1]]);
                            AddEdge(sampleNodes[s], sampleNodes[s + 1], w, isExisting: true);
                        }
                    }
                    else
                    {
                        // Нелинейная кривая — используем только коннекторы
                        AddConnectorEdges(elem);
                    }
                }
                else
                {
                    // Фитинг — соединяем все коннекторы между собой
                    AddConnectorEdges(elem);
                }
            }
        }

        /// <summary>
        /// Добавляет узлы и рёбра для элемента на основе его коннекторов.
        /// Используется для фитингов и нелинейных кривых.
        /// </summary>
        private void AddConnectorEdges(Element elem)
        {
            var connectors = GetConnectors(elem);
            if (connectors.Count == 0) return;

            var nodeIds = connectors.Select(c => AddOrGetNode(c.Origin)).ToList();

            for (int i = 0; i < nodeIds.Count; i++)
                for (int j = i + 1; j < nodeIds.Count; j++)
                {
                    double weight = _positions[nodeIds[i]].DistanceTo(_positions[nodeIds[j]]);
                    AddEdge(nodeIds[i], nodeIds[j], weight, isExisting: true);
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
