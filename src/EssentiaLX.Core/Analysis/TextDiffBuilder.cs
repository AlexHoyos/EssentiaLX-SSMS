using System;
using System.Collections.Generic;

namespace EssentiaLX.Core.Analysis
{
    public enum DiffLineKind
    {
        Unchanged,
        Removed,
        Added
    }

    public sealed class DiffLine
    {
        public DiffLineKind Kind { get; set; }
        public int? OldLineNumber { get; set; }
        public int? NewLineNumber { get; set; }
        public string Text { get; set; } = string.Empty;

        public string Prefix => Kind == DiffLineKind.Added ? "+ " : (Kind == DiffLineKind.Removed ? "- " : "  ");
        public string OldLineLabel => OldLineNumber.HasValue ? OldLineNumber.Value.ToString() : string.Empty;
        public string NewLineLabel => NewLineNumber.HasValue ? NewLineNumber.Value.ToString() : string.Empty;
    }

    /// <summary>
    /// Calcula diferencias línea por línea (LCS) entre el script original capturado antes del primer cambio
    /// y el script actual capturado al detener la sesión de seguimiento.
    /// </summary>
    public static class TextDiffBuilder
    {
        public static IReadOnlyList<DiffLine> BuildLineDiff(string originalText, string currentText)
        {
            string[] oldLines = SplitLines(originalText);
            string[] newLines = SplitLines(currentText);

            int m = oldLines.Length;
            int n = newLines.Length;

            // Recorte rápido de prefijo y sufijo idénticos para optimizar scripts grandes.
            int prefix = 0;
            while (prefix < m && prefix < n && string.Equals(oldLines[prefix], newLines[prefix], StringComparison.Ordinal))
            {
                prefix++;
            }

            int suffix = 0;
            while (suffix < (m - prefix) && suffix < (n - prefix) &&
                   string.Equals(oldLines[m - 1 - suffix], newLines[n - 1 - suffix], StringComparison.Ordinal))
            {
                suffix++;
            }

            var result = new List<DiffLine>(m + n);

            for (int i = 0; i < prefix; i++)
            {
                result.Add(new DiffLine
                {
                    Kind = DiffLineKind.Unchanged,
                    OldLineNumber = i + 1,
                    NewLineNumber = i + 1,
                    Text = oldLines[i]
                });
            }

            int midM = m - prefix - suffix;
            int midN = n - prefix - suffix;

            if (midM > 0 || midN > 0)
            {
                // Si el bloque central excede un umbral enorme, evitamos matriz O(M*N) pesada mostrando bloque removido + agregado.
                if ((long)midM * midN > 4_000_000L)
                {
                    for (int i = 0; i < midM; i++)
                    {
                        result.Add(new DiffLine
                        {
                            Kind = DiffLineKind.Removed,
                            OldLineNumber = prefix + i + 1,
                            Text = oldLines[prefix + i]
                        });
                    }
                    for (int j = 0; j < midN; j++)
                    {
                        result.Add(new DiffLine
                        {
                            Kind = DiffLineKind.Added,
                            NewLineNumber = prefix + j + 1,
                            Text = newLines[prefix + j]
                        });
                    }
                }
                else
                {
                    int[,] dp = new int[midM + 1, midN + 1];
                    for (int i = midM - 1; i >= 0; i--)
                    {
                        for (int j = midN - 1; j >= 0; j--)
                        {
                            if (string.Equals(oldLines[prefix + i], newLines[prefix + j], StringComparison.Ordinal))
                            {
                                dp[i, j] = dp[i + 1, j + 1] + 1;
                            }
                            else
                            {
                                dp[i, j] = Math.Max(dp[i + 1, j], dp[i, j + 1]);
                            }
                        }
                    }

                    int x = 0;
                    int y = 0;
                    while (x < midM && y < midN)
                    {
                        if (string.Equals(oldLines[prefix + x], newLines[prefix + y], StringComparison.Ordinal))
                        {
                            result.Add(new DiffLine
                            {
                                Kind = DiffLineKind.Unchanged,
                                OldLineNumber = prefix + x + 1,
                                NewLineNumber = prefix + y + 1,
                                Text = oldLines[prefix + x]
                            });
                            x++;
                            y++;
                        }
                        else if (dp[x + 1, y] >= dp[x, y + 1])
                        {
                            result.Add(new DiffLine
                            {
                                Kind = DiffLineKind.Removed,
                                OldLineNumber = prefix + x + 1,
                                Text = oldLines[prefix + x]
                            });
                            x++;
                        }
                        else
                        {
                            result.Add(new DiffLine
                            {
                                Kind = DiffLineKind.Added,
                                NewLineNumber = prefix + y + 1,
                                Text = newLines[prefix + y]
                            });
                            y++;
                        }
                    }

                    while (x < midM)
                    {
                        result.Add(new DiffLine
                        {
                            Kind = DiffLineKind.Removed,
                            OldLineNumber = prefix + x + 1,
                            Text = oldLines[prefix + x]
                        });
                        x++;
                    }

                    while (y < midN)
                    {
                        result.Add(new DiffLine
                        {
                            Kind = DiffLineKind.Added,
                            NewLineNumber = prefix + y + 1,
                            Text = newLines[prefix + y]
                        });
                        y++;
                    }
                }
            }

            for (int i = 0; i < suffix; i++)
            {
                int oldIdx = m - suffix + i;
                int newIdx = n - suffix + i;
                result.Add(new DiffLine
                {
                    Kind = DiffLineKind.Unchanged,
                    OldLineNumber = oldIdx + 1,
                    NewLineNumber = newIdx + 1,
                    Text = oldLines[oldIdx]
                });
            }

            return result;
        }

        private static string[] SplitLines(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return Array.Empty<string>();
            }
            return text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        }
    }
}
