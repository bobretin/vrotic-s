using UnityEngine;
using UnityEngine.Rendering;

namespace MultiBar.Liquids
{
    /// <summary>
    /// Shows where and what is being poured in: a soft tinted cloud with expanding ripples,
    /// centred on the point where the stream lands (falls back to the surface centre).
    /// Optional mixing swirls are available but off by default.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class LiquidMixingVisual : MonoBehaviour
    {
        private const int SpiralCount = 2;
        private const int RippleCount = 3;
        private const float ImpactMemorySeconds = 2.5f;

        [SerializeField, Range(16, 48)] private int segments = 28;
        [SerializeField, Range(24, 64)] private int rippleSegments = 40;
        [SerializeField, Min(0.001f)] private float lineWidth = 0.008f;
        [SerializeField, Min(0.001f)] private float rippleWidth = 0.005f;
        [SerializeField, Min(0.2f)] private float rippleDuration = 0.9f;

        [Header("Impact look")]
        [Tooltip("Spiral lines on the surface while mixing. Off by default.")]
        [SerializeField] private bool showSwirls = false;
        [Tooltip("Soft tinted cloud under the stream.")]
        [SerializeField] private bool showCloud = true;
        [SerializeField, Range(0f, 1f)] private float cloudOpacity = 0.45f;
        [SerializeField, Range(0.1f, 0.9f)] private float cloudRadiusFactor = 0.42f;

        private LiquidContainer owner;
        private LineRenderer[] lines;
        private LineRenderer[] ripples;
        private MaterialPropertyBlock[] rippleProperties;
        private Material runtimeMaterial;
        private GameObject surfaceObject;
        private Mesh surfaceMesh;
        private MeshRenderer surfaceRenderer;
        private Material surfaceMaterial;
        private Texture2D cloudTexture;
        private float animationTime;

        private Vector3 impactPoint;
        private float impactTime = -100f;

        /// <summary>Called by the pouring source every frame the stream is landing.</summary>
        public void SetImpactPoint(Vector3 worldPoint)
        {
            impactPoint = worldPoint;
            impactTime = Time.time;
        }

        public void Configure(LiquidContainer container)
        {
            owner = container;
            EnsureVisuals();
        }

        private void EnsureVisuals()
        {
            if (lines != null && ripples != null) return;

            if (runtimeMaterial == null)
                runtimeMaterial = CreateTransparentMaterial("LM_Mixing_Runtime_" + GetInstanceID());

            if (lines == null)
            {
                lines = new LineRenderer[SpiralCount];
                for (int i = 0; i < lines.Length; i++)
                    lines[i] = CreateLine("MixingSwirl_" + i, segments, lineWidth, lineWidth * 0.25f);
            }

            if (ripples == null)
            {
                ripples = new LineRenderer[RippleCount];
                rippleProperties = new MaterialPropertyBlock[RippleCount];
                for (int i = 0; i < ripples.Length; i++)
                {
                    ripples[i] = CreateLine("ImpactRipple_" + i, rippleSegments + 1, rippleWidth, rippleWidth);
                    rippleProperties[i] = new MaterialPropertyBlock();
                }
            }

            EnsureSurfaceLayer();
        }

        private LineRenderer CreateLine(string itemName, int pointCount, float startWidth, float endWidth)
        {
            GameObject item = new GameObject(itemName);
            item.transform.SetParent(transform, false);
            LineRenderer line = item.AddComponent<LineRenderer>();
            line.useWorldSpace = true;
            line.positionCount = pointCount;
            line.startWidth = startWidth;
            line.endWidth = endWidth;
            line.numCornerVertices = 3;
            line.numCapVertices = 2;
            line.alignment = LineAlignment.View;
            line.shadowCastingMode = ShadowCastingMode.Off;
            line.receiveShadows = false;
            line.startColor = Color.white;
            line.endColor = Color.white;
            if (runtimeMaterial != null) line.sharedMaterial = runtimeMaterial;
            line.enabled = false;
            return line;
        }

        /// <summary>A unit-radius flat disc with UVs; it is scaled and moved, never rebuilt.</summary>
        private void EnsureSurfaceLayer()
        {
            if (surfaceObject != null) return;

            surfaceObject = new GameObject("IncomingSurfaceLayer_" + GetInstanceID());
            surfaceObject.hideFlags = HideFlags.DontSave;
            MeshFilter filter = surfaceObject.AddComponent<MeshFilter>();
            surfaceRenderer = surfaceObject.AddComponent<MeshRenderer>();
            surfaceRenderer.shadowCastingMode = ShadowCastingMode.Off;
            surfaceRenderer.receiveShadows = false;

            surfaceMaterial = CreateTransparentMaterial("LM_IncomingSurface_" + GetInstanceID());
            if (surfaceMaterial != null)
            {
                cloudTexture = CreateCloudTexture();
                if (surfaceMaterial.HasProperty("_BaseMap")) surfaceMaterial.SetTexture("_BaseMap", cloudTexture);
                if (surfaceMaterial.HasProperty("_MainTex")) surfaceMaterial.SetTexture("_MainTex", cloudTexture);
                if (surfaceMaterial.HasProperty("_Cull")) surfaceMaterial.SetFloat("_Cull", 0f);
                surfaceRenderer.sharedMaterial = surfaceMaterial;
            }

            int ringSegments = Mathf.Clamp(rippleSegments, 24, 64);
            Vector3[] vertices = new Vector3[ringSegments + 1];
            Vector2[] uvs = new Vector2[ringSegments + 1];
            int[] triangles = new int[ringSegments * 3];
            vertices[0] = Vector3.zero;
            uvs[0] = new Vector2(0.5f, 0.5f);
            for (int i = 0; i < ringSegments; i++)
            {
                float angle = i / (float)ringSegments * Mathf.PI * 2f;
                float cos = Mathf.Cos(angle);
                float sin = Mathf.Sin(angle);
                vertices[i + 1] = new Vector3(cos, 0f, sin);
                uvs[i + 1] = new Vector2(0.5f + cos * 0.5f, 0.5f + sin * 0.5f);

                int triangle = i * 3;
                triangles[triangle] = 0;
                triangles[triangle + 1] = (i + 1) % ringSegments + 1;
                triangles[triangle + 2] = i + 1;
            }

            surfaceMesh = new Mesh { name = "LM_IncomingSurfaceMesh_" + GetInstanceID() };
            surfaceMesh.SetVertices(vertices);
            surfaceMesh.SetUVs(0, uvs);
            surfaceMesh.SetTriangles(triangles, 0);
            surfaceMesh.RecalculateNormals();
            surfaceMesh.RecalculateBounds();
            filter.sharedMesh = surfaceMesh;
            surfaceRenderer.enabled = false;
        }

        private static Material CreateTransparentMaterial(string materialName)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("Sprites/Default");
            if (shader == null) return null;

            Material material = new Material(shader) { name = materialName };
            ConfigureTransparency(material);
            return material;
        }

