#if UNITY_EDITOR
using System.Text;
using MultiBar.Liquids;
using UnityEditor;
using UnityEngine;

namespace MultiBar.Cocktails.Editor
{
    /// <summary>
    /// Puts the amount hint on vessels in which drinks are made (glasses, the shaker).
    /// Select the vessels, then use the menu. Safe to run again.
    /// Bottles do not need it: they are only poured out of.
    /// </summary>
    public static class CocktailHintSetup
    {
        private const string MaterialPath = "Assets/Cocktails/Materials/HintBar.mat";

        [MenuItem("MultiBar/Cocktails/Add Hints To Selected Vessels")]
        private static void AddToSelection()
        {
            var log = new StringBuilder();
            int added = 0;
            foreach (GameObject selected in Selection.gameObjects)
            {
                if (selected.GetComponent<LiquidContainer>() == null) continue;
                AddTo(selected, 0f);
                added++;
                log.AppendLine("hints on " + selected.name);
            }
            if (added == 0) EditorUtility.DisplayDialog("Add hints", "Select vessels that have a LiquidContainer (glasses, the shaker).", "OK");
            else Debug.Log(log.ToString());
        }

        /// <param name="fixedTargetVolume">Millilitres to aim for in this vessel; 0 = a share of its capacity.</param>
        public static CocktailHintDisplay AddTo(GameObject vessel, float fixedTargetVolume)
        {
            var display = vessel.GetComponent<CocktailHintDisplay>();
            if (display == null) display = Undo.AddComponent<CocktailHintDisplay>(vessel);

            var so = new SerializedObject(display);
            so.FindProperty("barMaterial").objectReferenceValue = GetMaterial();
            so.FindProperty("fixedTargetVolume").floatValue = fixedTargetVolume;
            so.ApplyModifiedPropertiesWithoutUndo();

            EditorUtility.SetDirty(vessel);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(vessel.scene);
            return display;
        }

        private static Material GetMaterial()
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            if (material != null) return material;

            if (!AssetDatabase.IsValidFolder("Assets/Cocktails")) AssetDatabase.CreateFolder("Assets", "Cocktails");
            if (!AssetDatabase.IsValidFolder("Assets/Cocktails/Materials")) AssetDatabase.CreateFolder("Assets/Cocktails", "Materials");

            // Draws vertex colours without lighting and always on top (see Assets/Cocktails/Shaders/HintBar.shader).
            material = new Material(Shader.Find("MultiBar/HintBar")) { name = "HintBar" };
            AssetDatabase.CreateAsset(material, MaterialPath);
            return material;
        }
    }
}
#endif
