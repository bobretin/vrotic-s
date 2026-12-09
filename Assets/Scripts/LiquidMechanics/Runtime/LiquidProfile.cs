using System;
using UnityEngine;

namespace MultiBar.Liquids
{
    /// <summary>
    /// Inner cavity of a vessel as a stack of (possibly oval) rings, stored in the local space of the
    /// liquid object (which sits with an identity transform under the vessel root).
    /// Baked in the editor from the 3D glass model, then used by <see cref="LiquidVolumeMesh"/>.
    /// </summary>
    [CreateAssetMenu(menuName = "MultiBar/Liquid Profile", fileName = "LiquidProfile")]
    public sealed class LiquidProfile : ScriptableObject
    {
        [Serializable]
        public struct Ring
        {
            public float y;
            public float cx;
            public float cz;
            public float rx;
            public float rz;
        }

        [Tooltip("Rings from the bottom of the cavity to the rim.")]
        public Ring[] rings = new Ring[0];

        [Tooltip("Where the stream leaves the vessel, relative to the rim ring (1 = exactly on the inner edge).")]
        public float lipScale = 1.04f;

        [Tooltip("Cavity volume in local units cubed. Multiply by the vessel scale cubed to get real volume.")]
        public float cavityVolumeLocal;

        public string bakedFrom;

        public bool IsValid => rings != null && rings.Length >= 2;

        /// <summary>Share of the cavity volume (0..1) that lies below the given local height.</summary>
        public float VolumeFractionUpTo(float y)
        {
            if (!IsValid) return 0f;
            float total = 0f;
            float below = 0f;
            for (int i = 0; i < rings.Length - 1; i++)
            {
                Ring a = rings[i];
                Ring b = rings[i + 1];
                float height = b.y - a.y;
                if (height <= 0f) continue;
                float areaA = Mathf.PI * a.rx * a.rz;
                float areaB = Mathf.PI * b.rx * b.rz;
                total += 0.5f * (areaA + areaB) * height;
                if (y >= b.y)
                {
                    below += 0.5f * (areaA + areaB) * height;
                }
                else if (y > a.y)
                {
                    float t = (y - a.y) / height;
                    float areaAtY = Mathf.Lerp(areaA, areaB, t);
                    below += 0.5f * (areaA + areaAtY) * (y - a.y);
                }
            }
            return total > 0f ? Mathf.Clamp01(below / total) : 0f;
        }
    }
}
