using MultiBar.Liquids;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace MultiBar.Cocktails
{
    /// <summary>
    /// Hint for the vessel a drink is being made in (a glass or the shaker). While the player holds the vessel,
    /// or has just poured into it, a small bar hangs over it: one row per ingredient of the current order.
    /// Each row fills while that ingredient is poured; the light zone is the accepted amount, the tick is the exact
    /// amount, and a row turns red when too much was poured. The hand that is pouring also gets a pulse when an
    /// ingredient enters its zone, reaches the exact amount, or goes over.
    /// The recipe comes from <see cref="CocktailOrder"/>; the whole thing is switched off with
    /// <c>CocktailOrder.Hints = HintMode.Off</c>. It does nothing while there is no order.
    /// </summary>
    [RequireComponent(typeof(LiquidContainer))]
    [DisallowMultipleComponent]
    public sealed class CocktailHintDisplay : MonoBehaviour
    {
        [Header("Amounts")]
        [Tooltip("Aim for this share of the vessel's capacity when no fixed volume is given.")]
        [SerializeField, Range(0.3f, 1f)] private float targetFill01 = 0.8f;
        [Tooltip("Millilitres of finished drink to aim for in this vessel. 0 = use the share of the capacity above. (The shaker needs a fixed amount, one glass worth.)")]
        [SerializeField, Min(0f)] private float fixedTargetVolume;

        [Header("Look")]
        [SerializeField] private Material barMaterial;
        [SerializeField, Min(0.05f)] private float barWidth = 0.13f;
        [SerializeField, Min(0f)] private float heightAbove = 0.22f;
        [Tooltip("The bar stays visible this long (seconds) after the last change, even when the vessel is not held.")]
        [SerializeField, Min(0f)] private float lingerSeconds = 4f;

        [Header("Vibration")]
        [SerializeField] private bool pulsesEnabled = true;

        private const int MaxRows = 7;                   // up to 6 ingredients + one row for "something else"
        private const int QuadsPerRow = 5;               // track, zone, fill, overshoot, tick
        private const int QuadCount = 1 + MaxRows * QuadsPerRow;
        private const float RowHeight = 0.011f;
        private const float RowGap = 0.004f;
        private const float Padding = 0.005f;
        private const float ForeignVisibleMl = 1.5f;
        private const float PourerMaxAge = 0.8f;

        private static readonly Color32 PanelColor = new Color32(14, 14, 20, 215);
        private static readonly Color32 TrackColor = new Color32(48, 50, 58, 255);
        private static readonly Color32 ZoneColor = new Color32(255, 255, 255, 80);
        private static readonly Color32 OverColor = new Color32(229, 72, 77, 255);
        private static readonly Color32 TickColor = new Color32(255, 255, 255, 255);
        private static readonly Color32 TickGoodColor = new Color32(80, 230, 110, 255);
        private static readonly Color32 ForeignColor = new Color32(214, 120, 40, 255);
        private static readonly Color32 Hidden = new Color32(0, 0, 0, 0);

        private LiquidContainer container;
        private XRBaseInteractable grab;
        private GameObject barObject;
        private MeshRenderer barRenderer;
        private Mesh mesh;
        private Vector3[] vertices;
        private Color32[] colors;
        private Camera viewer;
        private float nextCameraSearch;

        private readonly IngredientHint[] hints = new IngredientHint[MaxRows];
        private readonly float[] previousAmounts = new float[MaxRows];
        private int hintCount;
        private float foreignMl;

        private bool visible;
        private bool dirty;
        private float lastChangeTime = float.NegativeInfinity;
        private float lastVolume;
        private int startFrame;

        /// <summary>Millilitres of drink this vessel is aimed at.</summary>
        public float TargetVolume
        {
            get
            {
                if (fixedTargetVolume > 0f) return fixedTargetVolume;
                if (container == null) container = GetComponent<LiquidContainer>();
                return container != null ? container.Capacity * targetFill01 : 0f;
            }
        }

        private void Awake()
        {
            container = GetComponent<LiquidContainer>();
            grab = GetComponentInParent<XRBaseInteractable>();
            startFrame = Time.frameCount;
            BuildBar();
        }

        private void OnEnable()
        {
            container.ContentsChanged += OnContentsChanged;
            CocktailOrder.Changed += OnOrderChanged;
            lastVolume = container.CurrentVolume;
            ResetBaseline();
        }

        private void OnDisable()
        {
            if (container != null) container.ContentsChanged -= OnContentsChanged;
            CocktailOrder.Changed -= OnOrderChanged;
            SetVisible(false);
        }

        private void OnDestroy()
        {
            if (barObject != null) Destroy(barObject);
            if (mesh != null) Destroy(mesh);
        }

        private void Update()
        {
            bool wanted = WantsVisible();
            if (wanted != visible) SetVisible(wanted);
        }

        private void LateUpdate()
        {
            if (!visible) return;
            if (dirty)
            {
                dirty = false;
                Rebuild();
            }
            Place();
        }

        private bool WantsVisible()
        {
            if (CocktailOrder.Hints == HintMode.Off || CocktailOrder.Current == null) return false;
            if (!container.IsOpen) return false;
            bool held = grab != null && grab.isSelected;
            return held || Time.time - lastChangeTime < lingerSeconds;
        }

        private void SetVisible(bool value)
        {
            visible = value;
            if (barRenderer != null) barRenderer.enabled = value;
            if (value)
            {
                Rebuild();
                Place();
            }
        }

        private void OnOrderChanged(CocktailRecipe recipe)
        {
            ResetBaseline();
            dirty = true;
        }

        private void OnContentsChanged(LiquidContainer changed)
        {
            // The vessel announces itself once while it starts up: that is not a pour.
            if (Time.frameCount <= startFrame + 2)
            {
                lastVolume = container.CurrentVolume;
                ResetBaseline();
                return;
            }

            if (Mathf.Abs(container.CurrentVolume - lastVolume) > 0.01f) lastChangeTime = Time.time;
            lastVolume = container.CurrentVolume;
            dirty = true;
            CheckPulses();
        }

        // ---------------- vibration ----------------

        private void ResetBaseline()
        {
            hintCount = CocktailHints.Compute(CocktailOrder.Current, container.Ingredients, TargetVolume, hints, out foreignMl);
            for (int i = 0; i < MaxRows; i++) previousAmounts[i] = i < hintCount ? hints[i].Amount : 0f;
        }

        private void CheckPulses()
        {
            hintCount = CocktailHints.Compute(CocktailOrder.Current, container.Ingredients, TargetVolume, hints, out foreignMl);
            bool canPulse = pulsesEnabled && PourTracker.HapticsEnabled && CocktailOrder.Hints != HintMode.Off && CocktailOrder.Current != null;

            XRBaseInteractable pourer = null;
            bool havePourer = canPulse && PourTracker.TryGetRecentPourer(container, PourerMaxAge, out pourer);

            for (int i = 0; i < hintCount; i++)
            {
                float before = previousAmounts[i];
                float now = hints[i].Amount;
                previousAmounts[i] = now;
                if (!havePourer || now <= before + 0.01f) continue;

                // Strongest event wins when several are crossed at once.
                if (before <= hints[i].ZoneHigh && now > hints[i].ZoneHigh) HapticFeedback.Play(pourer, 0.9f, 0.14f);          // too much
                else if (before < hints[i].Target && now >= hints[i].Target) HapticFeedback.Play(pourer, 0.6f, 0.09f);        // exact amount
                else if (before < hints[i].ZoneLow && now >= hints[i].ZoneLow) HapticFeedback.Play(pourer, 0.28f, 0.04f);     // entered the zone
            }
        }

        // ---------------- drawing ----------------

        private void BuildBar()
        {
            vertices = new Vector3[QuadCount * 4];
            colors = new Color32[QuadCount * 4];

            var triangles = new int[QuadCount * 6];
            var uv = new Vector2[QuadCount * 4];
            var normals = new Vector3[QuadCount * 4];
            for (int q = 0; q < QuadCount; q++)
            {
                int v = q * 4;
                int t = q * 6;
                triangles[t] = v; triangles[t + 1] = v + 2; triangles[t + 2] = v + 1;
                triangles[t + 3] = v + 2; triangles[t + 4] = v + 3; triangles[t + 5] = v + 1;
                for (int k = 0; k < 4; k++) normals[v + k] = Vector3.back;
            }

            mesh = new Mesh { name = "CocktailHintBar", hideFlags = HideFlags.DontSave };
            mesh.MarkDynamic();
            mesh.vertices = vertices;
            mesh.uv = uv;
            mesh.normals = normals;
            mesh.colors32 = colors;
            mesh.triangles = triangles;

            barObject = new GameObject("HintBar_" + name);
            barObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            barRenderer = barObject.AddComponent<MeshRenderer>();
            barRenderer.sharedMaterial = barMaterial != null ? barMaterial : CreateFallbackMaterial();
            barRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            barRenderer.receiveShadows = false;
            barRenderer.enabled = false;
        }

        private static Material fallbackMaterial;

        private static Material CreateFallbackMaterial()
        {
            if (fallbackMaterial != null) return fallbackMaterial;
            Shader shader = Shader.Find("MultiBar/HintBar");
            if (shader == null) shader = Shader.Find("Sprites/Default");
            fallbackMaterial = new Material(shader) { hideFlags = HideFlags.DontSave };
            return fallbackMaterial;
        }

        private void Rebuild()
        {
            hintCount = CocktailHints.Compute(CocktailOrder.Current, container.Ingredients, TargetVolume, hints, out foreignMl);
            bool showForeign = foreignMl >= ForeignVisibleMl && hintCount < MaxRows;
            int rows = hintCount + (showForeign ? 1 : 0);
            if (rows == 0)
            {
                for (int q = 0; q < QuadCount; q++) Collapse(q);
                Upload();
                return;
            }

            float width = barWidth;
            float height = rows * RowHeight + (rows - 1) * RowGap;
            float top = height * 0.5f;

            WriteQuad(0, -width * 0.5f - Padding, -top - Padding, width * 0.5f + Padding, top + Padding, PanelColor);

            for (int r = 0; r < MaxRows; r++)
            {
                int first = 1 + r * QuadsPerRow;
                float yTop = top - r * (RowHeight + RowGap);
                float yBottom = yTop - RowHeight;

                if (r < hintCount) WriteIngredientRow(first, hints[r], yBottom, yTop, width);
                else if (r == hintCount && showForeign) WriteForeignRow(first, yBottom, yTop, width);
                else for (int k = 0; k < QuadsPerRow; k++) Collapse(first + k);
            }
            Upload();
        }

        private void WriteIngredientRow(int first, IngredientHint hint, float y0, float y1, float width)
        {
            float left = -width * 0.5f;
            float scale = Mathf.Max(0.001f, hint.ZoneHigh * 1.3f);
            System.Func<float, float> xOf = value => left + width * Mathf.Clamp01(value / scale);

            WriteQuad(first, left, y0, left + width, y1, TrackColor);
            WriteQuad(first + 1, xOf(hint.ZoneLow), y0, xOf(hint.ZoneHigh), y1, ZoneColor);

            Color32 fill = hint.Ingredient != null ? (Color32)new Color(hint.Ingredient.Color.r, hint.Ingredient.Color.g, hint.Ingredient.Color.b, 1f) : (Color32)Color.white;
            float filledTo = Mathf.Min(hint.Amount, hint.ZoneHigh);
            if (filledTo > 0.01f) WriteQuad(first + 2, left, y0, xOf(filledTo), y1, fill);
            else Collapse(first + 2);

            if (hint.Over) WriteQuad(first + 3, xOf(hint.ZoneHigh), y0, xOf(hint.Amount), y1, OverColor);
            else Collapse(first + 3);

            float tick = xOf(hint.Target);
            WriteQuad(first + 4, tick - 0.0009f, y0 - 0.0015f, tick + 0.0009f, y1 + 0.0015f, hint.InZone ? TickGoodColor : TickColor);
        }

        private void WriteForeignRow(int first, float y0, float y1, float width)
        {
            float left = -width * 0.5f;
            float share = Mathf.Clamp01(foreignMl / Mathf.Max(1f, TargetVolume * 0.12f));
            WriteQuad(first, left, y0, left + width, y1, TrackColor);
            Collapse(first + 1);
            WriteQuad(first + 2, left, y0, left + width * Mathf.Max(0.08f, share), y1, ForeignColor);
            Collapse(first + 3);
            Collapse(first + 4);
        }

        private void WriteQuad(int index, float x0, float y0, float x1, float y1, Color32 color)
        {
            int v = index * 4;
            vertices[v] = new Vector3(x0, y0, 0f);
            vertices[v + 1] = new Vector3(x1, y0, 0f);
            vertices[v + 2] = new Vector3(x0, y1, 0f);
            vertices[v + 3] = new Vector3(x1, y1, 0f);
            colors[v] = colors[v + 1] = colors[v + 2] = colors[v + 3] = color;
        }

        private void Collapse(int index)
        {
            int v = index * 4;
            vertices[v] = vertices[v + 1] = vertices[v + 2] = vertices[v + 3] = Vector3.zero;
            colors[v] = colors[v + 1] = colors[v + 2] = colors[v + 3] = Hidden;
        }

        private void Upload()
        {
            mesh.vertices = vertices;
            mesh.colors32 = colors;
            mesh.RecalculateBounds();
        }

        private void Place()
        {
            if (barObject == null) return;
            Vector3 position = transform.position + Vector3.up * heightAbove;
            barObject.transform.position = position;

            Camera cam = GetViewer();
            if (cam == null) return;
            Vector3 away = position - cam.transform.position;
            if (away.sqrMagnitude > 0.0001f) barObject.transform.rotation = Quaternion.LookRotation(away, Vector3.up);
        }

        private Camera GetViewer()
        {
            if (viewer != null && viewer.isActiveAndEnabled) return viewer;
            if (Time.unscaledTime < nextCameraSearch) return null;
            nextCameraSearch = Time.unscaledTime + 2f;
            viewer = Camera.main;
            if (viewer == null) viewer = FindFirstObjectByType<Camera>();
            return viewer;
        }
    }
}
