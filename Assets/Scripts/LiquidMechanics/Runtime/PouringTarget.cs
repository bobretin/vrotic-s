using System.Collections.Generic;
using UnityEngine;

namespace MultiBar.Liquids
{
    [RequireComponent(typeof(LiquidContainer))]
    public class PouringTarget : MonoBehaviour
    {
        private static readonly List<PouringTarget> active = new List<PouringTarget>();

        /// <summary>All enabled vessels that can receive liquid.</summary>
        public static IReadOnlyList<PouringTarget> Active => active;

        [SerializeField] private Transform openingPoint;
        public LiquidContainer Container { get; private set; }
        public Vector3 OpeningPosition => openingPoint != null ? openingPoint.position : transform.position;

        private void Awake() => Container = GetComponent<LiquidContainer>();
        private void Reset() => Container = GetComponent<LiquidContainer>();

        private void OnEnable()
        {
            if (!active.Contains(this)) active.Add(this);
        }

        private void OnDisable() => active.Remove(this);
    }
}
