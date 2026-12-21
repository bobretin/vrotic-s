using UnityEngine;

namespace MultiBar.Cocktails
{
    /// <summary>
    /// A small progress bar that hangs in the air above an object and always faces the player.
    /// Built from two quads at start (no assets besides two unlit materials), shown only on request.
    /// </summary>
    public sealed class ShakeProgressBar : MonoBehaviour
    {
        [SerializeField] private Material backgroundMaterial;
        [SerializeField] private Material fillMaterial;
        [SerializeField, Min(0.02f)] private float width = 0.12f;
        [SerializeField, Min(0.002f)] private float height = 0.014f;
        [SerializeField, Min(0f)] private float border = 0.003f;
        [SerializeField] private Color emptyColor = new Color(1f, 0.55f, 0.1f, 1f);
        [SerializeField] private Color fullColor = new Color(0.25f, 0.9f, 0.35f, 1f);

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");

        private Transform follow;
        private float heightAboveTarget = 0.18f;
        private Transform fillTransform;
        private MeshRenderer backgroundRenderer;
        private MeshRenderer fillRenderer;
        private MaterialPropertyBlock block;
        private Mesh backgroundMesh;
        private Mesh fillMesh;
        private Camera viewer;
        private float nextCameraSearch;
        private float progress = -1f;

        public bool Visible { get; private set; }

        private void Awake()
        {
            Build();
            SetVisible(false);
        }

        private void OnDestroy()
        {
            if (backgroundMesh != null) Destroy(backgroundMesh);
            if (fillMesh != null) Destroy(fillMesh);
        }

        public void SetTarget(Transform target, float heightAbove)
        {
            follow = target;
            heightAboveTarget = heightAbove;
        }

        public void SetVisible(bool visible)
        {
            Visible = visible;
            if (backgroundRenderer != null) backgroundRenderer.enabled = visible;
            if (fillRenderer != null) fillRenderer.enabled = visible;
            if (visible) Place();
        }

        public void SetProgress(float value01)
        {
            value01 = Mathf.Clamp01(value01);
            if (Mathf.Approximately(value01, progress) || fillTransform == null) return;
            progress = value01;

            fillTransform.localScale = new Vector3(Mathf.Max(0.0001f, value01), 1f, 1f);
            Color color = Color.Lerp(emptyColor, fullColor, value01);
            fillRenderer.GetPropertyBlock(block);
            block.SetColor(BaseColorId, color);
            block.SetColor(ColorId, color);
            fillRenderer.SetPropertyBlock(block);
        }

        private void LateUpdate()
        {
            if (Visible) Place();
        }

        private void Place()
        {
            if (follow == null) return;
            Vector3 position = follow.position + Vector3.up * heightAboveTarget;
            transform.position = position;

            Camera cam = GetViewer();
            if (cam == null) return;
            Vector3 away = position - cam.transform.position;
            if (away.sqrMagnitude > 0.0001f) transform.rotation = Quaternion.LookRotation(away, Vector3.up);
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

        private void Build()
        {
            block = new MaterialPropertyBlock();
            float w = width;
            float h = height;
            float b = border;

            backgroundMesh = CreateQuad(-w * 0.5f - b, -h * 0.5f - b, w * 0.5f + b, h * 0.5f + b);
            fillMesh = CreateQuad(0f, -h * 0.5f, w, h * 0.5f);

            backgroundRenderer = CreatePart("Background", backgroundMesh, backgroundMaterial, new Vector3(0f, 0f, 0.0005f));
            fillRenderer = CreatePart("Fill", fillMesh, fillMaterial, new Vector3(-w * 0.5f, 0f, 0f));
            fillTransform = fillRenderer.transform;
            SetProgress(0f);
        }

        private MeshRenderer CreatePart(string partName, Mesh mesh, Material material, Vector3 localPosition)
        {
            var part = new GameObject(partName);
            part.transform.SetParent(transform, false);
            part.transform.localPosition = localPosition;
            part.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = part.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material != null ? material : CreateFallbackMaterial();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return renderer;
        }

        private static Material fallbackMaterial;

        private static Material CreateFallbackMaterial()
        {
            if (fallbackMaterial != null) return fallbackMaterial;
            Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("Unlit/Color");
            fallbackMaterial = new Material(shader) { hideFlags = HideFlags.DontSave };
            return fallbackMaterial;
        }

        /// <summary>A quad that is visible from the -Z side (the side that looks at the player).</summary>
        private static Mesh CreateQuad(float x0, float y0, float x1, float y1)
        {
            var mesh = new Mesh { name = "ShakeBarQuad", hideFlags = HideFlags.DontSave };
            mesh.vertices = new[]
            {
                new Vector3(x0, y0, 0f), new Vector3(x1, y0, 0f),
                new Vector3(x0, y1, 0f), new Vector3(x1, y1, 0f)
            };
            mesh.normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back };
            mesh.uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) };
            mesh.triangles = new[] { 0, 2, 1, 2, 3, 1 };
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
