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
    [Min(0f), Tooltip("Половина длительности перелистывания в секундах.")]
    public float halfFlipDuration = 0.22f;

    readonly HashSet<Vector2Control> swipedSticks = new HashSet<Vector2Control>();
    RectTransform currentContent;
    RectTransform incomingContent;
    UnityEngine.UI.Image incomingImage;
    TMP_Text incomingTitle;
    TMP_Text incomingIngredients;
    Coroutine slide;
    int index;

    void Awake()
    {
        if (!TryGetComponent<Canvas>(out var canvas) || canvas.renderMode != RenderMode.WorldSpace)
            return;

        if (!TryGetComponent<TrackedDeviceGraphicRaycaster>(out _))
            gameObject.AddComponent<TrackedDeviceGraphicRaycaster>();

        // Луч остаётся на доске во время сдвига её содержимого.
        if (!TryGetComponent<Graphic>(out _))
            gameObject.AddComponent<Image>().color = Color.clear;
    }

    void Start()
    {
        if (recipes != null && recipes.Length > 0)
            ShowRecipe(index);

        if (cardPivot == null)
            return;

        if (!cardPivot.TryGetComponent<UnityEngine.UI.RectMask2D>(out _))
            cardPivot.gameObject.AddComponent<UnityEngine.UI.RectMask2D>();

        currentContent = CreateContent("RecipeContent");
        incomingContent = CreateContent("IncomingRecipeContent");
        incomingContent.gameObject.SetActive(false);
        incomingImage = PrepareGraphic(cocktailImage);
        incomingTitle = PrepareGraphic(titleText);
        incomingIngredients = PrepareGraphic(ingredientsText);
    }

    RectTransform CreateContent(string name)
    {
        var contentObject = new GameObject(name, typeof(RectTransform));
        contentObject.layer = cardPivot.gameObject.layer;
        var content = (RectTransform)contentObject.transform;
        content.SetParent(cardPivot, false);
        content.anchorMin = Vector2.zero;
        content.anchorMax = Vector2.one;
        content.pivot = cardPivot.pivot;
        content.offsetMin = Vector2.zero;
        content.offsetMax = Vector2.zero;
        return content;
    }

    T PrepareGraphic<T>(T graphic) where T : UnityEngine.UI.MaskableGraphic
    {
        if (graphic == null)
            return null;

        graphic.maskable = true;
        graphic.raycastTarget = false;
        graphic.rectTransform.SetParent(currentContent, false);
        return Instantiate(graphic, incomingContent, false);
    }

    void Update()
    {
        swipedSticks.RemoveWhere(stick => !stick.device.added ||
            stick.ReadValue().sqrMagnitude <= StickReleaseThreshold * StickReleaseThreshold);
    }

    void OnDisable()
    {
        swipedSticks.Clear();
        if (slide != null)
        {
            StopCoroutine(slide);
            ResetSlide();
        }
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

        TrySlide(value.x < 0f ? 1 : -1);
    }

    public void Next() { TrySlide(1); }
    public void Prev() { TrySlide(-1); }

    void TrySlide(int direction)
    {
        if (!isActiveAndEnabled || slide != null || recipes == null || recipes.Length < 2)
            return;

        int nextIndex = (index + direction + recipes.Length) % recipes.Length;
        float duration = 2f * halfFlipDuration;
        float width = cardPivot != null ? cardPivot.rect.width : 0f;
        if (currentContent == null || duration <= 0f || width <= 0f)
        {
            ShowRecipe(nextIndex);
            return;
        }

        slide = StartCoroutine(SlideRoutine(nextIndex, width * direction, duration));
    }

    IEnumerator SlideRoutine(int nextIndex, float distance, float duration)
    {
        ApplyRecipe(recipes[nextIndex], incomingImage, incomingTitle, incomingIngredients);
        incomingContent.anchoredPosition = new Vector2(distance, 0f);
        incomingContent.gameObject.SetActive(true);

        for (float elapsed = 0f; elapsed < duration; elapsed += Time.unscaledDeltaTime)
        {
            float offset = distance * Mathf.SmoothStep(0f, 1f, elapsed / duration);
            currentContent.anchoredPosition = new Vector2(-offset, 0f);
            incomingContent.anchoredPosition = new Vector2(distance - offset, 0f);
            yield return null;
        }

        ShowRecipe(nextIndex);
        ResetSlide();
    }

    void ResetSlide()
    {
        currentContent.anchoredPosition = Vector2.zero;
        incomingContent.gameObject.SetActive(false);
        slide = null;
    }

    void ShowRecipe(int recipeIndex)
    {
        index = recipeIndex;
        ApplyRecipe(recipes[index], cocktailImage, titleText, ingredientsText);
    }

    static void ApplyRecipe(Recipe recipe, UnityEngine.UI.Image image, TMP_Text title, TMP_Text ingredients)
    {
        if (image != null) image.sprite = recipe.image;
        if (title != null) title.text = recipe.title;
        if (ingredients != null) ingredients.text = recipe.ingredients;
    }
}
