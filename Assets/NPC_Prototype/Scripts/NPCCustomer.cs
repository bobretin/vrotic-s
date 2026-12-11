using System;
using System.Collections;
using UnityEngine;
using UnityEngine.UI;

public class NPCCustomer : MonoBehaviour
{
    [Header("UI")]
    [SerializeField] private GameObject orderCanvas;
    [SerializeField] private Image drinkIcon;

    [Header("Timings & Bounce")]
    [SerializeField] private float appearDuration = 0.5f;
    [SerializeField] private float reactionDelay = 0.6f;
    [SerializeField] private float disappearDuration = 0.4f;
    [SerializeField] private float bounceStrength = 1.9f; // Чем больше, тем сильнее отскок

    public bool CanAcceptDrink { get; private set; }
    public event Action OnDisappeared;

    private bool isServing;

    private void Start()
    {
        CanAcceptDrink = false;

        if (orderCanvas != null)
            orderCanvas.SetActive(false);

        transform.localScale = Vector3.zero;
        StartCoroutine(AppearRoutine());
    }

    public void SetOrderSprite(Sprite sprite)
    {
        if (drinkIcon == null) return;

        drinkIcon.color = Color.white;
        if (sprite != null)
            drinkIcon.sprite = sprite;
    }

    private IEnumerator AppearRoutine()
    {
        float duration = Mathf.Max(0.01f, appearDuration);
        float elapsed = 0f;

        while (elapsed < duration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.Clamp01(elapsed / duration);
            float scale = EaseOutBack(t, bounceStrength);
            transform.localScale = Vector3.one * scale;
            yield return null;
        }

        transform.localScale = Vector3.one;

        if (orderCanvas != null)
            orderCanvas.SetActive(true);

        CanAcceptDrink = true;
    }

    public void ServeDrink(DrinkType drinkType)
    {
        if (!CanAcceptDrink || isServing)
            return;

        isServing = true;
        CanAcceptDrink = false;
        StartCoroutine(ServeAndDisappearRoutine(drinkType));
    }

    private IEnumerator ServeAndDisappearRoutine(DrinkType drinkType)
    {
        if (drinkIcon != null)
            drinkIcon.color = (drinkType == DrinkType.Red) ? Color.red : Color.green;

        yield return new WaitForSeconds(reactionDelay);

        float duration = Mathf.Max(0.01f, disappearDuration);
        float elapsed = 0f;

        while (elapsed < duration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.Clamp01(elapsed / duration);
            // Слегка «вспухает» перед тем, как сжаться в точку (anticipation bounce)
            float scale = 1f - EaseInBack(t, bounceStrength);
            transform.localScale = Vector3.one * scale;
            yield return null;
        }

        transform.localScale = Vector3.zero;
        OnDisappeared?.Invoke();
        Destroy(gameObject);
    }

    private static float EaseOutBack(float t, float overshoot)
    {
        float c3 = overshoot + 1f;
        float tm1 = t - 1f;
        return 1f + c3 * tm1 * tm1 * tm1 + overshoot * tm1 * tm1;
    }

    private static float EaseInBack(float t, float overshoot)
    {
        float c3 = overshoot + 1f;
        return c3 * t * t * t - overshoot * t * t;
    }
}