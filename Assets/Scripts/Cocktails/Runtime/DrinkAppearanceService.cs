using System.Collections.Generic;
using MultiBar.Liquids;
using UnityEngine;

namespace MultiBar.Cocktails
{
    /// <summary>
    /// Gives a finished cocktail its own colour. Watches every vessel of the scene; when what is in a vessel matches a
    /// recipe of the book, the vessel is told to use that recipe's colour for the mixed drink instead of the plain
    /// average of its ingredients. It reacts only when the contents change, never every frame.
    /// One of these in the scene is enough; vessels that appear later are picked up automatically.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class DrinkAppearanceService : MonoBehaviour
    {
        [SerializeField] private CocktailRecipeBook recipeBook;
        [Tooltip("How closely the proportions must match a recipe (0..1) before the drink gets its colour.")]
        [SerializeField, Range(0.3f, 1f)] private float matchThreshold = 0.75f;

        private readonly List<LiquidContainer> hooked = new List<LiquidContainer>();

        private void OnEnable()
        {
            LiquidContainer.Registered += Hook;
            LiquidContainer.Unregistered += Unhook;
            var existing = LiquidContainer.All;
            for (int i = 0; i < existing.Count; i++) Hook(existing[i]);
        }

        private void OnDisable()
        {
            LiquidContainer.Registered -= Hook;
            LiquidContainer.Unregistered -= Unhook;
            for (int i = hooked.Count - 1; i >= 0; i--)
            {
                if (hooked[i] == null) continue;
                hooked[i].ContentsChanged -= Apply;
                hooked[i].ClearMixedColorOverride();
            }
            hooked.Clear();
        }

        private void Hook(LiquidContainer container)
        {
            if (container == null || hooked.Contains(container)) return;
            hooked.Add(container);
            container.ContentsChanged += Apply;
            Apply(container);
        }

        private void Unhook(LiquidContainer container)
        {
            if (container == null || !hooked.Remove(container)) return;
            container.ContentsChanged -= Apply;
        }

        private void Apply(LiquidContainer container)
        {
            if (container == null) return;
            if (recipeBook == null || container.Ingredients.Count < 2)
            {
                container.ClearMixedColorOverride();
                return;
            }

            CocktailRecipe best = null;
            float bestMatch = matchThreshold;
            for (int i = 0; i < recipeBook.Count; i++)
            {
                CocktailRecipe recipe = recipeBook[i];
                if (recipe == null || !recipe.OverridesResultColor) continue;
                float match = CocktailEvaluator.CompositionMatch(recipe, container.Ingredients, container.CurrentVolume);
                if (match >= bestMatch)
                {
                    bestMatch = match;
                    best = recipe;
                }
            }

            if (best != null) container.SetMixedColorOverride(best.ResultColor);
            else container.ClearMixedColorOverride();
        }
    }
}