        private static void ConfigureTransparency(Material material)
        {
            material.SetOverrideTag("RenderType", "Transparent");
            if (material.HasProperty("_Surface")) material.SetFloat("_Surface", 1f);
            if (material.HasProperty("_Blend")) material.SetFloat("_Blend", 0f);
            if (material.HasProperty("_SrcBlend")) material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            if (material.HasProperty("_DstBlend")) material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            if (material.HasProperty("_ZWrite")) material.SetFloat("_ZWrite", 0f);
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.renderQueue = (int)RenderQueue.Transparent;
        }

        private void Update()
        {
            if (owner == null) owner = GetComponentInParent<LiquidContainer>();
            EnsureVisuals();
            if (owner == null) return;

            animationTime += Mathf.Max(0f, Time.deltaTime);
            LiquidVolumeMesh mesh = owner.VolumeMesh;
            float strength = Mathf.Clamp01(owner.MixingStrength);
            bool visible = mesh != null && mesh.DisplayedFill01 > 0.001f && strength > 0.01f;

            for (int i = 0; i < lines.Length; i++) lines[i].enabled = visible && showSwirls;
            for (int i = 0; i < ripples.Length; i++) ripples[i].enabled = visible;
            if (surfaceRenderer != null) surfaceRenderer.enabled = visible && showCloud;
            if (!visible) return;

            Color incomingColor = owner.IncomingMixtureColor;
            Color tint = incomingColor;
            tint.a = strength * 0.85f;
            SetMaterialColor(runtimeMaterial, tint);

            Vector3 center = mesh.GetSurfaceCenterWorld() + Vector3.up * 0.004f;
            float surfaceRadius = mesh.SurfaceRadiusWorld;

            // Ripples start where the stream actually lands.
            bool hasImpact = Time.time - impactTime < ImpactMemorySeconds;
            Vector3 source = hasImpact ? impactPoint : center;
            source = ClampToSurface(source, center, surfaceRadius * 0.9f);

            if (showCloud) UpdateCloud(source, surfaceRadius, incomingColor, strength);
            if (showSwirls) UpdateSwirls(center, surfaceRadius, strength);
            UpdateRipples(source, center, surfaceRadius, tint);
        }

        private void UpdateCloud(Vector3 source, float surfaceRadius, Color incomingColor, float strength)
        {
            if (surfaceObject == null) return;

            float radius = surfaceRadius * cloudRadiusFactor * Mathf.Lerp(0.7f, 1f, strength);
            surfaceObject.transform.position = source + Vector3.up * 0.001f;
            surfaceObject.transform.rotation = Quaternion.identity;
            surfaceObject.transform.localScale = new Vector3(radius, 1f, radius);

            Color color = incomingColor;
            color.a = Mathf.Clamp01(strength * 1.5f) * cloudOpacity;
            SetMaterialColor(surfaceMaterial, color);
        }

