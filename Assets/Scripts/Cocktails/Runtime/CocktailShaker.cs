using System;
using MultiBar.Liquids;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace MultiBar.Cocktails
{
    /// <summary>
    /// A shaker: closes the vessel while its lid is on and turns real shaking movement into mixing progress.
    /// - Lid off: the shaker can be filled and poured out like any vessel.
    /// - Lid on: it is closed (nothing flows in or out) and, while it is held, shaking mixes the drink.
    /// The progress lives in the <see cref="LiquidContainer"/> (Mixedness) and travels with the liquid when it is poured.
    /// </summary>
    [RequireComponent(typeof(LiquidContainer))]
    [DisallowMultipleComponent]
    public sealed class CocktailShaker : MonoBehaviour
    {
        [Header("Lid")]
        [SerializeField] private ShakerLidSocket lidSocket;
        [Tooltip("With the lid on, nothing is poured out of the shaker or into it.")]
        [SerializeField] private bool closeWhenLidOn = true;

        [Header("Shaking")]
        [Tooltip("Speed (m/s) a stroke has to reach to count. Carrying the shaker around is slower than that.")]
        [SerializeField, Min(0.2f)] private float minStrokeSpeed = 1.0f;
        [Tooltip("How many strokes are needed to mix a drink completely.")]
        [SerializeField, Min(1)] private int strokesToMix = 10;
        [Tooltip("Shortest time between two strokes; filters hand jitter.")]
        [SerializeField, Min(0.02f)] private float strokeCooldown = 0.12f;
        [Tooltip("The shaker needs at least this much liquid (ml) to count as being shaken.")]
        [SerializeField, Min(0f)] private float minLiquid = 20f;
        [Tooltip("Only count strokes while a hand holds the shaker.")]
        [SerializeField] private bool requireHeld = true;

        [Header("Feedback")]
        [SerializeField] private ShakeProgressBar progressBar;
        [SerializeField, Min(0f)] private float barHeight = 0.2f;
        [SerializeField] private bool hapticsEnabled = true;
        [SerializeField, Range(0f, 1f)] private float strokeHapticAmplitude = 0.15f;
        [SerializeField, Range(0f, 1f)] private float doneHapticAmplitude = 0.7f;

        private const float VelocitySmoothing = 0.04f;
        private const float MaxPlausibleSpeed = 15f;
        private const float DoneBarTime = 1.5f;

        private LiquidContainer container;
        private XRGrabInteractable grab;
        private ShakeStrokeCounter counter;
        private Vector3 lastPosition;
        private Vector3 smoothedVelocity;
        private int lidState = -1; // -1 unknown, 0 off, 1 on
        private float lastDoneTime = float.NegativeInfinity;

        public bool IsLidOn => lidState == 1;
        public float Progress => container != null ? container.Mixedness : 0f;
        public bool IsMixed => container != null && !container.NeedsMixing;

        /// <summary>Raised once when the drink in the shaker has been shaken completely.</summary>
        public event Action<CocktailShaker> MixingCompleted;

        private void Awake()
        {
            container = GetComponent<LiquidContainer>();
            grab = GetComponent<XRGrabInteractable>();
            counter.Reset();
            lastPosition = transform.position;
            if (progressBar != null) progressBar.SetTarget(transform, barHeight);
        }

        private void OnDisable()
        {
            if (progressBar != null) progressBar.SetVisible(false);
        }

        private void OnDestroy()
        {
            if (progressBar != null) Destroy(progressBar.gameObject);
        }

        private void LateUpdate()
        {
            float deltaTime = Time.deltaTime;
            if (deltaTime <= 0f) return;

            UpdateLid();
            Vector3 velocity = MeasureVelocity(deltaTime);

            bool held = !requireHeld || (grab != null && grab.isSelected);
            bool canShake = IsLidOn && held && container.CurrentVolume >= minLiquid && container.Ingredients.Count >= 2;

            if (canShake)
            {
                if (counter.Step(velocity, Time.time, minStrokeSpeed, strokeCooldown)) RegisterStroke();
            }
            else
            {
                counter.Reset();
            }

            UpdateBar(held);
        }

        private void UpdateLid()
        {
            int state = lidSocket != null && lidSocket.HasLid ? 1 : 0;
            if (state == lidState) return;
            lidState = state;
            if (closeWhenLidOn) container.SetOpen(state == 0);
            counter.Reset();
        }

        private Vector3 MeasureVelocity(float deltaTime)
        {
            Vector3 position = transform.position;
            Vector3 raw = (position - lastPosition) / deltaTime;
            lastPosition = position;
            if (raw.sqrMagnitude > MaxPlausibleSpeed * MaxPlausibleSpeed) raw = Vector3.zero; // a teleport is not a shake

            float blend = 1f - Mathf.Exp(-deltaTime / VelocitySmoothing);
            smoothedVelocity = Vector3.Lerp(smoothedVelocity, raw, blend);
            return smoothedVelocity;
        }

        private void RegisterStroke()
        {
            bool wasMixed = !container.NeedsMixing;
            container.AddMixProgress(1f / strokesToMix);
            container.ReportShaking(0.7f);

            if (hapticsEnabled) HapticFeedback.Play(grab, strokeHapticAmplitude, 0.03f);

            if (!wasMixed && !container.NeedsMixing)
            {
                lastDoneTime = Time.time;
                if (hapticsEnabled) HapticFeedback.Play(grab, doneHapticAmplitude, 0.2f);
                MixingCompleted?.Invoke(this);
            }
        }

        private void UpdateBar(bool held)
        {
            if (progressBar == null) return;

            bool justDone = Time.time - lastDoneTime < DoneBarTime;
            bool show = IsLidOn && held && container.CurrentVolume >= minLiquid &&
                        (container.NeedsMixing || justDone);

            if (show != progressBar.Visible) progressBar.SetVisible(show);
            if (show) progressBar.SetProgress(container.Mixedness);
        }
    }
}
