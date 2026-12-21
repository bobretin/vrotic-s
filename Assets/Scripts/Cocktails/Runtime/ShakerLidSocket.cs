using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace MultiBar.Cocktails
{
    /// <summary>
    /// The seat of a shaker lid. A normal XR socket, but it only accepts objects that carry a <see cref="ShakerLid"/>,
    /// so a bottle or a glass cannot be pushed into it.
    /// </summary>
    public sealed class ShakerLidSocket : XRSocketInteractor
    {
        /// <summary>True while a lid sits in the socket.</summary>
        public bool HasLid => hasSelection && IsLid(firstInteractableSelected);

        public override bool CanHover(IXRHoverInteractable interactable)
        {
            return base.CanHover(interactable) && IsLid(interactable);
        }

        public override bool CanSelect(IXRSelectInteractable interactable)
        {
            return base.CanSelect(interactable) && IsLid(interactable);
        }

        private static bool IsLid(object interactable)
        {
            return interactable is Component component && component.GetComponentInParent<ShakerLid>() != null;
        }
    }
}
