using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

/// <summary>
/// Свайп по доске рецептов листает карточки: влево = следующая, вправо = предыдущая.
/// Не использует EventSystem/XRUIInputModule — каждый кадр сам опрашивает
/// NearFarInteractor'ы обеих рук: луч (raycast по коллайдеру доски) + состояние
/// курка (uiPressInput). Работает и с XR Device Simulator, и с реальными контроллерами.
/// </summary>
public class RecipeSwipeHandler : MonoBehaviour
{
    [Tooltip("Flipper that will receive Next/Prev calls.")]
    public RecipeCardFlipper flipper;

    [Tooltip("Минимальная длина свайпа в пикселях канваса.")]
    public float swipeThreshold = 80f;

    [Tooltip("Максимальная дальность луча для начала свайпа, метры.")]
    public float maxDistance = 5f;

    Collider boardCollider;
    NearFarInteractor activeInteractor;
    float startX;
    float currentX;
    static List<NearFarInteractor> interactors;

    void Awake()
    {
        boardCollider = GetComponent<Collider>();
        if (boardCollider == null)
            Debug.LogWarning("[RecipeSwipeHandler] Нет Collider на объекте " + name + " — свайп работать не будет.", this);
    }

    void OnEnable()
    {
        // Список интеракторов обновляем при включении доски (риг уже в сцене).
        if (interactors == null)
            interactors = new List<NearFarInteractor>();
        interactors.Clear();
        interactors.AddRange(FindObjectsByType<NearFarInteractor>(FindObjectsSortMode.None));
    }

    void Update()
    {
        if (flipper == null || boardCollider == null || interactors == null)
            return;

        if (activeInteractor == null)
        {
            // Ищем руку, у которой курок только что нажат и луч смотрит на доску.
            foreach (var nfi in interactors)
            {
                if (nfi == null || !nfi.isActiveAndEnabled)
                    continue;
                if (!nfi.uiPressInput.ReadWasPerformedThisFrame())
                    continue;
                if (TryRaycastX(nfi, out float x))
                {
                    activeInteractor = nfi;
                    startX = x;
                    currentX = x;
                    break;
                }
            }
            return;
        }

        // Свайп уже идёт: обновляем конечную точку, пока луч попадает в доску.
        if (!activeInteractor.isActiveAndEnabled || !activeInteractor.uiPressInput.ReadIsPerformed())
        {
            float dx = currentX - startX;
            activeInteractor = null;
            if (Mathf.Abs(dx) >= swipeThreshold)
            {
                if (dx < 0f)
                    flipper.Next();   // свайп влево — следующая карточка
                else
                    flipper.Prev();   // свайп вправо — предыдущая
            }
            return;
        }

        if (TryRaycastX(activeInteractor, out float cx))
            currentX = cx;
    }

    bool TryRaycastX(NearFarInteractor nfi, out float localX)
    {
        localX = 0f;
        Transform t = nfi.transform;
        var ray = new Ray(t.position, t.forward);
        if (!boardCollider.Raycast(ray, out RaycastHit hit, maxDistance))
            return false;
        localX = transform.InverseTransformPoint(hit.point).x;
        return true;
    }
}
