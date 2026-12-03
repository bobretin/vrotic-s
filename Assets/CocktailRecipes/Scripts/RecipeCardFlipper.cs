using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.Controls;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Readers;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.UI;

/// <summary>
/// Показывает и перелистывает карточки рецептов по кнопкам и горизонтальному вводу XR.
/// </summary>
public class RecipeCardFlipper : MonoBehaviour, IScrollHandler
{
    const float StickSwipeThreshold = 0.65f;
    const float StickReleaseThreshold = 0.25f;

    [System.Serializable]
    public class Recipe
    {
        public string title;
        public Sprite image;
        [TextArea(1, 3)] public string ingredients;
    }

    [Header("Data")]
    public Recipe[] recipes;

    [Header("References")]
    public RectTransform cardPivot;
    public Image cocktailImage;
    public TMP_Text titleText;
    public TMP_Text ingredientsText;

    [Header("Animation")]
    public float halfFlipDuration = 0.22f;

    readonly HashSet<Vector2Control> swipedSticks = new HashSet<Vector2Control>();
    int index;
    bool flipping;

    void Awake()
    {
        if (!TryGetComponent<Canvas>(out var canvas) || canvas.renderMode != RenderMode.WorldSpace)
            return;

        if (!TryGetComponent<TrackedDeviceGraphicRaycaster>(out _))
            gameObject.AddComponent<TrackedDeviceGraphicRaycaster>();

        // Луч остаётся на доске, пока её содержимое поворачивается при перелистывании.
        if (!TryGetComponent<Graphic>(out _))
            gameObject.AddComponent<Image>().color = Color.clear;
    }

    void Start()
    {
        if (recipes != null && recipes.Length > 0)
            Apply();
    }

    void Update()
    {
        swipedSticks.RemoveWhere(stick => !stick.device.added ||
            stick.ReadValue().sqrMagnitude <= StickReleaseThreshold * StickReleaseThreshold);
    }

    void OnDisable()
    {
        swipedSticks.Clear();
    }

    public void OnScroll(PointerEventData eventData)
    {
        if (eventData is not TrackedDeviceEventData { interactor: NearFarInteractor interactor })
            return;

        var scrollInput = interactor.uiScrollInput;
        var action = scrollInput.inputSourceMode switch
        {
            XRInputValueReader.InputSourceMode.InputAction => scrollInput.inputAction,
            XRInputValueReader.InputSourceMode.InputActionReference => scrollInput.inputActionReference?.action,
            _ => null
        };
        if (action?.activeControl is not Vector2Control stick)
            return;

        // Действие UI Scroll инвертирует X, поэтому направление читаем со стика.
        Vector2 value = stick.ReadValue();
        float horizontal = Mathf.Abs(value.x);
        if (horizontal < StickSwipeThreshold || horizontal <= Mathf.Abs(value.y) || !swipedSticks.Add(stick))
            return;

        TryFlip(value.x < 0f ? 1 : -1);
    }

    public void Next() { TryFlip(1); }
    public void Prev() { TryFlip(-1); }

    void TryFlip(int dir)
    {
        if (flipping || recipes == null || recipes.Length == 0)
            return;
        StartCoroutine(FlipRoutine(dir));
    }

    IEnumerator FlipRoutine(int dir)
    {
        flipping = true;

        // Первая половина поворота ставит карточку ребром.
        for (float t = 0f; t < halfFlipDuration; t += Time.deltaTime)
        {
            float k = EaseInOut(t / halfFlipDuration);
            cardPivot.localEulerAngles = new Vector3(0f, Mathf.Lerp(0f, 90f * dir, k), 0f);
            yield return null;
        }

        index = (index + dir + recipes.Length) % recipes.Length;
        Apply();

        // Вторая половина поворота разворачивает новую карточку к игроку.
        for (float t = 0f; t < halfFlipDuration; t += Time.deltaTime)
        {
            float k = EaseInOut(t / halfFlipDuration);
            cardPivot.localEulerAngles = new Vector3(0f, Mathf.Lerp(-90f * dir, 0f, k), 0f);
            yield return null;
        }

        cardPivot.localEulerAngles = Vector3.zero;
        flipping = false;
    }

    void Apply()
    {
        Recipe r = recipes[index];
        if (cocktailImage != null) cocktailImage.sprite = r.image;
        if (titleText != null) titleText.text = r.title;
        if (ingredientsText != null) ingredientsText.text = r.ingredients;
    }

    static float EaseInOut(float t)
    {
        return t * t * (3f - 2f * t);
    }
}
