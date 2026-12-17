using System;
using System.Collections.Generic;
using System.Linq;
using EssentiaLX.Scripting.Models;

namespace EssentiaLX.Scripting.Services
{
    public static class DependencySorter
    {
        /// <summary>
        /// Ordena tablas de padre a hijo (para INSERT/CREATE). Para DELETE/DROP basta invertir la lista.
        /// </summary>
        public static IReadOnlyList<string> SortParentsFirst(
            IEnumerable<string> tableNames,
            IEnumerable<ForeignKeyEdge> edges)
        {
            var nodes = new HashSet<string>(tableNames ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var inDegree = nodes.ToDictionary(n => n, _ => 0, StringComparer.OrdinalIgnoreCase);
            var adjacency = nodes.ToDictionary(n => n, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);

            foreach (var edge in edges ?? Enumerable.Empty<ForeignKeyEdge>())
            {
                if (string.Equals(edge.ParentTable, edge.ChildTable, StringComparison.OrdinalIgnoreCase)) continue;
                if (!nodes.Contains(edge.ParentTable) || !nodes.Contains(edge.ChildTable)) continue;

                if (adjacency[edge.ParentTable].Add(edge.ChildTable))
                {
                    inDegree[edge.ChildTable]++;
                }
            }

            var queue = new Queue<string>(inDegree.Where(kv => kv.Value == 0).Select(kv => kv.Key).OrderBy(k => k, StringComparer.OrdinalIgnoreCase));
            var ordered = new List<string>(nodes.Count);

            while (queue.Count > 0)
            {
                string current = queue.Dequeue();
                ordered.Add(current);
                foreach (string child in adjacency[current])
                {
                    inDegree[child]--;
                    if (inDegree[child] == 0)
                    {
                        queue.Enqueue(child);
                    }
                }
            }

            // Si existen ciclos FK, agregar los nodos restantes al final de forma determinista.
            foreach (string remaining in nodes.Where(n => !ordered.Contains(n, StringComparer.OrdinalIgnoreCase)).OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                ordered.Add(remaining);
            }

            return ordered;
        }
    }
}
