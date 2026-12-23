using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace MultiBar.Liquids
{
    /// <summary>
    /// Emits ingredient payloads from a wet mouth and delivers them after flight.
    /// The stream follows gravity; the receiver does not gain volume instantly.
    ///
    /// The vessel pours whenever its liquid reaches the lip, with or without a receiver below:
    /// the stream ends on the first surface it meets (a receiving vessel's liquid, a table, the floor)
    /// and liquid that has nowhere to go is spilled.
    ///
    /// Visuals: smooth parabolic jet that narrows while falling, soft edges with a highlight,
    /// scrolling flow texture, animated "fall" at the start and "detach" at the end,
    /// and a splash at the impact point. The stream starts on the real rim of the vessel,
    /// slightly inside the liquid, so there is no visible gap between liquid and stream.
    /// </summary>
    [DisallowMultipleComponent]
    public class PouringSource : MonoBehaviour
    {
        private const int MaxSegments = 48;

        [Header("Pouring")]
        [SerializeField] private LiquidContainer container;
        [SerializeField] private Transform pourPoint;
        [SerializeField, Range(0f, 180f)] private float pourAngle = 45f;
        [SerializeField, Min(0.1f)] private float flowRate = 25f;
        [SerializeField, Min(0.1f)] private float rayDistance = 2.5f;
        [SerializeField] private LayerMask targetLayers = ~0;
        [SerializeField, Min(0.02f)] private float batchInterval = 0.06f;
        [SerializeField, Min(0.1f)] private float streamSpeed = 2.5f;

        [Header("Spilling")]
        [Tooltip("Pour even when no vessel is below. The stream ends on the first surface it meets and the liquid is lost.")]
        [SerializeField] private bool pourWithoutTarget = true;

        [Header("Stream appearance")]
        [SerializeField] private LineRenderer stream;
        [SerializeField, Min(0.002f)] private float streamWidth = 0.022f;
        [Tooltip("More segments = smoother arc.")]
        [SerializeField, Range(8, MaxSegments)] private int streamSegmentCount = 28;
        [Tooltip("Amplitude of the soft sideways sway (meters). 0 = perfectly straight arc.")]
        [SerializeField, Min(0f)] private float streamWobble = 0.003f;
        [SerializeField, Range(0.2f, 1f)] private float streamOpacity = 0.92f;
        [Tooltip("How fast the highlights run down the stream.")]
        [SerializeField, Min(0f)] private float flowScrollSpeed = 2.5f;
        [Tooltip("Texture repeats per meter of stream length.")]
        [SerializeField, Min(0.5f)] private float textureTilesPerMeter = 4f;
        [Tooltip("The stream visibly falls from the mouth at the start and detaches at the end.")]
        [SerializeField] private bool animateFallAndDetach = true;
        [Tooltip("End the stream on the liquid surface of the receiving vessel instead of its rim.")]
        [SerializeField] private bool endOnLiquidSurface = true;
        [Tooltip("How far (in stream widths) the stream starts inside the vessel, so it joins the liquid without a gap.")]
        [SerializeField, Range(0f, 2f)] private float streamStartOverlap = 0.6f;

        [Header("Wide mouths (flasks, shakers, glasses)")]
        [Tooltip("Where the mouth is wide, the stream starts as wide as the sheet of liquid on the lip and narrows while falling. Grows with the tilt. Narrow bottle necks are not affected.")]
        [SerializeField] private bool spreadOnWideMouth = true;
        [Tooltip("Mouths narrower than this (meters) keep the normal thin stream. Real bottles are about 0.02, wide vessels 0.06 and more.")]
        [SerializeField, Min(0.01f)] private float wideMouthMinDiameter = 0.04f;
        [Tooltip("Share of the wet part of the rim that the stream covers at its start.")]
        [SerializeField, Range(0.3f, 1f)] private float spreadFillFraction = 0.85f;
        [Tooltip("Upper limit of the stream width at the mouth (meters).")]
        [SerializeField, Min(0.01f)] private float maxSpreadWidth = 0.16f;
        [Tooltip("Part of the flight over which the wide start narrows to the normal jet (0..1).")]
        [SerializeField, Range(0.2f, 1f)] private float spreadFallLength = 0.65f;
        [Tooltip("How fast the width follows the tilt. Higher = quicker, lower = smoother.")]
        [SerializeField, Min(1f)] private float spreadResponse = 8f;

        [Header("Splash")]
        [Tooltip("Optional. If empty, a splash particle system is created automatically on the first pour.")]
        [SerializeField] private ParticleSystem droplets;
        [SerializeField] private bool autoCreateSplash = true;

        private readonly Vector3[] points = new Vector3[MaxSegments];
        private readonly RaycastHit[] rayHits = new RaycastHit[32];
        private readonly PouringFlightQueue flightQueue = new PouringFlightQueue();

        private float animationTime;
        private float batchTime;
        private float lastFlightTime = 0.08f;
        private bool pouring;

        // Stream trajectory (cached so the stream can finish its flight after the pour stops).
        private Vector3 pathStart;
        private Vector3 pathVelocity;
        private Vector3 pathSide = Vector3.right;
        private float pathFlight = 0.1f;
        private Color pathColor = Color.white;
        private float pathWidth;
        private float headT;
        private float tailT;
        private float retractHead;
        private bool streamActive;
        private bool retracting;
        private bool usingAttachedCurve;
        private bool curveInitialized;

        private Material runtimeStreamMaterial;
        private Texture2D streamTexture;
        private AnimationCurve attachedWidth;
        private AnimationCurve growingWidth;
        private AnimationCurve spreadWidth;
        private bool usingSpreadCurve;
        private float currentSpreadWidth;
        private float pathStartWidth;
        private const int SpreadKeyCount = 12;

        private ParticleSystem splash;
        private GameObject splashObject;
        private Material splashMaterial;
        private Texture2D splashTexture;

        private LiquidContainer impactContainer;
        private LiquidMixingVisual impactVisual;

        public float FlowRate => flowRate;
        public bool IsPouring => pouring;
        public int InFlightBatchCount => flightQueue.Count;
        public void SetFlowRate(float value) => flowRate = Mathf.Max(0.1f, value);

        /// <summary>Raised whenever liquid leaves a source towards a receiving vessel: source, receiver, millilitres.</summary>
        public static event System.Action<PouringSource, LiquidContainer, float> Poured;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Poured = null;

        private void Reset() => container = GetComponent<LiquidContainer>();

        private void Awake()
        {
            if (container == null) container = GetComponent<LiquidContainer>();
            PrepareStreamRenderer();

            if (droplets != null)
                droplets.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }

        // ------------------------------------------------------------------ setup

        private void PrepareStreamRenderer()
        {
            if (stream == null) return;

            attachedWidth = BuildCurve(
                new Keyframe(0f, 0.50f), new Keyframe(0.08f, 1.00f),
                new Keyframe(0.55f, 0.74f), new Keyframe(0.90f, 0.58f),
                new Keyframe(1f, 0.95f));
            growingWidth = BuildCurve(
                new Keyframe(0f, 0.50f), new Keyframe(0.10f, 1.00f),
                new Keyframe(0.60f, 0.76f), new Keyframe(0.90f, 0.55f),
                new Keyframe(1f, 0.12f));

            spreadWidth = new AnimationCurve();
            for (int i = 0; i < SpreadKeyCount; i++)
                spreadWidth.AddKey(new Keyframe(i / (float)(SpreadKeyCount - 1), 1f));

            Gradient gradient = new Gradient();
            gradient.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[]
                {
                    new GradientAlphaKey(0.60f, 0f), new GradientAlphaKey(1f, 0.12f),
                    new GradientAlphaKey(1f, 0.90f), new GradientAlphaKey(0.92f, 1f)
                });

            stream.useWorldSpace = true;
            stream.positionCount = Mathf.Clamp(streamSegmentCount, 8, MaxSegments);
            stream.widthMultiplier = streamWidth;
            stream.widthCurve = attachedWidth;
            usingAttachedCurve = true;
            curveInitialized = true;
            stream.colorGradient = gradient;
            stream.numCornerVertices = 6;
            stream.numCapVertices = 6;
            stream.alignment = LineAlignment.View;
            stream.textureMode = LineTextureMode.Tile;
            stream.shadowCastingMode = ShadowCastingMode.Off;
            stream.receiveShadows = false;

            runtimeStreamMaterial = CreateStreamMaterial(stream.sharedMaterial);
            if (runtimeStreamMaterial != null)
            {
                runtimeStreamMaterial.name = "LM_Stream_Runtime_" + GetInstanceID();
                streamTexture = CreateStreamTexture();
                SetMaterialTexture(runtimeStreamMaterial, streamTexture);
                SetMaterialTextureScale(runtimeStreamMaterial, new Vector2(textureTilesPerMeter, 1f));
                SetMaterialColor(runtimeStreamMaterial, Color.white);
                stream.sharedMaterial = runtimeStreamMaterial;
            }

            stream.enabled = false;
        }

        /// <summary>Created lazily on the first real pour, so idle vessels spawn nothing.</summary>
        private void CreateSplash()
        {
            splashObject = new GameObject("LM_Splash_Runtime_" + GetInstanceID());
            splashObject.transform.rotation = Quaternion.Euler(-90f, 0f, 0f); // cone emits upwards

            splash = splashObject.AddComponent<ParticleSystem>();
            splash.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            ParticleSystem.MainModule main = splash.main;
            main.loop = true;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.25f, 0.5f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.25f, 0.65f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.006f, 0.014f);
            main.gravityModifier = 1f;
            main.maxParticles = 120;

            ParticleSystem.EmissionModule emission = splash.emission;
            emission.rateOverTime = 0f;

            ParticleSystem.ShapeModule shape = splash.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 28f;
            shape.radius = 0.008f;

            ParticleSystem.ColorOverLifetimeModule colorOverLifetime = splash.colorOverLifetime;
            colorOverLifetime.enabled = true;
            Gradient fade = new Gradient();
            fade.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0.9f, 0f), new GradientAlphaKey(0.7f, 0.5f), new GradientAlphaKey(0f, 1f) });
            colorOverLifetime.color = fade;

            ParticleSystem.SizeOverLifetimeModule sizeOverLifetime = splash.sizeOverLifetime;
            sizeOverLifetime.enabled = true;
            sizeOverLifetime.size = new ParticleSystem.MinMaxCurve(1f, BuildCurve(new Keyframe(0f, 1f), new Keyframe(1f, 0.3f)));

            ParticleSystemRenderer particleRenderer = splashObject.GetComponent<ParticleSystemRenderer>();
            particleRenderer.renderMode = ParticleSystemRenderMode.Billboard;
            particleRenderer.shadowCastingMode = ShadowCastingMode.Off;
            particleRenderer.receiveShadows = false;

            splashMaterial = CreateParticleMaterial();
            if (splashMaterial != null)
            {
                splashTexture = CreateSoftDotTexture();
                SetMaterialTexture(splashMaterial, splashTexture);
                particleRenderer.sharedMaterial = splashMaterial;
            }

            droplets = splash;
        }

        // ------------------------------------------------------------------ update

        private void Update()
        {
            float deltaTime = Mathf.Max(0f, Time.deltaTime);
            flightQueue.Advance(deltaTime);
            animationTime += deltaTime;

            if (!TryGetPourFrame(out Vector3 origin, out Vector3 hitPoint,
                    out PouringTarget target, out float availableSpace))
            {
                StopPour();
                UpdateRetract(deltaTime);
                return;
            }

            // Start slightly inside the mouth and never wider than the mouth itself.
            float widthScale = Mathf.Clamp(Mathf.Sqrt(flowRate / 25f), 0.45f, 1.5f);
            float width = streamWidth * widthScale;
            Vector3 start = origin;
            LiquidVolumeMesh volumeMesh = container.VolumeMesh;
            if (volumeMesh != null)
            {
                Vector3 inward = volumeMesh.RimCenterWorld - origin;
                float inwardLength = inward.magnitude;
                if (inwardLength > 0.0001f)
                    start += inward / inwardLength * Mathf.Min(inwardLength, width * streamStartOverlap);

                float mouthDiameter = volumeMesh.RimRadiusWorld * 2f;
                if (mouthDiameter > 0.002f) width = Mathf.Min(width, mouthDiameter * 0.9f);
            }
            pathWidth = width;
            pathStartWidth = ComputeSpreadStartWidth(width, volumeMesh, deltaTime);

            lastFlightTime = CalculateFlightTime(start, hitPoint);
            Color sourceMixtureColor = container.MixtureColor;
            pathColor = sourceMixtureColor;

            SolveTrajectory(start, hitPoint, lastFlightTime);
            if (target != null) ReportImpact(target.Container, hitPoint);
            retracting = false;
            tailT = 0f;
            streamActive = true;
            headT = animateFallAndDetach
                ? Mathf.Clamp(headT + deltaTime / Mathf.Max(0.05f, pathFlight), 0.03f, 1f)
                : 1f;

            DrawStream(headT, 0f, sourceMixtureColor);
            UpdateSplash(hitPoint, sourceMixtureColor, headT >= 0.999f);

            pouring = true;
            batchTime += deltaTime;

            if (batchTime >= batchInterval)
            {
                float batchDuration = batchTime;
                batchTime = 0f;

                float wanted = Mathf.Min(flowRate * batchDuration, container.CurrentVolume);
                float deliver = target != null ? Mathf.Clamp(availableSpace, 0f, wanted) : 0f;
                float spill = wanted - deliver;

                if (deliver > 0.0001f)
                {
                    LiquidPayload payload = container.ExtractLiquid(deliver);
                    flightQueue.Enqueue(container, target.Container, payload, lastFlightTime);
                    Poured?.Invoke(this, target.Container, payload.Volume);
                }

                // Nowhere to go (no vessel below, or the receiver is full): the liquid is spilled.
                if (spill > 0.0001f && pourWithoutTarget) container.ExtractLiquid(spill);
            }

            if (container.CurrentVolume <= 0.001f) StopPour();
        }

        /// <summary>
        /// Decides whether liquid is leaving the mouth this frame, where the stream lands and which
        /// vessel (if any) receives it. <paramref name="target"/> is null when the stream falls on
        /// something that is not a vessel, or on nothing at all.
        /// </summary>
        private bool TryGetPourFrame(out Vector3 origin, out Vector3 hitPoint,
            out PouringTarget target, out float availableSpace)
        {
            origin = default;
            hitPoint = default;
            target = null;
            availableSpace = 0f;

            if (container == null || pourPoint == null || container.CurrentVolume <= 0.001f || !container.IsOpen) return false;

            float tilt = Vector3.Angle(transform.up, Vector3.up);
            if (tilt <= pourAngle) return false;

            if (!container.TryGetWetOpening(pourPoint.position, out origin)) return false;

            // A vessel whose opening is under the stream receives it, whatever the colliders say
            // (a lip that is inside a collider cannot raycast it, and a capsule is not the shape of a glass).
            bool hitSomething;
            PouringTarget hitTarget;
            if (TryFindOpeningTarget(origin, out hitTarget, out Vector3 openingLanding))
            {
                hitSomething = true;
                hitPoint = openingLanding;
            }
            else
            {
                hitSomething = CastDown(origin, out hitPoint, out hitTarget);
                hitTarget = null; // the outer wall of a vessel (or any other surface): the liquid is spilled there
            }

            if (hitTarget != null && hitTarget.Container != null && hitTarget.Container != container)
            {
                target = hitTarget;

                // The stream should end on the liquid, not on the glass rim above it.
                if (endOnLiquidSurface &&
                    TryGetSurfaceHit(target.Container, origin, rayDistance, out Vector3 surfacePoint))
                    hitPoint = surfacePoint;
                else if (target.Container.VolumeMesh != null && target.Container.VolumeMesh.HasShape)
                    hitPoint = target.Container.VolumeMesh.GetFloorPointWorld(hitPoint);

                availableSpace = target.Container.RemainingSpace - flightQueue.PendingVolumeFor(target.Container);
                if (availableSpace > 0.001f) return true;

                // Receiver is full: keep pouring (overflow) only when spilling is allowed.
                availableSpace = 0f;
                return pourWithoutTarget;
            }

            // Nothing that can receive liquid below: pour onto whatever is there, or into the air.
            if (!pourWithoutTarget) return false;
            if (!hitSomething) hitPoint = origin + Vector3.down * rayDistance;
            return true;
        }

        private bool CastDown(Vector3 origin, out Vector3 hitPoint, out PouringTarget target)
        {
            hitPoint = origin + Vector3.down * rayDistance;
            target = null;

            int hitCount = Physics.RaycastNonAlloc(origin, Vector3.down, rayHits, rayDistance,
                targetLayers, QueryTriggerInteraction.Ignore);

            int nearestIndex = -1;
            float nearestDistance = float.MaxValue;
            for (int i = 0; i < hitCount; i++)
            {
                Transform hitTransform = rayHits[i].collider.transform;
                if (hitTransform == transform || hitTransform.IsChildOf(transform)) continue;
                if (rayHits[i].distance < nearestDistance)
                {
                    nearestDistance = rayHits[i].distance;
                    nearestIndex = i;
                }
            }

            if (nearestIndex < 0) return false;
            RaycastHit nearestHit = rayHits[nearestIndex];
            hitPoint = nearestHit.point;
            target = nearestHit.collider.GetComponentInParent<PouringTarget>();
            return true;
        }

        /// <summary>
        /// Finds the vessel whose opening the stream falls into: the vertical line below the lip crosses the
        /// plane of the opening inside its rim. Works also when the lip is already inside the vessel.
        /// </summary>
        private bool TryFindOpeningTarget(Vector3 origin, out PouringTarget best, out Vector3 landing)
        {
            best = null;
            landing = default;
            float bestDistance = float.MaxValue;

            IReadOnlyList<PouringTarget> all = PouringTarget.Active;
            for (int i = 0; i < all.Count; i++)
            {
                PouringTarget candidate = all[i];
                if (candidate == null || candidate.Container == null || candidate.Container == container || !candidate.Container.IsOpen) continue;
                LiquidVolumeMesh mesh = candidate.Container.VolumeMesh;
                if (mesh == null || !mesh.HasShape) continue;

                float radius = mesh.RimRadiusWorld;
                if (radius < 0.001f) continue;

                Vector3 axis = mesh.RimAxisWorld;
                float facing = Vector3.Dot(Vector3.down, axis);
                if (facing > -0.2f) continue; // the opening does not face upwards

                Vector3 center = mesh.RimCenterWorld;
                float distance = Vector3.Dot(center - origin, axis) / facing;
                if (distance > rayDistance || distance < -mesh.CavityDepthWorld) continue;

                Vector3 crossing = origin + Vector3.down * distance;
                if ((crossing - center).magnitude > radius * 1.1f) continue;

                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = candidate;
                    landing = crossing;
                }
            }

            return best != null;
        }

        /// <summary>
        /// Intersects the falling stream with the liquid surface plane of the receiver.
        /// Returns false when the vessel is empty or the stream would hit the glass wall.
        /// </summary>
        private static bool TryGetSurfaceHit(LiquidContainer target, Vector3 origin, float maxDistance, out Vector3 point)
        {
            point = default;
            LiquidVolumeMesh mesh = target.VolumeMesh;
            if (mesh == null || mesh.DisplayedFill01 <= 0.001f) return false;

            Vector3 center = mesh.GetSurfaceCenterWorld();
            Vector3 normal = mesh.SurfaceNormalWorld;
            float denominator = Vector3.Dot(normal, Vector3.down);
            if (Mathf.Abs(denominator) < 0.0001f) return false;

            float distance = Vector3.Dot(center - origin, normal) / denominator;
            if (distance < 0.01f || distance > maxDistance) return false;

            Vector3 hit = origin + Vector3.down * distance;
            Vector3 offset = hit - center;
            offset -= normal * Vector3.Dot(offset, normal);
            if (offset.magnitude > mesh.SurfaceRadiusWorld) return false;

            point = hit;
            return true;
        }

        /// <summary>Tells the receiver where the stream lands, so ripples start there.</summary>
        private void ReportImpact(LiquidContainer targetContainer, Vector3 point)
        {
            if (targetContainer != impactContainer || impactVisual == null)
            {
                impactContainer = targetContainer;
                LiquidVolumeMesh mesh = targetContainer != null ? targetContainer.VolumeMesh : null;
                impactVisual = mesh != null ? mesh.GetComponent<LiquidMixingVisual>() : null;
            }

            if (impactVisual != null) impactVisual.SetImpactPoint(point);
        }

        private float CalculateFlightTime(Vector3 start, Vector3 end)
        {
            return Mathf.Clamp(Vector3.Distance(start, end) / Mathf.Max(0.1f, streamSpeed), 0.08f, 0.45f);
        }

        // ------------------------------------------------------------------ stream

        private void SolveTrajectory(Vector3 start, Vector3 end, float flightTime)
        {
            Vector3 gravity = Physics.gravity;
            pathStart = start;
            pathFlight = flightTime;
            pathVelocity = (end - start - 0.5f * gravity * flightTime * flightTime) / flightTime;

            Vector3 axis = (end - start).normalized;
            Vector3 side = Vector3.Cross(axis, Vector3.forward);
            if (side.sqrMagnitude < 0.01f) side = Vector3.Cross(axis, Vector3.right);
            pathSide = side.normalized;
        }

        /// <summary>Draws the part of the cached trajectory between tail and head (0..1).</summary>
        private void DrawStream(float head, float tail, Color liquidColor)
        {
            if (stream == null) return;

            int count = Mathf.Clamp(streamSegmentCount, 8, MaxSegments);
            stream.enabled = true;
            if (stream.positionCount != count) stream.positionCount = count;
            bool attached = head >= 0.999f;
            bool spread = spreadOnWideMouth && spreadWidth != null && pathStartWidth > pathWidth * 1.05f;
            if (spread) ApplySpreadCurve(head, tail, attached);
            else SetWidthCurve(attached);

            stream.widthMultiplier = spread ? pathStartWidth : (pathWidth > 0f ? pathWidth : streamWidth);

            Color tint = liquidColor;
            tint.a = streamOpacity;
            SetMaterialColor(runtimeStreamMaterial, tint);
            SetMaterialTextureOffset(runtimeStreamMaterial, new Vector2(-animationTime * flowScrollSpeed, 0f));

            Vector3 gravity = Physics.gravity;
            for (int i = 0; i < count; i++)
            {
                float u = i / (float)(count - 1);
                float t = Mathf.Lerp(tail, head, u);
                float time = t * pathFlight;
                float envelope = Mathf.Sin(t * Mathf.PI);
                float sway = Mathf.Sin(animationTime * 7f + t * 6f) * streamWobble * envelope;
                points[i] = pathStart + pathVelocity * time + 0.5f * gravity * time * time + pathSide * sway;
            }

            for (int i = 0; i < count; i++) stream.SetPosition(i, points[i]);
        }

        /// <summary>
        /// Width of the stream where it leaves the vessel. For a wide mouth it follows the sheet of liquid that
        /// runs over the lip (it grows with the tilt); for a narrow neck it stays the normal stream width.
        /// </summary>
        private float ComputeSpreadStartWidth(float bodyWidth, LiquidVolumeMesh mesh, float deltaTime)
        {
            float target = bodyWidth;
            if (spreadOnWideMouth && mesh != null)
            {
                float mouthDiameter = mesh.RimRadiusWorld * 2f;
                float wide = Mathf.Clamp01((mouthDiameter - wideMouthMinDiameter) / Mathf.Max(0.005f, wideMouthMinDiameter * 0.5f));
                wide = wide * wide * (3f - 2f * wide);
                if (wide > 0f)
                {
                    float wanted = Mathf.Min(mesh.GetWetRimWidthWorld() * spreadFillFraction, maxSpreadWidth, mouthDiameter * 0.95f);
                    target = Mathf.Lerp(bodyWidth, Mathf.Max(bodyWidth, wanted), wide);
                }
            }

            if (currentSpreadWidth < bodyWidth) currentSpreadWidth = bodyWidth;
            float blend = 1f - Mathf.Exp(-spreadResponse * Mathf.Max(0f, deltaTime));
            currentSpreadWidth = Mathf.Lerp(currentSpreadWidth, target, blend);
            return currentSpreadWidth;
        }

        /// <summary>
        /// Width profile of the stream: wide at the lip, narrowing to the normal jet over the first part of the
        /// flight. The line width multiplier is the start width, the curve holds the relative width.
        /// </summary>
        private void ApplySpreadCurve(float head, float tail, bool attached)
        {
            float peak = Mathf.Max(0.0001f, pathStartWidth);
            const float holdWide = 0.05f;
            float fall = Mathf.Max(holdWide + 0.05f, spreadFallLength);

            for (int i = 0; i < SpreadKeyCount; i++)
            {
                float u = i / (float)(SpreadKeyCount - 1);
                float t = Mathf.Lerp(tail, head, u);

                float normal = (attached ? attachedWidth : growingWidth).Evaluate(u) * pathWidth;
                float profile = 1f - Mathf.SmoothStep(0f, 1f, (t - holdWide) / (fall - holdWide));
                float tip = attached ? 1f : Mathf.Lerp(0.12f, 1f, Mathf.Clamp01((1f - u) / 0.3f));
                float absolute = Mathf.Max(normal, pathStartWidth * profile * tip);

                spreadWidth.MoveKey(i, new Keyframe(u, Mathf.Clamp(absolute / peak, 0.02f, 1f)));
            }
            for (int i = 0; i < SpreadKeyCount; i++) spreadWidth.SmoothTangents(i, 0f);

            stream.widthCurve = spreadWidth;
            usingSpreadCurve = true;
        }

        private void SetWidthCurve(bool attached)
        {
            if (curveInitialized && attached == usingAttachedCurve && !usingSpreadCurve) return;
            stream.widthCurve = attached ? attachedWidth : growingWidth;
            usingSpreadCurve = false;
            usingAttachedCurve = attached;
            curveInitialized = true;
        }

        private void UpdateRetract(float deltaTime)
        {
            if (!retracting || stream == null) return;

            tailT += deltaTime / Mathf.Max(0.05f, pathFlight);
            if (tailT >= retractHead - 0.02f)
            {
                ResetStream();
                return;
            }

            DrawStream(retractHead, tailT, pathColor);
        }

        private void ResetStream()
        {
            streamActive = false;
            retracting = false;
            headT = 0f;
            tailT = 0f;
            if (stream != null) stream.enabled = false;
            currentSpreadWidth = 0f;
            pathStartWidth = 0f;
            StopSplash();
        }

        // ------------------------------------------------------------------ splash

        private void UpdateSplash(Vector3 hitPoint, Color liquidColor, bool streamReachedTarget)
        {
            if (droplets == null && autoCreateSplash && streamReachedTarget) CreateSplash();
            if (droplets == null) return;

            ParticleSystem.MainModule main = droplets.main;
            Color color = liquidColor;
            color.a = 0.9f;
            main.startColor = new ParticleSystem.MinMaxGradient(color);

            if (!streamReachedTarget) return;

            if (droplets == splash && splashObject != null)
            {
                splashObject.transform.position = hitPoint + Vector3.up * 0.005f;
                float flowScale = Mathf.Clamp(flowRate / 25f, 0.3f, 2f);
                ParticleSystem.EmissionModule emission = splash.emission;
                emission.rateOverTime = 45f * flowScale;
            }

            if (!droplets.isEmitting) droplets.Play();
        }

        private void StopSplash()
        {
            if (droplets != null && droplets.isEmitting)
                droplets.Stop(true, ParticleSystemStopBehavior.StopEmitting);
        }

        private void StopPour()
        {
            pouring = false;
            batchTime = 0f;
            StopSplash();

            if (!streamActive) return;
            streamActive = false;

            if (animateFallAndDetach && stream != null && stream.enabled && headT > 0.1f)
            {
                retracting = true;
                retractHead = headT;
                tailT = 0f;
            }
            else
            {
                ResetStream();
            }
        }

        private void OnDisable()
        {
            pouring = false;
            batchTime = 0f;
            ResetStream();
            flightQueue.Flush();
        }

        private void OnDestroy()
        {
            flightQueue.Flush();
            DestroyRuntime(runtimeStreamMaterial);
            DestroyRuntime(streamTexture);
            DestroyRuntime(splashMaterial);
            DestroyRuntime(splashTexture);
            if (splashObject != null) DestroyRuntime(splashObject);
        }

        // ------------------------------------------------------------------ helpers

        private static void DestroyRuntime(Object target)
        {
            if (target == null) return;
            if (Application.isPlaying) Destroy(target);
            else DestroyImmediate(target);
        }

        private static AnimationCurve BuildCurve(params Keyframe[] keys)
        {
            AnimationCurve curve = new AnimationCurve(keys);
            for (int i = 0; i < curve.length; i++) curve.SmoothTangents(i, 0f);
            return curve;
        }

        private static Material CreateStreamMaterial(Material source)
        {
            // Reuse the assigned material when it is already a transparent one.
            if (source != null && source.renderQueue >= 3000) return new Material(source);

            Material material = CreateTransparentMaterial("Universal Render Pipeline/Unlit");
            return material;
        }

        private static Material CreateParticleMaterial()
        {
            Material material = CreateTransparentMaterial("Universal Render Pipeline/Particles/Unlit");
            if (material == null) material = CreateTransparentMaterial("Universal Render Pipeline/Unlit");
            return material;
        }

        private static Material CreateTransparentMaterial(string preferredShader)
        {
            Shader shader = Shader.Find(preferredShader);
            if (shader == null) shader = Shader.Find("Sprites/Default");
            if (shader == null) return null;

            Material material = new Material(shader);
            if (material.HasProperty("_Surface"))
            {
                material.SetFloat("_Surface", 1f);
                material.SetFloat("_Blend", 0f);
                material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                if (material.HasProperty("_SrcBlendAlpha")) material.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
                if (material.HasProperty("_DstBlendAlpha")) material.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
                material.SetFloat("_ZWrite", 0f);
                material.SetFloat("_Cull", 0f);
                material.SetOverrideTag("RenderType", "Transparent");
                material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                material.renderQueue = (int)RenderQueue.Transparent;
            }
            return material;
        }

        private static void SetMaterialColor(Material material, Color color)
        {
            if (material == null) return;
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
            if (material.HasProperty("_Color")) material.SetColor("_Color", color);
        }

        private static void SetMaterialTexture(Material material, Texture texture)
        {
            if (material == null) return;
            if (material.HasProperty("_BaseMap")) material.SetTexture("_BaseMap", texture);
            if (material.HasProperty("_MainTex")) material.SetTexture("_MainTex", texture);
        }

        private static void SetMaterialTextureScale(Material material, Vector2 scale)
        {
            if (material == null) return;
            if (material.HasProperty("_BaseMap")) material.SetTextureScale("_BaseMap", scale);
            if (material.HasProperty("_MainTex")) material.SetTextureScale("_MainTex", scale);
        }

        private static void SetMaterialTextureOffset(Material material, Vector2 offset)
        {
            if (material == null) return;
            if (material.HasProperty("_BaseMap")) material.SetTextureOffset("_BaseMap", offset);
            if (material.HasProperty("_MainTex")) material.SetTextureOffset("_MainTex", offset);
        }

        /// <summary>
        /// U runs along the stream (tileable), V across it: soft transparent edges,
        /// darker rim and a bright highlight stripe for a glossy liquid look.
        /// </summary>
        private static Texture2D CreateStreamTexture()
        {
            const int width = 32;
            const int height = 64;
            Texture2D texture = new Texture2D(width, height, TextureFormat.RGBA32, true, true)
            {
                name = "LM_Stream_Runtime_Tex",
                wrapModeU = TextureWrapMode.Repeat,
                wrapModeV = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            Color[] pixels = new Color[width * height];
            for (int y = 0; y < height; y++)
            {
                float v = (y + 0.5f) / height;
                float edge = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(Mathf.Min(v, 1f - v) / 0.22f));
                float highlight = Mathf.Exp(-Mathf.Pow((v - 0.33f) / 0.09f, 2f));

                for (int x = 0; x < width; x++)
                {
                    float u = (x + 0.5f) / width;
                    float streak = 0.5f + 0.5f * Mathf.Sin((u * 2f + v * 0.35f) * Mathf.PI * 2f);
                    float brightness = Mathf.Lerp(0.72f, 0.88f, edge) + 0.12f * highlight;
                    brightness = Mathf.Clamp01(brightness * (0.94f + 0.06f * streak));
                    float alpha = edge * (0.90f + 0.10f * streak);
                    pixels[y * width + x] = new Color(brightness, brightness, brightness, alpha);
                }
            }

            texture.SetPixels(pixels);
            texture.Apply(true, true);
            return texture;
        }

        private static Texture2D CreateSoftDotTexture()
        {
            const int size = 32;
            Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, true, true)
            {
                name = "LM_Splash_Runtime_Tex",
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
                    float alpha = Mathf.Pow(Mathf.Clamp01(1f - distance), 0.8f);
                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            }

            texture.SetPixels(pixels);
            texture.Apply(true, true);
            return texture;
        }
    }
}
