// Adapted from vrchat-project-mcp (MIT License) with accurate PC/Android thresholds,
// Avatars 3.0 Playable Layers + Write Defaults checks, 256-bit synced budget tracking,
// and Undo-safe backup. See THIRD_PARTY_NOTICES.md.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityMCP.Editor;

namespace UnityMCP.VRChatUtils
{
    /// <summary>
    /// Zero-compile-dependency VRChat Avatar 3.0 inspection, auditing, menu/parameter CRUD,
    /// and Undo-safe backup helpers.
    /// </summary>
    public static class VrcAvatarHelper
    {
        public const int MaxSyncedParameterBits = 256;

        public static Type DescriptorType => VrcSerializedHelper.FindType("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor");
        public static Type LegacyDescriptorType => VrcSerializedHelper.FindType("VRC.SDKBase.VRC_AvatarDescriptor");
        public static Type MenuType => VrcSerializedHelper.FindType("VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu");
        public static Type ParametersType => VrcSerializedHelper.FindType("VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionParameters");
        public static Type PipelineManagerType => VrcSerializedHelper.FindType("VRC.Core.PipelineManager");
        public static Type AvatarPerformanceStatsType => VrcSerializedHelper.FindType("VRC.SDKBase.Validation.Performance.Stats.AvatarPerformanceStats")
                                                          ?? VrcSerializedHelper.FindType("VRC.SDKBase.AvatarPerformanceStats");
        public static Type AvatarPerformanceType => VrcSerializedHelper.FindType("VRC.SDKBase.Validation.Performance.AvatarPerformance")
                                                     ?? VrcSerializedHelper.FindType("VRC.SDKBase.AvatarPerformance");

        public static bool IsAvatarSdkInstalled => DescriptorType != null || LegacyDescriptorType != null;

        private sealed class InspectAvatarRequest
        {
            public string target { get; set; }
            public bool includeMenu { get; set; } = true;
            public bool includeParameters { get; set; } = true;
            public bool includeLayers { get; set; } = true;
            public bool includeStats { get; set; } = true;
            public bool includeTextures { get; set; } = true;
            public bool includePlugins { get; set; } = true;
            public int menuDepth { get; set; } = 4;
            public bool includePrefabAvatars { get; set; } = false;
        }

        // ==================================================================
        // MCP Dispatch Entrypoint
        // ==================================================================

        public static async Task<object> InspectAvatarFromJson(string dataJson)
        {
            try
            {
                var req = JsonConvert.DeserializeObject<InspectAvatarRequest>(dataJson) ?? new InspectAvatarRequest();
                int depth = Mathf.Clamp(req.menuDepth, 0, 8);
                return await EditorUtilities
                    .RunOnMainThread(() => InspectAvatar(
                        req.target,
                        req.includeMenu,
                        req.includeParameters,
                        req.includeLayers,
                        req.includeStats,
                        req.includeTextures,
                        req.includePlugins,
                        depth,
                        req.includePrefabAvatars))
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[UnityMCP] Error inspecting avatar: {ex.Message}");
                return new { error = ex.Message };
            }
        }

        // ==================================================================
        // Discovery & Inspection
        // ==================================================================

        public static List<Dictionary<string, object>> FindAvatars(bool includePrefabAssets = false, int limit = 50)
        {
            var avatars = new List<Dictionary<string, object>>();
            Type descType = DescriptorType;
            Type legacyType = LegacyDescriptorType;

            Scene scene = SceneManager.GetActiveScene();
            if (scene.IsValid() && scene.isLoaded)
            {
                foreach (GameObject root in scene.GetRootGameObjects())
                {
                    CollectAvatarsInHierarchy(root, descType, legacyType, avatars, limit);
                    if (avatars.Count >= limit) return avatars;
                }
            }

            if (includePrefabAssets && avatars.Count < limit && (descType != null || legacyType != null))
            {
                string[] guids = AssetDatabase.FindAssets("t:Prefab");
                foreach (string guid in guids)
                {
                    if (avatars.Count >= limit) break;
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    GameObject contents = null;
                    try
                    {
                        contents = PrefabUtility.LoadPrefabContents(path);
                        Component desc = FindAvatarDescriptorOrNull(contents);
                        if (desc != null)
                        {
                            avatars.Add(new Dictionary<string, object>
                            {
                                { "name", desc.gameObject.name },
                                { "path", path },
                                { "activeSelf", desc.gameObject.activeSelf },
                                { "isPrefabAsset", true },
                                { "descriptorType", desc.GetType().FullName }
                            });
                        }
                    }
                    catch { }
                    finally
                    {
                        if (contents != null) PrefabUtility.UnloadPrefabContents(contents);
                    }
                }
            }

            return avatars;
        }

        private static void CollectAvatarsInHierarchy(
            GameObject go,
            Type descType,
            Type legacyType,
            List<Dictionary<string, object>> avatars,
            int limit)
        {
            if (go == null || avatars.Count >= limit) return;

            Component desc = null;
            if (descType != null) desc = go.GetComponent(descType);
            if (desc == null && legacyType != null) desc = go.GetComponent(legacyType);

            if (desc != null)
            {
                avatars.Add(new Dictionary<string, object>
                {
                    { "name", go.name },
                    { "path", VrcSerializedHelper.GetGameObjectPath(go) },
                    { "instanceId", go.GetInstanceID() },
                    { "activeSelf", go.activeSelf },
                    { "activeInHierarchy", go.activeInHierarchy },
                    { "isPrefabAsset", false },
                    { "descriptorType", desc.GetType().FullName }
                });
            }

            foreach (Transform child in go.transform)
            {
                CollectAvatarsInHierarchy(child.gameObject, descType, legacyType, avatars, limit);
            }
        }

        public static Component FindAvatarDescriptorOrNull(GameObject root)
        {
            if (root == null) return null;
            Type descType = DescriptorType;
            if (descType != null)
            {
                Component c = root.GetComponentInChildren(descType, true);
                if (c != null) return c;
            }
            Type legacyType = LegacyDescriptorType;
            if (legacyType != null)
            {
                Component c = root.GetComponentInChildren(legacyType, true);
                if (c != null) return c;
            }
            return null;
        }

        public static Component FindAvatarDescriptor(GameObject root)
        {
            Component desc = FindAvatarDescriptorOrNull(root);
            if (desc == null)
            {
                throw new InvalidOperationException(
                    IsAvatarSdkInstalled
                        ? $"No VRCAvatarDescriptor found on '{(root != null ? root.name : "?")}'."
                        : "VRChat Avatars SDK is not installed in this project (VRCAvatarDescriptor type not found).");
            }
            return desc;
        }

