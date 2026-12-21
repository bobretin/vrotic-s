using System.Collections.Generic;
using MultiBar.Liquids;
using UnityEngine;

namespace MultiBar.Cocktails
{
    /// <summary>Outcome of comparing a served drink with a recipe. All factors are 0..1.</summary>
    public readonly struct CocktailResult
    {
        /// <summary>Final score 0..1.</summary>
        public readonly float Score;
        public readonly int Stars;
        /// <summary>How close the proportions of the ingredients are to the recipe.</summary>
        public readonly float Composition;
        /// <summary>Penalty factor for a glass that is not full enough (1 = full enough).</summary>
        public readonly float FillFactor;
        /// <summary>Penalty factor for a drink that was not shaken enough (1 = mixed or no shaking needed).</summary>
        public readonly float MixFactor;
        /// <summary>Penalty factor for missing ice / garnish (1 = all there or not tracked).</summary>
        public readonly float ExtrasFactor;
        /// <summary>Share of the drink that is something the recipe does not contain.</summary>
        public readonly float ForeignShare;
        /// <summary>How full the glass is (share of its capacity).</summary>
        public readonly float Fill01;
        public readonly bool IsEmpty;

        public CocktailResult(float score, int stars, float composition, float fillFactor, float mixFactor,
            float extrasFactor, float foreignShare, float fill01, bool isEmpty)
        {
            Score = score;
            Stars = stars;
            Composition = composition;
            FillFactor = fillFactor;
            MixFactor = mixFactor;
            ExtrasFactor = extrasFactor;
            ForeignShare = foreignShare;
            Fill01 = fill01;
            IsEmpty = isEmpty;
        }

        public override string ToString()
        {
            return IsEmpty
                ? "empty glass: score 0, 0 stars"
                : $"score {Score:P0}, {Stars} stars | composition {Composition:P0}, fill {FillFactor:P0} (glass {Fill01:P0}), " +
                  $"mix {MixFactor:P0}, extras {ExtrasFactor:P0}, foreign {ForeignShare:P0}";
        }
    }

    /// <summary>
    /// Compares what is in a glass with a <see cref="CocktailRecipe"/>. Pure data in, result out:
    /// no scene access, no per-frame cost. Call it when a drink is served (or for a hint, when contents change).
    /// </summary>
    public static class CocktailEvaluator
    {
        // How hard a deviation beyond the tolerance is punished.
        private const float Sensitivity = 2f;
        // Something the recipe does not contain is punished harder than a wrong amount.
        private const float ForeignWeight = 2f;
        private const float ForeignAllowance = 0.02f;
        private const float MinVolume = 0.5f;

        private const float EmptyGlassFloor = 0.4f;     // fill multiplier of a (nearly) empty glass
        private const float UnmixedFloor = 0.5f;        // mix multiplier of a drink that was not shaken at all
        private const float MissingExtraFloor = 0.75f;  // multiplier per completely missing extra

        /// <summary>Evaluates the drink in a glass; how well it was shaken is read from the glass itself.</summary>
        /// <param name="extras">Pieces in the glass by ingredient id (ice, garnish). Pass null when pieces are not
        /// tracked yet: the recipe's extras are then ignored instead of counted as missing.</param>
        public static CocktailResult Evaluate(CocktailRecipe recipe, LiquidContainer glass,
            IReadOnlyDictionary<string, int> extras = null)
        {
            if (recipe == null || glass == null) return default;
            return Evaluate(recipe, glass.Ingredients, glass.CurrentVolume, glass.Fill01, glass.Mixedness, extras);
        }

        /// <param name="mixedness">0 = not shaken, 1 = fully mixed. Ignored when the recipe needs no shaking.</param>
        public static CocktailResult Evaluate(CocktailRecipe recipe, LiquidContainer glass,
            float mixedness, IReadOnlyDictionary<string, int> extras = null)
        {
            if (recipe == null || glass == null) return default;
            return Evaluate(recipe, glass.Ingredients, glass.CurrentVolume, glass.Fill01, mixedness, extras);
        }

        /// <summary>
        /// How closely the proportions of a drink match a recipe, 0..1 (1 = exact, within the recipe's tolerance).
        /// Looks at the liquids only: not at the fill level, shaking or ice. Used to recognise which cocktail a drink is.
        /// </summary>
        public static float CompositionMatch(CocktailRecipe recipe, IReadOnlyDictionary<string, float> contents, float totalVolume)
        {
            if (recipe == null || contents == null || totalVolume <= MinVolume || recipe.TotalParts <= 0f) return 0f;
            return ComputeComposition(recipe, contents, totalVolume, out _);
        }

        private static float ComputeComposition(CocktailRecipe recipe, IReadOnlyDictionary<string, float> contents,
            float totalVolume, out float foreignShare)
        {
            float excess = 0f;
            float recipeShare = 0f;
            for (int i = 0; i < recipe.LiquidCount; i++)
            {
                IngredientDefinition ingredient = recipe.GetLiquid(i).ingredient;
                if (ingredient == null) continue;

                contents.TryGetValue(ingredient.Id, out float volume);
                float actual = Mathf.Max(0f, volume) / totalVolume;
                float target = recipe.GetTargetShare(i);
                recipeShare += actual;
                excess += Mathf.Max(0f, Mathf.Abs(actual - target) - recipe.Tolerance);
            }

            foreignShare = Mathf.Clamp01(1f - recipeShare);
            excess += ForeignWeight * Mathf.Max(0f, foreignShare - ForeignAllowance);
            return Mathf.Clamp01(1f - excess * Sensitivity);
        }

        public static CocktailResult Evaluate(CocktailRecipe recipe, IReadOnlyDictionary<string, float> contents,
            float totalVolume, float fill01, float mixedness = 1f, IReadOnlyDictionary<string, int> extras = null)
        {
            if (recipe == null || contents == null || totalVolume <= MinVolume || recipe.TotalParts <= 0f)
                return new CocktailResult(0f, 0, 0f, 0f, 0f, 1f, 0f, Mathf.Clamp01(fill01), true);

            // 1. Proportions of the liquids.
            float composition = ComputeComposition(recipe, contents, totalVolume, out float foreign);

            // 2. Glass filled enough.
            float fill = Mathf.Clamp01(fill01);
            float fillRatio = Mathf.Clamp01(fill / Mathf.Max(0.01f, recipe.MinFill01));
            float fillFactor = Mathf.Lerp(EmptyGlassFloor, 1f, fillRatio);

            // 3. Shaken enough.
            float mixFactor = recipe.RequiresShake
                ? Mathf.Lerp(UnmixedFloor, 1f, Mathf.Clamp01(mixedness))
                : 1f;

            // 4. Ice, garnish.
            float extrasFactor = 1f;
            if (extras != null)
            {
                for (int i = 0; i < recipe.ExtraCount; i++)
                {
                    CocktailRecipe.Extra extra = recipe.GetExtra(i);
                    if (extra.ingredient == null || extra.count <= 0) continue;
                    extras.TryGetValue(extra.ingredient.Id, out int have);
                    float ratio = Mathf.Clamp01(have / (float)extra.count);
                    extrasFactor *= Mathf.Lerp(MissingExtraFloor, 1f, ratio);
                }
            }

            float score = Mathf.Clamp01(composition * fillFactor * mixFactor * extrasFactor);
            return new CocktailResult(score, recipe.StarsFor(score), composition, fillFactor, mixFactor,
                extrasFactor, foreign, fill, false);
        }
    }
}
