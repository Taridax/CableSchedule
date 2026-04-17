using Autodesk.Revit.DB;
using System;
using System.Collections.Generic;
using System.Linq;

namespace СableSchedule
{
    /// <summary>
    /// Реализация алгоритма Дейкстры для поиска кратчайшего пути
    /// в графе кабеленесущей сети.
    ///
    /// Виртуальные узлы (приборы) не добавляются в граф постоянно —
    /// они существуют только внутри одного вызова FindPath.
    /// Это позволяет использовать один граф для нескольких пар приборов.
    /// </summary>
    internal static class DijkstraSolver
    {
        /// <summary>
        /// Ищет кратчайший путь от source до target через граф кабеленесущей сети.
        /// </summary>
        /// <param name="graph">Граф сети (неизменяем)</param>
        /// <param name="source">Координаты первого прибора</param>
        /// <param name="target">Координаты второго прибора</param>
        /// <param name="proximityRadius">Радиус поиска ближайших узлов сети (футы)</param>
        /// <returns>
        /// Список XYZ-точек маршрута от source до target,
        /// или null если путь не найден.
        /// </returns>
        public static List<XYZ> FindPath(
            MepGraph graph,
            XYZ source,
            XYZ target,
            double proximityRadius)
        {
            // Ищем узлы сети рядом с каждым прибором
            var sourceNear = graph.FindNearby(source, proximityRadius);
            var targetNear = graph.FindNearby(target, proximityRadius);

            if (sourceNear.Count == 0 || targetNear.Count == 0)
                return null; // Ни один элемент трассы не попал в радиус

            // Виртуальные узлы для приборов добавляются поверх существующих:
            // sourceVirtual = n,  targetVirtual = n + 1
            int n = graph.NodeCount;
            int sourceVirtual = n;
            int targetVirtual = n + 1;
            int total = n + 2;

            // Инициализация массивов Дейкстры
            var dist = new double[total];
            var prev = new int[total];
            for (int i = 0; i < total; i++) { dist[i] = double.MaxValue; prev[i] = -1; }
            dist[sourceVirtual] = 0;

            // Очередь с приоритетом через SortedSet.
            // Элемент (расстояние, id узла); при равных расстояниях сортируем по id
            // чтобы обеспечить детерминированное поведение.
            // Item1 = расстояние, Item2 = id узла
            var queue = new SortedSet<(double, int)>(
                Comparer<(double, int)>.Create((a, b) =>
                    a.Item1 != b.Item1 ? a.Item1.CompareTo(b.Item1) : a.Item2.CompareTo(b.Item2)));

            queue.Add((0, sourceVirtual));

            while (queue.Count > 0)
            {
                var min = queue.Min;
                queue.Remove(min);
                double d = min.Item1;
                int u    = min.Item2;

                if (d > dist[u]) continue; // устаревшая запись
                if (u == targetVirtual) break; // нашли цель

                // Получаем соседей в зависимости от типа узла
                IEnumerable<(int neighbor, double weight)> neighbors;

                if (u == sourceVirtual)
                {
                    // Из виртуального узла прибора — ко всем ближайшим узлам сети
                    neighbors = sourceNear.Select(x => (x.nodeId, x.distance));
                }
                else
                {
                    // Из обычного узла сети — к соседям в графе
                    var graphNeighbors = graph.GetNeighbors(u).ToList();

                    // Если этот узел близко к целевому прибору — добавляем ребро к targetVirtual
                    var toTarget = targetNear.FirstOrDefault(x => x.nodeId == u);
                    if (toTarget.nodeId == u)
                        graphNeighbors.Add((targetVirtual, toTarget.distance));

                    neighbors = graphNeighbors;
                }

                foreach (var (v, weight) in neighbors)
                {
                    double newDist = d + weight;
                    if (newDist < dist[v])
                    {
                        dist[v] = newDist;
                        prev[v] = u;
                        queue.Add((newDist, v));
                    }
                }
            }

            if (dist[targetVirtual] == double.MaxValue)
                return null; // Путь не найден

            // Восстанавливаем путь из массива предшественников
            var pathIds = new List<int>();
            for (int cur = targetVirtual; cur != -1; cur = prev[cur])
                pathIds.Add(cur);
            pathIds.Reverse();

            // Переводим id узлов в XYZ-координаты
            return pathIds.Select(id =>
            {
                if (id == sourceVirtual) return source;
                if (id == targetVirtual) return target;
                return graph.GetPosition(id);
            }).ToList();
        }
    }
}
