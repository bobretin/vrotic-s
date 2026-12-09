using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace MultiBar.Liquids.EditorTools
{
    /// <summary>
    /// One-click conversion of a 3D bottle/glass model into a working liquid vessel:
    /// bakes the cavity profile, makes the glass transparent, adds the liquid volume, the pour point,
    /// the stream, the LiquidContainer / PouringSource / PouringTarget and the grab interaction
    /// (copied from the existing prototype bottle).
    /// </summary>
    public static class LiquidVesselSetup
    {
        private const string Folder = "Assets/LiquidProfiles";
        private const string MaterialFolder = Folder + "/Materials";
        private const string PrototypePath = "LiquidMechanics_Prototype/Bottle";

        [MenuItem("MultiBar/Liquids/Convert Selected To Liquid Vessel")]
        private static void ConvertSelectedMenu()
        {
            foreach (GameObject selected in Selection.gameObjects)
                Debug.Log(Convert(selected, new Color(0.5f, 0.05f, 0.1f, 1f), selected.name.ToLowerInvariant(), -1f));
        }

        public static string Convert(GameObject root, Color liquidColor, string ingredientId, float startFill)
        {
            StringBuilder report = new StringBuilder();
            report.AppendLine("=== " + root.name);

            // The 3D model: the first mesh below the root that is not the liquid itself.
            MeshRenderer modelRenderer = null;
            foreach (MeshRenderer candidate in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (candidate.name == "Liquid" || candidate.GetComponent<LiquidVolumeMesh>() != null) continue;
                modelRenderer = candidate;
                break;
            }
            MeshFilter modelFilter = modelRenderer != null ? modelRenderer.GetComponent<MeshFilter>() : null;
            if (modelRenderer == null || modelFilter == null)
            {
                report.AppendLine("FAILED: no 3D model (MeshRenderer) found below the selected object.");
                return report.ToString();
            }

            Undo.RegisterFullObjectHierarchyUndo(root, "Convert to liquid vessel");
            EnsureFolder(Folder);
            EnsureFolder(MaterialFolder);

            GameObject prototype = GameObject.Find(PrototypePath);

            // 1) Bake the cavity profile.
            LiquidProfileBaker.BakeResult bake = LiquidProfileBaker.Bake(root.transform, modelFilter, modelRenderer, 32);
            report.AppendLine(bake.report);
            if (!bake.ok) return report.ToString();

            string profilePath = Folder + "/" + root.name + "_Profile.asset";
            LiquidProfile profile = AssetDatabase.LoadAssetAtPath<LiquidProfile>(profilePath);
            if (profile != null)
            {
                EditorUtility.CopySerialized(bake.profile, profile);
                Object.DestroyImmediate(bake.profile);
            }
            else
            {
                profile = bake.profile;
                AssetDatabase.CreateAsset(profile, profilePath);
            }
            EditorUtility.SetDirty(profile);

            // A negative start fill means: fill it like a real bottle, up to just below the neck (about 5 cm under the rim).
            if (startFill < 0f)
            {
                float depthLocal = 0.05f / Mathf.Max(0.0001f, Mathf.Abs(root.transform.lossyScale.y));
                startFill = profile.VolumeFractionUpTo(bake.topY - depthLocal);
                report.AppendLine("Realistic fill: " + Mathf.Round(startFill * 100f) + "% of the cavity (level 5 cm below the rim)");
            }

            // 2) Glass: only the glass part becomes transparent, labels and caps stay as they are.
            MakeGlassTransparent(root, modelRenderer, prototype, report);

            // 3) Liquid object.
            Transform liquidTransform = root.transform.Find("Liquid");
            GameObject liquid = liquidTransform != null ? liquidTransform.gameObject : new GameObject("Liquid");
            liquid.transform.SetParent(root.transform, false);
            liquid.transform.localPosition = Vector3.zero;
            liquid.transform.localRotation = Quaternion.identity;
            liquid.transform.localScale = Vector3.one;

            LiquidVolumeMesh volumeMesh = liquid.GetComponent<LiquidVolumeMesh>();
            if (volumeMesh == null) volumeMesh = liquid.AddComponent<LiquidVolumeMesh>();
            MeshRenderer liquidRenderer = liquid.GetComponent<MeshRenderer>();
            liquidRenderer.sharedMaterial = GetLiquidMaterial(prototype);
            liquidRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            SerializedObject volumeObject = new SerializedObject(volumeMesh);
            volumeObject.FindProperty("profile").objectReferenceValue = profile;
            volumeObject.FindProperty("editorPreviewFill").floatValue = Mathf.Clamp01(startFill);
            volumeObject.FindProperty("editorPreviewColor").colorValue = liquidColor;
            volumeObject.ApplyModifiedPropertiesWithoutUndo();

            // 4) Pour point on the rim, and the stream.
            Transform pourPoint = root.transform.Find("PourPoint");
            if (pourPoint == null)
            {
                pourPoint = new GameObject("PourPoint").transform;
                pourPoint.SetParent(root.transform, false);
            }
            pourPoint.localPosition = bake.rimCenterLocal;

            Transform streamTransform = root.transform.Find("LM_Pouring_Stream");
            if (streamTransform == null)
            {
                streamTransform = new GameObject("LM_Pouring_Stream").transform;
                streamTransform.SetParent(root.transform, false);
            }
            LineRenderer stream = streamTransform.GetComponent<LineRenderer>();
            if (stream == null) stream = streamTransform.gameObject.AddComponent<LineRenderer>();
            stream.positionCount = 2;
            stream.useWorldSpace = true;
            stream.enabled = false;
            stream.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            stream.receiveShadows = false;
            stream.sharedMaterial = GetStreamMaterial(prototype);

            // 5) The vessel logic.
            float scale = Mathf.Abs(root.transform.lossyScale.x * root.transform.lossyScale.y * root.transform.lossyScale.z);
            float capacityMl = Mathf.Max(5f, Mathf.Round(bake.volumeLocal * scale * 1_000_000f / 5f) * 5f);

            LiquidContainer container = root.GetComponent<LiquidContainer>();
            if (container == null) container = root.AddComponent<LiquidContainer>();
            SerializedObject containerObject = new SerializedObject(container);
            SetFloat(containerObject, "capacity", capacityMl);
            SetFloat(containerObject, "startingVolume", capacityMl * Mathf.Clamp01(startFill));
            SetString(containerObject, "ingredientId", ingredientId);
            SetColor(containerObject, "ingredientColor", liquidColor);
            SetReference(containerObject, "liquidVisual", liquid.transform, liquid, liquidRenderer);
            SetReference(containerObject, "liquidRenderer", liquid.transform, liquid, liquidRenderer);
            SetReference(containerObject, "liquidVolumeMesh", volumeMesh, volumeMesh.gameObject, volumeMesh);
            containerObject.ApplyModifiedPropertiesWithoutUndo();
            report.AppendLine("Capacity: " + capacityMl + " ml, start " + Mathf.Round(capacityMl * startFill) + " ml");

            PouringSource source = root.GetComponent<PouringSource>();
            if (source == null) source = root.AddComponent<PouringSource>();
            SerializedObject sourceObject = new SerializedObject(source);
            SetReference(sourceObject, "container", container, container.gameObject, container);
            SetReference(sourceObject, "pourPoint", pourPoint, pourPoint.gameObject, pourPoint);
            SetReference(sourceObject, "stream", stream, stream.gameObject, stream);
            sourceObject.ApplyModifiedPropertiesWithoutUndo();

            if (root.GetComponent<PouringTarget>() == null) root.AddComponent<PouringTarget>();

            // 6) Physics and grabbing, mirrored from the prototype bottle.
            if (root.GetComponent<Collider>() == null) AddCapsule(root, modelRenderer);
            Rigidbody body = root.GetComponent<Rigidbody>();
            if (body == null) body = root.AddComponent<Rigidbody>();
            if (prototype != null)
            {
                Rigidbody prototypeBody = prototype.GetComponent<Rigidbody>();
                if (prototypeBody != null) CopySimpleValues(prototypeBody, body);

                Component prototypeGrab = prototype.GetComponent("XRGrabInteractable");
                if (prototypeGrab != null)
                {
                    Component grab = root.GetComponent(prototypeGrab.GetType());
                    if (grab == null) grab = root.AddComponent(prototypeGrab.GetType());
                    CopySimpleValues(prototypeGrab, grab);
                    report.AppendLine("Grab interaction copied from the prototype bottle.");
                }
                else report.AppendLine("The prototype bottle has no XRGrabInteractable; grabbing was not added.");
            }
            else report.AppendLine("Prototype bottle not found in the scene; grabbing was not added.");

            // 7) Show the liquid in the editor right away.
            volumeMesh.SetProfile(profile);
            volumeMesh.SetFill(Mathf.Clamp01(startFill));
            MaterialPropertyBlock block = new MaterialPropertyBlock();
            block.SetColor("_BaseColor", liquidColor);
            liquidRenderer.SetPropertyBlock(block);

            AssetDatabase.SaveAssets();
            EditorSceneManager.MarkSceneDirty(root.scene);
            report.AppendLine("OK: " + root.name + " is a liquid vessel now.");
            return report.ToString();
        }

        // ------------------------------------------------------------------ pieces

        private static void MakeGlassTransparent(GameObject root, MeshRenderer renderer, GameObject prototype, StringBuilder report)
        {
            Material template = null;
            if (prototype != null)
            {
                Transform prototypeBody = prototype.transform.Find("Body");
                Renderer prototypeRenderer = prototypeBody != null ? prototypeBody.GetComponent<Renderer>() : null;
                if (prototypeRenderer != null) template = prototypeRenderer.sharedMaterial;
            }

            Material[] materials = renderer.sharedMaterials;
            bool anyGlass = false;
            foreach (Material candidate in materials) if (LiquidProfileBaker.IsGlassMaterial(candidate)) anyGlass = true;
            int changed = 0;
            for (int i = 0; i < materials.Length; i++)
            {
                Material original = materials[i];
                if (original == null) continue;
                if (anyGlass && !LiquidProfileBaker.IsGlassMaterial(original)) continue;
                if (original.name.EndsWith("_GlassFX")) continue; // already converted

                Color tint = original.HasProperty("_BaseColor") ? original.GetColor("_BaseColor") : Color.white;
                tint.a = 0.30f;

                Material glass;
                if (template != null)
                {
                    glass = new Material(template);
                }
                else
                {
                    Shader shader = Shader.Find("Universal Render Pipeline/Lit");
                    glass = new Material(shader);
                    glass.SetFloat("_Surface", 1f);
                    glass.SetFloat("_Blend", 0f);
                    glass.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                    glass.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                    glass.SetFloat("_ZWrite", 0f);
                    glass.SetFloat("_Smoothness", 0.9f);
                    glass.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                    glass.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
                }

                if (glass.HasProperty("_BaseColor")) glass.SetColor("_BaseColor", tint);
                glass.name = root.name + "_GlassFX";
                string path = MaterialFolder + "/" + root.name + "_Glass" + i + "_GlassFX.mat";
                glass.name = Path.GetFileNameWithoutExtension(path);
                AssetDatabase.DeleteAsset(path);
                AssetDatabase.CreateAsset(glass, path);
                materials[i] = glass;
                changed++;
            }

            if (changed > 0) renderer.sharedMaterials = materials;
            report.AppendLine("Transparent glass materials: " + changed);
        }

        private static Material GetLiquidMaterial(GameObject prototype)
        {
            if (prototype != null)
            {
                Transform prototypeLiquid = prototype.transform.Find("Liquid");
                Renderer prototypeRenderer = prototypeLiquid != null ? prototypeLiquid.GetComponent<Renderer>() : null;
                if (prototypeRenderer != null && prototypeRenderer.sharedMaterial != null)
                {
                    Material shared = prototypeRenderer.sharedMaterial;
                    if (!string.IsNullOrEmpty(AssetDatabase.GetAssetPath(shared))) return shared;

                    string clonePath = MaterialFolder + "/LM_Liquid_Shared.mat";
                    Material existing = AssetDatabase.LoadAssetAtPath<Material>(clonePath);
                    if (existing != null) return existing;
                    Material clone = new Material(shared) { name = "LM_Liquid_Shared" };
                    AssetDatabase.CreateAsset(clone, clonePath);
                    return clone;
                }
            }

            string path = MaterialFolder + "/LM_Liquid_Shared.mat";
            Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material != null) return material;
            material = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "LM_Liquid_Shared" };
            if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", 0.85f);
            AssetDatabase.CreateAsset(material, path);
            return material;
        }

        private static Material GetStreamMaterial(GameObject prototype)
        {
            if (prototype != null)
            {
                Transform prototypeStream = prototype.transform.Find("LM_Pouring_Stream");
                Renderer prototypeRenderer = prototypeStream != null ? prototypeStream.GetComponent<Renderer>() : null;
                if (prototypeRenderer != null && prototypeRenderer.sharedMaterial != null)
                    return prototypeRenderer.sharedMaterial;
            }
            return new Material(Shader.Find("Sprites/Default"));
        }

        private static void AddCapsule(GameObject root, MeshRenderer renderer)
        {
            Bounds bounds = renderer.bounds;
            CapsuleCollider capsule = root.AddComponent<CapsuleCollider>();
            Vector3 scale = root.transform.lossyScale;
            float horizontalScale = (Mathf.Abs(scale.x) + Mathf.Abs(scale.z)) * 0.5f;
            capsule.direction = 1;
            capsule.radius = Mathf.Max(bounds.size.x, bounds.size.z) * 0.5f / horizontalScale * 0.95f;
            capsule.height = bounds.size.y / Mathf.Abs(scale.y);
            capsule.center = root.transform.InverseTransformPoint(bounds.center);
        }

        // ------------------------------------------------------------------ helpers

        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            string parent = Path.GetDirectoryName(path).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }

        private static void SetFloat(SerializedObject target, string name, float value)
        {
            SerializedProperty property = target.FindProperty(name);
            if (property != null && property.propertyType == SerializedPropertyType.Float) property.floatValue = value;
            else if (property != null && property.propertyType == SerializedPropertyType.Integer) property.intValue = Mathf.RoundToInt(value);
        }

        private static void SetString(SerializedObject target, string name, string value)
        {
            SerializedProperty property = target.FindProperty(name);
            if (property != null && property.propertyType == SerializedPropertyType.String) property.stringValue = value;
        }

        private static void SetColor(SerializedObject target, string name, Color value)
        {
            SerializedProperty property = target.FindProperty(name);
            if (property != null && property.propertyType == SerializedPropertyType.Color) property.colorValue = value;
        }

        /// <summary>Assigns an object reference, picking the right kind (Transform / GameObject / component) from the field type.</summary>
        private static void SetReference(SerializedObject target, string name, Object asObject, GameObject asGameObject, Component asComponent)
        {
            SerializedProperty property = target.FindProperty(name);
            if (property == null || property.propertyType != SerializedPropertyType.ObjectReference) return;
            string type = property.type; // for example "PPtr<$Transform>"
            if (type.Contains("GameObject")) property.objectReferenceValue = asGameObject;
            else if (type.Contains("Transform")) property.objectReferenceValue = asComponent != null ? asComponent.transform : asObject;
            else property.objectReferenceValue = asComponent != null ? (Object)asComponent : asObject;
        }

        /// <summary>
        /// Copies plain values (numbers, bools, enums, vectors) from one component to another.
        /// It never touches references, arrays or the owner of the component, and refuses to write
        /// anything if the owner would change.
        /// </summary>
        private static void CopySimpleValues(Component from, Component to)
        {
            if (from == null || to == null || from == to) return;

            GameObject owner = to.gameObject;
            SerializedObject source = new SerializedObject(from);
            SerializedObject destination = new SerializedObject(to);
            SerializedProperty iterator = source.GetIterator();
            bool enterChildren = true;
            while (iterator.Next(enterChildren))
            {
                enterChildren = true;
                string path = iterator.propertyPath;
                if (IsHeaderProperty(path) || path.Contains(".Array.") || iterator.isArray)
                {
                    enterChildren = false;
                    continue;
                }

                if (!IsSimple(iterator.propertyType)) continue;

                SerializedProperty destinationProperty = destination.FindProperty(path);
                if (destinationProperty == null || destinationProperty.propertyType != iterator.propertyType) continue;
                destinationProperty.boxedValue = iterator.boxedValue;
            }

            SerializedProperty ownerProperty = destination.FindProperty("m_GameObject");
            if (ownerProperty != null && ownerProperty.objectReferenceValue != owner)
            {
                Debug.LogError("CopySimpleValues aborted: it would have moved the component to another object.");
                return;
            }

            destination.ApplyModifiedPropertiesWithoutUndo();
        }

        private static bool IsHeaderProperty(string path)
        {
            return path == "m_Script" || path == "m_Name" ||
                   path.StartsWith("m_GameObject") || path.StartsWith("m_ObjectHideFlags") ||
                   path.StartsWith("m_EditorHideFlags") || path.StartsWith("m_EditorClassIdentifier") ||
                   path.StartsWith("m_CorrespondingSourceObject") || path.StartsWith("m_PrefabInstance") ||
                   path.StartsWith("m_PrefabAsset");
        }

        private static bool IsSimple(SerializedPropertyType type)
        {
            switch (type)
            {
                case SerializedPropertyType.Integer:
                case SerializedPropertyType.Boolean:
                case SerializedPropertyType.Float:
                case SerializedPropertyType.String:
                case SerializedPropertyType.Color:
                case SerializedPropertyType.LayerMask:
                case SerializedPropertyType.Enum:
                case SerializedPropertyType.Vector2:
                case SerializedPropertyType.Vector3:
                case SerializedPropertyType.Vector4:
                case SerializedPropertyType.Rect:
                case SerializedPropertyType.Quaternion:
                case SerializedPropertyType.Vector2Int:
                case SerializedPropertyType.Vector3Int:
                    return true;
                default:
                    return false;
            }
        }
    }
}
