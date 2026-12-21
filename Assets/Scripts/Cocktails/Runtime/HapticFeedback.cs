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
        public static void Play(XRBaseInteractable interactable, float amplitude, float duration)
        {
            if (interactable == null || !interactable.isSelected) return;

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
