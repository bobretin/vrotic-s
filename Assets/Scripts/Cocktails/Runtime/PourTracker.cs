using System.Collections.Generic;
using MultiBar.Liquids;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace MultiBar.Cocktails
{
    /// <summary>
    /// Listens to every pour of the scene (no component needed).
    /// - gives a light tick of vibration to the hand that holds the pouring vessel, every few millilitres;
    /// - remembers who poured into which vessel, so that hints can send their pulses to that very hand.
    /// Vibration only exists on controllers; with hand tracking the calls quietly do nothing.
    /// </summary>
    public static class PourTracker
    {
        /// <summary>Master switch for all pouring vibration (tick and hint pulses).</summary>
        public static bool HapticsEnabled = true;

        /// <summary>One tick of vibration per this many millilitres poured.</summary>
        public const float TickVolume = 10f;
        private const float TickAmplitude = 0.12f;
        private const float TickDuration = 0.025f;
        private const float StreamPause = 0.5f;

        private sealed class PourerState
        {
            public XRBaseInteractable grab;
            public float accumulated;
            public float lastTime;
        }

        private struct RecentPour
        {
            public PouringSource Source;
            public float Time;
        }

        private static readonly Dictionary<PouringSource, PourerState> pourers = new Dictionary<PouringSource, PourerState>();
        private static readonly Dictionary<LiquidContainer, RecentPour> recent = new Dictionary<LiquidContainer, RecentPour>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Initialize()
        {
            pourers.Clear();
            recent.Clear();
            PouringSource.Poured -= OnPoured;
            PouringSource.Poured += OnPoured;
        }

        /// <summary>The vessel that was recently (within <paramref name="maxAge"/> seconds) poured into <paramref name="target"/>, if it is held.</summary>
        public static bool TryGetRecentPourer(LiquidContainer target, float maxAge, out XRBaseInteractable grab)
        {
            grab = null;
            if (target == null || !recent.TryGetValue(target, out RecentPour pour)) return false;
            if (pour.Source == null || Time.time - pour.Time > maxAge) return false;
            if (!pourers.TryGetValue(pour.Source, out PourerState state)) return false;
            grab = state.grab;
            return grab != null;
        }

        private static void OnPoured(PouringSource source, LiquidContainer target, float milliliters)
        {
            if (source == null || target == null) return;

            if (!pourers.TryGetValue(source, out PourerState state))
            {
                if (pourers.Count > 32) Prune();
                state = new PourerState { grab = source.GetComponentInParent<XRBaseInteractable>() };
                pourers[source] = state;
            }

            float now = Time.time;
            if (now - state.lastTime > StreamPause) state.accumulated = 0f; // a new stream starts counting afresh
            state.lastTime = now;
            recent[target] = new RecentPour { Source = source, Time = now };

            if (!HapticsEnabled) return;
            state.accumulated += milliliters;
            if (state.accumulated < TickVolume) return;
            state.accumulated %= TickVolume;
            HapticFeedback.Play(state.grab, TickAmplitude, TickDuration);
        }

        private static void Prune()
        {
            var dead = new List<PouringSource>();
            foreach (KeyValuePair<PouringSource, PourerState> item in pourers)
                if (item.Key == null) dead.Add(item.Key);
            for (int i = 0; i < dead.Count; i++) pourers.Remove(dead[i]);

            var deadTargets = new List<LiquidContainer>();
            foreach (KeyValuePair<LiquidContainer, RecentPour> item in recent)
                if (item.Key == null) deadTargets.Add(item.Key);
            for (int i = 0; i < deadTargets.Count; i++) recent.Remove(deadTargets[i]);
        }
    }
}
