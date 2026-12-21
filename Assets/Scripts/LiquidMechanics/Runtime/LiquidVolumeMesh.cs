using System;
using System.Collections.Generic;
using UnityEngine;

namespace MultiBar.Liquids
{
    /// <summary>
    /// Closed liquid volume clipped by a gravity-aligned surface.
    /// The vessel shape is either a baked <see cref="LiquidProfile"/> (any round or oval bottle/glass)
    /// or, for legacy primitives, a simple cylinder taken from the "Body" transform.
    /// The plane offset is solved from the requested fill, so tilting the vessel moves liquid
    /// towards its lower side without changing the logical volume.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public sealed class LiquidVolumeMesh : MonoBehaviour
    {
        private const int VolumeSearchIterations = 14;
        private const int ProfileSlices = 96;
        private const int LegacySlices = 48;
        private const int MaxProfileSegments = 36;
        private const float PlaneEpsilon = 0.00001f;
        private const float MinRadius = 0.0005f;

        [SerializeField] private Transform body;
        [Tooltip("Baked inner cavity of a 3D model. When set, it replaces the cylinder taken from Body.")]
        [SerializeField] private LiquidProfile profile;
        [Header("Editor preview (only when the game is not running)")]
        [Tooltip("Fill shown in the editor so the liquid is visible without pressing Play. In play mode the LiquidContainer controls the fill.")]
        [SerializeField, Range(0f, 1f)] private float editorPreviewFill = 0f;
        [SerializeField] private Color editorPreviewColor = new Color(0.5f, 0.05f, 0.1f, 1f);
        [SerializeField, Range(16, 96)] private int radialSegments = 48;
        [SerializeField, Range(0.65f, 0.95f)] private float radiusFactor = 0.9f;
        [SerializeField, Min(0.005f)] private float bottomMargin = 0.025f;
        [SerializeField, Min(0.005f)] private float topMargin = 0.02f;
        [SerializeField, Range(15f, 60f)] private float rebuildsPerSecond = 30f;
        [SerializeField, Min(1f)] private float surfaceResponse = 11f;
        [SerializeField, Min(1f)] private float fillResponse = 18f;
        [SerializeField, Range(0f, 8f)] private float maximumSloshAngle = 3.5f;
        [SerializeField, Min(0.1f)] private float sloshDecay = 3.5f;

        private struct ShapeRing
        {
            public float y;
            public float cx;
            public float cz;
            public float rx;
            public float rz;
        }

        private struct Vtx
        {
            public Vector3 p;
            public Vector3 n;

            public Vtx(Vector3 position, Vector3 normal)
            {
                p = position;
                n = normal;
            }
        }

        private readonly List<ShapeRing> shape = new List<ShapeRing>(48);
        private readonly List<Vtx> baseVertices = new List<Vtx>(1400);
        private readonly List<int> baseTriangles = new List<int>(4800);
        private readonly List<Vector3> outputVertices = new List<Vector3>(2048);
        private readonly List<Vector3> outputNormals = new List<Vector3>(2048);
        private readonly List<int> outputTriangles = new List<int>(2048);
        private readonly List<Vtx> clipInput = new List<Vtx>(4);
        private readonly List<Vtx> clipOutput = new List<Vtx>(4);
        private readonly List<Vector3> surfacePoints = new List<Vector3>(96);
        private readonly List<Vector3> capPoints = new List<Vector3>(96);
        private readonly List<Vector3> segmentPoints = new List<Vector3>(256);
        private readonly List<Vector3> capLoop = new List<Vector3>(128);
        private readonly List<Vector2> capLoop2D = new List<Vector2>(128);
        private readonly List<int> capEars = new List<int>(128);
        private bool[] segmentUsed = new bool[0];

        private ShapeRing[] slices = new ShapeRing[0];
        private float[] sliceArea = new float[0];
        private float totalArea;
        private float sliceThickness;

        private MeshFilter meshFilter;
        private MeshRenderer meshRenderer;
        private Mesh generatedMesh;
        private float fill01;
        private float displayedFill01;
        private bool displayFillInitialized;
        private bool shapeValid;
        private bool usingProfile;
        private bool profileShapeBuilt;
        private float lipScale = 1f;
        private float lipRaise;
        private float bottom;
        private float top;
        private Vector3 rimCenterLocal;
        private float rimRadiusLocal;
        private float surfaceRadiusLocal;
        private float planeOffset;
        private Vector3 localSurfaceNormal = Vector3.up;
        private Vector3 renderSurfaceNormal = Vector3.up;
        private Vector3 surfaceCenterLocal;
        private float sloshEnergy;
        private float animationTime;
        private float nextRebuildTime;
        private bool dirty = true;
        private bool surfaceInitialized;
        private Matrix4x4 previousLocalToWorld;

        public float DisplayedFill01 => displayedFill01;
        public bool HasProfile => usingProfile;

        /// <summary>True once the vessel shape (opening and floor) is known, also when the vessel is empty.</summary>
        public bool HasShape => shapeValid;

        /// <summary>Direction the opening of the vessel faces (the vessel axis), in world space.</summary>
        public Vector3 RimAxisWorld => transform.TransformDirection(Vector3.up).normalized;

        /// <summary>Height of the cavity in world units.</summary>
        public float CavityDepthWorld => (top - bottom) * Mathf.Abs(transform.lossyScale.y);

        /// <summary>
        /// Where a stream that falls straight down through the opening at <paramref name="worldPoint"/> lands inside
        /// an empty vessel: on its floor, or on the inner wall if the vessel narrows below that spot.
        /// </summary>
        public Vector3 GetFloorPointWorld(Vector3 worldPoint)
        {
            if (!shapeValid) return worldPoint;
            Vector3 local = transform.InverseTransformPoint(worldPoint);
            const int steps = 48;
            float stepHeight = (top - bottom) / steps;
            float landing = bottom;
            for (int i = 0; i <= steps; i++)
            {
                float y = top - i * stepHeight;
                ShapeRing ring = SampleShape(y);
                float dx = (local.x - ring.cx) / ring.rx;
                float dz = (local.z - ring.cz) / ring.rz;
                if (dx * dx + dz * dz <= 1f) continue;
                landing = Mathf.Min(top, y + stepHeight);
                break;
            }
            return transform.TransformPoint(new Vector3(local.x, landing, local.z));
        }

        private bool HasShapeSource => (profile != null && profile.IsValid) || body != null;

        public void Configure(Transform vesselBody, float radiusScale = 0.9f)
        {
            body = vesselBody;
            radiusFactor = Mathf.Clamp(radiusScale, 0.65f, 0.95f);
            displayFillInitialized = false;
            displayedFill01 = fill01;
            EnsureComponents();
            dirty = true;
            Rebuild();
        }

        public void SetProfile(LiquidProfile newProfile)
        {
            profile = newProfile;
            profileShapeBuilt = false;
            EnsureComponents();
            dirty = true;
            Rebuild();
        }

        public void SetFill(float value)
        {
            float nextFill = Mathf.Clamp01(value);
            bool snap = !displayFillInitialized || !Application.isPlaying || nextFill < displayedFill01;
            fill01 = nextFill;
            if (snap)
            {
                displayedFill01 = fill01;
                displayFillInitialized = true;
            }
            EnsureComponents();
            dirty = true;
            Rebuild();
        }

        public bool ContainsWorldPoint(Vector3 worldPoint)
        {
            return ContainsLocalPoint(transform.InverseTransformPoint(worldPoint), false);
        }

        /// <summary>
        /// Finds the lowered lip that liquid actually reaches before it spills. Returns true when the
        /// liquid touches it. <paramref name="flowPoint"/> is where the stream leaves the vessel
        /// (on the outer edge of the rim, so there is no visible gap between liquid and stream).
        /// </summary>
        public bool TryGetWetOpening(Vector3 worldOpening, out Vector3 flowPoint)
        {
            if (!shapeValid)
            {
                flowPoint = worldOpening;
                return false;
            }

            ShapeRing rim = shape[shape.Count - 1];
            Vector3 normal = renderSurfaceNormal;
            float hx = normal.x * rim.rx;
            float hz = normal.z * rim.rz;
            float h = Mathf.Sqrt(hx * hx + hz * hz);

            float offsetX = 0f;
            float offsetZ = 0f;
            if (h > 0.000001f)
            {
                // Lowest point of the (possibly oval) rim for the current gravity direction.
                offsetX = -rim.rx * hx / h;
                offsetZ = -rim.rz * hz / h;
            }

            Vector3 wetPoint = new Vector3(rim.cx + offsetX, top, rim.cz + offsetZ);
            Vector3 lipPoint = new Vector3(rim.cx + offsetX * lipScale, top + lipRaise, rim.cz + offsetZ * lipScale);
            flowPoint = transform.TransformPoint(lipPoint);
            return ContainsLocalPoint(wetPoint, false);
        }

        /// <summary>
        /// Width (world units) of the liquid sheet that runs over the lip: the part of the rim that is below
        /// the liquid surface. 0 while the liquid does not reach the rim. It grows with the tilt of a wide
        /// vessel and can never exceed the diameter of the opening.
        /// </summary>
        public float GetWetRimWidthWorld()
        {
            if (!shapeValid || displayedFill01 <= 0.001f) return 0f;

            ShapeRing rim = shape[shape.Count - 1];
            Vector3 normal = renderSurfaceNormal;
            float hx = normal.x * rim.rx;
            float hz = normal.z * rim.rz;
            float h = Mathf.Sqrt(hx * hx + hz * hz);
            float threshold = planeOffset - normal.y * top - normal.x * rim.cx - normal.z * rim.cz;

            float widthLocal;
            if (h < 0.000001f)
            {
                widthLocal = threshold >= 0f ? rim.rx + rim.rz : 0f;
            }
            else
            {
                // The rim point at angle t is wet while cos(t - phi) <= q (phi = direction of the tilt).
                float q = threshold / h;
                if (q <= -1f) return 0f;
                float sinPhi = hz / h;
                float cosPhi = hx / h;
                float perpendicular = Mathf.Sqrt(rim.rx * rim.rx * sinPhi * sinPhi + rim.rz * rim.rz * cosPhi * cosPhi);
                float factor = q >= 0f ? 1f : Mathf.Sqrt(1f - q * q);
                widthLocal = 2f * perpendicular * factor;
            }

            Vector3 scale = transform.lossyScale;
            return widthLocal * (Mathf.Abs(scale.x) + Mathf.Abs(scale.z)) * 0.5f;
        }

        public bool IsOpeningWet(Vector3 worldOpening)
        {
            return TryGetWetOpening(worldOpening, out _);
        }

        public Vector3 SurfaceNormalWorld => transform.TransformDirection(renderSurfaceNormal).normalized;

        public Vector3 GetSurfaceCenterWorld()
        {
            return transform.TransformPoint(surfaceCenterLocal);
        }

        public float SurfaceRadiusWorld
        {
            get
            {
                Vector3 scale = transform.lossyScale;
                return surfaceRadiusLocal * (Mathf.Abs(scale.x) + Mathf.Abs(scale.z)) * 0.5f;
            }
        }

        /// <summary>Centre of the vessel opening in world space.</summary>
        public Vector3 RimCenterWorld => transform.TransformPoint(rimCenterLocal);

        /// <summary>Inner radius of the vessel opening in world space.</summary>
        public float RimRadiusWorld
        {
            get
            {
                Vector3 scale = transform.lossyScale;
                return rimRadiusLocal * (Mathf.Abs(scale.x) + Mathf.Abs(scale.z)) * 0.5f;
            }
        }

        public void AddSlosh(float impulse)
        {
            sloshEnergy = Mathf.Clamp01(Mathf.Max(sloshEnergy, impulse));
            dirty = true;
        }

        /// <summary>Shows the liquid in the editor without Play. Does nothing while the game is running.</summary>
        private void ApplyEditorPreview()
        {
            if (Application.isPlaying || editorPreviewFill <= 0f || !HasShapeSource) return;
            EnsureComponents();
            fill01 = editorPreviewFill;
            displayedFill01 = editorPreviewFill;
            displayFillInitialized = true;
            if (meshRenderer != null)
            {
                MaterialPropertyBlock block = new MaterialPropertyBlock();
                Color previewColor = ResolveEditorPreviewColor();
                block.SetColor("_BaseColor", previewColor);
                block.SetColor("_Color", previewColor);
                meshRenderer.SetPropertyBlock(block);
            }
        }

        private bool ContainsLocalPoint(Vector3 point, bool clampToOpening)
        {
            if (displayedFill01 <= 0.001f || !shapeValid) return false;
            if (clampToOpening) point.y = Mathf.Clamp(point.y, bottom, top);
            if (point.y < bottom - PlaneEpsilon || point.y > top + PlaneEpsilon) return false;

            ShapeRing ring = SampleShape(point.y);
            float dx = (point.x - ring.cx) / (ring.rx + PlaneEpsilon);
            float dz = (point.z - ring.cz) / (ring.rz + PlaneEpsilon);
            if (dx * dx + dz * dz > 1f) return false;
            return Vector3.Dot(renderSurfaceNormal, point) <= planeOffset + PlaneEpsilon;
        }

        /// <summary>
        /// Colour of the liquid while the game is not running: always the colour of the container's ingredient,
        /// so the editor never shows another drink than Play Mode. The own colour field is only a fallback for
        /// a liquid mesh that does not sit on a container.
        /// </summary>
        private Color ResolveEditorPreviewColor()
        {
            LiquidContainer container = GetComponentInParent<LiquidContainer>();
            return container != null ? container.IngredientColor : editorPreviewColor;
        }

        /// <summary>Re-applies the editor preview colour, e.g. after the ingredient was changed in the inspector.</summary>
        public void RefreshEditorColor()
        {
            if (Application.isPlaying || editorPreviewFill <= 0f || !HasShapeSource) return;
            EnsureComponents();
            if (meshRenderer == null) return;
            Color color = ResolveEditorPreviewColor();
            MaterialPropertyBlock block = new MaterialPropertyBlock();
            block.SetColor("_BaseColor", color);
            block.SetColor("_Color", color);
            meshRenderer.SetPropertyBlock(block);
        }

        private void OnEnable()
        {
            if (body == null && transform.parent != null)
                body = transform.parent.Find("Body");
            EnsureComponents();
            previousLocalToWorld = transform.localToWorldMatrix;
            dirty = true;
            ApplyEditorPreview();
            Rebuild();
        }

        private void Update()
        {
            if (!HasShapeSource || meshFilter == null) return;

            float deltaTime = Mathf.Max(0f, Time.deltaTime);
            if (Application.isPlaying)
            {
                AdvanceDisplayedFill(deltaTime);
            }
            else if (displayedFill01 != fill01)
            {
                displayedFill01 = fill01;
                displayFillInitialized = true;
                dirty = true;
            }
            animationTime += deltaTime;
            Vector3 targetNormal = GetGravitySurfaceNormal();
            if (!surfaceInitialized)
            {
                localSurfaceNormal = targetNormal;
                surfaceInitialized = true;
                dirty = true;
            }

            float remainingAngle = Vector3.Angle(localSurfaceNormal, targetNormal);
            if (remainingAngle > 0.01f)
            {
                float blend = 1f - Mathf.Exp(-surfaceResponse * deltaTime);
                localSurfaceNormal = Vector3.Slerp(localSurfaceNormal, targetNormal, blend).normalized;
                dirty = true;
            }

            if (sloshEnergy > 0.0001f)
            {
                sloshEnergy = Mathf.Max(0f, sloshEnergy - sloshDecay * deltaTime * sloshEnergy);
                dirty = true;
            }

            Matrix4x4 currentMatrix = transform.localToWorldMatrix;
            if (currentMatrix != previousLocalToWorld)
            {
                previousLocalToWorld = currentMatrix;
                if (Application.isPlaying && remainingAngle > 0.5f)
                    AddSlosh(Mathf.Clamp01(remainingAngle / 45f) * 0.55f);
                dirty = true;
            }

            float interval = 1f / Mathf.Max(15f, rebuildsPerSecond);
            if (dirty && Time.realtimeSinceStartup >= nextRebuildTime)
            {
                nextRebuildTime = Time.realtimeSinceStartup + interval;
                Rebuild();
            }
        }

        private void AdvanceDisplayedFill(float deltaTime)
        {
            if (!displayFillInitialized || displayedFill01 > fill01)
            {
                displayedFill01 = fill01;
                displayFillInitialized = true;
                dirty = true;
                return;
            }

            float blend = 1f - Mathf.Exp(-fillResponse * Mathf.Max(0f, deltaTime));
            float nextFill = Mathf.Lerp(displayedFill01, fill01, blend);
            if (Mathf.Abs(fill01 - nextFill) < 0.0001f) nextFill = fill01;
            if (Mathf.Abs(nextFill - displayedFill01) < 0.0000001f) return;
            displayedFill01 = nextFill;
            dirty = true;
        }

        private Vector3 GetGravitySurfaceNormal()
        {
            Vector3 normal = transform.InverseTransformDirection(Vector3.up).normalized;
            return normal.sqrMagnitude < 0.5f ? Vector3.up : normal;
        }

        private void OnValidate()
        {
            radialSegments = Mathf.Clamp(radialSegments, 16, 96);
            rebuildsPerSecond = Mathf.Clamp(rebuildsPerSecond, 15f, 60f);
            profileShapeBuilt = false;
            if (isActiveAndEnabled)
            {
                EnsureComponents();
                ApplyEditorPreview();
                dirty = true;
                Rebuild();
            }
        }

        private void EnsureComponents()
        {
            if (meshFilter == null) meshFilter = GetComponent<MeshFilter>();
            if (meshRenderer == null) meshRenderer = GetComponent<MeshRenderer>();

            if (generatedMesh == null && meshFilter != null && meshFilter.sharedMesh != null &&
                meshFilter.sharedMesh.name == "LiquidVolume_Runtime")
                generatedMesh = meshFilter.sharedMesh;

            if (generatedMesh == null)
            {
                // DontSave: the mesh is rebuilt on load, so it must not be written into the scene file.
                generatedMesh = new Mesh { name = "LiquidVolume_Runtime", hideFlags = HideFlags.DontSave };
                generatedMesh.MarkDynamic();
            }

            if (meshFilter != null && meshFilter.sharedMesh != generatedMesh)
                meshFilter.sharedMesh = generatedMesh;
        }

        // ------------------------------------------------------------------ vessel shape

        private bool BuildShape()
        {
            if (profile != null && profile.IsValid)
            {
                usingProfile = true;
                if (profileShapeBuilt && shapeValid) return true;

                shape.Clear();
                for (int i = 0; i < profile.rings.Length; i++)
                {
                    LiquidProfile.Ring ring = profile.rings[i];
                    shape.Add(new ShapeRing
                    {
                        y = ring.y, cx = ring.cx, cz = ring.cz,
                        rx = Mathf.Max(MinRadius, ring.rx), rz = Mathf.Max(MinRadius, ring.rz)
                    });
                }
                lipScale = Mathf.Max(1f, profile.lipScale);
                lipRaise = 0f;
                profileShapeBuilt = true;
                FinishShape(ProfileSlices);
                return shapeValid;
            }

            usingProfile = false;
            profileShapeBuilt = false;
            if (body == null)
            {
                shapeValid = false;
                return false;
            }

            Vector3 bodyScale = body.localScale;
            Vector3 center = transform.InverseTransformPoint(body.position);
            float bodyRadius = Mathf.Min(Mathf.Abs(bodyScale.x), Mathf.Abs(bodyScale.z)) * 0.5f;
            float liquidRadius = bodyRadius * radiusFactor;
            float bottomY = center.y - Mathf.Abs(bodyScale.y) + bottomMargin;
            float topY = center.y + Mathf.Abs(bodyScale.y) - topMargin;
            if (liquidRadius <= 0.0001f || topY <= bottomY)
            {
                shapeValid = false;
                return false;
            }

            shape.Clear();
            shape.Add(new ShapeRing { y = bottomY, cx = center.x, cz = center.z, rx = liquidRadius, rz = liquidRadius });
            shape.Add(new ShapeRing { y = topY, cx = center.x, cz = center.z, rx = liquidRadius, rz = liquidRadius });
            // The stream leaves over the real glass rim, not over the (smaller) liquid edge.
            lipScale = bodyRadius / liquidRadius;
            lipRaise = topMargin;
            FinishShape(LegacySlices);
            return shapeValid;
        }

        private void FinishShape(int sliceCount)
        {
            bottom = shape[0].y;
            top = shape[shape.Count - 1].y;

            ShapeRing rim = shape[shape.Count - 1];
            rimCenterLocal = new Vector3(rim.cx, top, rim.cz);
            rimRadiusLocal = (rim.rx + rim.rz) * 0.5f;
            surfaceRadiusLocal = rimRadiusLocal;

            if (slices.Length != sliceCount)
            {
                slices = new ShapeRing[sliceCount];
                sliceArea = new float[sliceCount];
            }

            sliceThickness = (top - bottom) / sliceCount;
            totalArea = 0f;
            for (int i = 0; i < sliceCount; i++)
            {
                ShapeRing sample = SampleShape(bottom + (i + 0.5f) * sliceThickness);
                slices[i] = sample;
                sliceArea[i] = Mathf.PI * sample.rx * sample.rz;
                totalArea += sliceArea[i];
            }

            shapeValid = totalArea > 0.00000001f && sliceThickness > 0f;
        }

        private ShapeRing SampleShape(float y)
        {
            int last = shape.Count - 1;
            if (y <= shape[0].y)
            {
                ShapeRing first = shape[0];
                first.y = y;
                return first;
            }

            for (int i = 0; i < last; i++)
            {
                ShapeRing a = shape[i];
                ShapeRing b = shape[i + 1];
                if (y > b.y) continue;
                float span = b.y - a.y;
                float t = span > 0.000001f ? (y - a.y) / span : 0f;
                return new ShapeRing
                {
                    y = y,
                    cx = Mathf.Lerp(a.cx, b.cx, t),
                    cz = Mathf.Lerp(a.cz, b.cz, t),
                    rx = Mathf.Lerp(a.rx, b.rx, t),
                    rz = Mathf.Lerp(a.rz, b.rz, t)
                };
            }

            ShapeRing end = shape[last];
            end.y = y;
            return end;
        }

        // ------------------------------------------------------------------ rebuild

        private void Rebuild()
        {
            dirty = false;
            if (meshFilter == null || meshRenderer == null || generatedMesh == null) return;

            // The shape (opening, floor) must be known even while the vessel is empty.
            bool shapeBuilt = BuildShape();
            if (displayedFill01 <= 0.001f || !shapeBuilt)
            {
                generatedMesh.Clear();
                meshRenderer.enabled = true;
                return;
            }

            Vector3 targetNormal = GetGravitySurfaceNormal();
            if (!surfaceInitialized || !Application.isPlaying)
            {
                localSurfaceNormal = targetNormal;
                surfaceInitialized = true;
            }
            renderSurfaceNormal = localSurfaceNormal;

            if (sloshEnergy > 0.0001f && maximumSloshAngle > 0f)
            {
                float angle = Mathf.Sin(animationTime * 10f) * maximumSloshAngle * sloshEnergy;
                Vector3 axis = Vector3.Cross(localSurfaceNormal, targetNormal);
                if (axis.sqrMagnitude < 0.01f) axis = Vector3.Cross(localSurfaceNormal, Vector3.right);
                if (axis.sqrMagnitude < 0.01f) axis = Vector3.Cross(localSurfaceNormal, Vector3.forward);
                renderSurfaceNormal = Quaternion.AngleAxis(angle, axis.normalized) * localSurfaceNormal;
            }

            planeOffset = SolvePlaneOffset(renderSurfaceNormal, displayedFill01);
            BuildBaseMesh();
            ClipToSurface();
            BuildSurfaceCap();

            generatedMesh.Clear();
            generatedMesh.SetVertices(outputVertices);
            generatedMesh.SetNormals(outputNormals);
            generatedMesh.SetTriangles(outputTriangles, 0);
            generatedMesh.RecalculateBounds();
            meshFilter.sharedMesh = generatedMesh;
            meshRenderer.enabled = true;
        }

        private float SolvePlaneOffset(Vector3 normal, float targetFill)
        {
            float minimum = float.MaxValue;
            float maximum = float.MinValue;
            for (int i = 0; i < shape.Count; i++)
            {
                ShapeRing ring = shape[i];
                float h = Mathf.Sqrt(normal.x * normal.x * ring.rx * ring.rx + normal.z * normal.z * ring.rz * ring.rz);
                float center = normal.y * ring.y + normal.x * ring.cx + normal.z * ring.cz;
                minimum = Mathf.Min(minimum, center - h);
                maximum = Mathf.Max(maximum, center + h);
            }

            for (int iteration = 0; iteration < VolumeSearchIterations; iteration++)
            {
                float middle = (minimum + maximum) * 0.5f;
                float volume = EstimateVolumeBelow(normal, middle);
                if (volume < targetFill) minimum = middle;
                else maximum = middle;
            }

            return (minimum + maximum) * 0.5f;
        }

        /// <summary>Fraction of the cavity that lies below the plane (normal . p = offset).</summary>
        private float EstimateVolumeBelow(Vector3 normal, float offset)
        {
            float below = 0f;
            float halfSlice = sliceThickness * 0.5f;

            for (int i = 0; i < slices.Length; i++)
            {
                ShapeRing s = slices[i];
                float area = sliceArea[i];
                float hx = normal.x * s.rx;
                float hz = normal.z * s.rz;
                float h = Mathf.Sqrt(hx * hx + hz * hz);

                if (h < 0.000001f)
                {
                    // Plane parallel to the slices: weight the slice that the level cuts through.
                    if (Mathf.Abs(normal.y) < 0.000001f) continue;
                    float level = offset / normal.y;
                    float fraction = normal.y > 0f
                        ? (level - (s.y - halfSlice)) / sliceThickness
                        : ((s.y + halfSlice) - level) / sliceThickness;
                    below += area * Mathf.Clamp01(fraction);
                    continue;
                }

                float threshold = offset - normal.y * s.y - normal.x * s.cx - normal.z * s.cz;
                float q = threshold / h;
                if (q >= 1f) below += area;
                else if (q > -1f)
                    below += area * (Mathf.Acos(-q) + q * Mathf.Sqrt(Mathf.Max(0f, 1f - q * q))) / Mathf.PI;
            }

            return totalArea > 0f ? below / totalArea : 0f;
        }

        // ------------------------------------------------------------------ geometry

        /// <summary>Builds the full closed cavity (a lathe of the shape rings) before it is clipped.</summary>
        private void BuildBaseMesh()
        {
            baseVertices.Clear();
            baseTriangles.Clear();

            int segments = usingProfile
                ? Mathf.Clamp(radialSegments, 12, MaxProfileSegments)
                : Mathf.Clamp(radialSegments, 16, 96);
            int ringCount = shape.Count;
            int stride = segments + 1;

            for (int k = 0; k < ringCount; k++)
            {
                ShapeRing ring = shape[k];
                for (int i = 0; i <= segments; i++)
                {
                    float angle = i / (float)segments * Mathf.PI * 2f;
                    Vector3 position = new Vector3(ring.cx + Mathf.Cos(angle) * ring.rx, ring.y,
                        ring.cz + Mathf.Sin(angle) * ring.rz);
                    baseVertices.Add(new Vtx(position, Vector3.up));
                }
            }

            // Smooth side normals from the neighbouring rings and segments.
            for (int k = 0; k < ringCount; k++)
            {
                ShapeRing ring = shape[k];
                int previousRing = Mathf.Max(k - 1, 0);
                int nextRing = Mathf.Min(k + 1, ringCount - 1);
                for (int i = 0; i <= segments; i++)
                {
                    int previousSegment = i == 0 ? segments - 1 : i - 1;
                    int nextSegment = i == segments ? 1 : i + 1;
                    Vector3 position = baseVertices[k * stride + i].p;
                    Vector3 alongHeight = baseVertices[nextRing * stride + i].p - baseVertices[previousRing * stride + i].p;
                    Vector3 alongAngle = baseVertices[k * stride + nextSegment].p - baseVertices[k * stride + previousSegment].p;
                    Vector3 normal = Vector3.Cross(alongHeight, alongAngle);
                    Vector3 outward = new Vector3(position.x - ring.cx, 0f, position.z - ring.cz);
                    if (Vector3.Dot(normal, outward) < 0f) normal = -normal;
                    if (normal.sqrMagnitude < 0.00000000001f)
                        normal = outward.sqrMagnitude > 0.00000000001f ? outward : Vector3.up;
                    baseVertices[k * stride + i] = new Vtx(position, normal.normalized);
                }
            }

            int bottomCapStart = baseVertices.Count;
            for (int i = 0; i <= segments; i++)
                baseVertices.Add(new Vtx(baseVertices[i].p, Vector3.down));
            int topCapStart = baseVertices.Count;
            for (int i = 0; i <= segments; i++)
                baseVertices.Add(new Vtx(baseVertices[(ringCount - 1) * stride + i].p, Vector3.up));

            ShapeRing bottomRing = shape[0];
            ShapeRing topRing = shape[ringCount - 1];
            int bottomCenter = baseVertices.Count;
            baseVertices.Add(new Vtx(new Vector3(bottomRing.cx, bottomRing.y, bottomRing.cz), Vector3.down));
            int topCenter = baseVertices.Count;
            baseVertices.Add(new Vtx(new Vector3(topRing.cx, topRing.y, topRing.cz), Vector3.up));

            for (int k = 0; k < ringCount - 1; k++)
            {
                for (int i = 0; i < segments; i++)
                {
                    int lower = k * stride + i;
                    int upper = (k + 1) * stride + i;
                    baseTriangles.Add(lower); baseTriangles.Add(upper); baseTriangles.Add(upper + 1);
                    baseTriangles.Add(lower); baseTriangles.Add(upper + 1); baseTriangles.Add(lower + 1);
                }
            }

            for (int i = 0; i < segments; i++)
            {
                baseTriangles.Add(topCenter); baseTriangles.Add(topCapStart + i + 1); baseTriangles.Add(topCapStart + i);
                baseTriangles.Add(bottomCenter); baseTriangles.Add(bottomCapStart + i); baseTriangles.Add(bottomCapStart + i + 1);
            }
        }

        private void ClipToSurface()
        {
            outputVertices.Clear();
            outputNormals.Clear();
            outputTriangles.Clear();
            surfacePoints.Clear();
            capPoints.Clear();
            segmentPoints.Clear();
            surfaceCenterLocal = renderSurfaceNormal * planeOffset;

            for (int triangle = 0; triangle < baseTriangles.Count; triangle += 3)
            {
                Vtx a = baseVertices[baseTriangles[triangle]];
                Vtx b = baseVertices[baseTriangles[triangle + 1]];
                Vtx c = baseVertices[baseTriangles[triangle + 2]];

                bool insideA = Vector3.Dot(renderSurfaceNormal, a.p) - planeOffset <= PlaneEpsilon;
                bool insideB = Vector3.Dot(renderSurfaceNormal, b.p) - planeOffset <= PlaneEpsilon;
                bool insideC = Vector3.Dot(renderSurfaceNormal, c.p) - planeOffset <= PlaneEpsilon;

                if (insideA && insideB && insideC)
                {
                    AddOutputTriangle(a, b, c);
                    continue;
                }
                if (!insideA && !insideB && !insideC) continue;

                clipInput.Clear();
                clipInput.Add(a);
                clipInput.Add(b);
                clipInput.Add(c);
                int surfaceBefore = surfacePoints.Count;
                ClipPolygon(clipInput, clipOutput);
                if (surfacePoints.Count - surfaceBefore == 2)
                {
                    segmentPoints.Add(surfacePoints[surfaceBefore]);
                    segmentPoints.Add(surfacePoints[surfaceBefore + 1]);
                }

                for (int i = 1; i < clipOutput.Count - 1; i++)
                    AddOutputTriangle(clipOutput[0], clipOutput[i], clipOutput[i + 1]);
            }
        }

        private void ClipPolygon(List<Vtx> input, List<Vtx> output)
        {
            output.Clear();
            for (int i = 0; i < input.Count; i++)
            {
                Vtx current = input[i];
                Vtx next = input[(i + 1) % input.Count];
                float currentDistance = Vector3.Dot(renderSurfaceNormal, current.p) - planeOffset;
                float nextDistance = Vector3.Dot(renderSurfaceNormal, next.p) - planeOffset;
                bool currentInside = currentDistance <= PlaneEpsilon;
                bool nextInside = nextDistance <= PlaneEpsilon;

                if (currentInside) output.Add(current);
                if (currentInside == nextInside) continue;

                float denominator = currentDistance - nextDistance;
                float t = Mathf.Abs(denominator) < 0.000001f ? 0.5f : currentDistance / denominator;
                t = Mathf.Clamp01(t);
                Vector3 intersection = Vector3.Lerp(current.p, next.p, t);
                Vector3 normal = Vector3.Lerp(current.n, next.n, t);
                normal = normal.sqrMagnitude > 0.000001f ? normal.normalized : current.n;
                output.Add(new Vtx(intersection, normal));
                surfacePoints.Add(intersection);
            }
        }

        private void BuildSurfaceCap()
        {
            for (int i = 0; i < surfacePoints.Count; i++)
            {
                Vector3 candidate = surfacePoints[i];
                bool duplicate = false;
                for (int j = 0; j < capPoints.Count; j++)
                {
                    if ((capPoints[j] - candidate).sqrMagnitude > 0.00000001f) continue;
                    duplicate = true;
                    break;
                }
                if (!duplicate) capPoints.Add(candidate);
            }

            if (capPoints.Count < 3) return;

            Vector3 center = Vector3.zero;
            for (int i = 0; i < capPoints.Count; i++) center += capPoints[i];
            center /= capPoints.Count;
            surfaceCenterLocal = center;

            float distanceSum = 0f;
            for (int i = 0; i < capPoints.Count; i++) distanceSum += (capPoints[i] - center).magnitude;
            surfaceRadiusLocal = distanceSum / capPoints.Count;

            Vector3 helper = Mathf.Abs(Vector3.Dot(renderSurfaceNormal, Vector3.up)) < 0.9f
                ? Vector3.up : Vector3.right;
            Vector3 u = Vector3.Cross(renderSurfaceNormal, helper).normalized;
            Vector3 v = Vector3.Cross(renderSurfaceNormal, u).normalized;

            // The real outline of the cut, also when it is concave (the neck of a flask).
            if (TriangulateCapLoops(u, v) > 0) return;

            // Fallback when the outline could not be closed: fan around the centre.
            capPoints.Sort((a, b) =>
            {
                Vector3 deltaA = a - center;
                Vector3 deltaB = b - center;
                float angleA = Mathf.Atan2(Vector3.Dot(deltaA, v), Vector3.Dot(deltaA, u));
                float angleB = Mathf.Atan2(Vector3.Dot(deltaB, v), Vector3.Dot(deltaB, u));
                return angleA.CompareTo(angleB);
            });

            Vtx centerVertex = new Vtx(center, renderSurfaceNormal);
            for (int i = 0; i < capPoints.Count; i++)
            {
                AddOutputTriangle(centerVertex,
                    new Vtx(capPoints[i], renderSurfaceNormal),
                    new Vtx(capPoints[(i + 1) % capPoints.Count], renderSurfaceNormal));
            }
        }

        /// <summary>Chains the cut segments into closed outlines and fills each of them. Returns how many were filled.</summary>
        private int TriangulateCapLoops(Vector3 u, Vector3 v)
        {
            int segmentCount = segmentPoints.Count / 2;
            if (segmentCount < 3) return 0;
            if (segmentUsed.Length < segmentCount) segmentUsed = new bool[segmentCount * 2];
            for (int i = 0; i < segmentCount; i++) segmentUsed[i] = false;

            float tolerance = Mathf.Max(0.00001f, (top - bottom) * 0.0002f);
            float toleranceSquared = tolerance * tolerance;
            int filled = 0;

            for (int start = 0; start < segmentCount; start++)
            {
                if (segmentUsed[start]) continue;
                segmentUsed[start] = true;
                capLoop.Clear();
                capLoop.Add(segmentPoints[start * 2]);
                Vector3 current = segmentPoints[start * 2 + 1];
                capLoop.Add(current);

                bool progressed = true;
                while (progressed)
                {
                    progressed = false;
                    if (capLoop.Count >= 3 && (current - capLoop[0]).sqrMagnitude <= toleranceSquared) break;
                    for (int j = 0; j < segmentCount; j++)
                    {
                        if (segmentUsed[j]) continue;
                        Vector3 pointA = segmentPoints[j * 2];
                        Vector3 pointB = segmentPoints[j * 2 + 1];
                        if ((pointA - current).sqrMagnitude <= toleranceSquared) current = pointB;
                        else if ((pointB - current).sqrMagnitude <= toleranceSquared) current = pointA;
                        else continue;
                        segmentUsed[j] = true;
                        capLoop.Add(current);
                        progressed = true;
                        break;
                    }
                }

                if (capLoop.Count >= 3 && (capLoop[capLoop.Count - 1] - capLoop[0]).sqrMagnitude <= toleranceSquared)
                    capLoop.RemoveAt(capLoop.Count - 1);
                if (capLoop.Count < 3) continue;
                if (TriangulateLoop(capLoop, u, v)) filled++;
            }

            return filled;
        }

        private bool TriangulateLoop(List<Vector3> loop, Vector3 u, Vector3 v)
        {
            int n = loop.Count;
            capLoop2D.Clear();
            for (int i = 0; i < n; i++) capLoop2D.Add(new Vector2(Vector3.Dot(loop[i], u), Vector3.Dot(loop[i], v)));

            float area2 = 0f;
            for (int i = 0; i < n; i++)
            {
                Vector2 p = capLoop2D[i];
                Vector2 q = capLoop2D[(i + 1) % n];
                area2 += p.x * q.y - q.x * p.y;
            }
            if (Mathf.Abs(area2) < 0.0000000001f) return false;
            if (area2 < 0f)
            {
                loop.Reverse();
                capLoop2D.Reverse();
            }

            Vector2 centroid2 = Vector2.zero;
            Vector3 centroid3 = Vector3.zero;
            for (int i = 0; i < n; i++)
            {
                centroid2 += capLoop2D[i];
                centroid3 += loop[i];
            }
            centroid2 /= n;
            centroid3 /= n;

            bool starShaped = true;
            for (int i = 0; i < n; i++)
            {
                Vector2 p = capLoop2D[i] - centroid2;
                Vector2 q = capLoop2D[(i + 1) % n] - centroid2;
                if (p.x * q.y - p.y * q.x <= 0f)
                {
                    starShaped = false;
                    break;
                }
            }

            if (starShaped)
            {
                Vtx centerVertex = new Vtx(centroid3, renderSurfaceNormal);
                for (int i = 0; i < n; i++)
                    AddOutputTriangle(centerVertex, new Vtx(loop[i], renderSurfaceNormal), new Vtx(loop[(i + 1) % n], renderSurfaceNormal));
                return true;
            }

            // Concave outline: ear clipping.
            capEars.Clear();
            for (int i = 0; i < n; i++) capEars.Add(i);
            int guard = n * n + 16;
            while (capEars.Count > 3 && guard-- > 0)
            {
                bool clipped = false;
                int count = capEars.Count;
                for (int i = 0; i < count; i++)
                {
                    int ia = capEars[(i + count - 1) % count];
                    int ib = capEars[i];
                    int ic = capEars[(i + 1) % count];
                    Vector2 a = capLoop2D[ia];
                    Vector2 b = capLoop2D[ib];
                    Vector2 c = capLoop2D[ic];
                    float cross = (b.x - a.x) * (c.y - b.y) - (b.y - a.y) * (c.x - b.x);
                    if (cross <= 0.000000001f) continue;

                    bool blocked = false;
                    for (int k = 0; k < count; k++)
                    {
                        int ik = capEars[k];
                        if (ik == ia || ik == ib || ik == ic) continue;
                        if (!PointInTriangle(capLoop2D[ik], a, b, c)) continue;
                        blocked = true;
                        break;
                    }
                    if (blocked) continue;

                    AddOutputTriangle(new Vtx(loop[ia], renderSurfaceNormal), new Vtx(loop[ib], renderSurfaceNormal), new Vtx(loop[ic], renderSurfaceNormal));
                    capEars.RemoveAt(i);
                    clipped = true;
                    break;
                }
                if (!clipped) break;
            }

            // Whatever is left (a last triangle, or a degenerate rest) is fanned.
            for (int i = 1; i < capEars.Count - 1; i++)
            {
                AddOutputTriangle(new Vtx(loop[capEars[0]], renderSurfaceNormal),
                    new Vtx(loop[capEars[i]], renderSurfaceNormal),
                    new Vtx(loop[capEars[i + 1]], renderSurfaceNormal));
            }
            return true;
        }

        private static bool PointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float d1 = (b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x);
            float d2 = (c.x - b.x) * (p.y - b.y) - (c.y - b.y) * (p.x - b.x);
            float d3 = (a.x - c.x) * (p.y - c.y) - (a.y - c.y) * (p.x - c.x);
            return d1 > 0.000000000001f && d2 > 0.000000000001f && d3 > 0.000000000001f;
        }

        private void AddOutputTriangle(Vtx a, Vtx b, Vtx c)
        {
            int start = outputVertices.Count;
            outputVertices.Add(a.p);
            outputVertices.Add(b.p);
            outputVertices.Add(c.p);
            outputNormals.Add(a.n);
            outputNormals.Add(b.n);
            outputNormals.Add(c.n);
            outputTriangles.Add(start);
            outputTriangles.Add(start + 1);
            outputTriangles.Add(start + 2);
        }

        private void OnDestroy()
        {
            if (generatedMesh == null) return;
            if (Application.isPlaying) Destroy(generatedMesh);
            else DestroyImmediate(generatedMesh);
        }
    }
}
