using UnityEngine;

namespace MultiBar.Cocktails
{
    /// <summary>
    /// Sets an order when the game starts, so that the hints can be used and tested without the guest system.
    /// Once the NPCs hand out orders themselves (CocktailOrder.Set), switch this component off or remove it.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CocktailOrderStarter : MonoBehaviour
    {
        [Tooltip("The order to start with. Empty = a random one from the book.")]
        [SerializeField] private CocktailRecipe startRecipe;
        [SerializeField] private CocktailRecipeBook book;

        private void Start()
        {
            CocktailRecipe recipe = startRecipe != null ? startRecipe : (book != null ? book.GetRandom() : null);
            if (recipe != null) CocktailOrder.Set(recipe);
        }
    }
}