        private void UpdateSwirls(Vector3 center, float surfaceRadius, float strength)
        {
            float radius = surfaceRadius * Mathf.Lerp(1.0f, 0.4f, strength);
            for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
            {
                LineRenderer line = lines[lineIndex];
                line.positionCount = segments;
                line.startWidth = lineWidth;
                line.endWidth = lineWidth * 0.25f;
                for (int i = 0; i < segments; i++)
                {
                    float t = i / (float)(segments - 1);
                    float direction = lineIndex == 0 ? 1f : -1f;
                    float angle = direction * (t * Mathf.PI * 3.2f + animationTime * 3f) + lineIndex * Mathf.PI;
                    float pointRadius = radius * (0.12f + t * 0.78f);
                    Vector3 point = center + Vector3.right * (Mathf.Cos(angle) * pointRadius) +
                        Vector3.forward * (Mathf.Sin(angle) * pointRadius);
                    line.SetPosition(i, point);
                }
            }
        }

        private void UpdateRipples(Vector3 source, Vector3 center, float surfaceRadius, Color tint)
        {
            int pointCount = Mathf.Clamp(rippleSegments, 24, 64) + 1;
            float wallRadius = surfaceRadius * 0.96f;

            for (int rippleIndex = 0; rippleIndex < ripples.Length; rippleIndex++)
            {
                float phase = Mathf.Repeat(animationTime / rippleDuration + rippleIndex / (float)RippleCount, 1f);
                float radius = surfaceRadius * Mathf.Lerp(0.05f, 0.9f, phase);
                float fade = (1f - phase) * (1f - phase);
                Color color = tint;
                color.a = tint.a * fade * 0.7f;

                LineRenderer ripple = ripples[rippleIndex];
                ripple.positionCount = pointCount;
                ripple.startWidth = rippleWidth * Mathf.Lerp(1f, 0.25f, phase);
                ripple.endWidth = ripple.startWidth;
                for (int i = 0; i < pointCount; i++)
                {
                    float angle = i / (float)(pointCount - 1) * Mathf.PI * 2f;
                    Vector3 point = source + Vector3.right * (Mathf.Cos(angle) * radius) +
                        Vector3.forward * (Mathf.Sin(angle) * radius);
                    // Rings that reach the glass wall are squashed against it instead of leaving the liquid.
                    ripple.SetPosition(i, ClampToSurface(point, center, wallRadius));
                }

                MaterialPropertyBlock properties = rippleProperties[rippleIndex];
                properties.Clear();
                properties.SetColor("_BaseColor", color);
                properties.SetColor("_Color", color);
                ripple.SetPropertyBlock(properties);
            }
        }

        private static Vector3 ClampToSurface(Vector3 point, Vector3 center, float maxRadius)
        {
            Vector3 offset = point - center;
            offset.y = 0f;
            float magnitude = offset.magnitude;
            if (magnitude > maxRadius && magnitude > 0.00001f) offset *= maxRadius / magnitude;
            return new Vector3(center.x + offset.x, center.y, center.z + offset.z);
        }

        private static Texture2D CreateCloudTexture()
        {
            const int size = 64;
            Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, true, true)
            {
                name = "LM_Cloud_Runtime_Tex",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            Color[] pixels = new Color[size * size];
            float half = size * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x + 0.5f - half) / half;
                    float dy = (y + 0.5f - half) / half;
                    float distance = Mathf.Sqrt(dx * dx + dy * dy);
                    float alpha = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(1f - distance));
                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            }

            texture.SetPixels(pixels);
            texture.Apply(true, true);
            return texture;
        }

        private static void SetMaterialColor(Material material, Color color)
        {
            if (material == null) return;
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
            if (material.HasProperty("_Color")) material.SetColor("_Color", color);
        }

        private void OnDisable()
        {
            if (lines != null)
                for (int i = 0; i < lines.Length; i++)
                    if (lines[i] != null) lines[i].enabled = false;
            if (ripples != null)
                for (int i = 0; i < ripples.Length; i++)
                    if (ripples[i] != null) ripples[i].enabled = false;
            if (surfaceRenderer != null) surfaceRenderer.enabled = false;
        }

        private void OnDestroy()
        {
            DestroyRuntimeObject(surfaceObject);
            DestroyRuntimeObject(surfaceMesh);
            DestroyRuntimeObject(surfaceMaterial);
            DestroyRuntimeObject(cloudTexture);
            DestroyRuntimeObject(runtimeMaterial);
        }

        private static void DestroyRuntimeObject(Object item)
        {
            if (item == null) return;
            if (Application.isPlaying) Destroy(item);
            else DestroyImmediate(item);
        }
    }
}
