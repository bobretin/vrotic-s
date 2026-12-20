using UnityEngine;

namespace MultiBar.Cocktails
{
    /// <summary>
    /// One kind of ingredient (a liquid from a bottle, ice, a garnish...).
    /// A new bottle needs no code: create an asset of this type, put its Id into
    /// LiquidContainer.ingredientId of the bottle and use the asset in recipes.
    /// </summary>
    [CreateAssetMenu(menuName = "MultiBar/Cocktails/Ingredient", fileName = "Ingredient_New")]
    public sealed class IngredientDefinition : ScriptableObject
    {
        [Tooltip("Unique id. Must be the same text as LiquidContainer.ingredientId on the bottle that holds this ingredient.")]
        [SerializeField] private string id;
        [Tooltip("Name shown to the player.")]
        [SerializeField] private string displayName;
        [Tooltip("Colour of the liquid / of the item, used by hints and UI.")]
        [SerializeField] private Color color = Color.white;
        [Tooltip("Liquids are poured and measured in the vessel. Non-liquids (ice, garnish) are counted as pieces.")]
        [SerializeField] private bool isLiquid = true;

        public string Id => id;
        public string DisplayName => string.IsNullOrEmpty(displayName) ? id : displayName;
        public Color Color => color;
        public bool IsLiquid => isLiquid;

        private void OnValidate()
        {
            if (!string.IsNullOrWhiteSpace(id)) return;
            string assetName = name.StartsWith("Ingredient_") ? name.Substring("Ingredient_".Length) : name;
            id = assetName.Trim().ToLowerInvariant().Replace(' ', '_');
        }
    }
}
