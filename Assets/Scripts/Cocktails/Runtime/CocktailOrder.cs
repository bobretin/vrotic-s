using System;
using UnityEngine;

namespace MultiBar.Cocktails
{
    public enum HintMode
    {
        /// <summary>No hints at all: the player works only from the recipe card.</summary>
        Off = 0,
        /// <summary>A small bar with the amounts hangs over the vessel that is being filled.</summary>
        OnVessel = 1
    }

    /// <summary>
    /// The cocktail the player is making right now. Whoever hands out orders (the NPC system) calls
    /// <see cref="Set"/> when a guest orders and <see cref="Clear"/> when the drink is served;
    /// the hints read <see cref="Current"/>. Nothing else is needed to connect the two.
    /// </summary>
    public static class CocktailOrder
    {
        private static CocktailRecipe current;
        private static HintMode hints = HintMode.OnVessel;

        /// <summary>The recipe being made, or null when there is no order.</summary>
        public static CocktailRecipe Current => current;

        /// <summary>How much help the player gets. Can be changed at any time (difficulty setting).</summary>
        public static HintMode Hints
        {
            get => hints;
            set
            {
                if (hints == value) return;
                hints = value;
                Changed?.Invoke(current);
            }
        }

        /// <summary>Raised when the order or the hint mode changes.</summary>
        public static event Action<CocktailRecipe> Changed;

        public static void Set(CocktailRecipe recipe)
        {
            if (current == recipe) return;
            current = recipe;
            Changed?.Invoke(current);
        }

        public static void Clear() => Set(null);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            current = null;
            hints = HintMode.OnVessel;
            Changed = null;
        }
    }
}