        public static Dictionary<string, object> InspectAvatar(
            string target = null,
            bool includeMenu = true,
            bool includeParameters = true,
            bool includeLayers = true,
            bool includeStats = true,
            bool includeTextures = true,
            bool includePlugins = true,
            int menuDepth = 4,
            bool includePrefabAvatars = false)
        {
            if (!IsAvatarSdkInstalled)
            {
                return new Dictionary<string, object>
                {
                    { "error", "VRChat Avatars SDK is not installed in this project (VRCAvatarDescriptor not found)." },
                    { "installedPackages", GetInstalledPackages() }
                };
            }

            string resolvedTarget = target;
            if (string.IsNullOrWhiteSpace(resolvedTarget))
            {
                var found = FindAvatars(includePrefabAvatars, 50);
                var activeSceneAvatars = found
                    .Where(a => a.TryGetValue("isPrefabAsset", out object p) && p is bool pb && !pb)
                    .Where(a => a.TryGetValue("activeInHierarchy", out object act) && act is bool ab && ab)
                    .ToList();

                if (activeSceneAvatars.Count == 1)
                {
                    resolvedTarget = "#" + activeSceneAvatars[0]["instanceId"];
                }
                else
                {
                    return new Dictionary<string, object>
                    {
                        { "error", activeSceneAvatars.Count == 0
                            ? "No active avatar found in the scene. Pass 'target' explicitly (e.g. name, path, #instanceId, or Assets/...prefab)."
                            : $"Multiple active avatars ({activeSceneAvatars.Count}) found in the scene. Pass 'target' to choose one." },
                        { "avatars", found }
                    };
                }
            }

            using (VrcSerializedHelper.TargetContext context = VrcSerializedHelper.ResolveTarget(resolvedTarget, includeInactive: true))
            {
                Component descriptor = FindAvatarDescriptor(context.Root);
                GameObject avatarRoot = descriptor.gameObject;
                var descSo = new SerializedObject(descriptor);

                var result = new Dictionary<string, object>
                {
                    { "name", avatarRoot.name },
                    { "path", context.IsPrefabAsset ? context.PrefabPath : VrcSerializedHelper.GetGameObjectPath(avatarRoot) },
                    { "instanceId", avatarRoot.GetInstanceID() },
                    { "isPrefabAsset", context.IsPrefabAsset },
                    { "descriptorType", descriptor.GetType().FullName },
                    { "inspectionMode", "EditMode" },
                    { "inspectionNote", "Inspects Edit-mode scene/prefab state prior to NDMF, Modular Avatar, VRCFury, and Avatar Optimizer build passes." },
                    { "installedPackages", GetInstalledPackages() }
                };

                // Blueprint ID
                Type pipelineType = PipelineManagerType;
                if (pipelineType != null)
                {
                    Component pipeline = avatarRoot.GetComponentInChildren(pipelineType, true);
                    if (pipeline != null)
                    {
                        SerializedProperty bp = VrcSerializedHelper.TryFindTopLevelProperty(new SerializedObject(pipeline), "blueprintId");
                        if (bp != null) result["blueprintId"] = bp.stringValue;
                    }
                }

                // View position
                SerializedProperty viewPos = VrcSerializedHelper.TryFindTopLevelProperty(descSo, "ViewPosition");
                if (viewPos != null && viewPos.propertyType == SerializedPropertyType.Vector3)
                {
                    Vector3 vp = viewPos.vector3Value;
                    result["viewPosition"] = new { x = vp.x, y = vp.y, z = vp.z };
                }

                // Playable Layers (Avatars 3.0 base & special layers + Write Defaults audit)
                if (includeLayers)
                {
                    result["playableLayers"] = DumpPlayableLayers(avatarRoot, descSo);
                }

                // Expressions Menu
                if (includeMenu)
                {
                    SerializedProperty menuProp = VrcSerializedHelper.TryFindTopLevelProperty(descSo, "expressionsMenu");
                    UnityEngine.Object menuAsset = menuProp != null ? menuProp.objectReferenceValue : null;
                    result["expressionsMenu"] = menuAsset != null
                        ? DumpMenuAsset(menuAsset, true, Math.Max(0, menuDepth), new HashSet<UnityEngine.Object>())
                        : new Dictionary<string, object> { { "assigned", false } };
                }

                // Expression Parameters + 256-bit synced budget
                if (includeParameters)
                {
                    SerializedProperty paramsProp = VrcSerializedHelper.TryFindTopLevelProperty(descSo, "expressionParameters");
                    UnityEngine.Object paramsAsset = paramsProp != null ? paramsProp.objectReferenceValue : null;
                    result["expressionParameters"] = paramsAsset != null
                        ? DumpParametersAsset(paramsAsset)
                        : new Dictionary<string, object> { { "assigned", false }, { "syncedBitsUsed", 0 }, { "maxSyncedBits", MaxSyncedParameterBits } };
                }

                // Performance stats (SDK preferred, accurate PC + Android fallback)
                if (includeStats)
                {
                    result["performance"] = GetPerformanceStats(avatarRoot, descriptor);
                }

                // Render & Mesh info
                result["renderInfo"] = CollectRenderInfo(avatarRoot);

                // Texture / VRAM audit
                if (includeTextures)
                {
                    result["textureInfo"] = CollectTextureInfo(avatarRoot);
                }

                // Plugins (Modular Avatar, VRCFury, PhysBones, Contacts, AAO)
                if (includePlugins)
                {
                    result["plugins"] = CollectPluginsSummary(avatarRoot);
                }

                // Cross-source deduplicated synced parameter budget summary
                if (includeParameters)
                {
                    SerializedProperty paramsProp = VrcSerializedHelper.TryFindTopLevelProperty(descSo, "expressionParameters");
                    UnityEngine.Object paramsAsset = paramsProp != null ? paramsProp.objectReferenceValue : null;
                    result["syncedParameterBudgetSummary"] = BuildCombinedSyncedBudget(avatarRoot, paramsAsset);
                }

                return result;
            }
        }

        private static Dictionary<string, object> BuildCombinedSyncedBudget(GameObject avatarRoot, UnityEngine.Object paramsAsset)
        {
            var combined = new Dictionary<string, int>(StringComparer.Ordinal);
            int baseBits = 0;

            if (paramsAsset != null)
            {
                var so = new SerializedObject(paramsAsset);
                SerializedProperty parameters = VrcSerializedHelper.TryFindTopLevelProperty(so, "parameters");
                if (parameters != null && parameters.isArray)
                {
                    for (int i = 0; i < parameters.arraySize; i++)
                    {
                        SerializedProperty elem = parameters.GetArrayElementAtIndex(i);
                        string pName = VrcSerializedHelper.TryFindRelativeProperty(elem, "name")?.stringValue;
                        string vType = VrcSerializedHelper.GetEnumName(VrcSerializedHelper.TryFindRelativeProperty(elem, "valueType"));
                        SerializedProperty syncedProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "networkSynced");
                        bool synced = syncedProp == null || syncedProp.boolValue;
                        int bits = BitCostForType(vType, synced);
                        baseBits += bits;
                        if (bits > 0 && !string.IsNullOrEmpty(pName))
                        {
                            combined[pName] = combined.TryGetValue(pName, out int existing) ? Math.Max(existing, bits) : bits;
                        }
                    }
                }
            }

            Dictionary<string, int> maBitsByKey = ModularAvatarHelper.CollectSyncedParameterBits(avatarRoot);
            int maBitsDeduped = 0;
            foreach (KeyValuePair<string, int> kv in maBitsByKey)
            {
                maBitsDeduped += kv.Value;
                combined[kv.Key] = combined.TryGetValue(kv.Key, out int existing) ? Math.Max(existing, kv.Value) : kv.Value;
            }

            int totalUniqueBits = 0;
            foreach (int b in combined.Values) totalUniqueBits += b;

            return new Dictionary<string, object>
            {
                { "baseSyncedBits", baseBits },
                { "maSyncedBitsDeduped", maBitsDeduped },
                { "combinedUniqueSyncedBits", totalUniqueBits },
                { "maxSyncedBits", MaxSyncedParameterBits },
                { "remainingBits", MaxSyncedParameterBits - totalUniqueBits },
                { "exceedsLimit", totalUniqueBits > MaxSyncedParameterBits },
                { "note", "Edit-mode estimate deduplicating non-internal names across VRCExpressionParameters and ModularAvatarParameters (internalParameter entries count per component instance). Does not include ModularAvatarMenuItem auto-params, VRCFury generated params, or custom bit widths." }
            };
        }

        // ==================================================================
        // Playable Layers & Write Defaults Analysis
        // ==================================================================

        public static Dictionary<string, object> DumpPlayableLayers(GameObject avatarRoot, SerializedObject descSo)
        {
            var result = new Dictionary<string, object>();
            var baseLayers = DumpLayerArray(descSo, "baseAnimationLayers");
            var specialLayers = DumpLayerArray(descSo, "specialAnimationLayers");
            result["baseAnimationLayers"] = baseLayers;
            result["specialAnimationLayers"] = specialLayers;
            result["writeDefaultsSummary"] = BuildWriteDefaultsSummary(baseLayers, specialLayers);

            Animator animator = avatarRoot.GetComponentInChildren<Animator>(true);
            if (animator != null)
            {
                result["animatorIsHuman"] = animator.isHuman;
                result["rootAnimatorController"] = animator.runtimeAnimatorController != null
                    ? new Dictionary<string, object>
                    {
                        { "name", animator.runtimeAnimatorController.name },
                        { "path", AssetDatabase.GetAssetPath(animator.runtimeAnimatorController) }
                    }
                    : null;
            }
            return result;
        }

        private static Dictionary<string, object> BuildWriteDefaultsSummary(
            List<Dictionary<string, object>> baseLayers,
            List<Dictionary<string, object>> specialLayers)
        {
            var wdOn = new List<string>();
            var wdOff = new List<string>();
            var mixed = new List<string>();
            var defaultOff = new List<string>();

            var all = new List<Dictionary<string, object>>(baseLayers.Count + specialLayers.Count);
            all.AddRange(baseLayers);
            all.AddRange(specialLayers);

            foreach (var layer in all)
            {
                string type = layer.TryGetValue("type", out object t) ? (t as string ?? "?") : "?";
                string consistency = layer.TryGetValue("wdConsistency", out object c) ? (c as string ?? "") : "";
                switch (consistency)
                {
                    case "AllOn": wdOn.Add(type); break;
                    case "AllOff": wdOff.Add(type); break;
                    case "Mixed": mixed.Add(type); break;
                    case "SdkDefaultOff": defaultOff.Add(type); break;
                }
            }

            bool hasMixedWithin = mixed.Count > 0;
            bool hasCrossLayerMismatch = hasMixedWithin || (wdOn.Count > 0 && (wdOff.Count > 0 || defaultOff.Count > 0));
            var warnings = new List<string>();

            if (hasMixedWithin)
            {
                warnings.Add($"Mixed Write Defaults inside controller(s): {string.Join(", ", mixed)}.");
            }
            if (wdOn.Count > 0 && wdOff.Count > 0)
            {
                warnings.Add($"Cross-layer Write Defaults mismatch: WD-On ({string.Join(", ", wdOn)}) vs WD-Off ({string.Join(", ", wdOff)}).");
            }
            if (wdOn.Count > 0 && defaultOff.Count > 0)
            {
                warnings.Add($"Cross-layer Write Defaults risk: WD-On custom layer(s) ({string.Join(", ", wdOn)}) paired with SDK default layer(s) assuming WD-Off ({string.Join(", ", defaultOff)}).");
            }

            return new Dictionary<string, object>
            {
                { "layersWithWdOn", wdOn },
                { "layersWithWdOff", wdOff },
                { "layersMixed", mixed },
                { "defaultLayersAssumingWdOff", defaultOff },
                { "hasMixedWithinController", hasMixedWithin },
                { "hasCrossLayerMismatch", hasCrossLayerMismatch },
                { "warnings", warnings }
            };
        }

