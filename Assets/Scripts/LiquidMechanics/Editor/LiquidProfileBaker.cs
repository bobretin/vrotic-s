using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace MultiBar.Liquids.EditorTools
{
    /// <summary>
    /// Measures the inner cavity of a vessel model by shooting rays through it and writes the result
    /// into a <see cref="LiquidProfile"/>. Works for any round or oval vessel whose axis is local Y.
    ///
    /// All parts of the model take part. For every ray through the axis the cavity is the space between
    /// the walls nearest to the axis, so labels, bands, caps and a missing piece of the outer wall do not
    /// matter. Each ring is measured with rays in 12 directions and fitted as an oval of the same area,
    /// which also gives the right volume for faceted (low-poly) glass.
    /// Models without an inner wall (a single shell) get the outer shell shrunk by a few percent.
    /// Solid parts below the cavity (the stem of a goblet) are left out.
    /// </summary>
    public static class LiquidProfileBaker
    {
        private struct Tri
        {
            public Vector3 a, b, c;
        }

        private enum Kind
        {
            None,
            Solid,
            Cavity
        }

        public sealed class BakeResult
        {
            public bool ok;
            public string report;
            public LiquidProfile profile;
            public float volumeLocal;
            public Vector3 rimCenterLocal;
            public float bottomY;
            public float topY;
        }

        private const float HollowInset = 0.015f;
        private const float ShellInset = 0.07f;
        private const int RayDirections = 12;

        public static bool IsGlassMaterial(Material material)
        {
            if (material == null) return false;
            if (material.name.IndexOf("glass", System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return material.HasProperty("_Smoothness") && material.GetFloat("_Smoothness") >= 0.9f;
        }

        /// <param name="vesselRoot">Root of the vessel. The profile is expressed in its local space.</param>
        public static BakeResult Bake(Transform vesselRoot, MeshFilter filter, MeshRenderer renderer, int ringCount = 32)
        {
            BakeResult result = new BakeResult();
            StringBuilder report = new StringBuilder();
            Mesh mesh = filter != null ? filter.sharedMesh : null;
            if (mesh == null)
            {
                result.report = "The model has no mesh.";
                return result;
            }

            Matrix4x4 toLocal = vesselRoot.worldToLocalMatrix * filter.transform.localToWorldMatrix;
            Vector3[] vertices = mesh.vertices;
            for (int i = 0; i < vertices.Length; i++) vertices[i] = toLocal.MultiplyPoint3x4(vertices[i]);

            List<Tri> triangles = new List<Tri>(4096);
            bool boundsStarted = false;
            Bounds bounds = new Bounds();
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                int[] indices = mesh.GetTriangles(s);
                for (int t = 0; t + 2 < indices.Length; t += 3)
                {
                    Tri tri = new Tri { a = vertices[indices[t]], b = vertices[indices[t + 1]], c = vertices[indices[t + 2]] };
                    triangles.Add(tri);
                    if (!boundsStarted)
                    {
                        bounds = new Bounds(tri.a, Vector3.zero);
                        boundsStarted = true;
                    }
                    bounds.Encapsulate(tri.a);
                    bounds.Encapsulate(tri.b);
                    bounds.Encapsulate(tri.c);
                }
            }

            if (triangles.Count == 0)
            {
                result.report = "No triangles found in the model.";
                return result;
            }

            report.AppendLine("Model: " + mesh.subMeshCount + " submeshes, " + triangles.Count + " triangles");
            report.AppendLine("Model bounds (vessel space): size " + bounds.size.ToString("F3") + ", min.y " + bounds.min.y.ToString("F3") +
                              ", max.y " + bounds.max.y.ToString("F3"));
            if (bounds.size.y < Mathf.Max(bounds.size.x, bounds.size.z))
                report.AppendLine("WARNING: the vessel is not tallest along Y. The axis of the model should be Y.");

            List<float> buffer = new List<float>(16);
            List<Vector2> boundary = new List<Vector2>(32);
            float hitEpsilon = Mathf.Max(bounds.size.x, bounds.size.y, bounds.size.z) * 0.0004f;

            // 1) Hollow (inner wall) or single shell?
            int cavityProbes = 0;
            int solidProbes = 0;
            for (int p = 1; p <= 24; p++)
            {
                float y = Mathf.Lerp(bounds.min.y, bounds.max.y, p / 25f);
                Kind kind = Classify(triangles, bounds, y, true, buffer, hitEpsilon);
                if (kind == Kind.Cavity) cavityProbes++;
                else if (kind == Kind.Solid) solidProbes++;
            }
            bool hollow = cavityProbes >= 3 && cavityProbes >= solidProbes * 0.5f;
            report.AppendLine("Mode: " + (hollow ? "hollow (inner wall found)" : "single shell (no inner wall, cavity = shell shrunk by " + (ShellInset * 100f) + "%)") +
                              " [probes: cavity " + cavityProbes + ", solid " + solidProbes + "]");

            // 2) Coarse scan for the extent of the cavity.
            const int scanCount = 96;
            int firstCavity = -1;
            int lastCavity = -1;
            float[] scanY = new float[scanCount];
            float[] scanRadius = new float[scanCount];
            for (int i = 0; i < scanCount; i++)
            {
                scanY[i] = Mathf.Lerp(bounds.min.y, bounds.max.y, (i + 0.5f) / scanCount);
                if (Classify(triangles, bounds, scanY[i], hollow, buffer, hitEpsilon) != Kind.Cavity) continue;
                scanRadius[i] = CoarseRadius(triangles, bounds, scanY[i], hollow, buffer, hitEpsilon);
                if (firstCavity < 0) firstCavity = i;
                lastCavity = i;
            }

            if (firstCavity < 0)
            {
                result.report = report + "FAILED: no cavity found. The model is probably not a closed hollow vessel.";
                return result;
            }

            // A thin cavity below the real body (the hollow stem of a glass) is not a place for liquid:
            // the cavity starts where the body begins (radius of at least a quarter of the widest part).
            float widestScan = 0f;
            for (int i = 0; i < scanCount; i++) widestScan = Mathf.Max(widestScan, scanRadius[i]);
            bool trimmedBottom = false;
            int bestStart = -1;
            float bestWeight = 0f;
            for (int i = firstCavity; i <= lastCavity; i++)
            {
                if (scanRadius[i] < widestScan * 0.25f) continue;
                int segmentStart = i;
                float weight = 0f;
                while (i <= lastCavity && scanRadius[i] >= widestScan * 0.25f)
                {
                    weight += scanRadius[i] * scanRadius[i];
                    i++;
                }
                if (weight > bestWeight)
                {
                    bestWeight = weight;
                    bestStart = segmentStart;
                }
            }

            // Everything below the main body (a hollow foot, a thin stem) is not a place for liquid.
            // Parts above it (the neck of a bottle) are kept.
            if (bestStart > firstCavity + 1)
            {
                int start = bestStart - 1;
                report.AppendLine("Foot/stem below the main body ignored: cavity starts at y=" + scanY[start].ToString("F3") + " instead of y=" + scanY[firstCavity].ToString("F3"));
                firstCavity = start;
                trimmedBottom = true;
            }

            float bottomY = scanY[firstCavity];
            if (firstCavity > 0 && !trimmedBottom)
                bottomY = Refine(triangles, bounds, hollow, buffer, hitEpsilon, scanY[firstCavity - 1], scanY[firstCavity]);
            float topY = scanY[lastCavity];
            if (lastCavity < scanCount - 1)
                topY = Refine(triangles, bounds, hollow, buffer, hitEpsilon, scanY[lastCavity + 1], scanY[lastCavity]);
            if (topY <= bottomY + 0.0001f)
            {
                result.report = report + "FAILED: the cavity is too thin to bake.";
                return result;
            }

            // 3) Rings between the bottom and the rim, each measured with rays in several directions.
            int count = Mathf.Clamp(ringCount, 8, 64);
            LiquidProfile.Ring[] rings = new LiquidProfile.Ring[count];
            bool[] valid = new bool[count];
            float centerX = bounds.center.x;
            float centerZ = bounds.center.z;
            for (int i = 0; i < count; i++)
            {
                float y = Mathf.Lerp(bottomY, topY, i / (float)(count - 1));
                Kind kind = MeasureRing(triangles, bounds, y, hollow, centerX, centerZ, buffer, boundary, hitEpsilon,
                    out float cx, out float cz, out float rx, out float rz);
                rings[i].y = y;
                if (kind == Kind.Cavity)
                {
                    rings[i].cx = cx;
                    rings[i].cz = cz;
                    rings[i].rx = rx;
                    rings[i].rz = rz;
                    valid[i] = true;
                    centerX = cx;
                    centerZ = cz;
                }
                else
                {
                    rings[i].cx = centerX;
                    rings[i].cz = centerZ;
                }
            }

            // Unmeasurable rings take their values from the nearest measured neighbours.
            int interpolated = 0;
            for (int i = 0; i < count; i++)
            {
                if (valid[i]) continue;
                interpolated++;
                int before = i - 1;
                while (before >= 0 && !valid[before]) before--;
                int after = i + 1;
                while (after < count && !valid[after]) after++;
                if (before >= 0 && after < count)
                {
                    float t = (rings[i].y - rings[before].y) / Mathf.Max(0.00001f, rings[after].y - rings[before].y);
                    rings[i].cx = Mathf.Lerp(rings[before].cx, rings[after].cx, t);
                    rings[i].cz = Mathf.Lerp(rings[before].cz, rings[after].cz, t);
                    rings[i].rx = Mathf.Lerp(rings[before].rx, rings[after].rx, t);
                    rings[i].rz = Mathf.Lerp(rings[before].rz, rings[after].rz, t);
                }
                else
                {
                    int source = before >= 0 ? before : after;
                    if (source < 0 || source >= count) continue;
                    rings[i].cx = rings[source].cx;
                    rings[i].cz = rings[source].cz;
                    rings[i].rx = rings[source].rx;
                    rings[i].rz = rings[source].rz;
                }
            }

            float volume = 0f;
            float biggestJump = 0f;
            for (int i = 0; i < count - 1; i++)
            {
                float areaA = Mathf.PI * rings[i].rx * rings[i].rz;
                float areaB = Mathf.PI * rings[i + 1].rx * rings[i + 1].rz;
                volume += 0.5f * (areaA + areaB) * (rings[i + 1].y - rings[i].y);
                float radiusA = Mathf.Max(rings[i].rx, rings[i].rz);
                float radiusB = Mathf.Max(rings[i + 1].rx, rings[i + 1].rz);
                biggestJump = Mathf.Max(biggestJump, Mathf.Abs(radiusB - radiusA));
            }

            LiquidProfile profile = ScriptableObject.CreateInstance<LiquidProfile>();
            profile.rings = rings;
            profile.lipScale = 1.04f;
            profile.cavityVolumeLocal = volume;
            profile.bakedFrom = filter.sharedMesh.name;

            report.AppendLine("Cavity from y=" + bottomY.ToString("F3") + " to y=" + topY.ToString("F3") +
                              " (" + count + " rings, " + interpolated + " filled from neighbours), volume " + volume.ToString("F3") + " local units^3");
            report.AppendLine("Largest radius change between neighbouring rings: " + biggestJump.ToString("F3"));
            for (int i = 0; i < count; i += Mathf.Max(1, count / 10))
                report.AppendLine("  ring " + i + ": y=" + rings[i].y.ToString("F2") + " rx=" + rings[i].rx.ToString("F3") +
                                  " rz=" + rings[i].rz.ToString("F3") + (valid[i] ? "" : " (filled)"));
            LiquidProfile.Ring rim = rings[count - 1];
            report.AppendLine("Rim (opening): centre (" + rim.cx.ToString("F3") + ", " + rim.y.ToString("F3") + ", " + rim.cz.ToString("F3") +
                              "), radii " + rim.rx.ToString("F3") + " x " + rim.rz.ToString("F3"));

            result.ok = true;
            result.report = report.ToString();
            result.profile = profile;
            result.volumeLocal = volume;
            result.bottomY = bottomY;
            result.topY = topY;
            result.rimCenterLocal = new Vector3(rim.cx, topY, rim.cz);
            return result;
        }

        /// <summary>Bisects between an empty/solid height and a cavity height; returns the cavity side.</summary>
        private static float Refine(List<Tri> triangles, Bounds bounds, bool hollow, List<float> buffer, float eps,
            float outsideY, float insideY)
        {
            for (int i = 0; i < 12; i++)
            {
                float middle = (outsideY + insideY) * 0.5f;
                if (Classify(triangles, bounds, middle, hollow, buffer, eps) == Kind.Cavity) insideY = middle;
                else outsideY = middle;
            }
            return insideY;
        }

        /// <summary>Rough cavity radius at height y from one ray through the middle (0 when there is no cavity).</summary>
        private static float CoarseRadius(List<Tri> triangles, Bounds bounds, float y, bool hollow, List<float> buffer, float eps)
        {
            float reach = Mathf.Max(bounds.size.x, bounds.size.z) + 1f;
            Vector3 center = new Vector3(bounds.center.x, y, bounds.center.z);
            Kind kind = Line(triangles, center - Vector3.right * reach, Vector3.right, reach, hollow, buffer, eps, out float a, out float b);
            return kind == Kind.Cavity ? (b - a) * 0.5f : 0f;
        }

        /// <summary>Quick check with two rays through the middle of the model.</summary>
        private static Kind Classify(List<Tri> triangles, Bounds bounds, float y, bool hollow, List<float> buffer, float eps)
        {
            float reach = Mathf.Max(bounds.size.x, bounds.size.z) + 1f;
            Vector3 center = new Vector3(bounds.center.x, y, bounds.center.z);
            Kind kindX = Line(triangles, center - Vector3.right * reach, Vector3.right, reach, hollow, buffer, eps, out _, out _);
            Kind kindZ = Line(triangles, center - Vector3.forward * reach, Vector3.forward, reach, hollow, buffer, eps, out _, out _);
            if (kindX == Kind.None || kindZ == Kind.None) return Kind.None;
            if (kindX == Kind.Solid || kindZ == Kind.Solid) return Kind.Solid;
            return Kind.Cavity;
        }

        /// <summary>
        /// Measures the cavity cross-section at height y: rays in several directions through the centre give
        /// boundary points, which are fitted as an oval of the same area (centre refined once).
        /// </summary>
        private static Kind MeasureRing(List<Tri> triangles, Bounds bounds, float y, bool hollow, float startX, float startZ,
            List<float> buffer, List<Vector2> boundary, float eps,
            out float cx, out float cz, out float rx, out float rz)
        {
            cx = startX;
            cz = startZ;
            rx = 0f;
            rz = 0f;
            float reach = Mathf.Max(bounds.size.x, bounds.size.z) + 1f;

            for (int pass = 0; pass < 2; pass++)
            {
                boundary.Clear();
                int solidRays = 0;
                Vector3 center = new Vector3(cx, y, cz);
                for (int k = 0; k < RayDirections; k++)
                {
                    float angle = k * Mathf.PI / RayDirections;
                    Vector3 direction = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                    Vector3 origin = center - direction * reach;
                    Kind kind = Line(triangles, origin, direction, reach, hollow, buffer, eps, out float a, out float b);
                    if (kind == Kind.Solid) solidRays++;
                    if (kind != Kind.Cavity) continue;
                    Vector3 pointA = origin + direction * a;
                    Vector3 pointB = origin + direction * b;
                    boundary.Add(new Vector2(pointA.x, pointA.z));
                    boundary.Add(new Vector2(pointB.x, pointB.z));
                }

                if (boundary.Count < 8) return solidRays > 0 ? Kind.Solid : Kind.None;

                float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
                for (int i = 0; i < boundary.Count; i++)
                {
                    minX = Mathf.Min(minX, boundary[i].x);
                    maxX = Mathf.Max(maxX, boundary[i].x);
                    minZ = Mathf.Min(minZ, boundary[i].y);
                    maxZ = Mathf.Max(maxZ, boundary[i].y);
                }

                float newCx = (minX + maxX) * 0.5f;
                float newCz = (minZ + maxZ) * 0.5f;
                float halfX = (maxX - minX) * 0.5f;
                float halfZ = (maxZ - minZ) * 0.5f;
                if (halfX <= 0.00001f || halfZ <= 0.00001f) return Kind.None;

                // Area of the measured outline (points sorted around its centre).
                Vector2 middle = new Vector2(newCx, newCz);
                boundary.Sort((p, q) =>
                    Mathf.Atan2(p.y - middle.y, p.x - middle.x).CompareTo(Mathf.Atan2(q.y - middle.y, q.x - middle.x)));
                float area2 = 0f;
                for (int i = 0; i < boundary.Count; i++)
                {
                    Vector2 p = boundary[i] - middle;
                    Vector2 q = boundary[(i + 1) % boundary.Count] - middle;
                    area2 += p.x * q.y - q.x * p.y;
                }
                float area = Mathf.Abs(area2) * 0.5f;

                // Oval with the same proportions as the bounding box and the same area as the outline.
                float scale = Mathf.Sqrt(area / (Mathf.PI * halfX * halfZ));
                cx = newCx;
                cz = newCz;
                rx = halfX * scale;
                rz = halfZ * scale;
            }
            return Kind.Cavity;
        }

        /// <summary>
        /// One ray through the axis. <paramref name="centerT"/> is the distance from the ray origin to the axis.
        /// Hollow: the cavity is bounded by the walls nearest to the axis (at least two walls on each side,
        /// otherwise that spot is solid). Single shell: bounded by the outermost hits, shrunk a little.
        /// </summary>
        private static Kind Line(List<Tri> triangles, Vector3 origin, Vector3 direction, float centerT, bool hollow,
            List<float> buffer, float eps, out float a, out float b)
        {
            a = 0f;
            b = 0f;
            Cast(triangles, origin, direction, eps, buffer);

            int left = 0, right = 0;
            float nearLeft = float.MinValue, farLeft = float.MaxValue;
            float nearRight = float.MaxValue, farRight = float.MinValue;
            for (int i = 0; i < buffer.Count; i++)
            {
                float t = buffer[i];
                if (t < centerT)
                {
                    left++;
                    nearLeft = Mathf.Max(nearLeft, t);
                    farLeft = Mathf.Min(farLeft, t);
                }
                else if (t > centerT)
                {
                    right++;
                    nearRight = Mathf.Min(nearRight, t);
                    farRight = Mathf.Max(farRight, t);
                }
            }

            if (hollow)
            {
                if (left >= 2 && right >= 2)
                {
                    a = nearLeft;
                    b = nearRight;
                    float half = (b - a) * 0.5f;
                    a += half * HollowInset;
                    b -= half * HollowInset;
                    return b > a ? Kind.Cavity : Kind.None;
                }
                return left >= 1 && right >= 1 ? Kind.Solid : Kind.None;
            }

            if (left >= 1 && right >= 1)
            {
                a = farLeft;
                b = farRight;
                float half = (b - a) * 0.5f;
                a += half * ShellInset;
                b -= half * ShellInset;
                return b > a ? Kind.Cavity : Kind.None;
            }
            return Kind.None;
        }

        /// <summary>Distances along the ray at which it crosses the triangles, sorted, duplicates removed.</summary>
        private static void Cast(List<Tri> triangles, Vector3 origin, Vector3 direction, float eps, List<float> hits)
        {
            hits.Clear();
            for (int i = 0; i < triangles.Count; i++)
            {
                Tri tri = triangles[i];
                Vector3 edge1 = tri.b - tri.a;
                Vector3 edge2 = tri.c - tri.a;
                Vector3 p = Vector3.Cross(direction, edge2);
                float det = Vector3.Dot(edge1, p);
                if (Mathf.Abs(det) < 1e-14f) continue;
                float inv = 1f / det;
                Vector3 t = origin - tri.a;
                float u = Vector3.Dot(t, p) * inv;
                if (u < 0f || u > 1f) continue;
                Vector3 q = Vector3.Cross(t, edge1);
                float v = Vector3.Dot(direction, q) * inv;
                if (v < 0f || u + v > 1f) continue;
                float distance = Vector3.Dot(edge2, q) * inv;
                if (distance > 0f) hits.Add(distance);
            }

            hits.Sort();
            int write = 0;
            for (int read = 0; read < hits.Count; read++)
            {
                if (write > 0 && hits[read] - hits[write - 1] <= eps) continue;
                hits[write++] = hits[read];
            }
            if (write < hits.Count) hits.RemoveRange(write, hits.Count - write);
        }
    }
}
