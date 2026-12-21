using UnityEngine;

namespace MultiBar.Liquids
{
    /// <summary>Immutable ingredient amounts extracted from a vessel.</summary>
    public sealed class LiquidPayload
    {
        public static readonly LiquidPayload Empty = new LiquidPayload(
            new string[0], new float[0], new Color[0]);

        private readonly string[] ids;
        private readonly float[] amounts;
        private readonly Color[] colors;

        public float Volume { get; }

        /// <summary>
        /// How thoroughly this liquid was mixed (shaken) in the vessel it came from, 0..1.
        /// A single pure ingredient counts as 0: it is not blended with anything yet.
        /// </summary>
        public float Mixedness { get; }

        internal LiquidPayload(string[] ids, float[] amounts, Color[] colors, float mixedness = 0f)
        {
            this.ids = ids;
            this.amounts = amounts;
            this.colors = colors;
            Mixedness = Mathf.Clamp01(mixedness);
            float volume = 0f;
            for (int i = 0; i < amounts.Length; i++) volume += Mathf.Max(0f, amounts[i]);
            Volume = volume;
        }

        public float GetAmount(string id)
        {
            for (int i = 0; i < ids.Length; i++)
                if (ids[i] == id) return amounts[i];
            return 0f;
        }

        public Color GetColor(string id)
        {
            for (int i = 0; i < ids.Length; i++)
                if (ids[i] == id) return colors[i];
            return Color.clear;
        }

        /// <summary>
        /// Delivers a proportional share that fits the target and returns the remainder.
        /// Neither a null nor a full target can destroy the payload.
        /// </summary>
        public LiquidPayload AddTo(LiquidContainer target)
        {
            if (Volume <= 0.0001f) return Empty;
            if (target == null || target.RemainingSpace <= 0.0001f) return this;

            float acceptedVolume = Mathf.Min(Volume, target.RemainingSpace);
            float acceptedRatio = acceptedVolume / Volume;
            string[] remainingIds = new string[ids.Length];
            float[] remainingAmounts = new float[ids.Length];
            Color[] remainingColors = new Color[ids.Length];
            int remainingCount = 0;

            // The target needs to know the state before the delivery to work out how well the new liquid blends in.
            LiquidContainer.MixSnapshot snapshot = target.BeginMixedDelivery(ids, amounts);

            for (int i = 0; i < ids.Length; i++)
            {
                float accepted = amounts[i] * acceptedRatio;
                float remaining = amounts[i] - accepted;
                if (accepted > 0f) target.AddIngredientFromPayload(ids[i], accepted, colors[i]);
                if (remaining <= 0.0001f) continue;
                remainingIds[remainingCount] = ids[i];
                remainingAmounts[remainingCount] = remaining;
                remainingColors[remainingCount] = colors[i];
                remainingCount++;
            }

            target.EndMixedDelivery(snapshot, acceptedVolume, Mixedness);

            if (remainingCount == 0) return Empty;
            if (remainingCount != ids.Length)
            {
                System.Array.Resize(ref remainingIds, remainingCount);
                System.Array.Resize(ref remainingAmounts, remainingCount);
                System.Array.Resize(ref remainingColors, remainingCount);
            }
            return new LiquidPayload(remainingIds, remainingAmounts, remainingColors, Mixedness);
        }
    }
}
