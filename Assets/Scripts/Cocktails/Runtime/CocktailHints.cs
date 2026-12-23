using System.Collections.Generic;
using UnityEngine;

namespace MultiBar.Cocktails
{
    /// <summary>How much of one ingredient is in a vessel compared with what the recipe asks for (all in millilitres).</summary>
    public struct IngredientHint
    {
        public IngredientDefinition Ingredient;
        public float Amount;
        public float Target;
        /// <summary>Within [ZoneLow, ZoneHigh] the amount is accepted without losing points.</summary>
        public float ZoneLow;
        public float ZoneHigh;

        public bool InZone => Amount >= ZoneLow && Amount <= ZoneHigh;
        public bool Over => Amount > ZoneHigh;
    }

    /// <summary>Works out the amounts for a hint. Pure data in, data out; no scene access.</summary>
    public static class CocktailHints
    {
        /// <summary>
        /// Fills <paramref name="output"/> with one entry per liquid of the recipe (as many as fit) and returns how many.
        /// <paramref name="targetVolume"/> is the total amount of drink the player is aiming for in this vessel.
        /// <paramref name="foreignMl"/> is liquid that is not part of the recipe at all.
        /// </summary>
        public static int Compute(CocktailRecipe recipe, IReadOnlyDictionary<string, float> contents, float targetVolume,
            IngredientHint[] output, out float foreignMl)
        {
            foreignMl = 0f;
            if (recipe == null || contents == null || output == null || targetVolume <= 0f) return 0;

            float total = 0f;
            foreach (KeyValuePair<string, float> item in contents) total += Mathf.Max(0f, item.Value);

            int count = Mathf.Min(recipe.LiquidCount, output.Length);
            float inRecipe = 0f;
            float tolerance = recipe.Tolerance * targetVolume;
            for (int i = 0; i < count; i++)
            {
                IngredientDefinition ingredient = recipe.GetLiquid(i).ingredient;
                float amount = 0f;
                if (ingredient != null && contents.TryGetValue(ingredient.Id, out float volume)) amount = Mathf.Max(0f, volume);
                inRecipe += amount;

                float target = recipe.GetTargetShare(i) * targetVolume;
                output[i] = new IngredientHint
                {
                    Ingredient = ingredient,
                    Amount = amount,
                    Target = target,
                    ZoneLow = Mathf.Max(0f, target - tolerance),
                    ZoneHigh = target + tolerance
                };
            }

            foreignMl = Mathf.Max(0f, total - inRecipe);
            return count;
        }
    }
}
