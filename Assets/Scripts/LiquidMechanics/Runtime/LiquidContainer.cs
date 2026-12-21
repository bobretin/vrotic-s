using System.Collections.Generic;
using UnityEngine;

namespace MultiBar.Liquids
{
    /// <summary>
    /// Stores the exact volume of every ingredient in this vessel.
    /// The visible colour is a smoothed, volume-weighted mixture of those ingredients.
    /// </summary>
    [DisallowMultipleComponent]
    public class LiquidContainer : MonoBehaviour
    {
        [Header("Capacity (ml)")]
        [SerializeField, Min(1f)] private float capacity = 750f;
        [SerializeField, Min(0f)] private float startingVolume = 600f;
        [SerializeField] private string ingredientId = "juice";
        [SerializeField] private Color ingredientColor = new Color(1f, 0.32f, 0.04f, 1f);

        [Header("Liquid geometry")]
        [SerializeField] private Transform liquidVisual;
        [SerializeField] private Renderer liquidRenderer;
        [SerializeField] private LiquidVolumeMesh liquidVolumeMesh;
        [SerializeField] private bool anchorAtBottom = true;

        [Header("Mixture appearance")]
        [Tooltip("How quickly the visible liquid colour blends into the new mixture colour.")]
        [SerializeField, Min(0.1f)] private float colourBlendSpeed = 5f;
        [SerializeField, Min(0.1f)] private float mixingDuration = 1.8f;
        [Tooltip("Several ingredients that are not mixed yet: how strongly the colour of the last poured ingredient (the top layer) shows. 0 = plain average, 1 = only the top layer.")]
        [SerializeField, Range(0f, 1f)] private float unmixedTopBias = 0.75f;

        private readonly Dictionary<string, float> ingredients = new Dictionary<string, float>();
        private readonly Dictionary<string, Color> ingredientColors = new Dictionary<string, Color>();
        private Vector3 fullScale;
        private Vector3 fullPosition;
        private float bottomLocalY;
        private float currentVolume;
        private Color mixtureColor = new Color(0.2f, 0.6f, 1f, 1f);
        private Color visualMixtureColor = new Color(0.2f, 0.6f, 1f, 1f);
        private Color incomingMixtureColor = Color.white;
        private float mixingStrength;
        private MaterialPropertyBlock propertyBlock;
        private bool initialized;
        private float mixProgress;
        private const float DustVolume = 0.5f; // ml
        private bool open = true;
        private string lastAddedId;
        private bool hasMixedColorOverride;
        private Color mixedColorOverride;

        public float Capacity => capacity;
        public float CurrentVolume => currentVolume;
        public float Fill01 => capacity <= 0f ? 0f : Mathf.Clamp01(currentVolume / capacity);
        public float RemainingSpace => Mathf.Max(0f, capacity - currentVolume);
        public IReadOnlyDictionary<string, float> Ingredients => ingredients;
        public string IngredientId => ingredientId;
        public Color IngredientColor => ingredientColor;
        public Color MixtureColor => mixtureColor;
        public Color VisualMixtureColor => visualMixtureColor;
        public Color IncomingMixtureColor => incomingMixtureColor;
        public float MixingStrength => mixingStrength;
        public LiquidVolumeMesh VolumeMesh => liquidVolumeMesh;

        /// <summary>Raised whenever liquid is added or removed (also once at start). Hints and UI listen to this instead of polling.</summary>
        public event System.Action<LiquidContainer> ContentsChanged;

        /// <summary>
        /// How thoroughly the ingredients are mixed (shaken), 0..1. With a single ingredient there is nothing
        /// to mix, so it reads 1. When a second ingredient joins, it starts at 0 and has to be shaken up.
        /// </summary>
        public float Mixedness => ingredients.Count <= 1 ? 1f : mixProgress;

        /// <summary>True while at least two ingredients are in the vessel and they are not mixed yet.</summary>
        public bool NeedsMixing => ingredients.Count >= 2 && mixProgress < 0.999f;

        /// <summary>A closed vessel (a shaker with its lid on) neither pours nor receives liquid.</summary>
        public bool IsOpen => open;

        public event System.Action<LiquidContainer> MixednessChanged;
        public event System.Action<LiquidContainer> OpenChanged;

        // ---- registry of all vessels in the scene (same idea as PouringTarget.Active) ----
        private static readonly List<LiquidContainer> registry = new List<LiquidContainer>();
        public static IReadOnlyList<LiquidContainer> All => registry;
        public static event System.Action<LiquidContainer> Registered;
        public static event System.Action<LiquidContainer> Unregistered;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            registry.Clear();
            Registered = null;
            Unregistered = null;
        }

