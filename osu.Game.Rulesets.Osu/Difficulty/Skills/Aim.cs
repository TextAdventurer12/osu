// Copyright (c) ppy Pty Ltd <contact@ppy.sh>. Licensed under the MIT Licence.
// See the LICENCE file in the repository root for full licence text.

using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Rulesets.Difficulty.Preprocessing;
using osu.Game.Rulesets.Difficulty.Skills;
using osu.Game.Rulesets.Difficulty.Utils;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Osu.Difficulty.Evaluators.Aim;
using osu.Game.Rulesets.Osu.Difficulty.Preprocessing;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Osu.Objects;

namespace osu.Game.Rulesets.Osu.Difficulty.Skills
{
    /// <summary>
    /// Represents the skill required to correctly aim at every object in the map with a uniform CircleSize and normalized distances.
    /// </summary>
    public class Aim : TimeSkill
    {
        // Snap hit probability distribution constants
        private const double snap_horizontal_aim_dev_mult = 1.0;
        private const double snap_contamination_factor = 3.0;
        private const double snap_contamination_proportion = 0.5 / 100;

        // Flow hit probability distribution constants
        private const double flow_horizontal_aim_dev_mult = 1.0;

        /// <summary>
        /// The shape of the flow distribution. Values below 1 make the miss probability change more gradually with skill than a normal distribution.
        /// This makes the miss penalty harsher on maps with consistent flow aim, as a player needs to be further below FC skill to miss often.
        /// </summary>
        private const double flow_exponent = 0.7;

        /// <summary>
        /// The skill to difficulty ratio at which <see cref="flow_exponent"/> has no effect. Higher values make flow aim worth less overall.
        /// </summary>
        private const double flow_exponent_pivot = 2.8;

        /// <summary>
        /// How strongly the player favours whichever of snap or flow aim is less likely to miss.
        /// 1 makes the combined miss probability the harmonic mean of the snap and flow miss probabilities; higher values approach the smaller of the two.
        /// Tuned to keep star ratings close to choosing snap or flow from the ratio of their difficulties.
        /// </summary>
        private const double snap_flow_probability_exponent = 5.0;

        public readonly bool IncludeSliders;

        public Aim(Mod[] mods, bool includeSliders)
            : base(mods)
        {
            IncludeSliders = includeSliders;
        }

        // The strain of the current object if it is snapped and if it is flowed.
        // Which of the two is used for an object is only decided in HitProbability, once the player's skill is known.
        private double currentSnapStrain;
        private double currentFlowStrain;

        // The strain built up by previous objects, which both of the above build on.
        // Previous objects are assumed to have been played with whichever aim style is easier for them.
        private double historyStrain;

        private readonly List<double> sliderStrains = new List<double>();

        /// <param name="skill">The player's skill.</param>
        /// <param name="difficulty">Unused; the snap and flow strains in <paramref name="components"/> are used instead.</param>
        /// <param name="components">The object's snap strain and flow strain, as returned by <see cref="DifficultyComponentsAt"/>.</param>
        protected override double HitProbability(double skill, double difficulty, double[] components)
        {
            if (skill <= 0) return 0;

            double snapMissProbability = snapMissProbabilityAt(skill, components[0]);
            double flowMissProbability = flowMissProbabilityAt(skill, components[1]);

            // The probability of snapping is calculated last, from how likely the player is to miss with each aim style.
            double pSnap = calculateSnapProbability(snapMissProbability, flowMissProbability);
            double pFlow = 1 - pSnap;

            return 1 - (pSnap * snapMissProbability + pFlow * flowMissProbability);
        }

