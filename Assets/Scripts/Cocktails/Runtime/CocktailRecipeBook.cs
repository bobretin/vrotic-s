using UnityEngine;

namespace MultiBar.Cocktails
{
    /// <summary>
    /// The list of all cocktails of the bar. Used to recognise what a drink is (for its colour)
    /// and as the source of orders (NPC picks a recipe from here).
    /// </summary>
    [CreateAssetMenu(menuName = "MultiBar/Cocktails/Recipe Book", fileName = "CocktailRecipeBook")]
    public sealed class CocktailRecipeBook : ScriptableObject
    {
        [SerializeField] private CocktailRecipe[] recipes = System.Array.Empty<CocktailRecipe>();

        public int Count => recipes != null ? recipes.Length : 0;
        public CocktailRecipe this[int index] => recipes[index];

        /// <summary>A random recipe of the book, or null when the book is empty.</summary>
        public CocktailRecipe GetRandom()
        {
            int count = Count;
            if (count == 0) return null;
            for (int attempt = 0; attempt < count; attempt++)
            {
                CocktailRecipe recipe = recipes[Random.Range(0, count)];
                if (recipe != null) return recipe;
            }
            return null;
        }
    }
}