        #if UNITY_EDITOR
        private void OnValidate()
        {
            if (Application.isPlaying || liquidVisual == null) return;
            if (liquidRenderer == null) liquidRenderer = liquidVisual.GetComponent<Renderer>();
            if (liquidRenderer == null) return;
            mixtureColor = ingredientColor;
            visualMixtureColor = ingredientColor;
            ApplyVisualColor();
            LiquidVolumeMesh previewMesh = liquidVolumeMesh != null ? liquidVolumeMesh : liquidVisual.GetComponent<LiquidVolumeMesh>();
            if (previewMesh != null) previewMesh.RefreshEditorColor();
        }
        #endif

        private void Awake()
        {
            CacheVisualGeometry();
            InitializeContents();
        }

        private void OnEnable()
        {
            if (Application.isPlaying && !registry.Contains(this))
            {
                registry.Add(this);
                Registered?.Invoke(this);
            }
            if (!initialized && Application.isPlaying)
            {
                CacheVisualGeometry();
                InitializeContents();
            }
        }

        private void OnDisable()
        {
            if (registry.Remove(this)) Unregistered?.Invoke(this);
        }

        private void Update()
        {
            if (!initialized) return;
            float blend = 1f - Mathf.Exp(-colourBlendSpeed * Time.deltaTime);
            visualMixtureColor = Color.Lerp(visualMixtureColor, mixtureColor, blend);
            mixingStrength = Mathf.Max(0f, mixingStrength - Time.deltaTime / Mathf.Max(0.1f, mixingDuration));
            ApplyVisualColor();
        }

        private void CacheVisualGeometry()
        {
            if (liquidVisual != null)
            {
                fullScale = liquidVisual.localScale;
                fullPosition = liquidVisual.localPosition;
                bottomLocalY = fullPosition.y - fullScale.y;
                if (liquidVolumeMesh == null) liquidVolumeMesh = liquidVisual.GetComponent<LiquidVolumeMesh>();
                if (liquidVolumeMesh == null) liquidVolumeMesh = liquidVisual.gameObject.AddComponent<LiquidVolumeMesh>();
                Transform vesselBody = liquidVisual.parent != null ? liquidVisual.parent.Find("Body") : null;
                if (vesselBody != null) liquidVolumeMesh.Configure(vesselBody);
                if (liquidRenderer == null) liquidRenderer = liquidVisual.GetComponent<Renderer>();
                LiquidMixingVisual mixingVisual = liquidVisual.GetComponent<LiquidMixingVisual>();
                if (mixingVisual == null) mixingVisual = liquidVisual.gameObject.AddComponent<LiquidMixingVisual>();
                mixingVisual.Configure(this);
            }
            if (propertyBlock == null) propertyBlock = new MaterialPropertyBlock();
        }

        private void InitializeContents()
        {
            capacity = Mathf.Max(1f, capacity);
            currentVolume = Mathf.Clamp(startingVolume, 0f, capacity);
            ingredients.Clear();
            ingredientColors.Clear();
            mixingStrength = 0f;
            mixProgress = 0f;
            if (currentVolume > 0f)
            {
                string id = string.IsNullOrWhiteSpace(ingredientId) ? "ingredient" : ingredientId;
                ingredients[id] = currentVolume;
                ingredientColors[id] = ingredientColor;
            }
            initialized = true;
            RecalculateColor();
            visualMixtureColor = mixtureColor;
            RefreshVisuals();
        }

        /// <summary>Used by setup tools; retained for compatibility with existing scene objects.</summary>
        public void Configure(float newCapacity, float initialVolume, string id, Color color, Transform visual)
        {
            capacity = Mathf.Max(1f, newCapacity);
            startingVolume = Mathf.Clamp(initialVolume, 0f, capacity);
            ingredientId = string.IsNullOrWhiteSpace(id) ? "ingredient" : id;
            ingredientColor = color;
            liquidVisual = visual;
            liquidRenderer = visual != null ? visual.GetComponent<Renderer>() : null;
            liquidVolumeMesh = visual != null ? visual.GetComponent<LiquidVolumeMesh>() : null;
            CacheVisualGeometry();
            InitializeContents();
        }

        /// <summary>Adds one ingredient and returns the volume that was actually accepted.</summary>
        public float AddColoredLiquid(string id, float requestedAmount, Color color)
        {
            float volumeBefore = currentVolume;
            int countBefore = ingredients.Count;
            float accepted = AddIngredientCore(id, requestedAmount, color);
            // A plain addition is not blended with what is already in the vessel.
            if (accepted > 0f) ApplyMixOnAdd(volumeBefore, countBefore, accepted, 0f, 0f);
            return accepted;
        }

