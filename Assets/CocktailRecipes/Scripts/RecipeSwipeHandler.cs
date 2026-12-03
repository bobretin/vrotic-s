using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// Swipes on the recipe board flip cards: left = next, right = prev.
/// Works with XR ray interactor drags (XRUIInputModule) and with the mouse.
/// </summary>
public class RecipeSwipeHandler : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
{
    [Tooltip("Flipper that will receive Next/Prev calls.")]
    public RecipeCardFlipper flipper;

    [Tooltip("Минимальная длина свайпа в пикселях канваса.")]
    public float swipeThreshold = 80f;

    Vector2 startLocal;
    bool valid;
    Canvas canvas;

    void Awake()
    {
        canvas = GetComponentInParent<Canvas>();
    }

    Camera EventCamera(PointerEventData eventData)
    {
        if (eventData.pressEventCamera != null)
            return eventData.pressEventCamera;
        if (canvas != null && canvas.worldCamera != null)
            return canvas.worldCamera;
        return Camera.main;
    }

    public void OnBeginDrag(PointerEventData eventData)
    {
        valid = RectTransformUtility.ScreenPointToLocalPointInRectangle(
            (RectTransform)transform, eventData.position, EventCamera(eventData), out startLocal);
    }

    public void OnDrag(PointerEventData eventData) { }

    public void OnEndDrag(PointerEventData eventData)
    {
        if (!valid || flipper == null)
            return;

        Vector2 endLocal;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                (RectTransform)transform, eventData.position, EventCamera(eventData), out endLocal))
            return;

        float dx = endLocal.x - startLocal.x;
        if (Mathf.Abs(dx) < swipeThreshold)
            return;

        if (dx < 0f)
            flipper.Next();   // свайп влево — следующая карточка
        else
            flipper.Prev();   // свайп вправо — предыдущая
    }
}
