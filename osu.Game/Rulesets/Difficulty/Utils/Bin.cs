// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;

namespace osu.Game.Rulesets.Difficulty.Utils
{
    public struct Bin
    {
        public double Difficulty;
        public double Time;
        public double NoteCount;

        /// <summary>
        /// The mean of each difficulty component of the notes in this bin. See <see cref="Skills.TimeSkill.DifficultyComponentsAt"/>.
        /// </summary>
        public double[] Components;

        /// <summary>
        /// Creates bins using 2D quantile-based binning.
        /// First splits notes into time quantiles (equal note counts), then splits each time quantile into difficulty quantiles.
        /// </summary>
        public static List<Bin> CreateBins(List<double> difficulties, List<double> times, int difficultyDimensionLength, int timeDimensionLength)
            => CreateBins(difficulties, times, null, difficultyDimensionLength, timeDimensionLength);

        /// <summary>
        /// Creates bins using 2D quantile-based binning, additionally averaging each of the per-note <paramref name="components"/> within each bin.
        /// </summary>
        public static List<Bin> CreateBins(List<double> difficulties, List<double> times, List<double[]>? components, int difficultyDimensionLength, int timeDimensionLength)
        {
            if (difficulties.Count == 0 || times.Count == 0 || difficultyDimensionLength <= 0 || timeDimensionLength <= 0)
                return new List<Bin>();

            int n = difficulties.Count;
            var bins = new List<Bin>();
            int componentCount = components is { Count: > 0 } ? components[0].Length : 0;

            // Calculate how many notes per time quantile
            int notesPerTimeQuantile = (int)Math.Ceiling((double)n / timeDimensionLength);

            // Split into time quantiles
            for (int timeQuantile = 0; timeQuantile < timeDimensionLength; timeQuantile++)
            {
                int startIdx = timeQuantile * notesPerTimeQuantile;
                int endIdx = Math.Min(startIdx + notesPerTimeQuantile, n);

                if (startIdx >= n) break;

                int quantileSize = endIdx - startIdx;

                // Extract difficulties and times for this time quantile
                var quantileDifficulties = new List<double>(quantileSize);
                var quantileTimes = new List<double>(quantileSize);
                var quantileComponents = new List<double[]>(quantileSize);

                for (int i = startIdx; i < endIdx; i++)
                {
                    quantileDifficulties.Add(difficulties[i]);
                    quantileTimes.Add(times[i]);
                    quantileComponents.Add(components?[i] ?? Array.Empty<double>());
                }

                // Sort by difficulty for this quantile
                int[] sortedIndices = Enumerable.Range(0, quantileSize)
                                                .OrderBy(i => quantileDifficulties[i])
                                                .ToArray();

                // Calculate how many notes per difficulty quantile
                int notesPerDiffQuantile = (int)Math.Ceiling((double)quantileSize / difficultyDimensionLength);

                // Split this time quantile into difficulty quantiles
                for (int diffQuantile = 0; diffQuantile < difficultyDimensionLength; diffQuantile++)
                {
                    int diffStartIdx = diffQuantile * notesPerDiffQuantile;
                    int diffEndIdx = Math.Min(diffStartIdx + notesPerDiffQuantile, quantileSize);

                    if (diffStartIdx >= quantileSize)
                        break;

                    // Notes with different easiest components must not be averaged together. For example, averaging a note which is only easy to snap
                    // with one which is only easy to flow would give a bin which is hard to play either way, despite both notes being easy.
                    var groups = sortedIndices[diffStartIdx..diffEndIdx].GroupBy(i => indexOfEasiestComponent(quantileComponents[i]));

                    foreach (var group in groups)
                    {
                        double diffSum = 0;
                        double timeSum = 0;
                        double[] componentSums = new double[componentCount];
                        int count = 0;

                        foreach (int originalIdx in group)
                        {
                            diffSum += quantileDifficulties[originalIdx];
                            timeSum += quantileTimes[originalIdx];

                            for (int c = 0; c < componentCount; c++)
                                componentSums[c] += quantileComponents[originalIdx][c];

                            count++;
                        }

                        bins.Add(new Bin
                        {
                            Difficulty = diffSum / count,
                            Time = timeSum / count,
                            NoteCount = count,
                            Components = componentSums.Select(sum => sum / count).ToArray()
                        });
                    }
                }
            }

            // Sort by time
            return bins.OrderBy(b => b.Time).ToList();
        }

        private static int indexOfEasiestComponent(double[] components)
        {
            int easiest = 0;

            for (int i = 1; i < components.Length; i++)
            {
                if (components[i] < components[easiest])
                    easiest = i;
            }

            return easiest;
        }
    }
}