        private float AddIngredientCore(string id, float requestedAmount, Color color)
        {
            float accepted = Mathf.Min(Mathf.Max(0f, requestedAmount), RemainingSpace);
            if (accepted <= 0.0001f) return 0f;
            if (string.IsNullOrWhiteSpace(id)) id = "unknown";

            float previousVolume = currentVolume;
            if (!ingredients.ContainsKey(id)) ingredients[id] = 0f;
            ingredients[id] += accepted;
            ingredientColors[id] = color;
            lastAddedId = id;
            currentVolume = Mathf.Min(capacity, currentVolume + accepted);
            if (previousVolume > 0.0001f)
            {
                incomingMixtureColor = color;
                NotifyIncomingLiquid(accepted);
            }
            RecalculateColor();
            RefreshVisuals();
            return accepted;
        }

        public float AddLiquid(string id, float requestedAmount, Color color)
        {
            return AddColoredLiquid(id, requestedAmount, color);
        }

        public float GetIngredientAmount(string id)
        {
            return !string.IsNullOrEmpty(id) && ingredients.TryGetValue(id, out float amount) ? amount : 0f;
        }

        public float GetIngredientFraction(string id)
        {
            return currentVolume <= 0.0001f ? 0f : GetIngredientAmount(id) / currentVolume;
        }

        /// <summary>Extracts a proportional payload while reducing this vessel immediately.</summary>
        public LiquidPayload ExtractLiquid(float requestedAmount)
        {
            float removed = Mathf.Min(Mathf.Max(0f, requestedAmount), currentVolume);
            if (removed <= 0.0001f) return LiquidPayload.Empty;

            float ratio = removed / currentVolume;
            int count = ingredients.Count;
            string[] ids = new string[count];
            float[] amounts = new float[count];
            Color[] colors = new Color[count];
            int index = 0;
            foreach (KeyValuePair<string, float> item in ingredients)
            {
                ids[index] = item.Key;
                amounts[index] = item.Value * ratio;
                colors[index] = ingredientColors.TryGetValue(item.Key, out Color stored) ? stored : ingredientColor;
                index++;
            }

            float payloadMixedness = ingredients.Count >= 2 ? mixProgress : 0f;
            RemoveLiquid(removed);
            return new LiquidPayload(ids, amounts, colors, payloadMixedness);
        }

        /// <summary>Removes a proportional share of every ingredient in this vessel.</summary>
        public float RemoveLiquid(float requestedAmount)
        {
            float removed = Mathf.Min(Mathf.Max(0f, requestedAmount), currentVolume);
            if (removed <= 0.0001f) return 0f;

            float ratio = removed / currentVolume;
            var keys = new List<string>(ingredients.Keys);
            foreach (string key in keys)
            {
                ingredients[key] -= ingredients[key] * ratio;
                if (ingredients[key] <= 0.0001f) ingredients.Remove(key);
            }

            currentVolume = Mathf.Max(0f, currentVolume - removed);
            if (currentVolume < DustVolume)
            {
                // A drop that is left over is not worth keeping: the vessel counts as empty (and has no mixing state).
                currentVolume = 0f;
                ingredients.Clear();
            }
            if (currentVolume <= 0.0001f || ingredients.Count < 2) mixProgress = 0f;
            RecalculateColor();
            RefreshVisuals();
            return removed;
        }

        public float TransferTo(LiquidContainer target, float requestedAmount)
        {
            if (target == null || target == this) return 0f;
            float amount = Mathf.Min(Mathf.Max(0f, requestedAmount), currentVolume, target.RemainingSpace);
            if (amount <= 0.0001f) return 0f;

            LiquidPayload payload = ExtractLiquid(amount);
            LiquidPayload remainder = payload.AddTo(target);
            if (remainder.Volume > 0.0001f) remainder = remainder.AddTo(this);
            return amount - remainder.Volume;
        }

        public bool HasLiquidAtWorldPoint(Vector3 point)
        {
            return liquidVolumeMesh != null
                ? liquidVolumeMesh.ContainsWorldPoint(point)
                : currentVolume > 0.001f;
        }

        public bool HasLiquidAtOpening(Vector3 opening)
        {
            return TryGetWetOpening(opening, out _);
        }

        public bool TryGetWetOpening(Vector3 opening, out Vector3 flowPoint)
        {
            if (liquidVolumeMesh != null)
                return liquidVolumeMesh.TryGetWetOpening(opening, out flowPoint);
            flowPoint = opening;
            return currentVolume > 0.001f;
        }