        // The miss probabilities are calculated directly (rather than as 1 - hit probability) to keep their precision when they are very small,
        // since the snap probability depends on their ratio.
        private static double snapMissProbabilityAt(double skill, double difficulty)
        {
            if (difficulty <= 0) return 0;

            double d = DiffUtils.SQRT2 * difficulty;

            double baseMissProbability = missProbabilityOfBoth(DiffUtils.Erfc(skill / d), // Overshoot aim error
                DiffUtils.Erfc(skill / (d * snap_horizontal_aim_dev_mult))); // Sideways aim error

            double contaminatedMissProbability = DiffUtils.Erfc(skill / (d * snap_contamination_factor));

            return baseMissProbability * (1 - snap_contamination_proportion) + contaminatedMissProbability * snap_contamination_proportion;
        }

        private static double flowMissProbabilityAt(double skill, double difficulty)
        {
            if (difficulty <= 0) return 0;

            // Unlike snap there is no contamination, since the exponent already gives this distribution a longer tail.
            double deviations = flow_exponent_pivot * DiffUtils.Pow(skill / (difficulty * flow_exponent_pivot), flow_exponent);
            double x = deviations / DiffUtils.SQRT2;

            return missProbabilityOfBoth(DiffUtils.Erfc(x), // Overshoot aim error
                DiffUtils.Erfc(x / flow_horizontal_aim_dev_mult)); // Sideways aim error
        }

        /// <summary>
        /// The probability of missing when a hit requires succeeding at two independent events with the given miss probabilities.
        /// Equivalent to 1 - (1 - a)(1 - b).
        /// </summary>
        private static double missProbabilityOfBoth(double a, double b) => a + b - a * b;

        // A function that turns the snap and flow miss probabilities into the probability of snapping.
        // It has the constraints:
        // P(snap) + P(flow) = 1 (the object is always either snapped or flowed)
        // P(snap) = f(flowMiss/snapMiss), P(flow) = f(snapMiss/flowMiss) (ie snap and flow are symmetric and reversible)
        // Therefore: f(x) + f(1/x) = 1
        // 0 <= f(x) <= 1 (cannot have negative or greater than 100% probability of snapping or flowing)
        // This logistic function is a solution, which favours whichever style is less likely to miss and provides a tuneable constant.
        private static double calculateSnapProbability(double snapMissProbability, double flowMissProbability)
        {
            if (snapMissProbability == flowMissProbability)
                return 0.5;

            if (snapMissProbability == 0)
                return 1;

            if (flowMissProbability == 0)
                return 0;

            return DiffUtils.Logistic(-snap_flow_probability_exponent * Math.Log(flowMissProbability / snapMissProbability));
        }

        protected override double[] DifficultyComponentsAt(DifficultyHitObject current) => new[] { currentSnapStrain, currentFlowStrain };

        private double strainDecay(double ms) => DiffUtils.Pow(0.2, ms / 1000);

        protected override double StrainValueAt(DifficultyHitObject current)
        {
            if (Mods.Any(m => m is OsuModAutopilot))
                return 0;

            double decay = strainDecay(((OsuDifficultyHitObject)current).AdjustedDeltaTime);

            (double snapDifficulty, double flowDifficulty) = calculateAdjustedDifficulty(current);

            // The history is shared, rather than keeping separate snap and flow strains which build up as if every object was played with that style.
            // Separate strains would make patterns that alternate between snap and flow (e.g. jumps and streams) far too hard.
            currentSnapStrain = historyStrain * decay + snapDifficulty * (1 - decay);
            currentFlowStrain = historyStrain * decay + flowDifficulty * (1 - decay);
            historyStrain = historyStrain * decay + Math.Min(snapDifficulty, flowDifficulty) * (1 - decay);

            // A single representative strain is still needed for binning and strain counts.
            // Since the player will generally pick the easier aim style, the easier of the two strains is used.
            double currentStrain = Math.Min(currentSnapStrain, currentFlowStrain);

            if (current.BaseObject is Slider)
                sliderStrains.Add(currentStrain);

            return currentStrain;
        }

