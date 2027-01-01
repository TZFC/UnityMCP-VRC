// Adapted from vrchat-project-mcp (MIT License) with ManagedReference, Undo,
// and UnityMCP-VRC TargetContext upgrades. See THIRD_PARTY_NOTICES.md.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityMCP.VRChatUtils
{
    /// <summary>
    /// Zero-compile-dependency SerializedObject, TargetContext, reflection, and Editor.log helpers
    /// supporting Unity scenes, #instanceId targets, prefab assets, and [SerializeReference]
    /// (ManagedReference) payloads used by VRCFury and modern Unity components.
    /// </summary>
    public static class VrcSerializedHelper
    {
        private static readonly Dictionary<string, Type> TypeCache =
            new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);

        private static readonly string[] CandidateAssemblyKeywords =
        {
            "vrchat", "vrc", "assembly", "modular", "avatar",
            "vrcfury", "fury", "nadena", "ndmf", "anatawa",
            "wholesome", "liltoon", "poiyomi", "dynamic", "mcp"
        };

        /// <summary>
        /// Scoped wrapper around a resolved GameObject (scene object or loaded prefab contents).
        /// Always use inside a using block so prefab contents are cleanly unloaded.
        /// </summary>
        public sealed class TargetContext : IDisposable
        {
            public GameObject Root;
            public bool IsPrefabAsset;
            public string PrefabPath;
            public bool Dirty;
            public bool AssetSaved { get; private set; }
            public bool SceneDirty { get; private set; }

            public void MarkDirty()
            {
                Dirty = true;
            }

            public void SaveIfNeeded()
            {
                if (!Dirty || Root == null) return;
                if (IsPrefabAsset && !string.IsNullOrEmpty(PrefabPath))
                {
                    PrefabUtility.SaveAsPrefabAsset(Root, PrefabPath, out bool success);
                    if (!success)
                        throw new InvalidOperationException($"PrefabUtility.SaveAsPrefabAsset failed for '{PrefabPath}'.");
                    AssetSaved = true;
                }
                else if (Root.scene.IsValid())
                {
                    EditorSceneManager.MarkSceneDirty(Root.scene);
                    SceneDirty = true;
                }
                Dirty = false;
            }

            public void ApplyReceiptFields(IDictionary<string, object> target, GameObject targetObj = null)
            {
                if (target == null) return;
                target["applied"] = true;
                target["sceneDirty"] = SceneDirty;
                target["assetSaved"] = AssetSaved;
                target["isPrefabAsset"] = IsPrefabAsset;
                if (IsPrefabAsset)
                {
                    target["instanceId"] = null;
                    target["prefabAssetPath"] = PrefabPath;
                    target["relativePath"] = targetObj != null ? GetRelativePath(Root, targetObj) : "";
                }
                else
                {
                    target["instanceId"] = (targetObj ?? Root) != null ? (object)(targetObj ?? Root).GetInstanceID() : null;
                }
            }

            public void Dispose()
            {
                if (IsPrefabAsset && Root != null)
                {
                    PrefabUtility.UnloadPrefabContents(Root);
                    Root = null;
                }
            }
        }

        // ==================================================================
        // Target Resolution
        // ==================================================================

        public static TargetContext ResolveTarget(string target, bool includeInactive = true)
        {
            if (string.IsNullOrWhiteSpace(target))
                throw new ArgumentException("target cannot be empty.");

            target = target.Trim();

            // Form 1: "#12345" instance ID
            if (target.StartsWith("#", StringComparison.Ordinal))
            {
                if (!int.TryParse(target.Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int instanceId))
                    throw new ArgumentException($"Invalid instance ID format '{target}' (expected '#<number>').");

                UnityEngine.Object obj = EditorUtility.InstanceIDToObject(instanceId);
                if (obj is GameObject go)
                    return new TargetContext { Root = go };

                throw new InvalidOperationException($"No GameObject found for instance ID '{target}'.");
            }

            // Form 2: "Assets/...prefab" asset path
            if (target.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) &&
                target.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            {
                UnityEngine.Object main = AssetDatabase.LoadMainAssetAtPath(target);
                if (main is GameObject)
                {
                    GameObject contents = PrefabUtility.LoadPrefabContents(target);
                    return new TargetContext { Root = contents, IsPrefabAsset = true, PrefabPath = target };
                }
                throw new InvalidOperationException($"Prefab asset not found at '{target}'.");
            }

            // Form 3: Scene hierarchy path ("Root/Child/Leaf") or unique GameObject name
            return new TargetContext { Root = FindInActiveScene(target, includeInactive) };
        }

        public static GameObject FindInActiveScene(string nameOrPath, bool includeInactive = true)
        {
            Scene scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded)
                throw new InvalidOperationException($"No active loaded scene to resolve '{nameOrPath}'.");

            string normalized = nameOrPath.Replace('\\', '/');
            string[] parts = normalized.Split('/');

            var rootMatches = new List<GameObject>();
            GameObject[] roots = scene.GetRootGameObjects();
            foreach (GameObject root in roots)
            {
                if (root == null) continue;
                if (!includeInactive && !root.activeInHierarchy) continue;
                if (root.name == parts[0])
                {
                    rootMatches.Add(root);
                }
            }

            if (rootMatches.Count > 1)
            {
                throw new InvalidOperationException(
                    $"Root name '{parts[0]}' matched {rootMatches.Count} GameObjects; use '#<instanceId>'. Candidates: {FormatGameObjectCandidates(rootMatches)}.");
            }

            if (rootMatches.Count == 0)
            {
                // Fallback: exact path match or unique name search across active scene
                var matches = new List<GameObject>();
                bool isPath = parts.Length > 1;
                foreach (GameObject root in roots)
                {
                    CollectMatchesRecursive(root, normalized, parts[0], isPath, includeInactive, matches);
                }

                if (isPath)
                {
                    if (matches.Count == 1) return matches[0];
                    if (matches.Count > 1)
                    {
                        throw new InvalidOperationException(
                            $"GameObject path '{nameOrPath}' is ambiguous ({matches.Count} matches); use '#<instanceId>'. Candidates: {FormatGameObjectCandidates(matches)}.");
                    }
                    throw new InvalidOperationException($"GameObject path '{nameOrPath}' not found in active scene.");
                }

                if (matches.Count == 1) return matches[0];
                if (matches.Count > 1)
                {
                    throw new InvalidOperationException(
                        $"Name '{parts[0]}' matched {matches.Count} GameObjects; use full hierarchy path or '#<instanceId>'. Candidates: {FormatGameObjectCandidates(matches)}.");
                }
                string hint = includeInactive ? "" : " (pass includeInactive=true to include disabled objects)";
                throw new InvalidOperationException($"GameObject '{nameOrPath}' not found in active scene.{hint}");
            }

            GameObject current = rootMatches[0];
            for (int i = 1; i < parts.Length; i++)
            {
                var childMatches = new List<GameObject>();
                foreach (Transform child in current.transform)
                {
                    if (child.name == parts[i] && (includeInactive || child.gameObject.activeInHierarchy))
                    {
                        childMatches.Add(child.gameObject);
                    }
                }
                if (childMatches.Count == 0)
                {
                    throw new InvalidOperationException(
                        $"Path segment '{parts[i]}' not found under '{GetGameObjectPath(current)}'.");
                }
                if (childMatches.Count > 1)
                {
                    throw new InvalidOperationException(
                        $"Path segment '{parts[i]}' under '{GetGameObjectPath(current)}' matched {childMatches.Count} siblings; use '#<instanceId>'. Candidates: {FormatGameObjectCandidates(childMatches)}.");
                }
                current = childMatches[0];
            }

            return current;
        }

        private static string FormatGameObjectCandidates(List<GameObject> matches)
        {
            var sb = new StringBuilder();
            int limit = Math.Min(matches.Count, 10);
            for (int i = 0; i < limit; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append($"'{GetGameObjectPath(matches[i])}' (#{matches[i].GetInstanceID()})");
            }
            if (matches.Count > limit) sb.Append($", ... (+{matches.Count - limit} more)");
            return sb.ToString();
        }

        public static string GetRelativePath(GameObject root, GameObject target)
        {
            if (root == null || target == null) return "";
            if (target == root) return "";
            var parts = new List<string>();
            Transform current = target.transform;
            while (current != null && current != root.transform)
            {
                parts.Insert(0, current.name);
                current = current.parent;
            }
            return current == root.transform ? string.Join("/", parts) : GetGameObjectPath(target);
        }

        private static void CollectMatchesRecursive(
            GameObject node,
            string fullTarget,
            string leafName,
            bool isPath,
            bool includeInactive,
            List<GameObject> matches)
        {
            if (node == null) return;
            if (!includeInactive && !node.activeInHierarchy) return;

            if (isPath)
            {
                if (GetGameObjectPath(node) == fullTarget)
                    matches.Add(node);
            }
            else if (node.name == leafName)
            {
                matches.Add(node);
            }

            foreach (Transform child in node.transform)
            {
                CollectMatchesRecursive(child.gameObject, fullTarget, leafName, isPath, includeInactive, matches);
            }
        }

        public static string GetGameObjectPath(GameObject go)
        {
            if (go == null) return null;
            var parts = new List<string>();
            Transform current = go.transform;
            while (current != null)
            {
                parts.Insert(0, current.name);
                current = current.parent;
            }
            return string.Join("/", parts);
        }

        /// <summary>
        /// Returns true if <paramref name="current"/> or any ancestor up to <paramref name="stopAt"/>
        /// (inclusive) carries the "EditorOnly" tag and will be stripped on VRChat avatar build.
        /// </summary>
        public static bool IsEditorOnlyInHierarchy(Transform current, Transform stopAt = null)
        {
            while (current != null)
            {
                try
                {
                    if (current.CompareTag("EditorOnly")) return true;
                }
                catch { }
                if (current == stopAt) break;
                current = current.parent;
            }
            return false;
        }

        // ==================================================================
        // Reflection & Component Lookup
        // ==================================================================

        public static Type FindType(string typeName)
        {
            if (string.IsNullOrEmpty(typeName)) return null;
            lock (TypeCache)
            {
                if (TypeCache.TryGetValue(typeName, out Type cached)) return cached;
            }

            Type found = null;
            Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();

            // 1) Fast exact full-name lookup
            foreach (Assembly assembly in assemblies)
            {
                try
                {
                    Type t = assembly.GetType(typeName, false);
                    if (t != null)
                    {
                        found = t;
                        break;
                    }
                }
                catch { }
            }

            // 2) Short-name scan across relevant assemblies only
            if (found == null)
            {
                foreach (Assembly assembly in assemblies)
                {
                    string asmName = assembly.GetName().Name ?? string.Empty;
                    if (!IsCandidateAssembly(asmName)) continue;
                    try
                    {
                        foreach (Type t in assembly.GetTypes())
                        {
                            if (t.Name.Equals(typeName, StringComparison.OrdinalIgnoreCase))
                            {
                                found = t;
                                break;
                            }
                        }
                    }
                    catch { }
                    if (found != null) break;
                }
            }

            if (found != null)
            {
                lock (TypeCache) { TypeCache[typeName] = found; }
            }
            return found;
        }

        private static bool IsCandidateAssembly(string assemblyName)
        {
            foreach (string keyword in CandidateAssemblyKeywords)
            {
                if (assemblyName.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        public static List<Component> FindComponentsByTypeName(
            GameObject root,
            string typeName,
            bool recursive = false,
            bool allowSubstring = false)
        {
            var result = new List<Component>();
            if (root == null || string.IsNullOrEmpty(typeName)) return result;

            Component[] all = recursive
                ? root.GetComponentsInChildren<Component>(true)
                : root.GetComponents<Component>();

            foreach (Component comp in all)
            {
                if (comp == null) continue;
                Type t = comp.GetType();
                string fullName = t.FullName ?? t.Name;
                bool matched = allowSubstring
                    ? fullName.IndexOf(typeName, StringComparison.OrdinalIgnoreCase) >= 0
                    : (string.Equals(t.Name, typeName, StringComparison.Ordinal) ||
                       string.Equals(fullName, typeName, StringComparison.Ordinal));
                if (matched)
                    result.Add(comp);
            }
            return result;
        }

        public static Component FindComponent(
            GameObject root,
            string typeName,
            int index = -1,
            bool recursive = false,
            bool allowSubstring = false)
        {
            if (root == null) throw new ArgumentNullException(nameof(root));

            if (string.IsNullOrEmpty(typeName))
            {
                var own = new List<Component>();
                foreach (Component c in root.GetComponents<Component>())
                {
                    if (c != null && !(c is Transform)) own.Add(c);
                }
                if (own.Count == 0)
                    throw new InvalidOperationException($"GameObject '{root.name}' has no non-Transform components.");
                if (index < 0)
                {
                    if (own.Count > 1)
                    {
                        throw new InvalidOperationException(
                            $"GameObject '{root.name}' has {own.Count} components; specify componentType or componentIndex. Candidates: {FormatComponentCandidates(own)}.");
                    }
                    return own[0];
                }
                if (index >= own.Count)
                    throw new ArgumentOutOfRangeException(nameof(index), $"Component index {index} out of range (0..{own.Count - 1}).");
                return own[index];
            }

            List<Component> matches = FindComponentsByTypeName(root, typeName, recursive, allowSubstring);
            if (matches.Count == 0)
            {
                string scope = recursive ? $"under '{root.name}'" : $"on '{root.name}' (pass recursive=true to search children)";
                throw new InvalidOperationException($"No component matching '{typeName}' found {scope}.");
            }
            if (index < 0)
            {
                if (matches.Count > 1)
                {
                    throw new InvalidOperationException(
                        $"Component lookup '{typeName}' matched {matches.Count} components; pass an explicit componentIndex. Candidates: {FormatComponentCandidates(matches)}.");
                }
                return matches[0];
            }
            if (index >= matches.Count)
                throw new ArgumentOutOfRangeException(nameof(index), $"Component index {index} out of range (found {matches.Count} matching '{typeName}').");
            return matches[index];
        }

        private static string FormatComponentCandidates(List<Component> matches)
        {
            var sb = new StringBuilder();
            int limit = Math.Min(matches.Count, 10);
            for (int i = 0; i < limit; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append($"[{i}] {matches[i].GetType().Name} on '{GetGameObjectPath(matches[i].gameObject)}' (comp #{matches[i].GetInstanceID()})");
            }
            if (matches.Count > limit) sb.Append($", ... (+{matches.Count - limit} more)");
            return sb.ToString();
        }

        // ==================================================================
        // SerializedProperty Lookup & Path Resolution (incl. ManagedReference)
        // ==================================================================

        public static SerializedProperty TryFindTopLevelProperty(SerializedObject so, string name)
        {
            if (so == null || so.targetObject == null || string.IsNullOrEmpty(name)) return null;
            SerializedProperty direct = so.FindProperty(name);
            if (direct != null) return direct;

            SerializedProperty iterator = so.GetIterator();
            if (iterator.Next(true))
            {
                do
                {
                    if (iterator.name.Equals(name, StringComparison.OrdinalIgnoreCase))
                        return iterator.Copy();
                } while (iterator.Next(false));
            }
            return null;
        }

        public static SerializedProperty FindTopLevelProperty(SerializedObject so, string name)
        {
            SerializedProperty found = TryFindTopLevelProperty(so, name);
            if (found == null)
            {
                string typeName = so != null && so.targetObject != null ? so.targetObject.GetType().FullName : "?";
                throw new InvalidOperationException($"Serialized property '{name}' not found on '{typeName}'.");
            }
            return found;
        }

        public static SerializedProperty TryFindRelativeProperty(SerializedProperty parent, string name)
        {
            if (parent == null || string.IsNullOrEmpty(name)) return null;
            SerializedProperty direct = parent.FindPropertyRelative(name);
            if (direct != null) return direct;

            // Iterate direct children (works for both Generic and ManagedReference)
            SerializedProperty iterator = parent.Copy();
            SerializedProperty end = parent.GetEndProperty();
            int enterDepth = iterator.depth + 1;
            if (iterator.Next(true))
            {
                do
                {
                    if (iterator.depth == enterDepth &&
                        iterator.name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    {
                        return iterator.Copy();
                    }
                } while (iterator.Next(false) && !SerializedProperty.EqualContents(iterator, end));
            }
            return null;
        }

        public static SerializedProperty FindRelativeProperty(SerializedProperty parent, string name)
        {
            SerializedProperty found = TryFindRelativeProperty(parent, name);
            if (found == null)
            {
                string info = parent != null
                    ? (parent.propertyType == SerializedPropertyType.ManagedReference
                        ? $"ManagedReference({parent.managedReferenceFullTypename})"
                        : parent.type)
                    : "?";
                throw new InvalidOperationException(
                    $"Child property '{name}' not found under '{(parent != null ? parent.name : "?")}' ({info}).");
            }
            return found;
        }

        /// <summary>
        /// Resolves property paths like "defaultValue", "parameters.Array.data[0].nameOrPrefix",
        /// or ManagedReference paths like "content.state.actions.Array.data[0].obj".
        /// </summary>
        public static SerializedProperty ResolvePropertyPath(SerializedObject so, string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("propertyPath cannot be empty.");

            List<string> tokens = SplitPathTokens(path.Trim());
            SerializedProperty current = FindTopLevelProperty(so, tokens[0]);
            for (int i = 1; i < tokens.Count; i++)
            {
                string token = tokens[i];
                if (token.StartsWith("Array#", StringComparison.Ordinal))
                {
                    if (!int.TryParse(token.Substring(6), NumberStyles.Integer, CultureInfo.InvariantCulture, out int index))
                        throw new ArgumentException($"Invalid array index token '{token}' (expected Array.data[i]).");
                    if (!current.isArray)
                        throw new InvalidOperationException($"Property '{current.propertyPath}' is not an array.");
                    if (index < 0 || index >= current.arraySize)
                        throw new ArgumentOutOfRangeException(nameof(path), $"Array index {index} out of range (size {current.arraySize}) on '{current.propertyPath}'.");
                    current = current.GetArrayElementAtIndex(index);
                }
                else
                {
                    current = FindRelativeProperty(current, token);
                }
            }
            return current;
        }

        private static List<string> SplitPathTokens(string path)
        {
            string[] parts = path.Split('.');
            var tokens = new List<string>();
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (part.Equals("Array", StringComparison.OrdinalIgnoreCase) &&
                    i + 1 < parts.Length &&
                    parts[i + 1].StartsWith("data[", StringComparison.OrdinalIgnoreCase))
                {
                    string s = parts[i + 1];
                    int end = s.IndexOf(']');
                    tokens.Add("Array#" + (end > 5 ? s.Substring(5, end - 5) : "0"));
                    i++;
                }
                else
                {
                    int bracket = part.IndexOf('[');
                    if (bracket > 0 && part.EndsWith("]", StringComparison.Ordinal))
                    {
                        tokens.Add(part.Substring(0, bracket));
                        tokens.Add("Array#" + part.Substring(bracket + 1, part.Length - bracket - 2));
                    }
                    else
                    {
                        tokens.Add(part);
                    }
                }
            }
            return tokens;
        }

        // ==================================================================
        // SerializedObject / Property Reading (incl. ManagedReference)
        // ==================================================================

        public static Dictionary<string, object> SerializedObjectToDictionary(
            SerializedObject so,
            int maxDepth = 4,
            int maxProperties = 300)
        {
            var result = new Dictionary<string, object>();
            if (so == null || so.targetObject == null) return result;

            so.Update();
            SerializedProperty iterator = so.GetIterator();
            int count = 0;
            if (iterator.Next(true))
            {
                do
                {
                    if (iterator.name == "m_Script" || iterator.name == "m_ObjectHideFlags") continue;
                    result[iterator.name] = ReadPropertyValue(iterator, maxDepth);
                    if (++count >= maxProperties)
                    {
                        result["_truncated"] = true;
                        break;
                    }
                } while (iterator.Next(false));
            }
            return result;
        }

        public static Dictionary<string, object> ReadPropertyValue(SerializedProperty p, int depth = 4)
        {
            var result = new Dictionary<string, object>();
            result["type"] = p.propertyType.ToString();

            switch (p.propertyType)
            {
                case SerializedPropertyType.Integer:
                    result["value"] = p.longValue;
                    break;
                case SerializedPropertyType.Float:
                    result["value"] = Math.Round(p.doubleValue, 6);
                    break;
                case SerializedPropertyType.String:
                    result["value"] = p.stringValue;
                    break;
                case SerializedPropertyType.Boolean:
                    result["value"] = p.boolValue;
                    break;
                case SerializedPropertyType.Enum:
                    result["value"] = GetEnumName(p);
                    break;
                case SerializedPropertyType.Color:
                    result["value"] = new[] { p.colorValue.r, p.colorValue.g, p.colorValue.b, p.colorValue.a };
                    break;
                case SerializedPropertyType.Vector2:
                    result["value"] = new[] { p.vector2Value.x, p.vector2Value.y };
                    break;
                case SerializedPropertyType.Vector3:
                    result["value"] = new[] { p.vector3Value.x, p.vector3Value.y, p.vector3Value.z };
                    break;
                case SerializedPropertyType.Vector4:
                    result["value"] = new[] { p.vector4Value.x, p.vector4Value.y, p.vector4Value.z, p.vector4Value.w };
                    break;
                case SerializedPropertyType.Vector2Int:
                    result["value"] = new[] { p.vector2IntValue.x, p.vector2IntValue.y };
                    break;
                case SerializedPropertyType.Vector3Int:
                    result["value"] = new[] { p.vector3IntValue.x, p.vector3IntValue.y, p.vector3IntValue.z };
                    break;
                case SerializedPropertyType.Quaternion:
                    result["value"] = new[] { p.quaternionValue.x, p.quaternionValue.y, p.quaternionValue.z, p.quaternionValue.w };
                    break;
                case SerializedPropertyType.Rect:
                    result["value"] = new Dictionary<string, object>
                    {
                        { "x", p.rectValue.x }, { "y", p.rectValue.y },
                        { "width", p.rectValue.width }, { "height", p.rectValue.height }
                    };
                    break;
                case SerializedPropertyType.RectInt:
                    result["value"] = new Dictionary<string, object>
                    {
                        { "x", p.rectIntValue.x }, { "y", p.rectIntValue.y },
                        { "width", p.rectIntValue.width }, { "height", p.rectIntValue.height }
                    };
                    break;
                case SerializedPropertyType.Bounds:
                    result["value"] = new Dictionary<string, object>
                    {
                        { "center", new[] { p.boundsValue.center.x, p.boundsValue.center.y, p.boundsValue.center.z } },
                        { "size", new[] { p.boundsValue.size.x, p.boundsValue.size.y, p.boundsValue.size.z } }
                    };
                    break;
                case SerializedPropertyType.BoundsInt:
                    result["value"] = new Dictionary<string, object>
                    {
                        { "center", new[] { p.boundsIntValue.center.x, p.boundsIntValue.center.y, p.boundsIntValue.center.z } },
                        { "size", new[] { p.boundsIntValue.size.x, p.boundsIntValue.size.y, p.boundsIntValue.size.z } }
                    };
                    break;
                case SerializedPropertyType.LayerMask:
                case SerializedPropertyType.Character:
                    result["value"] = p.intValue;
                    break;
                case SerializedPropertyType.ObjectReference:
                    if (p.objectReferenceValue != null)
                    {
                        result["value"] = new Dictionary<string, object>
                        {
                            { "name", p.objectReferenceValue.name },
                            { "path", AssetDatabase.GetAssetPath(p.objectReferenceValue) },
                            { "type", p.objectReferenceValue.GetType().FullName },
                            { "instanceId", p.objectReferenceValue.GetInstanceID() }
                        };
                    }
                    else
                    {
                        result["value"] = null;
                    }
                    break;
                case SerializedPropertyType.ArraySize:
                    result["value"] = p.intValue;
                    break;
                case SerializedPropertyType.ManagedReference:
                    {
                        string fullTypeName = p.managedReferenceFullTypename;
                        result["managedReferenceFullTypename"] = fullTypeName;
                        result["managedReferenceId"] = p.managedReferenceId;
                        if (string.IsNullOrEmpty(fullTypeName))
                        {
                            result["value"] = null;
                        }
                        else if (depth <= 0)
                        {
                            result["value"] = "(depth limit)";
                        }
                        else
                        {
                            result["value"] = ReadChildProperties(p, depth - 1);
                        }
                        break;
                    }
                case SerializedPropertyType.Generic:
                    if (p.isArray)
                    {
                        result["value"] = depth > 0 ? (object)ReadArrayProperties(p, depth - 1) : $"(array length {p.arraySize}, depth limit)";
                    }
                    else
                    {
                        result["value"] = depth > 0 ? (object)ReadChildProperties(p, depth - 1) : "(depth limit)";
                    }
                    break;
                default:
                    result["value"] = $"({p.propertyType})";
                    break;
            }
            return result;
        }

        private static List<object> ReadArrayProperties(SerializedProperty array, int depth)
        {
            const int maxElements = 200;
            var list = new List<object>();
            int count = array.arraySize;
            int limit = Math.Min(count, maxElements);
            for (int i = 0; i < limit; i++)
            {
                list.Add(ReadPropertyValue(array.GetArrayElementAtIndex(i), depth));
            }
            if (count > limit)
            {
                list.Add($"... ({count - limit} more elements omitted)");
            }
            return list;
        }

        public static Dictionary<string, object> ReadChildProperties(SerializedProperty parent, int depth)
        {
            var dict = new Dictionary<string, object>();
            SerializedProperty iterator = parent.Copy();
            SerializedProperty end = parent.GetEndProperty();
            int childDepth = iterator.depth + 1;
            if (iterator.Next(true))
            {
                do
                {
                    if (iterator.depth == childDepth)
                    {
                        dict[iterator.name] = ReadPropertyValue(iterator, depth);
                    }
                } while (iterator.Next(false) && !SerializedProperty.EqualContents(iterator, end));
            }
            return dict;
        }

        private static List<string> ListDirectChildNames(SerializedProperty parent)
        {
            var names = new List<string>();
            SerializedProperty iterator = parent.Copy();
            SerializedProperty end = parent.GetEndProperty();
            int childDepth = iterator.depth + 1;
            if (iterator.Next(true))
            {
                do
                {
                    if (iterator.depth == childDepth) names.Add(iterator.name);
                } while (iterator.Next(false) && !SerializedProperty.EqualContents(iterator, end));
            }
            return names;
        }

        // ==================================================================
        // SerializedProperty Writing (incl. Undo + ManagedReference + Enum)
        // ==================================================================

        public static Dictionary<string, object> SetComponentProperty(
            string target,
            string componentType,
            string propertyPath,
            object value,
            int componentIndex = -1,
            bool recursive = false,
            bool allowSubstring = false)
        {
            using (TargetContext context = ResolveTarget(target, includeInactive: true))
            {
                Component comp = FindComponent(context.Root, componentType, componentIndex, recursive, allowSubstring);
                Undo.RecordObject(comp, "UnityMCP SetComponentProperty");
                var so = new SerializedObject(comp);
                so.Update();
                SerializedProperty prop = ResolvePropertyPath(so, propertyPath);
                WritePropertyValue(prop, value);
                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(comp);
                context.MarkDirty();
                context.SaveIfNeeded();

                so.Update();
                SerializedProperty updated = ResolvePropertyPath(so, propertyPath);
                var receipt = new Dictionary<string, object>
                {
                    { "target", target },
                    { "component", comp.GetType().FullName },
                    { "componentInstanceId", context.IsPrefabAsset ? (object)null : comp.GetInstanceID() },
                    { "componentPath", context.IsPrefabAsset ? GetRelativePath(context.Root, comp.gameObject) : GetGameObjectPath(comp.gameObject) },
                    { "property", propertyPath },
                    { "newValue", ReadPropertyValue(updated, 2) }
                };
                context.ApplyReceiptFields(receipt, comp.gameObject);
                return receipt;
            }
        }

        public static void WritePropertyValue(SerializedProperty p, object value)
        {
            switch (p.propertyType)
            {
                case SerializedPropertyType.Integer:
                    p.longValue = ToLong(value);
                    break;
                case SerializedPropertyType.Float:
                    p.floatValue = (float)ToDouble(value);
                    break;
                case SerializedPropertyType.String:
                    p.stringValue = value == null ? "" : ToText(value);
                    break;
                case SerializedPropertyType.Boolean:
                    p.boolValue = ToBool(value);
                    break;
                case SerializedPropertyType.Enum:
                    if (value is string enumName) SetEnumByName(p, enumName);
                    else SetEnumByInt(p, (int)ToLong(value));
                    break;
                case SerializedPropertyType.Color:
                    p.colorValue = ParseColor(value);
                    break;
                case SerializedPropertyType.Vector2:
                    {
                        double[] v = ParseNumbers(value, 2);
                        p.vector2Value = new Vector2((float)v[0], (float)v[1]);
                        break;
                    }
                case SerializedPropertyType.Vector3:
                    {
                        double[] v = ParseNumbers(value, 3);
                        p.vector3Value = new Vector3((float)v[0], (float)v[1], (float)v[2]);
                        break;
                    }
                case SerializedPropertyType.Vector4:
                    {
                        double[] v = ParseNumbers(value, 4);
                        p.vector4Value = new Vector4((float)v[0], (float)v[1], (float)v[2], (float)v[3]);
                        break;
                    }
                case SerializedPropertyType.Vector2Int:
                    {
                        double[] v = ParseNumbers(value, 2);
                        p.vector2IntValue = new Vector2Int((int)v[0], (int)v[1]);
                        break;
                    }
                case SerializedPropertyType.Vector3Int:
                    {
                        double[] v = ParseNumbers(value, 3);
                        p.vector3IntValue = new Vector3Int((int)v[0], (int)v[1], (int)v[2]);
                        break;
                    }
                case SerializedPropertyType.Quaternion:
                    {
                        double[] v = ParseNumbers(value, 4);
                        p.quaternionValue = new Quaternion((float)v[0], (float)v[1], (float)v[2], (float)v[3]);
                        break;
                    }
                case SerializedPropertyType.Rect:
                    {
                        var d = ToStringObjectDict(value, "Rect requires {x, y, width, height}.");
                        p.rectValue = new Rect(
                            (float)ToDouble(d["x"]), (float)ToDouble(d["y"]),
                            (float)ToDouble(d["width"]), (float)ToDouble(d["height"]));
                        break;
                    }
                case SerializedPropertyType.Bounds:
                    {
                        var d = ToStringObjectDict(value, "Bounds requires {center, size}.");
                        double[] c = ParseNumbers(d["center"], 3);
                        double[] s = ParseNumbers(d["size"], 3);
                        p.boundsValue = new Bounds(
                            new Vector3((float)c[0], (float)c[1], (float)c[2]),
                            new Vector3((float)s[0], (float)s[1], (float)s[2]));
                        break;
                    }
                case SerializedPropertyType.LayerMask:
                case SerializedPropertyType.Character:
                    p.intValue = (int)ToLong(value);
                    break;
                case SerializedPropertyType.ObjectReference:
                    AssignObjectReference(p, value);
                    break;
                case SerializedPropertyType.ManagedReference:
                case SerializedPropertyType.Generic:
                    {
                        if (p.propertyType == SerializedPropertyType.ManagedReference &&
                            string.IsNullOrEmpty(p.managedReferenceFullTypename))
                        {
                            throw new InvalidOperationException(
                                $"ManagedReference property '{p.propertyPath}' is null; instantiate a concrete type first.");
                        }
                        var d = ToStringObjectDict(
                            value,
                            $"Composite property '{p.name}' requires a dictionary. Fields: {string.Join(", ", ListDirectChildNames(p))}");
                        foreach (KeyValuePair<string, object> kv in d)
                        {
                            SerializedProperty child = TryFindRelativeProperty(p, kv.Key);
                            if (child == null)
                            {
                                throw new InvalidOperationException(
                                    $"Property '{p.name}' has no field '{kv.Key}'. Fields: {string.Join(", ", ListDirectChildNames(p))}");
                            }
                            WritePropertyValue(child, kv.Value);
                        }
                        break;
                    }
                default:
                    throw new NotSupportedException($"Writing property type {p.propertyType} is not supported ('{p.propertyPath}').");
            }
        }

        private static void AssignObjectReference(SerializedProperty p, object value)
        {
            if (value == null)
            {
                p.objectReferenceValue = null;
                SyncGuidWrapperId(p, null);
                return;
            }
            if (value is UnityEngine.Object directObj)
            {
                p.objectReferenceValue = directObj;
                if (p.objectReferenceValue != directObj)
                    throw new InvalidOperationException($"Type mismatch assigning {directObj.GetType().Name} to field of type {p.type}.");
                SyncGuidWrapperId(p, directObj);
                return;
            }

            string refStr = ToText(value);
            if (string.IsNullOrEmpty(refStr) || string.Equals(refStr, "null", StringComparison.OrdinalIgnoreCase))
            {
                p.objectReferenceValue = null;
                SyncGuidWrapperId(p, null);
                return;
            }

            UnityEngine.Object resolved = null;
            if (refStr.StartsWith("#", StringComparison.Ordinal) &&
                int.TryParse(refStr.Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id))
            {
                resolved = EditorUtility.InstanceIDToObject(id);
            }
            else
            {
                resolved = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(refStr);
            }

            if (resolved == null)
                throw new InvalidOperationException($"Could not load ObjectReference from '{refStr}'.");

            p.objectReferenceValue = resolved;
            if (p.objectReferenceValue != resolved)
            {
                throw new InvalidOperationException(
                    $"Type mismatch: field '{p.propertyPath}' expects {p.type}, but '{refStr}' is {resolved.GetType().Name}.");
            }
            SyncGuidWrapperId(p, resolved);
        }

        // VRCFury GuidWrapper stores both `objRef` and a serialized `id` string; GuidWrapper.SyncExt
        // restores `objRef` from `id` whenever `objRef` is null. Keep `id` in sync whenever `objRef`
        // is cleared or replaced so clearing/updating never snaps back to the old reference.
        private static void SyncGuidWrapperId(SerializedProperty objRefProp, UnityEngine.Object newObj)
        {
            if (objRefProp == null || !string.Equals(objRefProp.name, "objRef", StringComparison.Ordinal))
                return;

            string path = objRefProp.propertyPath;
            int lastDot = path.LastIndexOf('.');
            if (lastDot <= 0) return;

            string parentPath = path.Substring(0, lastDot);
            SerializedProperty parent = objRefProp.serializedObject.FindProperty(parentPath);
            if (parent == null) return;

            SerializedProperty idProp = TryFindRelativeProperty(parent, "id");
            if (idProp == null || idProp.propertyType != SerializedPropertyType.String) return;

            if (newObj == null)
            {
                idProp.stringValue = "";
                return;
            }

            // Prefer VRCFury's own VrcfObjectId.ObjectToId format when available.
            string computedId = "";
            try
            {
                Type vrcfIdType = FindType("VF.Utils.VrcfObjectId");
                MethodInfo objectToId = vrcfIdType?.GetMethod("ObjectToId", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(UnityEngine.Object) }, null);
                if (objectToId != null)
                {
                    computedId = objectToId.Invoke(null, new object[] { newObj }) as string ?? "";
                }
                else if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(newObj, out string guid, out long fileId) && !string.IsNullOrEmpty(guid))
                {
                    bool isMain = AssetDatabase.IsMainAsset(newObj);
                    string assetPath = AssetDatabase.GetAssetPath(newObj) ?? "";
                    computedId = isMain ? guid : $"{guid}:{fileId}";
                    if (!string.IsNullOrEmpty(assetPath))
                    {
                        computedId += "|" + assetPath.Replace("|", "");
                        if (!isMain) computedId += "|" + newObj.name.Replace("|", "");
                    }
                }
            }
            catch
            {
                computedId = "";
            }
            idProp.stringValue = computedId;
        }

        public static void SetEnumByName(SerializedProperty p, string enumName)
        {
            if (p == null || p.propertyType != SerializedPropertyType.Enum)
                throw new InvalidOperationException("Property is not an enum.");
            if (string.IsNullOrWhiteSpace(enumName))
                throw new ArgumentException($"Enum value cannot be empty. Valid values: {string.Join(" | ", p.enumNames)}");

            string target = enumName.Trim();
            for (int i = 0; i < p.enumNames.Length; i++)
            {
                if (p.enumNames[i].Equals(target, StringComparison.OrdinalIgnoreCase))
                {
                    p.enumValueIndex = i;
                    return;
                }
            }
            throw new ArgumentException($"Invalid enum value '{enumName}'. Valid values: {string.Join(" | ", p.enumNames)}");
        }

        /// <summary>
        /// Sets an enum SerializedProperty by integer, supporting both non-contiguous underlying
        /// values (e.g. VRCExpressionsMenu.Control.ControlType: Button=101, Toggle=102) and 0-based
        /// enum indices. Restores the previous value and throws on out-of-range integers instead of
        /// silently logging Unity's "enum index is out of range" error.
        /// </summary>
        public static void SetEnumByInt(SerializedProperty p, int rawValue)
        {
            if (p == null || p.propertyType != SerializedPropertyType.Enum)
                throw new InvalidOperationException("Property is not an enum.");

            int prevInt = p.intValue;

            // 1) Try as underlying enum integer value first (handles non-contiguous enums like 101/102/201).
            p.intValue = rawValue;
            if (p.enumValueIndex >= 0 && p.enumValueIndex < p.enumNames.Length)
                return;

            // 2) Fallback: treat as 0-based enumValueIndex for contiguous enums.
            if (rawValue >= 0 && rawValue < p.enumNames.Length)
            {
                p.enumValueIndex = rawValue;
                return;
            }

            // 3) Invalid value: restore prior value and throw clearly.
            p.intValue = prevInt;
            throw new ArgumentException(
                $"Invalid enum value {rawValue} for '{p.propertyPath}'. Valid names: {string.Join(" | ", p.enumNames)}");
        }

        public static string GetEnumName(SerializedProperty p)
        {
            if (p == null || p.propertyType != SerializedPropertyType.Enum) return null;
            int idx = p.enumValueIndex;
            return idx >= 0 && idx < p.enumNames.Length ? p.enumNames[idx] : idx.ToString(CultureInfo.InvariantCulture);
        }

        // ==================================================================
        // Value Conversion Helpers
        // ==================================================================

        public static double ToDouble(object value)
        {
            if (value == null) throw new ArgumentException("Numeric value cannot be null.");
            if (value is string s)
            {
                if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return d;
                throw new ArgumentException($"Cannot parse '{s}' as double.");
            }
            return Convert.ToDouble(value, CultureInfo.InvariantCulture);
        }

        public static long ToLong(object value)
        {
            if (value == null) throw new ArgumentException("Integer value cannot be null.");
            if (value is string s)
            {
                if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l)) return l;
                return (long)ToDouble(s);
            }
            return Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }

        public static bool ToBool(object value)
        {
            if (value is bool b) return b;
            string s = ToText(value);
            if (s == null) throw new ArgumentException("Boolean value cannot be null.");
            s = s.Trim().ToLowerInvariant();
            if (s == "true" || s == "1" || s == "yes" || s == "on") return true;
            if (s == "false" || s == "0" || s == "no" || s == "off") return false;
            throw new ArgumentException($"Cannot parse '{value}' as bool.");
        }

        public static string ToText(object value)
        {
            return value == null ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        private static Dictionary<string, object> ToStringObjectDict(object value, string errorMsg)
        {
            if (value is IDictionary<string, object> dict)
            {
                return new Dictionary<string, object>(dict, StringComparer.OrdinalIgnoreCase);
            }
            if (value is System.Collections.IDictionary rawDict)
            {
                var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                foreach (System.Collections.DictionaryEntry entry in rawDict)
                {
                    result[Convert.ToString(entry.Key, CultureInfo.InvariantCulture)] = entry.Value;
                }
                return result;
            }
            throw new ArgumentException(errorMsg);
        }

        private static double[] ParseNumbers(object value, int count)
        {
            var numbers = new double[count];
            if (value is System.Collections.IList list)
            {
                if (list.Count != count)
                    throw new ArgumentException($"Expected {count} numbers, got {list.Count}.");
                for (int i = 0; i < count; i++) numbers[i] = ToDouble(list[i]);
                return numbers;
            }
            if (value is System.Collections.IDictionary)
            {
                var d = ToStringObjectDict(value, $"Expected {count} numbers.");
                string[] keys = { "x", "y", "z", "w" };
                for (int i = 0; i < count; i++)
                {
                    if (!d.TryGetValue(keys[i], out object comp))
                        throw new ArgumentException($"Expected key '{keys[i]}' in vector dictionary for {count}-component value.");
                    numbers[i] = ToDouble(comp);
                }
                return numbers;
            }
            string text = ToText(value);
            if (text == null) throw new ArgumentException($"Expected {count} numbers (array, dictionary, or comma-separated string).");
            string[] parts = text.Split(',');
            if (parts.Length != count)
                throw new ArgumentException($"Expected {count} numbers, got {parts.Length} in '{text}'.");
            for (int i = 0; i < count; i++) numbers[i] = ToDouble(parts[i].Trim());
            return numbers;
        }

        private static Color ParseColor(object value)
        {
            if (value is Color c) return c;
            if (value is string s && s.StartsWith("#", StringComparison.Ordinal))
            {
                if (ColorUtility.TryParseHtmlString(s, out Color parsed)) return parsed;
                throw new ArgumentException($"Invalid HTML color string '{s}'.");
            }
            if (value is System.Collections.IList list)
            {
                double[] v = ParseNumbers(list, list.Count == 3 ? 3 : 4);
                return new Color((float)v[0], (float)v[1], (float)v[2], v.Length > 3 ? (float)v[3] : 1f);
            }
            var d = ToStringObjectDict(value, "Color requires '#RRGGBB[AA]', [r,g,b(,a)], or {r,g,b,a}.");
            float a = d.ContainsKey("a") ? (float)ToDouble(d["a"]) : 1f;
            return new Color((float)ToDouble(d["r"]), (float)ToDouble(d["g"]), (float)ToDouble(d["b"]), a);
        }

        public static string EnsureFolder(string folder)
        {
            folder = folder.Replace('\\', '/').TrimEnd('/');
            if (folder.StartsWith("Packages/", StringComparison.Ordinal)) return folder;
            if (!folder.StartsWith("Assets/", StringComparison.Ordinal))
                throw new ArgumentException($"Path must be under Assets/: '{folder}'.");
            string[] parts = folder.Split('/');
            string current = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                {
                    string guid = AssetDatabase.CreateFolder(current, parts[i]);
                    if (string.IsNullOrEmpty(guid))
                        throw new InvalidOperationException($"Failed to create folder '{next}'.");
                }
                current = next;
            }
            return current;
        }

        // ==================================================================
        // Editor.log Helpers
        // ==================================================================

        public static string ResolveEditorLogPath()
        {
            try
            {
                string path = Application.consoleLogPath;
                if (!string.IsNullOrEmpty(path) && File.Exists(path)) return path;
            }
            catch { }

            switch (Application.platform)
            {
                case RuntimePlatform.OSXEditor:
                    return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Personal), "Library", "Logs", "Unity", "Editor.log");
                case RuntimePlatform.WindowsEditor:
                    return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Unity", "Editor", "Editor.log");
                default:
                    return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Personal), ".config", "unity3d", "Editor.log");
            }
        }

        public static Dictionary<string, object> ReadFileTail(string path, int maxLines = 100, int maxBytes = 65536)
        {
            var result = new Dictionary<string, object> { { "path", path } };
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                result["error"] = "Editor.log file not found.";
                result["lines"] = new List<string>();
                return result;
            }

            try
            {
                string text;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long length = fs.Length;
                    long start = Math.Max(0, length - maxBytes);
                    fs.Seek(start, SeekOrigin.Begin);
                    var buffer = new byte[length - start];
                    int read = 0;
                    while (read < buffer.Length)
                    {
                        int n = fs.Read(buffer, read, buffer.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    text = Encoding.UTF8.GetString(buffer, 0, read);
                    if (start > 0)
                    {
                        int nl = text.IndexOf('\n');
                        if (nl >= 0) text = text.Substring(nl + 1);
                    }
                }

                string[] allLines = text.Split('\n');
                int end = allLines.Length;
                if (end > 0 && allLines[end - 1].TrimEnd('\r').Length == 0)
                {
                    end--;
                }
                var tail = new List<string>();
                for (int i = Math.Max(0, end - maxLines); i < end; i++)
                {
                    tail.Add(allLines[i].TrimEnd('\r'));
                }
                result["lines"] = tail;
            }
            catch (Exception ex)
            {
                result["error"] = ex.Message;
                result["lines"] = new List<string>();
            }
            return result;
        }
    }
}