        public void NotifyIncomingLiquid(float amount)
        {
            if (amount <= 0f) return;
            float impulse = Mathf.Clamp01(amount / Mathf.Max(1f, capacity * 0.025f));
            mixingStrength = Mathf.Clamp01(Mathf.Max(mixingStrength, 0.35f + impulse * 0.65f));
            if (liquidVolumeMesh != null) liquidVolumeMesh.AddSlosh(0.35f + impulse * 0.65f);
        }

        /// <summary>Opens or closes the vessel (a shaker lid). While closed, nothing is poured out or in.</summary>
        public void SetOpen(bool value)
        {
            if (open == value) return;
            open = value;
            OpenChanged?.Invoke(this);
        }

        /// <summary>Adds shaking progress. Only counts while there are at least two ingredients.</summary>
        public void AddMixProgress(float amount)
        {
            if (ingredients.Count < 2 || amount <= 0f) return;
            float before = mixProgress;
            mixProgress = Mathf.Clamp01(mixProgress + amount);
            RecalculateColor();
            if (!Mathf.Approximately(before, mixProgress)) MixednessChanged?.Invoke(this);
        }

        /// <summary>Makes the liquid swirl visibly (0..1), e.g. while the vessel is being shaken.</summary>
        public void ReportShaking(float intensity01)
        {
            mixingStrength = Mathf.Max(mixingStrength, Mathf.Clamp01(intensity01));
        }

        // ---- delivery of a LiquidPayload: the payload tells how mixed it is, the vessel works out the result ----

        internal readonly struct MixSnapshot
        {
            public readonly float Volume;
            public readonly int IngredientCount;
            public readonly float Similarity;

            public MixSnapshot(float volume, int ingredientCount, float similarity)
            {
                Volume = volume;
                IngredientCount = ingredientCount;
                Similarity = similarity;
            }
        }

        internal MixSnapshot BeginMixedDelivery(string[] ids, float[] amounts)
        {
            return new MixSnapshot(currentVolume, ingredients.Count, CompositionSimilarity(ids, amounts));
        }

        internal float AddIngredientFromPayload(string id, float amount, Color color)
        {
            return AddIngredientCore(id, amount, color);
        }

        internal void EndMixedDelivery(MixSnapshot snapshot, float deliveredVolume, float payloadMixedness)
        {
            if (deliveredVolume <= 0f) return;
            ApplyMixOnAdd(snapshot.Volume, snapshot.IngredientCount, deliveredVolume, payloadMixedness, snapshot.Similarity);
        }

        /// <summary>
        /// Blends the mixing state of what was already here with what has just been added.
        /// Liquid that is already mixed only counts as mixed to the degree it resembles what it joins.
        /// </summary>
        private void ApplyMixOnAdd(float volumeBefore, int countBefore, float added, float addedMixedness, float similarity)
        {
            ApplyMixOnAddCore(volumeBefore, countBefore, added, addedMixedness, similarity);
            RecalculateColor();
        }

        private void ApplyMixOnAddCore(float volumeBefore, int countBefore, float added, float addedMixedness, float similarity)
        {
            float before = mixProgress;
            if (ingredients.Count <= 1)
            {
                mixProgress = 0f;
            }
            else if (volumeBefore <= 0.0001f)
            {
                mixProgress = Mathf.Clamp01(addedMixedness);
            }
            else
            {
                float previous = countBefore >= 2 ? mixProgress : 0f;
                mixProgress = Mathf.Clamp01((previous * volumeBefore + addedMixedness * similarity * added) / (volumeBefore + added));
            }
            if (!Mathf.Approximately(before, mixProgress)) MixednessChanged?.Invoke(this);
        }

        /// <summary>1 = the payload has exactly the composition of this vessel, 0 = nothing in common.</summary>
        private float CompositionSimilarity(string[] ids, float[] amounts)
        {
            if (currentVolume <= 0.0001f) return 1f;
            float payloadTotal = 0f;
            for (int i = 0; i < amounts.Length; i++) payloadTotal += Mathf.Max(0f, amounts[i]);
            if (payloadTotal <= 0.0001f) return 0f;

            float distance = 0f;
            foreach (KeyValuePair<string, float> item in ingredients)
            {
                float own = item.Value / currentVolume;
                float incoming = 0f;
                for (int i = 0; i < ids.Length; i++)
                    if (ids[i] == item.Key) { incoming = Mathf.Max(0f, amounts[i]) / payloadTotal; break; }
                distance += Mathf.Abs(own - incoming);
            }
            for (int i = 0; i < ids.Length; i++)
                if (!ingredients.ContainsKey(ids[i])) distance += Mathf.Max(0f, amounts[i]) / payloadTotal;
            return Mathf.Clamp01(1f - 0.5f * distance);
        }

