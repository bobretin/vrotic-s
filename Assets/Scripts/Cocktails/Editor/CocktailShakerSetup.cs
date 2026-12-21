#if UNITY_EDITOR
using System.Text;
using MultiBar.Liquids;
using UnityEditor;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace MultiBar.Cocktails.Editor
{
    /// <summary>
    /// Turns a vessel and a lid into a working shaker: a lid socket on the vessel, the lid marker,
    /// a progress bar and the <see cref="CocktailShaker"/> component. Safe to run again on the same pair.
    /// Select the shaker and the lid (Ctrl-click), then use the menu.
    /// </summary>
    public static class CocktailShakerSetup
    {
        private const string MaterialFolder = "Assets/Cocktails/Materials";
        private const float SocketRadiusMeters = 0.05f;

        [MenuItem("MultiBar/Cocktails/Set Up Shaker (select shaker + lid)")]
        private static void SetUpFromSelection()
        {
            GameObject shaker = null;
            GameObject lid = null;
            foreach (GameObject selected in Selection.gameObjects)
            {
                if (selected.GetComponent<LiquidContainer>() != null) shaker = selected;
                else lid = selected;
            }

            if (shaker == null || lid == null)
            {
                EditorUtility.DisplayDialog("Set up shaker",
                    "Select two objects: the shaker (it has a LiquidContainer) and its lid (Ctrl-click the second).", "OK");
                return;
            }
            Debug.Log(SetUp(shaker, lid));
        }

        public static string SetUp(GameObject shaker, GameObject lid)
        {
            var log = new StringBuilder();
            Undo.IncrementCurrentGroup();

            // 1. lid
            if (lid.GetComponent<ShakerLid>() == null) Undo.AddComponent<ShakerLid>(lid);
            if (lid.GetComponent<Rigidbody>() == null) Undo.AddComponent<Rigidbody>(lid);
            var lidGrab = lid.GetComponent<XRGrabInteractable>();
            if (lidGrab == null) lidGrab = Undo.AddComponent<XRGrabInteractable>(lid);
            log.AppendLine("lid: " + lid.name);

            // 2. socket child, seated exactly where the lid sits now
            Transform socketTransform = shaker.transform.Find("LidSocket");
            if (socketTransform == null)
            {
                var socketObject = new GameObject("LidSocket");
                Undo.RegisterCreatedObjectUndo(socketObject, "Create LidSocket");
                socketObject.transform.SetParent(shaker.transform, false);
                socketTransform = socketObject.transform;
            }
            socketTransform.SetPositionAndRotation(lid.transform.position, lid.transform.rotation);

            var trigger = socketTransform.GetComponent<SphereCollider>();
            if (trigger == null) trigger = Undo.AddComponent<SphereCollider>(socketTransform.gameObject);
            trigger.isTrigger = true;
            float scale = Mathf.Max(0.0001f, Mathf.Abs(socketTransform.lossyScale.x));
            trigger.radius = SocketRadiusMeters / scale;

            var socket = socketTransform.GetComponent<ShakerLidSocket>();
            if (socket == null) socket = Undo.AddComponent<ShakerLidSocket>(socketTransform.gameObject);

            var socketSo = new SerializedObject(socket);
            Set(socketSo, "m_ShowInteractableHoverMeshes", p => p.boolValue = false, log);
            Set(socketSo, "m_RecycleDelayTime", p => p.floatValue = 1f, log);
            Set(socketSo, "m_StartingSelectedInteractable", p => p.objectReferenceValue = lidGrab, log);
            socketSo.ApplyModifiedPropertiesWithoutUndo();

            // 3. progress bar (hangs in the scene, not in the shaker: the shaker is scaled and tilts)
            ShakeProgressBar bar = FindOrCreateBar(shaker, log);

            // 4. shaker logic
            var controller = shaker.GetComponent<CocktailShaker>();
            if (controller == null) controller = Undo.AddComponent<CocktailShaker>(shaker);
            var controllerSo = new SerializedObject(controller);
            controllerSo.FindProperty("lidSocket").objectReferenceValue = socket;
            controllerSo.FindProperty("progressBar").objectReferenceValue = bar;
            controllerSo.ApplyModifiedPropertiesWithoutUndo();

            EditorUtility.SetDirty(shaker);
            EditorUtility.SetDirty(lid);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(shaker.scene);
            log.Insert(0, "Shaker set up: " + shaker.name + "\n");
            return log.ToString();
        }

        private static ShakeProgressBar FindOrCreateBar(GameObject shaker, StringBuilder log)
        {
            string barName = "ShakeBar_" + shaker.name;
            GameObject existing = GameObject.Find(barName);
            if (existing != null && existing.TryGetComponent(out ShakeProgressBar found)) return found;

            var barObject = new GameObject(barName);
            Undo.RegisterCreatedObjectUndo(barObject, "Create " + barName);
            var bar = barObject.AddComponent<ShakeProgressBar>();

            var so = new SerializedObject(bar);
            so.FindProperty("backgroundMaterial").objectReferenceValue = GetBarMaterial("ShakeBar_Background", new Color(0.07f, 0.07f, 0.09f, 1f));
            so.FindProperty("fillMaterial").objectReferenceValue = GetBarMaterial("ShakeBar_Fill", Color.white);
            so.ApplyModifiedPropertiesWithoutUndo();
            log.AppendLine("bar: " + barName);
            return bar;
        }

        private static Material GetBarMaterial(string name, Color color)
        {
            string path = MaterialFolder + "/" + name + ".mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material != null) return material;

            if (!AssetDatabase.IsValidFolder("Assets/Cocktails")) AssetDatabase.CreateFolder("Assets", "Cocktails");
            if (!AssetDatabase.IsValidFolder(MaterialFolder)) AssetDatabase.CreateFolder("Assets/Cocktails", "Materials");

            Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("Unlit/Color");
            material = new Material(shader) { name = name };
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
            if (material.HasProperty("_Color")) material.SetColor("_Color", color);
            AssetDatabase.CreateAsset(material, path);
            return material;
        }

        private static void Set(SerializedObject so, string property, System.Action<SerializedProperty> apply, StringBuilder log)
        {
            SerializedProperty p = so.FindProperty(property);
            if (p == null) { log.AppendLine("  (socket setting not found, left as default: " + property + ")"); return; }
            apply(p);
        }
    }
}
#endif