        /// <summary>
        /// Calculates the difficulty of <paramref name="current"/> if it is snapped and if it is flowed.
        /// </summary>
        private (double snap, double flow) calculateAdjustedDifficulty(DifficultyHitObject current)
        {
            const double skill_multiplier_snap = 78.3;
            const double skill_multiplier_agility = 32.5;
            const double skill_multiplier_flow = 251.0;
            const double skill_multiplier_spinner = 22.0;

            // Spinners must be spun regardless of aim style, so they add the same difficulty to both.
            if (current.BaseObject is Spinner)
            {
                double spinnerDifficulty = SpinnerEvaluator.EvaluateDifficultyOf(current) * skill_multiplier_spinner;
                return (spinnerDifficulty, spinnerDifficulty);
            }

            double snapDifficulty = SnapAimEvaluator.EvaluateDifficultyOf(current, IncludeSliders) * skill_multiplier_snap;
            double agilityDifficulty = AgilityEvaluator.EvaluateDifficultyOf(current) * skill_multiplier_agility;
            double flowDifficulty = FlowAimEvaluator.EvaluateDifficultyOf(current, IncludeSliders) * skill_multiplier_flow;

            (double snap, double flow) total = calculateTotalValue(snapDifficulty, agilityDifficulty, flowDifficulty);

            double multiplier = 1;

            if (Mods.Any(m => m is OsuModMagnetised))
            {
                float magnetisedStrength = Mods.OfType<OsuModMagnetised>().First().AttractionStrength.Value;
                multiplier *= 1.0 - magnetisedStrength;
            }

            multiplier *= 0.985 + DiffUtils.Pow(Math.Max(0, ((OsuDifficultyHitObject)current).OverallDifficulty), 2) / 4000;

            return (total.snap * multiplier, total.flow * multiplier);
        }

        private (double snap, double flow) calculateTotalValue(double snapDifficulty, double agilityDifficulty, double flowDifficulty)
        {
            const double skill_multiplier_total = 4.75;
            const double combined_snap_norm_exponent = 1.5;

            // We compare flow to combined snap and agility because snap by itself doesn't have enough difficulty to be above flow on streams
            // Agility on the other hand is supposed to measure the rate of cursor velocity changes while snapping
            // So snapping every circle on a stream requires an enormous amount of agility at which point it's easier to flow
            double combinedSnapDifficulty = DiffUtils.Norm(combined_snap_norm_exponent, snapDifficulty, agilityDifficulty);

            if (Mods.Any(m => m is OsuModTouchDevice))
            {
                agilityDifficulty = DiffUtils.Pow(agilityDifficulty, 0.89);
                snapDifficulty = DiffUtils.Pow(snapDifficulty, 0.93);
                combinedSnapDifficulty = DiffUtils.Norm(combined_snap_norm_exponent, snapDifficulty, agilityDifficulty);
            }

            if (Mods.Any(m => m is OsuModRelax))
            {
                combinedSnapDifficulty *= 0.75;
                flowDifficulty *= 0.6;
            }

            return (combinedSnapDifficulty * skill_multiplier_total, flowDifficulty * skill_multiplier_total);
        }

        public double GetDifficultSliders()
        {
            if (sliderStrains.Count == 0)
                return 0;

            double maxSliderStrain = sliderStrains.Max();

            if (maxSliderStrain == 0)
                return 0;

            return sliderStrains.Sum(strain => DiffUtils.Logistic(strain / maxSliderStrain, 0.5, 12.0));
        }

        public double CountTopWeightedSliders(double difficultyValue)
        {
            if (sliderStrains.Count == 0)
                return 0;

            double consistentTopStrain = difficultyValue * (1 - 0.9); // What would the top strain be if all strain values were identical

            if (consistentTopStrain == 0)
                return 0;

            // Use a weighted sum of all strains. Constants are arbitrary and give nice values
            return sliderStrains.Sum(s => DiffUtils.Logistic(s / consistentTopStrain, 0.88, 10, 1.1));
        }
    }
}
