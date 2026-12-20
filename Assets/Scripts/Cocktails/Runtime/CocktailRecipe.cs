using System;
using UnityEngine;

namespace MultiBar.Cocktails
{
    /// <summary>
    /// What a cocktail must contain. Liquids are given as "parts" (2 : 1 : 1), the evaluator compares
    /// proportions, not millilitres, so it does not matter how much the player pours in total.
    /// </summary>
    [CreateAssetMenu(menuName = "MultiBar/Cocktails/Recipe", fileName = "Recipe_New")]
    public sealed class CocktailRecipe : ScriptableObject
    {
        [Serializable]
        public struct LiquidPart
        {
            public IngredientDefinition ingredient;
            [Min(0.01f)] public float parts;
        }

        [Serializable]
        public struct Extra
        {
            public IngredientDefinition ingredient;
            [Min(1)] public int count;
        }

        [Header("Info (also used by the NPC / recipe board)")]
        [SerializeField] private string displayName = "New cocktail";
        [SerializeField] private Sprite icon;

        [Header("Composition")]
        [SerializeField] private LiquidPart[] liquids = Array.Empty<LiquidPart>();
        [Tooltip("Pieces (ice, garnish). Counted separately from the liquid.")]
        [SerializeField] private Extra[] extras = Array.Empty<Extra>();

        [Header("Requirements")]
        [Tooltip("Allowed deviation of every ingredient share (0.10 = 10 percentage points) before points are lost.")]
        [SerializeField, Range(0.02f, 0.4f)] private float tolerance = 0.10f;
        [Tooltip("The glass must be filled at least to this level (share of its capacity) for the full score.")]
        [SerializeField, Range(0.1f, 1f)] private float minFill01 = 0.6f;
        [Tooltip("The drink must be mixed in the shaker.")]
        [SerializeField] private bool requiresShake = true;

        [Header("Look of the finished drink")]
        [Tooltip("When on, the mixed drink gets this colour instead of the plain average of its ingredients.")]
        [SerializeField] private bool overrideResultColor;
        [SerializeField] private Color resultColor = Color.white;

        [Header("Stars (score 0..1)")]
        [SerializeField, Range(0f, 1f)] private float oneStar = 0.30f;
        [SerializeField, Range(0f, 1f)] private float twoStars = 0.60f;
        [SerializeField, Range(0f, 1f)] private float threeStars = 0.85f;

        public string DisplayName => displayName;
        public Sprite Icon => icon;
        public int LiquidCount => liquids != null ? liquids.Length : 0;
        public int ExtraCount => extras != null ? extras.Length : 0;
        public float Tolerance => tolerance;
        public float MinFill01 => minFill01;
        public bool RequiresShake => requiresShake;
        public bool OverridesResultColor => overrideResultColor;
        public Color ResultColor => resultColor;

        public LiquidPart GetLiquid(int index) => liquids[index];
        public Extra GetExtra(int index) => extras[index];

        public float TotalParts
        {
            get
            {
                float total = 0f;
                for (int i = 0; i < LiquidCount; i++)
                    if (liquids[i].ingredient != null) total += Mathf.Max(0f, liquids[i].parts);
                return total;
            }
        }

        /// <summary>Share (0..1) the liquid at <paramref name="index"/> should have in the finished drink.</summary>
        public float GetTargetShare(int index)
        {
            float total = TotalParts;
            if (total <= 0f || liquids[index].ingredient == null) return 0f;
            return Mathf.Max(0f, liquids[index].parts) / total;
        }

        public int StarsFor(float score01)
        {
            if (score01 >= threeStars) return 3;
            if (score01 >= twoStars) return 2;
            if (score01 >= oneStar) return 1;
            return 0;
        }

        private void OnValidate()
        {
            twoStars = Mathf.Max(twoStars, oneStar);
            threeStars = Mathf.Max(threeStars, twoStars);
        }
    }
}
