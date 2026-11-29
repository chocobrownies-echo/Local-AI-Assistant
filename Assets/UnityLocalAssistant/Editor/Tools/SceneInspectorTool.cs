using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityLocalAssistant.Tools
{
    public static class SceneInspectorTool
    {
        public static string GetSceneHierarchy(string rootPath = "", int maxDepth = 2, bool selectedOnly = false)
        {
            var sb = new StringBuilder();
            Scene activeScene = SceneManager.GetActiveScene();
            sb.AppendLine($"Scene: {activeScene.name} (Loaded: {activeScene.isLoaded})");

            if (selectedOnly)
            {
                GameObject[] selected = Selection.gameObjects;
                if (selected == null || selected.Length == 0)
                    return "Tidak ada GameObject yang sedang dipilih di Hierarchy.";

                sb.AppendLine($"Selected Objects ({selected.Length}):");
                foreach (var go in selected)
                {
                    AppendHierarchyRecursive(sb, go.transform, 0, maxDepth);
                }
                return sb.ToString();
            }

            if (!string.IsNullOrEmpty(rootPath))
            {
                GameObject rootObj = GameObject.Find(rootPath);
                if (rootObj == null)
                    return $"GameObject dengan path '{rootPath}' tidak ditemukan.";

                AppendHierarchyRecursive(sb, rootObj.transform, 0, maxDepth);
                return sb.ToString();
            }

            GameObject[] rootObjects = activeScene.GetRootGameObjects();
            foreach (var root in rootObjects)
            {
                AppendHierarchyRecursive(sb, root.transform, 0, maxDepth);
            }

            return sb.ToString();
        }

        private static void AppendHierarchyRecursive(StringBuilder sb, Transform current, int depth, int maxDepth)
        {
            if (depth > maxDepth) return;

            string indent = new string(' ', depth * 2);
            string activeTag = current.gameObject.activeInHierarchy ? "" : " [Inactive]";
            var compNames = GetComponentSummary(current.gameObject);

            sb.AppendLine($"{indent}- {current.name}{activeTag} ({compNames})");

            if (depth == maxDepth && current.childCount > 0)
            {
                sb.AppendLine($"{indent}  ... ({current.childCount} children tersembunyi)");
                return;
            }

            for (int i = 0; i < current.childCount; i++)
            {
                AppendHierarchyRecursive(sb, current.GetChild(i), depth + 1, maxDepth);
            }
        }

        private static string GetComponentSummary(GameObject go)
        {
            var components = go.GetComponents<Component>();
            var names = new List<string>();
            foreach (var c in components)
            {
                if (c == null) continue;
                if (c is Transform) continue; // Transform selalu ada, hemat token
                names.Add(c.GetType().Name);
            }
            return names.Count > 0 ? string.Join(", ", names) : "Transform";
        }

        public static string InspectGameObject(string target, string componentFilter = "")
        {
            GameObject go = target == "@selected" ? Selection.activeGameObject : GameObject.Find(target);
            if (go == null)
                return $"Target GameObject '{target}' tidak ditemukan.";

            var sb = new StringBuilder();
            sb.AppendLine($"GameObject: {go.name} | Tag: {go.tag} | Layer: {LayerMask.LayerToName(go.layer)} | Active: {go.activeSelf}");
            sb.AppendLine($"Transform: Pos={go.transform.localPosition}, Rot={go.transform.localEulerAngles}, Scale={go.transform.localScale}");

            var components = go.GetComponents<Component>();
            foreach (var comp in components)
            {
                if (comp == null || comp is Transform) continue;

                string typeName = comp.GetType().Name;
                if (!string.IsNullOrEmpty(componentFilter) &&
                    !typeName.ToLower().Contains(componentFilter.ToLower()))
                {
                    continue;
                }

                sb.AppendLine($"\n[Component: {typeName}]");
                DumpSerializedProperties(sb, comp);
            }

            return sb.ToString();
        }

        private static void DumpSerializedProperties(StringBuilder sb, Component comp)
        {
            using (var so = new SerializedObject(comp))
            {
                SerializedProperty prop = so.GetIterator();
                bool enterChildren = true;
                int fieldCount = 0;

                while (prop.NextVisible(enterChildren))
                {
                    enterChildren = false;
                    if (prop.name == "m_Script") continue;

                    // Batasi agar tidak meledak jika komponen memiliki array raksasa
                    if (++fieldCount > 35)
                    {
                        sb.AppendLine("  ... (properti dipotong untuk menghemat token)");
                        break;
                    }

                    sb.AppendLine($"  {prop.displayName}: {FormatPropertyValue(prop)}");
                }
            }
        }

        private static string FormatPropertyValue(SerializedProperty prop)
        {
            switch (prop.propertyType)
            {
                case SerializedPropertyType.Integer: return prop.intValue.ToString();
                case SerializedPropertyType.Boolean: return prop.boolValue.ToString();
                case SerializedPropertyType.Float: return prop.floatValue.ToString("F3");
                case SerializedPropertyType.String: return $"\"{prop.stringValue}\"";
                case SerializedPropertyType.Vector2: return prop.vector2Value.ToString();
                case SerializedPropertyType.Vector3: return prop.vector3Value.ToString();
                case SerializedPropertyType.Enum:
                    return prop.enumDisplayNames.Length > prop.enumValueIndex && prop.enumValueIndex >= 0
                        ? prop.enumDisplayNames[prop.enumValueIndex]
                        : prop.enumValueIndex.ToString();
                case SerializedPropertyType.ObjectReference:
                    return prop.objectReferenceValue != null
                        ? $"{prop.objectReferenceValue.name} ({prop.objectReferenceValue.GetType().Name})"
                        : "None";
                case SerializedPropertyType.Generic:
                    return prop.isArray ? $"Array[Size={prop.arraySize}]" : "{Struct/Object}";
                default:
                    return $"({prop.propertyType})";
            }
        }
    }
}