        public Color GetMixtureColor() => mixtureColor;

        private void RecalculateColor()
        {
            if (currentVolume <= 0.0001f || ingredients.Count == 0)
            {
                mixtureColor = new Color(0.2f, 0.6f, 1f, 1f);
                return;
            }

            Color average = ComputeAverageColor();
            if (ingredients.Count < 2)
            {
                mixtureColor = average;
                return;
            }

            // Several ingredients: fresh from the pour the top layer shows, shaking blends it into the finished drink.
            Color mixedLook = hasMixedColorOverride ? mixedColorOverride : average;
            float blend = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(mixProgress));
            mixtureColor = Color.Lerp(ComputeUnmixedColor(average), mixedLook, blend);
            mixtureColor.a = 1f;
        }

        /// <summary>Volume-weighted average of the ingredients (computed in linear space).</summary>
        private Color ComputeAverageColor()
        {
            Color linearSum = Color.black;
            foreach (KeyValuePair<string, float> item in ingredients)
            {
                Color source = ingredientColors.TryGetValue(item.Key, out Color stored) ? stored : ingredientColor;
                Color linear = source.linear;
                linearSum += new Color(linear.r, linear.g, linear.b, 1f) * item.Value;
            }

            Color mixedLinear = linearSum / Mathf.Max(0.0001f, currentVolume);
            Color result = mixedLinear.gamma;
            result.a = 1f;
            return result;
        }

        /// <summary>Look of a vessel with several ingredients that were not mixed: the top layer (last poured) dominates.</summary>
        private Color ComputeUnmixedColor(Color average)
        {
            Color top = average;
            if (lastAddedId != null && ingredients.ContainsKey(lastAddedId) && ingredientColors.TryGetValue(lastAddedId, out Color last))
            {
                top = last;
            }
            else
            {
                float biggest = -1f;
                foreach (KeyValuePair<string, float> item in ingredients)
                {
                    if (item.Value <= biggest) continue;
                    biggest = item.Value;
                    if (ingredientColors.TryGetValue(item.Key, out Color stored)) top = stored;
                }
            }

            top.a = 1f;
            return Color.Lerp(average, top, unmixedTopBias);
        }

        /// <summary>The finished (shaken) drink uses this colour instead of the plain average, e.g. the colour of its recipe.</summary>
        public void SetMixedColorOverride(Color color)
        {
            color.a = 1f;
            if (hasMixedColorOverride && mixedColorOverride == color) return;
            hasMixedColorOverride = true;
            mixedColorOverride = color;
            RecalculateColor();
        }

        public void ClearMixedColorOverride()
        {
            if (!hasMixedColorOverride) return;
            hasMixedColorOverride = false;
            RecalculateColor();
        }

        private void RefreshVisuals()
        {
            ContentsChanged?.Invoke(this);
            if (liquidVisual != null)
            {
                float fill = Fill01;
                if (liquidVolumeMesh != null)
                {
                    liquidVisual.localPosition = Vector3.zero;
                    liquidVisual.localRotation = Quaternion.identity;
                    liquidVisual.localScale = Vector3.one;
                    liquidVisual.gameObject.SetActive(true);
                    liquidVolumeMesh.SetFill(fill);
                }
                else
                {
                    if (anchorAtBottom)
                    {
                        liquidVisual.localScale = new Vector3(fullScale.x, Mathf.Max(0.0001f, fullScale.y * fill), fullScale.z);
                        Vector3 position = fullPosition;
                        position.y = bottomLocalY + fullScale.y * fill;
                        liquidVisual.localPosition = position;
                    }
                    else
                    {
                        liquidVisual.localScale = new Vector3(fullScale.x, Mathf.Max(0.0001f, fullScale.y * fill), fullScale.z);
                    }
                    liquidVisual.gameObject.SetActive(fill > 0.002f);
                }
            }

            ApplyVisualColor();
        }

        private void ApplyVisualColor()
        {
            if (liquidRenderer == null) return;
            if (propertyBlock == null) propertyBlock = new MaterialPropertyBlock();
            liquidRenderer.GetPropertyBlock(propertyBlock);
            Material material = liquidRenderer.sharedMaterial;
            if (material != null)
            {
                if (material.HasProperty("_BaseColor")) propertyBlock.SetColor("_BaseColor", visualMixtureColor);
                if (material.HasProperty("_Color")) propertyBlock.SetColor("_Color", visualMixtureColor);
            }
            liquidRenderer.SetPropertyBlock(propertyBlock);
        }
    }
}