        private static List<Dictionary<string, object>> DumpLayerArray(SerializedObject descSo, string propName)
        {
            var list = new List<Dictionary<string, object>>();
            SerializedProperty arr = VrcSerializedHelper.TryFindTopLevelProperty(descSo, propName);
            if (arr == null || !arr.isArray) return list;

            for (int i = 0; i < arr.arraySize; i++)
            {
                SerializedProperty elem = arr.GetArrayElementAtIndex(i);
                var entry = new Dictionary<string, object>();

                SerializedProperty typeProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "type");
                SerializedProperty isDefaultProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "isDefault");
                SerializedProperty ctrlProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "animatorController");

                entry["type"] = VrcSerializedHelper.GetEnumName(typeProp);
                entry["isDefault"] = isDefaultProp != null && isDefaultProp.boolValue;

                if (ctrlProp != null && ctrlProp.objectReferenceValue is RuntimeAnimatorController rac)
                {
                    entry["controllerName"] = rac.name;
                    entry["controllerPath"] = AssetDatabase.GetAssetPath(rac);

                    if (rac is AnimatorController ac)
                    {
                        entry["layerCount"] = ac.layers.Length;
                        int wdOn = 0, wdOff = 0, stateCount = 0;
                        foreach (AnimatorControllerLayer layer in ac.layers)
                        {
                            CountWriteDefaults(layer.stateMachine, ref wdOn, ref wdOff, ref stateCount);
                        }
                        entry["stateCount"] = stateCount;
                        entry["wdOnCount"] = wdOn;
                        entry["wdOffCount"] = wdOff;
                        entry["wdConsistency"] = stateCount == 0
                            ? "Empty"
                            : (wdOn > 0 && wdOff > 0 ? "Mixed" : (wdOn > 0 ? "AllOn" : "AllOff"));
                    }
                }
                else
                {
                    entry["controllerName"] = null;
                    if (isDefaultProp != null && isDefaultProp.boolValue)
                    {
                        entry["wdConsistency"] = "SdkDefaultOff";
                        entry["effectiveWriteDefaults"] = "Off (SDK Default)";
                    }
                }

                list.Add(entry);
            }
            return list;
        }

        private static void CountWriteDefaults(AnimatorStateMachine sm, ref int wdOn, ref int wdOff, ref int total)
        {
            if (sm == null) return;
            foreach (ChildAnimatorState child in sm.states)
            {
                total++;
                if (child.state.writeDefaultValues) wdOn++;
                else wdOff++;
            }
            foreach (ChildAnimatorStateMachine sub in sm.stateMachines)
            {
                CountWriteDefaults(sub.stateMachine, ref wdOn, ref wdOff, ref total);
            }
        }

        // ==================================================================
        // Performance Stats (SDK preferred, PC + Android fallback)
        // ==================================================================

        public static Dictionary<string, object> GetPerformanceStats(GameObject avatarRoot, Component descriptor)
        {
            // Try official VRChat SDK calculation first
            try
            {
                Type perfType = AvatarPerformanceType;
                Type statsType = AvatarPerformanceStatsType;
                if (perfType != null && statsType != null)
                {
                    object sdkStats = TryInvokeSdkPerformanceStats(perfType, statsType, avatarRoot, descriptor);
                    if (sdkStats != null)
                    {
                        return new Dictionary<string, object>
                        {
                            { "source", "SDK" },
                            { "stats", ExtractSimpleFields(sdkStats) }
                        };
                    }
                }
            }
            catch { }

            // Fallback estimate with accurate separate PC & Android/Quest thresholds
            Dictionary<string, object> estimate = EstimatePerformanceStats(avatarRoot);
            return new Dictionary<string, object>
            {
                { "source", "estimate" },
                { "note", "Fallback estimate using official VRChat PC and Android/Quest rank thresholds (SDK AvatarPerformance API unavailable via reflection)." },
                { "stats", estimate },
                { "pcRating", EstimatePcRating(estimate) },
                { "androidRating", EstimateAndroidRating(estimate) }
            };
        }

        private static object TryInvokeSdkPerformanceStats(Type perfType, Type statsType, GameObject avatarRoot, Component descriptor)
        {
            MethodInfo[] methods = perfType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            foreach (MethodInfo method in methods)
            {
                if (method.Name != "CalculatePerformanceStats") continue;
                ParameterInfo[] ps = method.GetParameters();
                // Modern VRCSDK 3.x: CalculatePerformanceStats(string avatarName, GameObject avatarObject, AvatarPerformanceStats perfStats, bool isMobilePlatform)
                if (ps.Length == 4 &&
                    ps[0].ParameterType == typeof(string) &&
                    ps[1].ParameterType == typeof(GameObject) &&
                    ps[2].ParameterType == statsType &&
                    ps[3].ParameterType == typeof(bool))
                {
                    bool isMobile = EditorUserBuildSettings.activeBuildTarget == BuildTarget.Android ||
                                    EditorUserBuildSettings.activeBuildTarget == BuildTarget.iOS;
                    object statsInstance = Activator.CreateInstance(statsType, new object[] { isMobile });
                    method.Invoke(null, new object[] { avatarRoot.name, avatarRoot, statsInstance, isMobile });
                    return statsInstance;
                }
                // Alternate: CalculatePerformanceStats(GameObject, AvatarPerformanceStats)
                if (ps.Length == 2 && ps[0].ParameterType == typeof(GameObject) && ps[1].ParameterType == statsType)
                {
                    object statsInstance = Activator.CreateInstance(statsType);
                    method.Invoke(null, new object[] { avatarRoot, statsInstance });
                    return statsInstance;
                }
            }
            return null;
        }

        private static Dictionary<string, object> ExtractSimpleFields(object obj)
        {
            var dict = new Dictionary<string, object>();
            if (obj == null) return dict;
            foreach (FieldInfo f in obj.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                try
                {
                    object val = f.GetValue(obj);
                    if (val == null || val is string || val is bool || val is int || val is long || val is float || val is double)
                    {
                        dict[f.Name] = val;
                    }
                    else if (val is Enum e)
                    {
                        dict[f.Name] = e.ToString();
                    }
                    else if (val is Vector3 v3)
                    {
                        dict[f.Name] = new[] { v3.x, v3.y, v3.z };
                    }
                }
                catch { }
            }
            return dict;
        }

        private static Dictionary<string, object> EstimatePerformanceStats(GameObject avatarRoot)
        {
            Renderer[] renderers = avatarRoot.GetComponentsInChildren<Renderer>(true);
            var uniqueMeshes = new HashSet<Mesh>();
            var uniqueMaterials = new HashSet<Material>();
            var bones = new HashSet<Transform>();

            long totalVerts = 0, totalTris = 0;
            int skinnedCount = 0, meshRendererCount = 0, materialSlots = 0;
            int activeRendererCount = 0, inactiveRendererCount = 0, skippedEditorOnlyRenderers = 0;

            foreach (Renderer r in renderers)
            {
                if (VrcSerializedHelper.IsEditorOnlyInHierarchy(r.transform, avatarRoot.transform))
                {
                    skippedEditorOnlyRenderers++;
                    continue;
                }
                if (r.gameObject.activeInHierarchy && r.enabled) activeRendererCount++;
                else inactiveRendererCount++;

                if (r is SkinnedMeshRenderer smr)
                {
                    skinnedCount++;
                    if (smr.sharedMesh != null)
                    {
                        uniqueMeshes.Add(smr.sharedMesh);
                        totalVerts += smr.sharedMesh.vertexCount;
                        try { totalTris += smr.sharedMesh.triangles.Length / 3; } catch { }
                    }
                    if (smr.bones != null)
                    {
                        foreach (Transform b in smr.bones)
                        {
                            if (b != null) bones.Add(b);
                        }
                    }
                }
                else if (r is MeshRenderer)
                {
                    meshRendererCount++;
                    MeshFilter mf = r.GetComponent<MeshFilter>();
                    if (mf != null && mf.sharedMesh != null)
                    {
                        uniqueMeshes.Add(mf.sharedMesh);
                        totalVerts += mf.sharedMesh.vertexCount;
                        try { totalTris += mf.sharedMesh.triangles.Length / 3; } catch { }
                    }
                }

                Material[] mats = r.sharedMaterials;
                if (mats != null)
                {
                    materialSlots += mats.Length;
                    foreach (Material m in mats)
                    {
                        if (m != null) uniqueMaterials.Add(m);
                    }
                }
            }

            int physBones = 0, physBoneColliders = 0, contacts = 0;
            int colliders = 0, lights = 0, particles = 0, audioSources = 0, cloth = 0, constraints = 0;
            int skippedEditorOnlyComponents = 0;

            foreach (Component c in avatarRoot.GetComponentsInChildren<Component>(true))
            {
                if (c == null) continue;
                if (VrcSerializedHelper.IsEditorOnlyInHierarchy(c.transform, avatarRoot.transform))
                {
                    skippedEditorOnlyComponents++;
                    continue;
                }
                string t = c.GetType().FullName ?? c.GetType().Name;
                if (t.IndexOf("VRCPhysBoneCollider", StringComparison.OrdinalIgnoreCase) >= 0) physBoneColliders++;
                else if (t.IndexOf("VRCPhysBone", StringComparison.OrdinalIgnoreCase) >= 0) physBones++;
                else if (t.IndexOf("VRCContact", StringComparison.OrdinalIgnoreCase) >= 0) contacts++;
                else if (t.IndexOf("Constraint", StringComparison.OrdinalIgnoreCase) >= 0) constraints++;
                else if (c is Collider) colliders++;
                else if (c is Light) lights++;
                else if (c is ParticleSystem) particles++;
                else if (c is AudioSource) audioSources++;
                else if (c is Cloth) cloth++;
            }

            return new Dictionary<string, object>
            {
                { "skinnedMeshCount", skinnedCount },
                { "meshRendererCount", meshRendererCount },
                { "activeRendererCount", activeRendererCount },
                { "inactiveRendererCount", inactiveRendererCount },
                { "skippedEditorOnlyRenderers", skippedEditorOnlyRenderers },
                { "skippedEditorOnlyComponents", skippedEditorOnlyComponents },
                { "uniqueMeshCount", uniqueMeshes.Count },
                { "uniqueMaterialCount", uniqueMaterials.Count },
                { "materialSlotCount", materialSlots },
                { "totalVertexCount", totalVerts },
                { "totalTriangleCount", totalTris },
                { "boneCount", bones.Count },
                { "physBoneCount", physBones },
                { "physBoneColliderCount", physBoneColliders },
                { "contactCount", contacts },
                { "colliderCount", colliders },
                { "lightCount", lights },
                { "particleSystemCount", particles },
                { "audioSourceCount", audioSources },
                { "clothCount", cloth },
                { "constraintCount", constraints }
            };
        }

        private static Dictionary<string, object> EstimatePcRating(Dictionary<string, object> s)
        {
            long tris = Convert.ToInt64(s["totalTriangleCount"]);
            long bones = Convert.ToInt64(s["boneCount"]);
            long mats = Convert.ToInt64(s["uniqueMaterialCount"]);
            long pbs = Convert.ToInt64(s["physBoneCount"]);

            var triR = Rate(tris, 32000, 70000, 70000, 70000);
            var boneR = Rate(bones, 75, 150, 256, 400);
            var matR = Rate(mats, 4, 8, 16, 32);
            var pbR = Rate(pbs, 4, 8, 16, 32);

            return new Dictionary<string, object>
            {
                { "triangles", triR },
                { "bones", boneR },
                { "materials", matR },
                { "physBones", pbR },
                { "overall", WorstRank(triR, boneR, matR, pbR) }
            };
        }

        private static Dictionary<string, object> EstimateAndroidRating(Dictionary<string, object> s)
        {
            long tris = Convert.ToInt64(s["totalTriangleCount"]);
            long bones = Convert.ToInt64(s["boneCount"]);
            long mats = Convert.ToInt64(s["uniqueMaterialCount"]);
            long pbs = Convert.ToInt64(s["physBoneCount"]);

            var triR = Rate(tris, 7500, 10000, 15000, 20000);
            var boneR = Rate(bones, 75, 90, 150, 150);
            var matR = Rate(mats, 1, 2, 4, 4);
            var pbR = Rate(pbs, 0, 4, 6, 8);

            return new Dictionary<string, object>
            {
                { "triangles", triR },
                { "bones", boneR },
                { "materials", matR },
                { "physBones", pbR },
                { "overall", WorstRank(triR, boneR, matR, pbR) }
            };
        }

        private static string Rate(long val, long excellent, long good, long medium, long poor)
        {
            if (val <= excellent) return "Excellent";
            if (val <= good) return "Good";
            if (val <= medium) return "Medium";
            if (val <= poor) return "Poor";
            return "VeryPoor";
        }

        private static int RankOrder(string r)
        {
            switch (r)
            {
                case "Excellent": return 0;
                case "Good": return 1;
                case "Medium": return 2;
                case "Poor": return 3;
                default: return 4;
            }
        }

        private static string WorstRank(params string[] ranks)
        {
            string worst = "Excellent";
            foreach (string r in ranks)
            {
                if (RankOrder(r) > RankOrder(worst)) worst = r;
            }
            return worst;
        }

        // ==================================================================
        // Render & Texture/VRAM Audit
        // ==================================================================

        public static Dictionary<string, object> CollectRenderInfo(GameObject avatarRoot)
        {
            Renderer[] renderers = avatarRoot.GetComponentsInChildren<Renderer>(true);
            var uniqueMeshes = new HashSet<Mesh>();
            var uniqueMaterials = new HashSet<Material>();
            var boneSet = new HashSet<Transform>();
            var items = new List<Dictionary<string, object>>();
            long totalVerts = 0, totalTris = 0;
            int skippedEditorOnlyRenderers = 0;

            foreach (Renderer r in renderers)
            {
                if (VrcSerializedHelper.IsEditorOnlyInHierarchy(r.transform, avatarRoot.transform))
                {
                    skippedEditorOnlyRenderers++;
                    continue;
                }
                var item = new Dictionary<string, object>
                {
                    { "path", VrcSerializedHelper.GetGameObjectPath(r.gameObject) },
                    { "type", r.GetType().Name },
                    { "active", r.gameObject.activeInHierarchy && r.enabled }
                };

                Mesh mesh = null;
                if (r is SkinnedMeshRenderer smr)
                {
                    mesh = smr.sharedMesh;
                    item["boneCount"] = smr.bones != null ? smr.bones.Length : 0;
                    if (smr.bones != null)
                    {
                        foreach (Transform b in smr.bones)
                        {
                            if (b != null) boneSet.Add(b);
                        }
                    }
                }
                else if (r is MeshRenderer)
                {
                    MeshFilter mf = r.GetComponent<MeshFilter>();
                    if (mf != null) mesh = mf.sharedMesh;
                }

                if (mesh != null)
                {
                    uniqueMeshes.Add(mesh);
                    item["mesh"] = mesh.name;
                    item["vertexCount"] = mesh.vertexCount;
                    item["blendShapeCount"] = mesh.blendShapeCount;
                    try
                    {
                        long tris = mesh.triangles.Length / 3;
                        item["triangleCount"] = tris;
                        totalTris += tris;
                    }
                    catch { }
                    totalVerts += mesh.vertexCount;
                }

                var matNames = new List<string>();
                if (r.sharedMaterials != null)
                {
                    foreach (Material m in r.sharedMaterials)
                    {
                        if (m == null) continue;
                        uniqueMaterials.Add(m);
                        matNames.Add(m.name);
                    }
                }
                item["materials"] = matNames;
                items.Add(item);
            }

            return new Dictionary<string, object>
            {
                { "rendererCount", items.Count },
                { "skippedEditorOnlyRenderers", skippedEditorOnlyRenderers },
                { "uniqueMeshCount", uniqueMeshes.Count },
                { "uniqueMaterialCount", uniqueMaterials.Count },
                { "totalVertexCount", totalVerts },
                { "totalTriangleCount", totalTris },
                { "totalBoneCount", boneSet.Count },
                { "renderers", items }
            };
        }

        public static Dictionary<string, object> CollectTextureInfo(GameObject avatarRoot)
        {
            var uniqueMaterials = new HashSet<Material>();
            int skippedEditorOnlyRenderers = 0;
            foreach (Renderer r in avatarRoot.GetComponentsInChildren<Renderer>(true))
            {
                if (VrcSerializedHelper.IsEditorOnlyInHierarchy(r.transform, avatarRoot.transform))
                {
                    skippedEditorOnlyRenderers++;
                    continue;
                }
                if (r.sharedMaterials == null) continue;
                foreach (Material m in r.sharedMaterials)
                {
                    if (m != null) uniqueMaterials.Add(m);
                }
            }

            var activeUsageCount = new Dictionary<Texture2D, int>();
            var dormantUsageCount = new Dictionary<Texture2D, int>();
            var allTextures = new HashSet<Texture2D>();

            foreach (Material m in uniqueMaterials)
            {
                Shader shader = m.shader;
                if (shader == null) continue;
                bool isLilToon = shader.name != null &&
                                 shader.name.IndexOf("lilToon", StringComparison.OrdinalIgnoreCase) >= 0;
                try
                {
                    int propCount = ShaderUtil.GetPropertyCount(shader);
                    for (int i = 0; i < propCount; i++)
                    {
                        if (ShaderUtil.GetPropertyType(shader, i) != ShaderUtil.ShaderPropertyType.TexEnv) continue;
                        string propName = ShaderUtil.GetPropertyName(shader, i);
                        Texture tex = m.GetTexture(propName);
                        if (tex is Texture2D tex2d)
                        {
                            allTextures.Add(tex2d);
                            if (isLilToon && IsDormantLilToonSlot(m, propName))
                            {
                                dormantUsageCount.TryGetValue(tex2d, out int dc);
                                dormantUsageCount[tex2d] = dc + 1;
                            }
                            else
                            {
                                activeUsageCount.TryGetValue(tex2d, out int ac);
                                activeUsageCount[tex2d] = ac + 1;
                            }
                        }
                    }
                }
                catch { }
            }

            long activeMem = 0, totalAssignedMem = 0, totalFile = 0;
            int activeTexCount = 0, dormantOnlyCount = 0;
            int compressedCount = 0, uncompressedCount = 0, maxW = 0, maxH = 0;
            var list = new List<Dictionary<string, object>>();

            foreach (Texture2D tex in allTextures)
            {
                activeUsageCount.TryGetValue(tex, out int activeUses);
                dormantUsageCount.TryGetValue(tex, out int dormantUses);
                bool dormantOnly = activeUses == 0 && dormantUses > 0;

                var info = BuildTextureInfo(tex);
                info["usedByMaterialCount"] = activeUses + dormantUses;
                info["activeUsageCount"] = activeUses;
                info["dormantUsageCount"] = dormantUses;
                info["dormantOnly"] = dormantOnly;
                list.Add(info);

                long mem = Convert.ToInt64(info["estimatedMemoryBytes"]);
                long file = Convert.ToInt64(info["assetFileBytes"]);
                totalAssignedMem += mem;
                totalFile += file;
                if (dormantOnly)
                {
                    dormantOnlyCount++;
                }
                else
                {
                    activeTexCount++;
                    activeMem += mem;
                    maxW = Math.Max(maxW, tex.width);
                    maxH = Math.Max(maxH, tex.height);
                }
                if ((bool)info["compressed"]) compressedCount++;
                else uncompressedCount++;
            }

            // Sort active textures first, then largest VRAM consumers first
            list = list
                .OrderBy(i => (bool)i["dormantOnly"] ? 1 : 0)
                .ThenByDescending(i => Convert.ToInt64(i["estimatedMemoryBytes"]))
                .ToList();

            return new Dictionary<string, object>
            {
                { "textureCount", list.Count },
                { "activeTextureCount", activeTexCount },
                { "dormantOnlyTextureCount", dormantOnlyCount },
                { "skippedEditorOnlyRenderers", skippedEditorOnlyRenderers },
                { "compressedTextureCount", compressedCount },
                { "uncompressedTextureCount", uncompressedCount },
                { "totalEstimatedMemoryBytes", activeMem },
                { "totalEstimatedMemoryMB", Math.Round(activeMem / (1024.0 * 1024.0), 2) },
                { "activeEstimatedMemoryBytes", activeMem },
                { "activeEstimatedMemoryMB", Math.Round(activeMem / (1024.0 * 1024.0), 2) },
                { "totalAssignedMemoryBytes", totalAssignedMem },
                { "totalAssignedMemoryMB", Math.Round(totalAssignedMem / (1024.0 * 1024.0), 2) },
                { "totalAssetFileBytes", totalFile },
                { "maxTextureWidth", maxW },
                { "maxTextureHeight", maxH },
                { "textures", list }
            };
        }

        private static bool IsPropertyOff(Material mat, string toggleProp)
        {
            return mat.HasProperty(toggleProp) && mat.GetFloat(toggleProp) < 0.5f;
        }

        private static bool IsDormantLilToonSlot(Material mat, string propName)
        {
            switch (propName)
            {
                case "_DitherTex":
                    return IsPropertyOff(mat, "_UseDither");

                case "_Main2ndTex":
                case "_Main2ndBlendMask":
                case "_Main2ndDissolveMask":
                case "_Main2ndDissolveNoiseMask":
                    return IsPropertyOff(mat, "_UseMain2ndTex");

                case "_Main3rdTex":
                case "_Main3rdBlendMask":
                case "_Main3rdDissolveMask":
                case "_Main3rdDissolveNoiseMask":
                    return IsPropertyOff(mat, "_UseMain3rdTex");

                case "_AlphaMask":
                    return IsPropertyOff(mat, "_AlphaMaskMode");

                case "_BumpMap":
                    return IsPropertyOff(mat, "_UseBumpMap");

                case "_Bump2ndMap":
                case "_Bump2ndScaleMask":
                    return IsPropertyOff(mat, "_UseBump2ndMap");

                case "_AnisotropyTangentMap":
                case "_AnisotropyScaleMask":
                case "_AnisotropyShiftNoiseMask":
                    return IsPropertyOff(mat, "_UseAnisotropy");

                case "_BacklightColorTex":
                    return IsPropertyOff(mat, "_UseBacklight");

                case "_ShadowStrengthMask":
                case "_ShadowBorderMask":
                case "_ShadowBlurMask":
                case "_ShadowColorTex":
                case "_Shadow2ndColorTex":
                case "_Shadow3rdColorTex":
                    return IsPropertyOff(mat, "_UseShadow");

                case "_RimShadeMask":
                    return IsPropertyOff(mat, "_UseRimShade");

                case "_SmoothnessTex":
                case "_MetallicGlossMap":
                case "_ReflectionColorTex":
                case "_ReflectionCubeTex":
                    return IsPropertyOff(mat, "_UseReflection");

                case "_MatCapTex":
                case "_MatCapBlendMask":
                    return IsPropertyOff(mat, "_UseMatCap");
                case "_MatCapBumpMap":
                    return IsPropertyOff(mat, "_UseMatCap") || IsPropertyOff(mat, "_MatCapCustomNormal");

                case "_MatCap2ndTex":
                case "_MatCap2ndBlendMask":
                    return IsPropertyOff(mat, "_UseMatCap2nd");
                case "_MatCap2ndBumpMap":
                    return IsPropertyOff(mat, "_UseMatCap2nd") || IsPropertyOff(mat, "_MatCap2ndCustomNormal");

                case "_RimColorTex":
                    return IsPropertyOff(mat, "_UseRim");

                case "_GlitterColorTex":
                    return IsPropertyOff(mat, "_UseGlitter");
                case "_GlitterShapeTex":
                    return IsPropertyOff(mat, "_UseGlitter") || IsPropertyOff(mat, "_GlitterApplyShape");

                case "_EmissionMap":
                case "_EmissionBlendMask":
                    return IsPropertyOff(mat, "_UseEmission");
                case "_EmissionGradTex":
                    return IsPropertyOff(mat, "_UseEmission") || IsPropertyOff(mat, "_EmissionUseGrad");

                case "_Emission2ndMap":
                case "_Emission2ndBlendMask":
                    return IsPropertyOff(mat, "_UseEmission2nd");
                case "_Emission2ndGradTex":
                    return IsPropertyOff(mat, "_UseEmission2nd") || IsPropertyOff(mat, "_Emission2ndUseGrad");

                case "_ParallaxMap":
                    return IsPropertyOff(mat, "_UseParallax");

                case "_AudioLinkMask":
                case "_AudioLinkLocalMap":
                    return IsPropertyOff(mat, "_UseAudioLink");

                default:
                    return false;
            }
        }

        private static Dictionary<string, object> BuildTextureInfo(Texture2D tex)
        {
            string path = AssetDatabase.GetAssetPath(tex);
            long memBytes = GetTextureMemorySize(tex);
            long fileBytes = 0;
            if (!string.IsNullOrEmpty(path))
            {
                try
                {
                    string abs = Path.GetFullPath(path);
                    if (File.Exists(abs)) fileBytes = new FileInfo(abs).Length;
                }
                catch { }
            }

            var info = new Dictionary<string, object>
            {
                { "name", tex.name },
                { "path", string.IsNullOrEmpty(path) ? null : path },
                { "width", tex.width },
                { "height", tex.height },
                { "format", tex.format.ToString() },
                { "compressed", IsCompressedFormat(tex.format) },
                { "mipmapCount", tex.mipmapCount },
                { "estimatedMemoryBytes", memBytes },
                { "assetFileBytes", fileBytes }
            };

            if (!string.IsNullOrEmpty(path) && AssetImporter.GetAtPath(path) is TextureImporter importer)
            {
                info["textureType"] = importer.textureType.ToString();
                info["sRGB"] = importer.sRGBTexture;
                info["isReadable"] = importer.isReadable;
                info["mipmapEnabled"] = importer.mipmapEnabled;
                info["crunchedCompression"] = importer.crunchedCompression;
                info["maxTextureSize"] = importer.maxTextureSize;
                try
                {
                    string platform = EditorUserBuildSettings.activeBuildTarget == BuildTarget.Android
                        ? "Android"
                        : (EditorUserBuildSettings.activeBuildTarget == BuildTarget.iOS ? "iPhone" : "Standalone");
                    TextureImporterPlatformSettings ps = importer.GetPlatformTextureSettings(platform);
                    info["platform"] = platform;
                    info["platformOverridden"] = ps.overridden;
                    info["platformFormat"] = ps.format.ToString();
                }
                catch { }
            }

            return info;
        }

        private static bool IsCompressedFormat(TextureFormat format)
        {
            string name = format.ToString();
            return name.IndexOf("DXT", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("BC", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("PVRTC", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("ETC", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("EAC", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("ASTC", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Crunched", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static long GetTextureMemorySize(Texture2D tex)
        {
            try
            {
                Type utilType = VrcSerializedHelper.FindType("UnityEditor.TextureUtil");
                if (utilType != null)
                {
                    MethodInfo method = utilType.GetMethod("GetStorageMemorySizeLong", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                        ?? utilType.GetMethod("GetStorageMemorySize", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                    if (method != null)
                    {
                        object val = method.Invoke(null, new object[] { tex });
                        if (val is long l) return l;
                        if (val is int i) return i;
                    }
                }
            }
            catch { }
            return (long)tex.width * tex.height * 4;
        }

        // ==================================================================
        // Installed Packages & Plugin Summaries
        // ==================================================================

        public static Dictionary<string, object> GetInstalledPackages()
        {
            string[] patterns =
            {
                "vrchat", "vrc", "modular-avatar", "nadena", "ndmf",
                "vrcfury", "fury", "avatar-optimizer", "anatawa",
                "poiyomi", "liltoon", "dynamic-bone", "gesture"
            };

            var upm = new List<Dictionary<string, object>>();
            try
            {
                foreach (UnityEditor.PackageManager.PackageInfo p in UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages())
                {
                    string haystack = $"{p.name} {p.displayName}";
                    if (patterns.Any(pat => haystack.IndexOf(pat, StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        upm.Add(new Dictionary<string, object>
                        {
                            { "name", p.name },
                            { "version", p.version },
                            { "displayName", p.displayName },
                            { "source", p.source.ToString() }
                        });
                    }
                }
            }
            catch { }

            var assetsFolders = new List<string>();
            try
            {
                foreach (string dir in Directory.GetDirectories(Application.dataPath))
                {
                    string folder = Path.GetFileName(dir);
                    if (patterns.Any(pat => folder.IndexOf(pat, StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        assetsFolders.Add($"Assets/{folder}");
                    }
                }
            }
            catch { }

            return new Dictionary<string, object>
            {
                { "vrchatSdkInstalled", IsAvatarSdkInstalled },
                { "packages", upm },
                { "assetFolders", assetsFolders }
            };
        }

        private static Dictionary<string, object> CollectPluginsSummary(GameObject avatarRoot)
        {
            return new Dictionary<string, object>
            {
                { "modularAvatar", ModularAvatarHelper.SummarizeOnAvatar(avatarRoot) },
                { "vrcFury", VrcFuryHelper.SummarizeOnAvatar(avatarRoot) }
            };
        }

        // ==================================================================
        // Backup (Undo-safe)
        // ==================================================================

        public static Dictionary<string, object> BackupAvatar(string target = null)
        {
            Scene scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded)
                throw new InvalidOperationException("No active loaded scene.");

            GameObject sourceRoot;
            var ignoredBackups = new List<string>();

            if (!string.IsNullOrWhiteSpace(target))
            {
                sourceRoot = VrcSerializedHelper.FindInActiveScene(target, includeInactive: true);
            }
            else
            {
                var displayed = new List<GameObject>();
                foreach (GameObject root in scene.GetRootGameObjects())
                {
                    if (FindAvatarDescriptorOrNull(root) == null) continue;
                    if (root.activeSelf) displayed.Add(root);
                    else ignoredBackups.Add(VrcSerializedHelper.GetGameObjectPath(root));
                }

                if (displayed.Count == 0)
                    throw new InvalidOperationException("No active avatar found in the scene to back up.");
                if (displayed.Count > 1)
                    throw new InvalidOperationException($"Multiple active avatars found ({displayed.Count}): {string.Join(", ", displayed.Select(g => g.name))}. Pass 'target' explicitly.");

                sourceRoot = displayed[0];
            }

            string timestamp = DateTime.Now.ToString("yyyyMMddHHmmss");
            GameObject backup = UnityEngine.Object.Instantiate(sourceRoot, sourceRoot.transform.parent, false);
            backup.name = $"{sourceRoot.name}({timestamp})";
            backup.SetActive(false);
            Undo.RegisterCreatedObjectUndo(backup, "UnityMCP Backup Avatar");
            EditorSceneManager.MarkSceneDirty(scene);
            EditorUtility.SetDirty(backup);

            return new Dictionary<string, object>
            {
                { "source", VrcSerializedHelper.GetGameObjectPath(sourceRoot) },
                { "backup", VrcSerializedHelper.GetGameObjectPath(backup) },
                { "backupInstanceId", backup.GetInstanceID() },
                { "timestamp", timestamp },
                { "ignoredHiddenBackups", ignoredBackups }
            };
        }

        // ==================================================================
        // Expressions Menu CRUD & Recursive Dump
        // ==================================================================

        public static List<Dictionary<string, object>> ListMenus(string search = null, int limit = 100)
        {
            if (MenuType == null) throw new InvalidOperationException("VRChat SDK3 (VRCExpressionsMenu) not installed.");
            return FindAssetsByTypeName("VRCExpressionsMenu", search, limit);
        }

        public static Dictionary<string, object> CreateMenu(string path, string name = null)
        {
            if (MenuType == null) throw new InvalidOperationException("VRChat SDK3 (VRCExpressionsMenu) not installed.");
            string fullPath = BuildAssetPath(path, name, "Menu");
            ScriptableObject menu = CreateSdkAsset("VRCExpressionsMenu", MenuType);
            menu.name = Path.GetFileNameWithoutExtension(fullPath);
            AssetDatabase.CreateAsset(menu, fullPath);
            AssetDatabase.SaveAssets();
            return new Dictionary<string, object> { { "path", fullPath }, { "name", menu.name } };
        }

        public static Dictionary<string, object> CopyMenu(string sourcePath, string targetPath)
        {
            LoadMenuAsset(sourcePath);
            return CopyAssetChecked(sourcePath, targetPath);
        }

        public static Dictionary<string, object> SetMenuControl(
            string menuPath,
            string action,
            int index = -1,
            IDictionary<string, object> control = null)
        {
            UnityEngine.Object menu = LoadMenuAsset(menuPath);
            Undo.RecordObject(menu, "UnityMCP SetMenuControl");
            var so = new SerializedObject(menu);
            so.Update();
            SerializedProperty controls = VrcSerializedHelper.FindTopLevelProperty(so, "controls");
            string act = (action ?? "").Trim().ToLowerInvariant();

            switch (act)
            {
                case "add":
                    if (control == null || !control.ContainsKey("name"))
                        throw new ArgumentException("Adding a control requires control[\"name\"].");
                    controls.InsertArrayElementAtIndex(controls.arraySize);
                    SerializedProperty addedControl = controls.GetArrayElementAtIndex(controls.arraySize - 1);
                    ResetMenuControlElement(addedControl);
                    ApplyControlFields(addedControl, control);
                    break;
                case "update":
                    {
                        string nameKey = control != null && control.TryGetValue("name", out object n) ? VrcSerializedHelper.ToText(n) : null;
                        int idx = ResolveArrayIndex(controls, index, "name", nameKey, "control");
                        ApplyControlFields(controls.GetArrayElementAtIndex(idx), control);
                        break;
                    }
                case "remove":
                    {
                        string nameKey = control != null && control.TryGetValue("name", out object n) ? VrcSerializedHelper.ToText(n) : null;
                        int idx = ResolveArrayIndex(controls, index, "name", nameKey, "control");
                        controls.DeleteArrayElementAtIndex(idx);
                        break;
                    }
                default:
                    throw new ArgumentException($"Invalid action '{action}' (expected add, update, or remove).");
            }

            so.ApplyModifiedProperties();
            EditorUtility.SetDirty(menu);
            AssetDatabase.SaveAssets();
            return DumpMenuAsset(menu, false, 0, new HashSet<UnityEngine.Object>());
        }

        public static Dictionary<string, object> BindMenuAndParameters(
            string avatarTarget,
            string menuPath = null,
            string parametersPath = null)
        {
            if (string.IsNullOrEmpty(menuPath) && string.IsNullOrEmpty(parametersPath))
                throw new ArgumentException("Provide menuPath and/or parametersPath.");

            using (VrcSerializedHelper.TargetContext context = VrcSerializedHelper.ResolveTarget(avatarTarget, includeInactive: true))
            {
                Component descriptor = FindAvatarDescriptor(context.Root);
                Undo.RecordObject(descriptor, "UnityMCP BindMenuAndParameters");
                var so = new SerializedObject(descriptor);
                so.Update();
                var result = new Dictionary<string, object> { { "avatar", descriptor.gameObject.name } };

                if (!string.IsNullOrEmpty(menuPath))
                {
                    SerializedProperty prop = VrcSerializedHelper.FindTopLevelProperty(so, "expressionsMenu");
                    prop.objectReferenceValue = LoadMenuAsset(menuPath);
                    result["menuPath"] = menuPath;
                }
                if (!string.IsNullOrEmpty(parametersPath))
                {
                    SerializedProperty prop = VrcSerializedHelper.FindTopLevelProperty(so, "expressionParameters");
                    prop.objectReferenceValue = LoadParametersAsset(parametersPath);
                    result["parametersPath"] = parametersPath;
                }

                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(descriptor);
                context.MarkDirty();
                context.SaveIfNeeded();
                result["saved"] = true;
                return result;
            }
        }

        public static Dictionary<string, object> DumpMenuAsset(
            UnityEngine.Object menu,
            bool recursive,
            int maxDepth,
            HashSet<UnityEngine.Object> activeStack)
        {
            return DumpMenuAssetInternal(menu, recursive, maxDepth, activeStack ?? new HashSet<UnityEngine.Object>(), new[] { 200 });
        }

        private static Dictionary<string, object> DumpMenuAssetInternal(
            UnityEngine.Object menu,
            bool recursive,
            int maxDepth,
            HashSet<UnityEngine.Object> activeStack,
            int[] remainingExpansions)
        {
            var result = new Dictionary<string, object>
            {
                { "name", menu.name },
                { "path", AssetDatabase.GetAssetPath(menu) }
            };

            if (!activeStack.Add(menu))
            {
                result["cycleDetected"] = true;
                return result;
            }

            try
            {
                var so = new SerializedObject(menu);
                SerializedProperty controls = VrcSerializedHelper.TryFindTopLevelProperty(so, "controls");
                if (controls == null)
                {
                    result["error"] = "No 'controls' property found.";
                    return result;
                }

                var controlList = new List<Dictionary<string, object>>();
                for (int i = 0; i < controls.arraySize; i++)
                {
                    SerializedProperty elem = controls.GetArrayElementAtIndex(i);
                    var c = new Dictionary<string, object> { { "index", i } };

                    c["name"] = VrcSerializedHelper.TryFindRelativeProperty(elem, "name")?.stringValue;
                    c["type"] = VrcSerializedHelper.GetEnumName(VrcSerializedHelper.TryFindRelativeProperty(elem, "type"));

                    SerializedProperty paramProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "parameter");
                    if (paramProp != null)
                    {
                        c["parameter"] = VrcSerializedHelper.TryFindRelativeProperty(paramProp, "name")?.stringValue;
                    }

                    SerializedProperty valProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "value");
                    if (valProp != null) c["value"] = valProp.floatValue;

                    SerializedProperty subMenuProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "subMenu");
                    if (subMenuProp != null && subMenuProp.objectReferenceValue != null)
                    {
                        UnityEngine.Object sub = subMenuProp.objectReferenceValue;
                        c["subMenuPath"] = AssetDatabase.GetAssetPath(sub);
                        if (recursive && maxDepth > 0)
                        {
                            if (remainingExpansions[0] > 0)
                            {
                                remainingExpansions[0]--;
                                c["subMenu"] = DumpMenuAssetInternal(sub, true, maxDepth - 1, activeStack, remainingExpansions);
                            }
                            else
                            {
                                c["subMenuTruncated"] = true;
                            }
                        }
                    }

                    SerializedProperty subParams = VrcSerializedHelper.TryFindRelativeProperty(elem, "subParameters");
                    if (subParams != null && subParams.arraySize > 0)
                    {
                        var spList = new List<string>();
                        for (int j = 0; j < subParams.arraySize; j++)
                        {
                            spList.Add(VrcSerializedHelper.TryFindRelativeProperty(subParams.GetArrayElementAtIndex(j), "name")?.stringValue);
                        }
                        c["subParameters"] = spList;
                    }

                    controlList.Add(c);
                }

                result["controlCount"] = controlList.Count;
                result["controls"] = controlList;
                return result;
            }
            finally
            {
                // Backtrack so shared submenus in a DAG are expanded again rather than falsely flagged as cycles.
                activeStack.Remove(menu);
            }
        }

        // Unity's InsertArrayElementAtIndex clones the previous element in non-empty arrays.
        // Reset every field explicitly so a Toggle added after a SubMenu doesn't inherit subMenu/icon/etc.
        private static void ResetMenuControlElement(SerializedProperty elem)
        {
            SerializedProperty nameProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "name");
            if (nameProp != null) nameProp.stringValue = "";

            SerializedProperty iconProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "icon");
            if (iconProp != null) iconProp.objectReferenceValue = null;

            SerializedProperty typeProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "type");
            if (typeProp != null && typeProp.propertyType == SerializedPropertyType.Enum)
                VrcSerializedHelper.SetEnumByName(typeProp, "Button");

            SerializedProperty paramProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "parameter");
            if (paramProp != null)
            {
                SerializedProperty pName = VrcSerializedHelper.TryFindRelativeProperty(paramProp, "name");
                if (pName != null) pName.stringValue = "";
            }

            SerializedProperty valProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "value");
            if (valProp != null) valProp.floatValue = 1f;

            SerializedProperty subMenuProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "subMenu");
            if (subMenuProp != null) subMenuProp.objectReferenceValue = null;

            SerializedProperty subParamsProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "subParameters");
            if (subParamsProp != null && subParamsProp.isArray) subParamsProp.ClearArray();

            SerializedProperty labelsProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "labels");
            if (labelsProp != null && labelsProp.isArray) labelsProp.ClearArray();
        }

        private static void ApplyControlFields(SerializedProperty elem, IDictionary<string, object> ctrl)
        {
            if (ctrl == null) throw new ArgumentNullException(nameof(ctrl));
            foreach (KeyValuePair<string, object> kv in ctrl)
            {
                switch (kv.Key.ToLowerInvariant())
                {
                    case "name":
                        VrcSerializedHelper.FindRelativeProperty(elem, "name").stringValue = VrcSerializedHelper.ToText(kv.Value) ?? "";
                        break;
                    case "type":
                        VrcSerializedHelper.SetEnumByName(VrcSerializedHelper.FindRelativeProperty(elem, "type"), VrcSerializedHelper.ToText(kv.Value));
                        break;
                    case "parameter":
                        {
                            SerializedProperty paramProp = VrcSerializedHelper.FindRelativeProperty(elem, "parameter");
                            VrcSerializedHelper.FindRelativeProperty(paramProp, "name").stringValue = VrcSerializedHelper.ToText(kv.Value) ?? "";
                            break;
                        }
                    case "value":
                        VrcSerializedHelper.FindRelativeProperty(elem, "value").floatValue = (float)VrcSerializedHelper.ToDouble(kv.Value);
                        break;
                    case "icon":
                    case "iconpath":
                        {
                            SerializedProperty icon = VrcSerializedHelper.FindRelativeProperty(elem, "icon");
                            icon.objectReferenceValue = kv.Value == null ? null : AssetDatabase.LoadAssetAtPath<Texture2D>(VrcSerializedHelper.ToText(kv.Value));
                            break;
                        }
                    case "submenu":
                    case "submenupath":
                        {
                            SerializedProperty sub = VrcSerializedHelper.FindRelativeProperty(elem, "subMenu");
                            sub.objectReferenceValue = kv.Value == null ? null : LoadMenuAsset(VrcSerializedHelper.ToText(kv.Value));
                            break;
                        }
                    default:
                        throw new ArgumentException($"Unknown menu control field '{kv.Key}'.");
                }
            }
        }

        // ==================================================================
        // Expression Parameters CRUD & 256-Bit Budget
        // ==================================================================

        public static List<Dictionary<string, object>> ListParameters(string search = null, int limit = 100)
        {
            if (ParametersType == null) throw new InvalidOperationException("VRChat SDK3 (VRCExpressionParameters) not installed.");
            return FindAssetsByTypeName("VRCExpressionParameters", search, limit);
        }

        public static Dictionary<string, object> CreateParameters(string path, string name = null)
        {
            if (ParametersType == null) throw new InvalidOperationException("VRChat SDK3 (VRCExpressionParameters) not installed.");
            string fullPath = BuildAssetPath(path, name, "Parameters");
            ScriptableObject asset = CreateSdkAsset("VRCExpressionParameters", ParametersType);
            asset.name = Path.GetFileNameWithoutExtension(fullPath);
            AssetDatabase.CreateAsset(asset, fullPath);
            AssetDatabase.SaveAssets();
            return new Dictionary<string, object> { { "path", fullPath }, { "name", asset.name } };
        }

        public static Dictionary<string, object> CopyParameters(string sourcePath, string targetPath)
        {
            LoadParametersAsset(sourcePath);
            return CopyAssetChecked(sourcePath, targetPath);
        }

        public static Dictionary<string, object> SetParameter(
            string parametersPath,
            string action,
            string name = null,
            int index = -1,
            IDictionary<string, object> parameter = null)
        {
            UnityEngine.Object asset = LoadParametersAsset(parametersPath);
            Undo.RecordObject(asset, "UnityMCP SetParameter");
            var so = new SerializedObject(asset);
            so.Update();
            SerializedProperty parameters = VrcSerializedHelper.FindTopLevelProperty(so, "parameters");
            string act = (action ?? "").Trim().ToLowerInvariant();

            switch (act)
            {
                case "add":
                    if (parameter == null || !parameter.ContainsKey("name"))
                        throw new ArgumentException("Adding a parameter requires parameter[\"name\"].");
                    parameters.InsertArrayElementAtIndex(parameters.arraySize);
                    SerializedProperty addedParam = parameters.GetArrayElementAtIndex(parameters.arraySize - 1);
                    ResetExpressionParameterElement(addedParam);
                    ApplyParameterFields(addedParam, parameter);
                    break;
                case "update":
                    {
                        int idx = ResolveArrayIndex(parameters, index, "name", name, "parameter");
                        ApplyParameterFields(parameters.GetArrayElementAtIndex(idx), parameter);
                        break;
                    }
                case "remove":
                    {
                        int idx = ResolveArrayIndex(parameters, index, "name", name, "parameter");
                        parameters.DeleteArrayElementAtIndex(idx);
                        break;
                    }
                default:
                    throw new ArgumentException($"Invalid action '{action}' (expected add, update, or remove).");
            }

            so.ApplyModifiedProperties();
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
            return DumpParametersAsset(asset);
        }

        public static int BitCostForType(string valueType, bool networkSynced = true)
        {
            if (!networkSynced || string.IsNullOrEmpty(valueType)) return 0;
            switch (valueType.Trim().ToLowerInvariant())
            {
                case "bool": return 1;
                case "int":
                case "float": return 8;
                default: return 0;
            }
        }

        public static Dictionary<string, object> DumpParametersAsset(UnityEngine.Object asset)
        {
            var result = new Dictionary<string, object>
            {
                { "name", asset.name },
                { "path", AssetDatabase.GetAssetPath(asset) }
            };

            var so = new SerializedObject(asset);
            SerializedProperty parameters = VrcSerializedHelper.TryFindTopLevelProperty(so, "parameters");
            if (parameters == null)
            {
                result["error"] = "No 'parameters' property found.";
                return result;
            }

            var list = new List<Dictionary<string, object>>();
            int bitsUsed = 0;

            for (int i = 0; i < parameters.arraySize; i++)
            {
                SerializedProperty elem = parameters.GetArrayElementAtIndex(i);
                string pName = VrcSerializedHelper.TryFindRelativeProperty(elem, "name")?.stringValue;
                string vType = VrcSerializedHelper.GetEnumName(VrcSerializedHelper.TryFindRelativeProperty(elem, "valueType"));
                float defVal = VrcSerializedHelper.TryFindRelativeProperty(elem, "defaultValue")?.floatValue ?? 0f;
                bool saved = VrcSerializedHelper.TryFindRelativeProperty(elem, "saved")?.boolValue ?? false;
                SerializedProperty syncedProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "networkSynced");
                bool synced = syncedProp == null || syncedProp.boolValue;
                int bits = BitCostForType(vType, synced);
                bitsUsed += bits;

                list.Add(new Dictionary<string, object>
                {
                    { "index", i },
                    { "name", pName },
                    { "valueType", vType },
                    { "defaultValue", defVal },
                    { "saved", saved },
                    { "networkSynced", synced },
                    { "bitCost", bits }
                });
            }

            result["parameterCount"] = list.Count;
            result["syncedBitsUsed"] = bitsUsed;
            result["maxSyncedBits"] = MaxSyncedParameterBits;
            result["remainingBits"] = MaxSyncedParameterBits - bitsUsed;
            result["exceedsLimit"] = bitsUsed > MaxSyncedParameterBits;
            result["parameters"] = list;
            return result;
        }

        // Unity's InsertArrayElementAtIndex clones the previous element in non-empty arrays.
        private static void ResetExpressionParameterElement(SerializedProperty elem)
        {
            SerializedProperty nameProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "name");
            if (nameProp != null) nameProp.stringValue = "";

            SerializedProperty typeProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "valueType");
            if (typeProp != null && typeProp.propertyType == SerializedPropertyType.Enum)
                VrcSerializedHelper.SetEnumByName(typeProp, "Int");

            SerializedProperty defProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "defaultValue");
            if (defProp != null) defProp.floatValue = 0f;

            SerializedProperty savedProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "saved");
            if (savedProp != null) savedProp.boolValue = true;

            SerializedProperty syncedProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "networkSynced");
            if (syncedProp != null) syncedProp.boolValue = true;
        }

        private static void ApplyParameterFields(SerializedProperty elem, IDictionary<string, object> param)
        {
            if (param == null) throw new ArgumentNullException(nameof(param));
            foreach (KeyValuePair<string, object> kv in param)
            {
                switch (kv.Key.ToLowerInvariant())
                {
                    case "name":
                        VrcSerializedHelper.FindRelativeProperty(elem, "name").stringValue = VrcSerializedHelper.ToText(kv.Value) ?? "";
                        break;
                    case "valuetype":
                    case "type":
                        VrcSerializedHelper.SetEnumByName(VrcSerializedHelper.FindRelativeProperty(elem, "valueType"), VrcSerializedHelper.ToText(kv.Value));
                        break;
                    case "defaultvalue":
                    case "default":
                        VrcSerializedHelper.FindRelativeProperty(elem, "defaultValue").floatValue = (float)VrcSerializedHelper.ToDouble(kv.Value);
                        break;
                    case "saved":
                        VrcSerializedHelper.FindRelativeProperty(elem, "saved").boolValue = VrcSerializedHelper.ToBool(kv.Value);
                        break;
                    case "networksynced":
                        {
                            SerializedProperty sp = VrcSerializedHelper.TryFindRelativeProperty(elem, "networkSynced");
                            if (sp != null) sp.boolValue = VrcSerializedHelper.ToBool(kv.Value);
                            break;
                        }
                    default:
                        throw new ArgumentException($"Unknown parameter field '{kv.Key}'.");
                }
            }
        }

        // ==================================================================
        // Internal Asset Helpers
        // ==================================================================

        public static UnityEngine.Object LoadMenuAsset(string path)
        {
            UnityEngine.Object asset = AssetDatabase.LoadMainAssetAtPath(path);
            if (asset == null) throw new InvalidOperationException($"Menu asset not found: '{path}'.");
            if (asset.GetType().FullName.IndexOf("ExpressionsMenu", StringComparison.OrdinalIgnoreCase) < 0)
                throw new InvalidOperationException($"Asset '{path}' is {asset.GetType().FullName}, not VRCExpressionsMenu.");
            return asset;
        }

        public static UnityEngine.Object LoadParametersAsset(string path)
        {
            UnityEngine.Object asset = AssetDatabase.LoadMainAssetAtPath(path);
            if (asset == null) throw new InvalidOperationException($"Parameters asset not found: '{path}'.");
            if (asset.GetType().FullName.IndexOf("ExpressionParameters", StringComparison.OrdinalIgnoreCase) < 0)
                throw new InvalidOperationException($"Asset '{path}' is {asset.GetType().FullName}, not VRCExpressionParameters.");
            return asset;
        }

        private static List<Dictionary<string, object>> FindAssetsByTypeName(string className, string search, int limit)
        {
            var items = new List<Dictionary<string, object>>();
            string filter = "t:" + className + (string.IsNullOrEmpty(search) ? "" : " " + search);
            string[] guids = AssetDatabase.FindAssets(filter);
            for (int i = 0; i < guids.Length && items.Count < limit; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                UnityEngine.Object asset = AssetDatabase.LoadMainAssetAtPath(path);
                if (asset != null)
                {
                    items.Add(new Dictionary<string, object>
                    {
                        { "name", asset.name },
                        { "path", path },
                        { "guid", guids[i] }
                    });
                }
            }
            return items;
        }

        private static ScriptableObject CreateSdkAsset(string className, Type fallbackType)
        {
            try
            {
                ScriptableObject created = ScriptableObject.CreateInstance(className);
                if (created != null) return created;
            }
            catch { }
            return fallbackType != null ? ScriptableObject.CreateInstance(fallbackType) : null;
        }

        private static string BuildAssetPath(string path, string name, string defaultName)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("path cannot be empty.");
            string normalized = path.Replace('\\', '/');
            if (normalized.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
            {
                if (!normalized.StartsWith("Assets/", StringComparison.Ordinal))
                    throw new ArgumentException($"path must be under Assets/: '{normalized}'.");
                int slash = normalized.LastIndexOf('/');
                if (slash > 0) VrcSerializedHelper.EnsureFolder(normalized.Substring(0, slash));
                return normalized;
            }
            string folder = VrcSerializedHelper.EnsureFolder(normalized);
            return $"{folder}/{(string.IsNullOrWhiteSpace(name) ? defaultName : name)}.asset";
        }

        private static Dictionary<string, object> CopyAssetChecked(string sourcePath, string targetPath)
        {
            int slash = targetPath.Replace('\\', '/').LastIndexOf('/');
            if (slash > 0) VrcSerializedHelper.EnsureFolder(targetPath.Replace('\\', '/').Substring(0, slash));
            string unique = AssetDatabase.GenerateUniqueAssetPath(targetPath);
            if (!AssetDatabase.CopyAsset(sourcePath, unique))
                throw new InvalidOperationException($"Failed to copy '{sourcePath}' to '{unique}'.");
            AssetDatabase.SaveAssets();
            return new Dictionary<string, object> { { "source", sourcePath }, { "target", unique } };
        }

        private static int ResolveArrayIndex(SerializedProperty array, int index, string nameField, string nameValue, string label)
        {
            if (index >= 0)
            {
                if (index >= array.arraySize)
                    throw new ArgumentOutOfRangeException(nameof(index), $"{label} index {index} out of range (size {array.arraySize}).");
                return index;
            }
            if (!string.IsNullOrEmpty(nameValue))
            {
                for (int i = 0; i < array.arraySize; i++)
                {
                    SerializedProperty np = VrcSerializedHelper.TryFindRelativeProperty(array.GetArrayElementAtIndex(i), nameField);
                    if (np != null && np.stringValue.Equals(nameValue, StringComparison.OrdinalIgnoreCase))
                        return i;
                }
                throw new InvalidOperationException($"No {label} named '{nameValue}' found.");
            }
            throw new ArgumentException($"Provide either index or {label} name.");
        }
    }
}
