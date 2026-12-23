using System;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Haptics;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace MultiBar.Cocktails
{
    /// <summary>
    /// Controller vibration for whoever is holding an object. Does nothing when the object is not held or when
    /// the hand has no vibration (hand tracking), so callers never need to check.
    /// </summary>
    public static class HapticFeedback
    {
        /// <summary>
        /// Raised for every vibration that is asked for, even when nothing can vibrate (not held, hand tracking).
        /// Lets sound effects, debug tools and tests follow the pulses: object, amplitude 0..1, duration in seconds.
        /// </summary>
        public static event Action<XRBaseInteractable, float, float> Requested;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Requested = null;

        public static void Play(XRBaseInteractable interactable, float amplitude, float duration)
        {
            if (interactable == null) return;
            Requested?.Invoke(interactable, amplitude, duration);
            if (!interactable.isSelected) return;

            var holders = interactable.interactorsSelecting;
            for (int i = 0; i < holders.Count; i++)
            {
                if (!(holders[i] is Component holder)) continue;
                HapticImpulsePlayer player = holder.GetComponentInParent<HapticImpulsePlayer>();
                if (player != null) player.SendHapticImpulse(Mathf.Clamp01(amplitude), Mathf.Max(0.01f, duration));
            }
        }
    }
}
