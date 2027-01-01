// Adapted from vrchat-project-mcp (MIT License) with accurate PC/Android thresholds,
// Avatars 3.0 Playable Layers + Write Defaults checks, 256-bit synced budget tracking,
// and Undo-safe backup. See THIRD_PARTY_NOTICES.md.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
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

        public static bool IsAvatarSdkInstalled => DescriptorType != null;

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

        public static List<Dictionary<string, object>> FindAvatars(
            bool includePrefabAssets = false,
            int limit = 50,
            List<Dictionary<string, object>> skippedPrefabs = null)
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
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[UnityMCP] Skipped prefab '{path}' during avatar scan: {ex.Message}");
                        skippedPrefabs?.Add(new Dictionary<string, object>
                        {
                            { "path", path },
                            { "reason", ex.Message }
                        });
                    }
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
            var found = new List<Component>();
            Type descType = DescriptorType;
            if (descType != null)
            {
                foreach (Component c in root.GetComponentsInChildren(descType, true))
                {
                    if (c != null) found.Add(c);
                }
            }
            Type legacyType = LegacyDescriptorType;
            if (legacyType != null)
            {
                foreach (Component c in root.GetComponentsInChildren(legacyType, true))
                {
                    if (c != null && !found.Contains(c)) found.Add(c);
                }
            }
            if (found.Count == 0) return null;
            if (found.Count > 1)
            {
                var candidates = found.Select(c => $"'{VrcSerializedHelper.GetGameObjectPath(c.gameObject)}' (#{c.gameObject.GetInstanceID()})");
                throw new InvalidOperationException(
                    $"Multiple avatar descriptors ({found.Count}) found under '{root.name}'. Target a specific avatar directly. Candidates: {string.Join(", ", candidates)}.");
            }
            return found[0];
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
                var skippedPrefabs = new List<Dictionary<string, object>>();
                var found = FindAvatars(includePrefabAvatars, 50, skippedPrefabs);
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
                    var resp = new Dictionary<string, object>
                    {
                        { "error", activeSceneAvatars.Count == 0
                            ? "No active avatar found in the scene. Pass 'target' explicitly (e.g. name, path, #instanceId, or Assets/...prefab)."
                            : $"Multiple active avatars ({activeSceneAvatars.Count}) found in the scene. Pass 'target' to choose one." },
                        { "avatars", found }
                    };
                    if (skippedPrefabs.Count > 0)
                        resp["skippedPrefabs"] = skippedPrefabs;
                    return resp;
                }
            }

            using (VrcSerializedHelper.TargetContext context = VrcSerializedHelper.ResolveTarget(resolvedTarget, includeInactive: true))
            {
                Component descriptor = FindAvatarDescriptor(context.Root);
                GameObject avatarRoot = descriptor.gameObject;
                var descSo = new SerializedObject(descriptor);

                string inspectionMode = context.IsPrefabAsset
                    ? "PrefabAsset"
                    : (EditorApplication.isPlaying ? "PlayMode" : "EditMode");
                string inspectionNote = inspectionMode == "PlayMode"
                    ? "Inspects live Play-mode scene state."
                    : (inspectionMode == "PrefabAsset"
                        ? "Inspects Prefab asset state prior to NDMF, Modular Avatar, VRCFury, and Avatar Optimizer build passes."
                        : "Inspects Edit-mode scene state prior to NDMF, Modular Avatar, VRCFury, and Avatar Optimizer build passes.");

                SerializedProperty customExprProp = VrcSerializedHelper.TryFindTopLevelProperty(descSo, "customExpressions");
                bool customExpressions = customExprProp == null || customExprProp.boolValue;

                var result = new Dictionary<string, object>
                {
                    { "name", avatarRoot.name },
                    { "path", context.IsPrefabAsset ? context.PrefabPath : VrcSerializedHelper.GetGameObjectPath(avatarRoot) },
                    { "instanceId", context.IsPrefabAsset ? (object)null : avatarRoot.GetInstanceID() },
                    { "isPrefabAsset", context.IsPrefabAsset },
                    { "descriptorType", descriptor.GetType().FullName },
                    { "customExpressions", customExpressions },
                    { "inspectionMode", inspectionMode },
                    { "inspectionNote", inspectionNote },
                    { "installedPackages", GetInstalledPackages() }
                };
                if (context.IsPrefabAsset)
                {
                    result["prefabAssetPath"] = context.PrefabPath;
                    result["relativeChildPath"] = VrcSerializedHelper.GetRelativePath(context.Root, avatarRoot);
                }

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
                    Dictionary<string, object> menuReport = menuAsset != null
                        ? DumpMenuAsset(menuAsset, true, Math.Max(0, menuDepth), new HashSet<UnityEngine.Object>())
                        : new Dictionary<string, object> { { "assigned", false } };
                    if (!customExpressions)
                    {
                        menuReport["inactiveBecauseCustomExpressionsDisabled"] = true;
                        menuReport["warning"] = "VRCAvatarDescriptor.customExpressions is false; this Expressions Menu is ignored until customExpressions is enabled.";
                    }
                    result["expressionsMenu"] = menuReport;
                }

                // Expression Parameters + 256-bit synced budget
                if (includeParameters)
                {
                    SerializedProperty paramsProp = VrcSerializedHelper.TryFindTopLevelProperty(descSo, "expressionParameters");
                    UnityEngine.Object paramsAsset = paramsProp != null ? paramsProp.objectReferenceValue : null;
                    Dictionary<string, object> paramsReport = paramsAsset != null
                        ? DumpParametersAsset(paramsAsset)
                        : new Dictionary<string, object> { { "assigned", false }, { "syncedBitsUsed", 0 }, { "maxSyncedBits", MaxSyncedParameterBits } };
                    if (!customExpressions)
                    {
                        paramsReport["inactiveBecauseCustomExpressionsDisabled"] = true;
                        paramsReport["warning"] = "VRCAvatarDescriptor.customExpressions is false; these Expression Parameters are ignored until customExpressions is enabled.";
                    }
                    result["expressionParameters"] = paramsReport;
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
                bool vrcFuryPresent = false;
                if (includePlugins)
                {
                    var pluginsSummary = CollectPluginsSummary(avatarRoot);
                    result["plugins"] = pluginsSummary;
                    if (pluginsSummary.TryGetValue("vrcFury", out object vfObj) &&
                        vfObj is Dictionary<string, object> vfDict &&
                        vfDict.TryGetValue("present", out object pObj) &&
                        pObj is bool pb)
                    {
                        vrcFuryPresent = pb;
                    }
                }
                else
                {
                    vrcFuryPresent = HasNonEditorOnlyVrcFury(avatarRoot);
                }

                // Cross-source deduplicated synced parameter budget summary
                if (includeParameters)
                {
                    SerializedProperty paramsProp = VrcSerializedHelper.TryFindTopLevelProperty(descSo, "expressionParameters");
                    UnityEngine.Object paramsAsset = paramsProp != null ? paramsProp.objectReferenceValue : null;
                    result["syncedParameterBudgetSummary"] = BuildCombinedSyncedBudget(avatarRoot, paramsAsset, vrcFuryPresent);
                }

                return result;
            }
        }

        private static bool HasNonEditorOnlyVrcFury(GameObject avatarRoot)
        {
            if (avatarRoot == null) return false;
            foreach (Component comp in avatarRoot.GetComponentsInChildren<Component>(true))
            {
                if (comp == null) continue;
                string fullName = comp.GetType().FullName ?? comp.GetType().Name;
                if (fullName.IndexOf("VF.", StringComparison.Ordinal) == 0 ||
                    fullName.IndexOf("VRCFury", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (!VrcSerializedHelper.IsEditorOnlyInHierarchy(comp.transform, avatarRoot.transform))
                        return true;
                }
            }
            return false;
        }

        private static Dictionary<string, object> BuildCombinedSyncedBudget(
            GameObject avatarRoot,
            UnityEngine.Object paramsAsset,
            bool vrcFuryPresent)
        {
            int baseBits = 0;
            int baseParamCount = 0;
            var manualCombined = new Dictionary<string, int>(StringComparer.Ordinal);

            if (paramsAsset != null)
            {
                var so = new SerializedObject(paramsAsset);
                SerializedProperty parameters = VrcSerializedHelper.TryFindTopLevelProperty(so, "parameters");
                if (parameters != null && parameters.isArray)
                {
                    baseParamCount = parameters.arraySize;
                    for (int i = 0; i < parameters.arraySize; i++)
                    {
                        SerializedProperty elem = parameters.GetArrayElementAtIndex(i);
                        string pName = VrcSerializedHelper.TryFindRelativeProperty(elem, "name")?.stringValue;
                        string vType = VrcSerializedHelper.GetEnumName(VrcSerializedHelper.TryFindRelativeProperty(elem, "valueType"));
                        SerializedProperty syncedProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "networkSynced");
                        bool synced = syncedProp == null || syncedProp.boolValue;
                        int bitWidth = VrcSerializedHelper.TryFindRelativeProperty(elem, "bitWidth")?.intValue ?? 0;
                        int bits = BitCostForType(vType, synced, bitWidth);
                        baseBits += bits;
                        if (bits > 0 && !string.IsNullOrEmpty(pName))
                        {
                            manualCombined[pName] = manualCombined.TryGetValue(pName, out int existing) ? Math.Max(existing, bits) : bits;
                        }
                    }
                }
            }

            var descriptorBudget = new Dictionary<string, object>
            {
                { "parameterCount", baseParamCount },
                { "syncedBitsUsed", baseBits },
                { "maxSyncedBits", MaxSyncedParameterBits },
                { "remainingBits", MaxSyncedParameterBits - baseBits },
                { "exceedsLimit", baseBits > MaxSyncedParameterBits }
            };

            Dictionary<string, int> maBitsByKey = ModularAvatarHelper.CollectSyncedParameterBits(avatarRoot);
            int maParametersDirectBits = 0;
            foreach (KeyValuePair<string, int> kv in maBitsByKey)
            {
                maParametersDirectBits += kv.Value;
                manualCombined[kv.Key] = manualCombined.TryGetValue(kv.Key, out int existing) ? Math.Max(existing, kv.Value) : kv.Value;
            }

            // Query NDMF ParameterInfo.ForUI.GetParametersForObject(avatarRoot, conflictHandler) via reflection.
            // Note: NDMF previews NDMF-registered providers only; VRCFury and other non-NDMF generators are excluded.
            Dictionary<string, object> ndmfPreview = TryQueryNdmfSyncedBudget(avatarRoot, vrcFuryPresent);
            if (ndmfPreview != null)
            {
                int ndmfBits = Convert.ToInt32(ndmfPreview["syncedBitsUsed"]);
                return new Dictionary<string, object>
                {
                    { "source", vrcFuryPresent ? "NDMF_partial_excludes_VRCFury" : "NDMF" },
                    { "descriptor", descriptorBudget },
                    { "ndmfPreview", ndmfPreview },
                    { "vrcFuryPresent", vrcFuryPresent },
                    { "finalBuiltCostKnown", !vrcFuryPresent },
                    { "baseSyncedBits", baseBits },
                    { "maSyncedBitsDeduped", maParametersDirectBits },
                    { "combinedUniqueSyncedBits", ndmfBits },
                    { "maxSyncedBits", MaxSyncedParameterBits },
                    { "remainingBits", MaxSyncedParameterBits - ndmfBits },
                    { "exceedsLimit", ndmfBits > MaxSyncedParameterBits },
                    { "note", vrcFuryPresent
                        ? "ndmfPreview comes from nadena.dev.ndmf.ParameterInfo.ForUI and excludes VRCFury/non-NDMF generators. Final built synced bit cost is unknown without running a processed build."
                        : "ndmfPreview comes from nadena.dev.ndmf.ParameterInfo.ForUI (matches MA Information window, incl. ModularAvatarMenuItem auto-params and registered NDMF providers)." }
                };
            }

            int totalUniqueBits = 0;
            foreach (int b in manualCombined.Values) totalUniqueBits += b;

            return new Dictionary<string, object>
            {
                { "source", "estimate" },
                { "descriptor", descriptorBudget },
                { "ndmfPreview", null },
                { "vrcFuryPresent", vrcFuryPresent },
                { "finalBuiltCostKnown", false },
                { "baseSyncedBits", baseBits },
                { "maSyncedBitsDeduped", maParametersDirectBits },
                { "combinedUniqueSyncedBits", totalUniqueBits },
                { "maxSyncedBits", MaxSyncedParameterBits },
                { "remainingBits", MaxSyncedParameterBits - totalUniqueBits },
                { "exceedsLimit", totalUniqueBits > MaxSyncedParameterBits },
                { "note", "Fallback estimate (NDMF ParameterInfo not installed). Honors numeric bitWidth (2-8) and ancestor ModularAvatarParameters remaps/prefixes, deduplicating non-internal names across VRCExpressionParameters and ModularAvatarParameters; excludes ModularAvatarMenuItem auto-params and VRCFury/non-NDMF generated params." }
            };
        }

        private static void RecordNdmfConflict(
            List<Dictionary<string, object>> conflicts,
            object conflictType,
            object p1,
            object p2)
        {
            if (conflicts == null) return;
            try
            {
                string name = p1?.GetType().GetProperty("EffectiveName")?.GetValue(p1)?.ToString()
                              ?? p2?.GetType().GetProperty("EffectiveName")?.GetValue(p2)?.ToString();
                object plugin1 = p1?.GetType().GetProperty("Plugin")?.GetValue(p1);
                object plugin2 = p2?.GetType().GetProperty("Plugin")?.GetValue(p2);
                conflicts.Add(new Dictionary<string, object>
                {
                    { "conflictType", conflictType?.ToString() ?? "Unknown" },
                    { "parameterName", name },
                    { "plugin1", plugin1?.GetType().GetProperty("DisplayName")?.GetValue(plugin1)?.ToString() ?? "Unknown" },
                    { "plugin2", plugin2?.GetType().GetProperty("DisplayName")?.GetValue(plugin2)?.ToString() ?? "Unknown" },
                    { "source1", p1?.GetType().GetProperty("Source")?.GetValue(p1)?.GetType().Name ?? "Unknown" },
                    { "source2", p2?.GetType().GetProperty("Source")?.GetValue(p2)?.GetType().Name ?? "Unknown" },
                    { "bitWidth1", p1?.GetType().GetProperty("NumericBitWidth")?.GetValue(p1) },
                    { "bitWidth2", p2?.GetType().GetProperty("NumericBitWidth")?.GetValue(p2) }
                });
            }
            catch { }
        }

        private static Dictionary<string, object> TryQueryNdmfSyncedBudget(GameObject avatarRoot, bool vrcFuryPresent)
        {
            try
            {
                Type piType = VrcSerializedHelper.FindType("nadena.dev.ndmf.ParameterInfo");
                if (piType == null) return null;

                object forUI = piType.GetField("ForUI", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
                if (forUI == null) return null;

                MethodInfo getParams = piType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .FirstOrDefault(m => m.Name == "GetParametersForObject" && m.GetParameters().Length == 2);
                if (getParams == null) return null;

                var conflicts = new List<Dictionary<string, object>>();
                object conflictHandlerDelegate = null;
                string conflictHandlerError = null;
                try
                {
                    Type handlerType = getParams.GetParameters()[1].ParameterType;
                    MethodInfo invokeInfo = handlerType.GetMethod("Invoke");
                    if (invokeInfo != null)
                    {
                        ParameterInfo[] hParams = invokeInfo.GetParameters();
                        if (hParams.Length == 3)
                        {
                            MethodInfo recordMethod = typeof(VrcAvatarHelper).GetMethod(
                                nameof(RecordNdmfConflict),
                                BindingFlags.NonPublic | BindingFlags.Static);
                            ParameterExpression pType = Expression.Parameter(hParams[0].ParameterType, "type");
                            ParameterExpression p1 = Expression.Parameter(hParams[1].ParameterType, "p1");
                            ParameterExpression p2 = Expression.Parameter(hParams[2].ParameterType, "p2");
                            MethodCallExpression call = Expression.Call(
                                recordMethod,
                                Expression.Constant(conflicts),
                                Expression.Convert(pType, typeof(object)),
                                Expression.Convert(p1, typeof(object)),
                                Expression.Convert(p2, typeof(object)));
                            conflictHandlerDelegate = Expression.Lambda(handlerType, call, pType, p1, p2).Compile();
                        }
                    }
                }
                catch (Exception ex)
                {
                    conflictHandlerError = ex.Message;
                }

                var paramList = getParams.Invoke(forUI, new object[] { avatarRoot, conflictHandlerDelegate }) as System.Collections.IEnumerable;
                if (paramList == null) return null;

                int totalBits = 0;
                int totalParams = 0;
                int syncedParams = 0;
                var bitsByPlugin = new Dictionary<string, int>(StringComparer.Ordinal);
                var bitsBySourceType = new Dictionary<string, int>(StringComparer.Ordinal);

                foreach (object p in paramList)
                {
                    if (p == null) continue;
                    totalParams++;
                    Type pt = p.GetType();
                    PropertyInfo buProp = pt.GetProperty("BitUsage");
                    int bits = buProp != null ? Convert.ToInt32(buProp.GetValue(p)) : 0;
                    if (bits <= 0) continue;

                    syncedParams++;
                    totalBits += bits;

                    object plugin = pt.GetProperty("Plugin")?.GetValue(p);
                    string pluginName = plugin?.GetType().GetProperty("DisplayName")?.GetValue(plugin)?.ToString() ?? "Unknown";
                    bitsByPlugin[pluginName] = (bitsByPlugin.TryGetValue(pluginName, out int pb) ? pb : 0) + bits;

                    object source = pt.GetProperty("Source")?.GetValue(p);
                    string sourceType = source != null ? source.GetType().Name : "Unknown";
                    bitsBySourceType[sourceType] = (bitsBySourceType.TryGetValue(sourceType, out int sb) ? sb : 0) + bits;
                }

                var preview = new Dictionary<string, object>
                {
                    { "syncedBitsUsed", totalBits },
                    { "totalProvidedParams", totalParams },
                    { "syncedProvidedParams", syncedParams },
                    { "maxSyncedBits", MaxSyncedParameterBits },
                    { "remainingBits", MaxSyncedParameterBits - totalBits },
                    { "exceedsLimit", totalBits > MaxSyncedParameterBits },
                    { "bitsByPlugin", bitsByPlugin },
                    { "bitsBySourceType", bitsBySourceType },
                    { "conflictCount", conflicts.Count },
                    { "conflicts", conflicts },
                    { "excludesNonNdmfGenerators", true },
                    { "vrcFuryExcluded", vrcFuryPresent }
                };
                if (!string.IsNullOrEmpty(conflictHandlerError))
                {
                    preview["conflictHandlerError"] = conflictHandlerError;
                }
                return preview;
            }
            catch
            {
                return null;
            }
        }

        // ==================================================================
        // Playable Layers & Write Defaults Analysis
        // ==================================================================

        public static Dictionary<string, object> DumpPlayableLayers(GameObject avatarRoot, SerializedObject descSo)
        {
            var result = new Dictionary<string, object>();
            SerializedProperty customizeProp = VrcSerializedHelper.TryFindTopLevelProperty(descSo, "customizeAnimationLayers");
            bool customizeAnimationLayers = customizeProp == null || customizeProp.boolValue;
            result["customizeAnimationLayers"] = customizeAnimationLayers;

            var baseLayers = DumpLayerArray(descSo, "baseAnimationLayers", !customizeAnimationLayers);
            var specialLayers = DumpLayerArray(descSo, "specialAnimationLayers", !customizeAnimationLayers);
            result["baseAnimationLayers"] = baseLayers;
            result["specialAnimationLayers"] = specialLayers;
            result["writeDefaultsSummary"] = BuildWriteDefaultsSummary(baseLayers, specialLayers, customizeAnimationLayers);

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
            List<Dictionary<string, object>> specialLayers,
            bool customizeAnimationLayers)
        {
            var wdOn = new List<string>();
            var wdOff = new List<string>();
            var mixed = new List<string>();
            var runtimeDefaultLayers = new List<string>();
            var utilityDefaultLayers = new List<string>();

            var all = new List<Dictionary<string, object>>(baseLayers.Count + specialLayers.Count);
            all.AddRange(baseLayers);
            all.AddRange(specialLayers);

            foreach (var layer in all)
            {
                string type = layer.TryGetValue("type", out object t) ? (t as string ?? "?") : "?";
                string consistency = layer.TryGetValue("wdConsistency", out object c) ? (c as string ?? "") : "";
                bool isUtility = string.Equals(type, "TPose", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(type, "IKPose", StringComparison.OrdinalIgnoreCase);

                switch (consistency)
                {
                    case "AllOn": wdOn.Add(type); break;
                    case "AllOff": wdOff.Add(type); break;
                    case "Mixed": mixed.Add(type); break;
                    case "SdkDefaultOff":
                        if (isUtility) utilityDefaultLayers.Add(type);
                        else runtimeDefaultLayers.Add(type);
                        break;
                }
            }

            bool hasMixedWithin = mixed.Count > 0;
            bool hasCrossLayerMismatch = wdOn.Count > 0 && (wdOff.Count > 0 || runtimeDefaultLayers.Count > 0);
            var warnings = new List<string>();

            if (!customizeAnimationLayers)
            {
                warnings.Add("VRCAvatarDescriptor.customizeAnimationLayers is false; VRChat ignores serialized custom controllers and uses SDK default layers (100% WD-Off in AnimatorController.layers).");
            }
            if (hasMixedWithin)
            {
                warnings.Add($"Mixed Write Defaults inside controller(s): {string.Join(", ", mixed)}.");
            }
            if (wdOn.Count > 0 && wdOff.Count > 0)
            {
                warnings.Add($"Cross-layer Write Defaults mismatch: WD-On ({string.Join(", ", wdOn)}) vs WD-Off ({string.Join(", ", wdOff)}).");
            }
            if (wdOn.Count > 0 && runtimeDefaultLayers.Count > 0)
            {
                warnings.Add($"Cross-layer Write Defaults mismatch: WD-On custom layer(s) ({string.Join(", ", wdOn)}) coexist with VRChat SDK default runtime layer(s) ({string.Join(", ", runtimeDefaultLayers)}), whose active AnimatorController.layers states are WD-Off.");
            }

            var defaultLayersWithSdkWdOff = new List<string>(runtimeDefaultLayers.Count + utilityDefaultLayers.Count);
            defaultLayersWithSdkWdOff.AddRange(runtimeDefaultLayers);
            defaultLayersWithSdkWdOff.AddRange(utilityDefaultLayers);

            return new Dictionary<string, object>
            {
                { "customizeAnimationLayers", customizeAnimationLayers },
                { "layersWithWdOn", wdOn },
                { "layersWithWdOff", wdOff },
                { "layersMixed", mixed },
                { "runtimeDefaultLayers", runtimeDefaultLayers },
                { "utilityDefaultLayers", utilityDefaultLayers },
                { "defaultLayersWithSdkWdOff", defaultLayersWithSdkWdOff },
                { "hasMixedWithinController", hasMixedWithin },
                { "hasCrossLayerMismatch", hasCrossLayerMismatch },
                { "warnings", warnings }
            };
        }

        private static List<Dictionary<string, object>> DumpLayerArray(SerializedObject descSo, string propName, bool forceSdkDefault)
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

                bool isDefault = isDefaultProp != null && isDefaultProp.boolValue;
                entry["type"] = VrcSerializedHelper.GetEnumName(typeProp);
                entry["isDefault"] = isDefault;

                if (forceSdkDefault)
                {
                    entry["effectiveActive"] = false;
                    entry["controllerName"] = ctrlProp != null && ctrlProp.objectReferenceValue != null
                        ? ctrlProp.objectReferenceValue.name
                        : null;
                    entry["wdConsistency"] = "SdkDefaultOff";
                    entry["effectiveWriteDefaults"] = "Off (SDK Default; customizeAnimationLayers=false)";
                }
                else if (!isDefault && ctrlProp != null && ctrlProp.objectReferenceValue is RuntimeAnimatorController rac)
                {
                    entry["effectiveActive"] = true;
                    entry["controllerName"] = rac.name;
                    entry["controllerPath"] = AssetDatabase.GetAssetPath(rac);

                    RuntimeAnimatorController resolved = rac;
                    if (rac is AnimatorOverrideController)
                    {
                        entry["isOverrideController"] = true;
                        entry["overrideControllerName"] = rac.name;
                        entry["overrideControllerPath"] = AssetDatabase.GetAssetPath(rac);
                        var seen = new HashSet<RuntimeAnimatorController> { rac };
                        while (resolved is AnimatorOverrideController aoc)
                        {
                            RuntimeAnimatorController baseCtrl = aoc.runtimeAnimatorController;
                            if (baseCtrl == null || !seen.Add(baseCtrl))
                            {
                                resolved = null;
                                break;
                            }
                            resolved = baseCtrl;
                        }
                        if (resolved != null)
                        {
                            entry["baseControllerName"] = resolved.name;
                            entry["baseControllerPath"] = AssetDatabase.GetAssetPath(resolved);
                        }
                    }

                    if (resolved is AnimatorController ac)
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
                    else
                    {
                        entry["wdConsistency"] = "Unknown";
                    }
                }
                else
                {
                    entry["effectiveActive"] = true;
                    entry["controllerName"] = null;
                    entry["wdConsistency"] = "SdkDefaultOff";
                    entry["effectiveWriteDefaults"] = "Off (VRChat SDK default controllers are 100% WD-Off in AnimatorController.layers)";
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
            string sdkFallbackReason = null;
            // Try official VRChat SDK calculation first
            try
            {
                Type perfType = AvatarPerformanceType;
                Type statsType = AvatarPerformanceStatsType;
                if (perfType == null || statsType == null)
                {
                    sdkFallbackReason = "VRChat SDK AvatarPerformance or AvatarPerformanceStats type not found.";
                }
                else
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
                    sdkFallbackReason = "No supported CalculatePerformanceStats overload matched on VRChat SDK AvatarPerformance.";
                }
            }
            catch (Exception ex)
            {
                sdkFallbackReason = $"SDK AvatarPerformance invocation failed: {ex.GetType().Name}: {ex.Message}";
            }

            // Fallback estimate with accurate separate PC & Android/Quest thresholds
            Dictionary<string, object> estimate = EstimatePerformanceStats(avatarRoot);
            return new Dictionary<string, object>
            {
                { "source", "estimate" },
                { "sdkFallbackReason", sdkFallbackReason },
                { "note", "Partial fallback estimate covering triangles, bones, material slots, and PhysBones only (excludes bounds, lights, particles, contacts, audio sources, and cloth). Official VRChat PC and Android/Quest rank thresholds applied to those 4 metrics." },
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
            long mats = Convert.ToInt64(s["materialSlotCount"]);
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
                { "overall", WorstRank(triR, boneR, matR, pbR) },
                { "overallScope", "partialFallbackEstimate (triangles, bones, materials, physBones only)" }
            };
        }

        private static Dictionary<string, object> EstimateAndroidRating(Dictionary<string, object> s)
        {
            long tris = Convert.ToInt64(s["totalTriangleCount"]);
            long bones = Convert.ToInt64(s["boneCount"]);
            long mats = Convert.ToInt64(s["materialSlotCount"]);
            long pbs = Convert.ToInt64(s["physBoneCount"]);

            var triR = Rate(tris, 7500, 10000, 15000, 20000);
            var boneR = Rate(bones, 75, 90, 150, 150);
            var matR = Rate(mats, 1, 1, 2, 4);
            var pbR = Rate(pbs, 0, 4, 6, 8);

            return new Dictionary<string, object>
            {
                { "triangles", triR },
                { "bones", boneR },
                { "materials", matR },
                { "physBones", pbR },
                { "overall", WorstRank(triR, boneR, matR, pbR) },
                { "overallScope", "partialFallbackEstimate (triangles, bones, materials, physBones only)" }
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

            var activeUsageCount = new Dictionary<Texture, int>();
            var dormantUsageCount = new Dictionary<Texture, int>();
            var allTextures = new HashSet<Texture>();
            var textureTypes = new Dictionary<string, int>(StringComparer.Ordinal);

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
                        if (tex != null)
                        {
                            if (allTextures.Add(tex))
                            {
                                string tn = tex.GetType().Name;
                                textureTypes[tn] = (textureTypes.TryGetValue(tn, out int tc) ? tc : 0) + 1;
                            }
                            if (isLilToon && IsDormantLilToonSlot(m, propName))
                            {
                                dormantUsageCount.TryGetValue(tex, out int dc);
                                dormantUsageCount[tex] = dc + 1;
                            }
                            else
                            {
                                activeUsageCount.TryGetValue(tex, out int ac);
                                activeUsageCount[tex] = ac + 1;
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

            foreach (Texture tex in allTextures)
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
                if (info.TryGetValue("compressed", out object cObj) && cObj is bool cb && cb) compressedCount++;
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
                { "textureTypes", textureTypes },
                { "activeTextureCount", activeTexCount },
                { "dormantOnlyTextureCount", dormantOnlyCount },
                { "skippedEditorOnlyRenderers", skippedEditorOnlyRenderers },
                { "compressedTextureCount", compressedCount },
                { "uncompressedTextureCount", uncompressedCount },
                { "totalEstimatedMemoryBytes", totalAssignedMem },
                { "totalEstimatedMemoryMB", Math.Round(totalAssignedMem / (1024.0 * 1024.0), 2) },
                { "totalAssignedMemoryBytes", totalAssignedMem },
                { "totalAssignedMemoryMB", Math.Round(totalAssignedMem / (1024.0 * 1024.0), 2) },
                { "activeNonDormantMemoryBytes", activeMem },
                { "activeNonDormantMemoryMB", Math.Round(activeMem / (1024.0 * 1024.0), 2) },
                { "totalAssetFileBytes", totalFile },
                { "maxTextureWidth", maxW },
                { "maxTextureHeight", maxH },
                { "dormantNote", "Renderer-material VRAM estimate (excludes non-renderer or animation-only textures not currently assigned to renderer material slots). totalEstimatedMemoryMB sums assigned Texture2D/Cubemap/RenderTexture/CustomRenderTexture slots; activeNonDormantMemoryMB excludes static disabled lilToon module slots, which may still be toggled on by AnimationClips at runtime." },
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

        private static Dictionary<string, object> BuildTextureInfo(Texture tex)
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

            string formatStr;
            bool compressed;
            if (tex is Texture2D tex2d)
            {
                formatStr = tex2d.format.ToString();
                compressed = IsCompressedFormat(tex2d.format);
            }
            else if (tex is Cubemap cm)
            {
                formatStr = cm.format.ToString();
                compressed = IsCompressedFormat(cm.format);
            }
            else
            {
                formatStr = tex.graphicsFormat.ToString();
                compressed = IsCompressedFormatName(formatStr);
            }

            var info = new Dictionary<string, object>
            {
                { "name", tex.name },
                { "textureClass", tex.GetType().Name },
                { "dimension", tex.dimension.ToString() },
                { "path", string.IsNullOrEmpty(path) ? null : path },
                { "width", tex.width },
                { "height", tex.height },
                { "format", formatStr },
                { "compressed", compressed },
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

        private static bool IsCompressedFormat(TextureFormat format) => IsCompressedFormatName(format.ToString());

        private static bool IsCompressedFormatName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.IndexOf("DXT", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("BC", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("PVRTC", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("ETC", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("EAC", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("ASTC", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Crunched", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static long GetTextureMemorySize(Texture tex)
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

            // Format/mipmap/slice-aware fallback estimate when TextureUtil is unavailable.
            double bpp = EstimateBitsPerPixel(tex);
            long pixels = (long)Math.Max(1, tex.width) * Math.Max(1, tex.height);
            long layers = 1;
            if (tex is Cubemap) layers = 6;
            else if (tex is Texture2DArray arr) layers = Math.Max(1, arr.depth);
            else if (tex is Texture3D t3d) layers = Math.Max(1, t3d.depth);
            else if (tex is CubemapArray cma) layers = Math.Max(1, cma.cubemapCount) * 6L;
            else if (tex is RenderTexture rt && rt.dimension == UnityEngine.Rendering.TextureDimension.Cube) layers = 6;
            else if (tex is RenderTexture rt2 && rt2.volumeDepth > 1) layers = rt2.volumeDepth;

            double mipFactor = tex.mipmapCount > 1 ? (4.0 / 3.0) : 1.0;
            return (long)Math.Ceiling((pixels * bpp / 8.0) * layers * mipFactor);
        }

        private static double EstimateBitsPerPixel(Texture tex)
        {
            string fmt = tex is Texture2D t2d
                ? t2d.format.ToString()
                : (tex is Cubemap cm ? cm.format.ToString() : tex.graphicsFormat.ToString());
            if (string.IsNullOrEmpty(fmt)) return 32.0;

            string u = fmt.ToUpperInvariant();
            if (u.Contains("DXT1") || u.Contains("BC1") || u.Contains("ETC_RGB") || u.Contains("ETC2_RGB")) return 4.0;
            if (u.Contains("BC4")) return 4.0;
            if (u.Contains("DXT5") || u.Contains("BC3") || u.Contains("BC5") || u.Contains("BC6") || u.Contains("BC7") || u.Contains("ETC2_RGBA") || u.Contains("EAC_R")) return 8.0;
            if (u.Contains("ASTC"))
            {
                if (u.Contains("4X4")) return 8.0;
                if (u.Contains("5X5")) return 5.12;
                if (u.Contains("6X6")) return 3.56;
                if (u.Contains("8X8")) return 2.0;
                if (u.Contains("10X10")) return 1.28;
                if (u.Contains("12X12")) return 0.89;
                return 4.0;
            }
            if (u.Contains("RGBAFLOAT") || u.Contains("R32G32B32A32")) return 128.0;
            if (u.Contains("RGBAHALF") || u.Contains("R16G16B16A16")) return 64.0;
            if (u.Contains("RGB24") || u.Contains("R8G8B8_")) return 24.0;
            if (u.Contains("RG16") || u.Contains("R8G8_")) return 16.0;
            if (u.Contains("R8") || u.Contains("ALPHA8")) return 8.0;
            return 32.0;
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
                // Enumerate actual VRCAvatarDescriptor (and legacy descriptor) components rather than scene roots
                // so multiple avatars nested under a container GameObject are never missed or conflated.
                var activeDescriptors = new List<GameObject>();
                var seen = new HashSet<GameObject>();
                Type descType = DescriptorType;
                Type legacyType = LegacyDescriptorType;

                foreach (GameObject root in scene.GetRootGameObjects())
                {
                    if (root == null) continue;
                    if (descType != null)
                    {
                        foreach (Component c in root.GetComponentsInChildren(descType, true))
                        {
                            if (c == null || !seen.Add(c.gameObject)) continue;
                            if (c.gameObject.activeInHierarchy) activeDescriptors.Add(c.gameObject);
                            else ignoredBackups.Add(VrcSerializedHelper.GetGameObjectPath(c.gameObject));
                        }
                    }
                    if (legacyType != null)
                    {
                        foreach (Component c in root.GetComponentsInChildren(legacyType, true))
                        {
                            if (c == null || !seen.Add(c.gameObject)) continue;
                            if (c.gameObject.activeInHierarchy) activeDescriptors.Add(c.gameObject);
                            else ignoredBackups.Add(VrcSerializedHelper.GetGameObjectPath(c.gameObject));
                        }
                    }
                }

                if (activeDescriptors.Count == 0)
                    throw new InvalidOperationException("No active VRCAvatarDescriptor found in the scene to back up.");
                if (activeDescriptors.Count > 1)
                {
                    var list = activeDescriptors.Select(g => $"'{VrcSerializedHelper.GetGameObjectPath(g)}' (#{g.GetInstanceID()})");
                    throw new InvalidOperationException($"Multiple active avatars found ({activeDescriptors.Count}): {string.Join(", ", list)}. Pass 'target' explicitly.");
                }

                sourceRoot = activeDescriptors[0];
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
                { "backupKind", "hierarchySnapshot" },
                { "sceneDirty", true },
                { "assetSaved", false },
                { "timestamp", timestamp },
                { "ignoredHiddenBackups", ignoredBackups },
                { "warning", "Hierarchy snapshot only: external assets (expressions menus, expression parameters, animator controllers, materials, meshes) remain shared with the original avatar." }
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

        public static Dictionary<string, object> CreateMenu(string path, string name = null, bool overwrite = false)
        {
            if (MenuType == null) throw new InvalidOperationException("VRChat SDK3 (VRCExpressionsMenu) not installed.");
            string fullPath = BuildAssetPath(path, name, "Menu");
            EnsureAssetPathWritable(fullPath, overwrite);
            ScriptableObject menu = CreateSdkAsset("VRCExpressionsMenu", MenuType);
            menu.name = Path.GetFileNameWithoutExtension(fullPath);
            AssetDatabase.CreateAsset(menu, fullPath);
            AssetDatabase.SaveAssets();
            return new Dictionary<string, object>
            {
                { "path", fullPath },
                { "name", menu.name },
                { "applied", true },
                { "assetSaved", true },
                { "sceneDirty", false }
            };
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
            var result = DumpMenuAsset(menu, false, 0, new HashSet<UnityEngine.Object>());
            result["applied"] = true;
            result["assetSaved"] = true;
            result["sceneDirty"] = false;
            return result;
        }

        public static Dictionary<string, object> BindMenuAndParameters(
            string avatarTarget,
            string menuPath = null,
            string parametersPath = null,
            bool enableCustomExpressions = true)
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
                if (enableCustomExpressions)
                {
                    SerializedProperty customExprProp = VrcSerializedHelper.TryFindTopLevelProperty(so, "customExpressions");
                    if (customExprProp != null)
                    {
                        customExprProp.boolValue = true;
                        result["customExpressions"] = true;
                    }
                }
                else
                {
                    SerializedProperty customExprProp = VrcSerializedHelper.TryFindTopLevelProperty(so, "customExpressions");
                    if (customExprProp != null)
                    {
                        result["customExpressions"] = customExprProp.boolValue;
                    }
                }

                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(descriptor);
                context.MarkDirty();
                context.SaveIfNeeded();
                context.ApplyReceiptFields(result, descriptor.gameObject);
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

        public static Dictionary<string, object> CreateParameters(string path, string name = null, bool overwrite = false)
        {
            if (ParametersType == null) throw new InvalidOperationException("VRChat SDK3 (VRCExpressionParameters) not installed.");
            string fullPath = BuildAssetPath(path, name, "Parameters");
            EnsureAssetPathWritable(fullPath, overwrite);
            ScriptableObject asset = CreateSdkAsset("VRCExpressionParameters", ParametersType);
            asset.name = Path.GetFileNameWithoutExtension(fullPath);
            AssetDatabase.CreateAsset(asset, fullPath);
            AssetDatabase.SaveAssets();
            return new Dictionary<string, object>
            {
                { "path", fullPath },
                { "name", asset.name },
                { "applied", true },
                { "assetSaved", true },
                { "sceneDirty", false }
            };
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
                    {
                        if (parameter == null || !parameter.ContainsKey("name"))
                            throw new ArgumentException("Adding a parameter requires parameter[\"name\"].");
                        string addName = VrcSerializedHelper.ToText(parameter["name"]);
                        if (string.IsNullOrEmpty(addName))
                            throw new ArgumentException("Parameter name cannot be empty.");
                        for (int i = 0; i < parameters.arraySize; i++)
                        {
                            SerializedProperty np = VrcSerializedHelper.TryFindRelativeProperty(parameters.GetArrayElementAtIndex(i), "name");
                            if (np != null && string.Equals(np.stringValue, addName, StringComparison.Ordinal))
                                throw new InvalidOperationException($"Parameter '{addName}' already exists at index {i} (use 'update' or 'upsert').");
                        }
                        parameters.InsertArrayElementAtIndex(parameters.arraySize);
                        SerializedProperty addedParam = parameters.GetArrayElementAtIndex(parameters.arraySize - 1);
                        ResetExpressionParameterElement(addedParam);
                        ApplyParameterFields(addedParam, parameter);
                        break;
                    }
                case "upsert":
                    {
                        string upsertName = !string.IsNullOrEmpty(name)
                            ? name
                            : (parameter != null && parameter.TryGetValue("name", out object un) ? VrcSerializedHelper.ToText(un) : null);
                        if (index >= 0)
                        {
                            int idx = ResolveArrayIndex(parameters, index, "name", upsertName, "parameter");
                            ApplyParameterFields(parameters.GetArrayElementAtIndex(idx), parameter);
                        }
                        else
                        {
                            if (string.IsNullOrEmpty(upsertName))
                                throw new ArgumentException("Upserting a parameter requires name or parameter[\"name\"].");
                            var matches = new List<int>();
                            for (int i = 0; i < parameters.arraySize; i++)
                            {
                                SerializedProperty np = VrcSerializedHelper.TryFindRelativeProperty(parameters.GetArrayElementAtIndex(i), "name");
                                if (np != null && string.Equals(np.stringValue, upsertName, StringComparison.Ordinal))
                                    matches.Add(i);
                            }
                            if (matches.Count > 1)
                                throw new InvalidOperationException($"Parameter name '{upsertName}' matched duplicate entries at indices [{string.Join(", ", matches)}]; specify index explicitly.");
                            if (matches.Count == 1)
                            {
                                ApplyParameterFields(parameters.GetArrayElementAtIndex(matches[0]), parameter);
                            }
                            else
                            {
                                if (parameter == null)
                                    throw new ArgumentException("Adding a new parameter via upsert requires parameter dictionary.");
                                var fields = new Dictionary<string, object>(parameter);
                                if (!fields.ContainsKey("name")) fields["name"] = upsertName;
                                parameters.InsertArrayElementAtIndex(parameters.arraySize);
                                SerializedProperty addedParam = parameters.GetArrayElementAtIndex(parameters.arraySize - 1);
                                ResetExpressionParameterElement(addedParam);
                                ApplyParameterFields(addedParam, fields);
                            }
                        }
                        break;
                    }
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
                    throw new ArgumentException($"Invalid action '{action}' (expected add, upsert, update, or remove).");
            }

            so.ApplyModifiedProperties();
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
            var result = DumpParametersAsset(asset);
            result["applied"] = true;
            result["assetSaved"] = true;
            result["sceneDirty"] = false;
            return result;
        }

        public static int BitCostForType(string valueType, bool networkSynced = true, int bitWidth = 0)
        {
            if (!networkSynced || string.IsNullOrEmpty(valueType)) return 0;
            switch (valueType.Trim().ToLowerInvariant())
            {
                case "bool": return 1;
                case "int":
                case "float": return bitWidth == 0 ? 8 : Mathf.Clamp(bitWidth, 2, 8);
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
                int rawBitWidth = VrcSerializedHelper.TryFindRelativeProperty(elem, "bitWidth")?.intValue ?? 0;
                int effectiveBitWidth = string.Equals(vType, "Bool", StringComparison.OrdinalIgnoreCase)
                    ? 1
                    : (rawBitWidth == 0 ? 8 : Mathf.Clamp(rawBitWidth, 2, 8));
                bool flippedRep = VrcSerializedHelper.TryFindRelativeProperty(elem, "flippedRepresentation")?.boolValue ?? false;
                bool useCustomLerp = VrcSerializedHelper.TryFindRelativeProperty(elem, "useCustomLerpDuration")?.boolValue ?? false;
                float customLerpDuration = VrcSerializedHelper.TryFindRelativeProperty(elem, "customLerpDuration")?.floatValue ?? 0f;
                int bits = BitCostForType(vType, synced, rawBitWidth);
                bitsUsed += bits;

                list.Add(new Dictionary<string, object>
                {
                    { "index", i },
                    { "name", pName },
                    { "valueType", vType },
                    { "bitWidth", rawBitWidth },
                    { "effectiveBitWidth", effectiveBitWidth },
                    { "flippedRepresentation", flippedRep },
                    { "useCustomLerpDuration", useCustomLerp },
                    { "customLerpDuration", customLerpDuration },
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

            SerializedProperty bwProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "bitWidth");
            if (bwProp != null) bwProp.intValue = 8;

            SerializedProperty flippedProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "flippedRepresentation");
            if (flippedProp != null) flippedProp.boolValue = false;

            SerializedProperty useLerpProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "useCustomLerpDuration");
            if (useLerpProp != null) useLerpProp.boolValue = false;

            SerializedProperty lerpProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "customLerpDuration");
            if (lerpProp != null) lerpProp.floatValue = 0f;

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
            bool bitWidthExplicit = false;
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
                    case "bitwidth":
                        {
                            bitWidthExplicit = true;
                            int bw = (int)VrcSerializedHelper.ToLong(kv.Value);
                            if (bw != 0 && bw != 1 && (bw < 2 || bw > 8))
                                throw new ArgumentOutOfRangeException("bitWidth", $"bitWidth must be 0 (default 8), 1 (Bool), or 2..8 (Int/Float); got {bw}.");
                            SerializedProperty bp = VrcSerializedHelper.TryFindRelativeProperty(elem, "bitWidth");
                            if (bp == null)
                                throw new InvalidOperationException("This VRChat SDK version does not expose VRCExpressionParameters.Parameter.bitWidth.");
                            bp.intValue = bw;
                            break;
                        }
                    case "flippedrepresentation":
                        {
                            SerializedProperty fp = VrcSerializedHelper.TryFindRelativeProperty(elem, "flippedRepresentation");
                            if (fp == null)
                                throw new InvalidOperationException("This VRChat SDK version does not expose VRCExpressionParameters.Parameter.flippedRepresentation.");
                            fp.boolValue = VrcSerializedHelper.ToBool(kv.Value);
                            break;
                        }
                    case "usecustomlerpduration":
                        {
                            SerializedProperty up = VrcSerializedHelper.TryFindRelativeProperty(elem, "useCustomLerpDuration");
                            if (up == null)
                                throw new InvalidOperationException("This VRChat SDK version does not expose VRCExpressionParameters.Parameter.useCustomLerpDuration.");
                            up.boolValue = VrcSerializedHelper.ToBool(kv.Value);
                            break;
                        }
                    case "customlerpduration":
                        {
                            float dur = (float)VrcSerializedHelper.ToDouble(kv.Value);
                            if (dur < 0f || dur > 300f)
                                throw new ArgumentOutOfRangeException("customLerpDuration", $"customLerpDuration must be in range 0..300; got {dur}.");
                            SerializedProperty cp = VrcSerializedHelper.TryFindRelativeProperty(elem, "customLerpDuration");
                            if (cp == null)
                                throw new InvalidOperationException("This VRChat SDK version does not expose VRCExpressionParameters.Parameter.customLerpDuration.");
                            cp.floatValue = dur;
                            break;
                        }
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

            // Reconcile/validate bitWidth against final valueType
            string finalType = VrcSerializedHelper.GetEnumName(VrcSerializedHelper.TryFindRelativeProperty(elem, "valueType"));
            SerializedProperty finalBwProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "bitWidth");
            if (finalBwProp != null)
            {
                bool isBool = string.Equals(finalType, "Bool", StringComparison.OrdinalIgnoreCase);
                bool isNumeric = string.Equals(finalType, "Int", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(finalType, "Float", StringComparison.OrdinalIgnoreCase);
                if (!bitWidthExplicit)
                {
                    if (isBool) finalBwProp.intValue = 1;
                    else if (isNumeric && finalBwProp.intValue == 1) finalBwProp.intValue = 8;
                }
                else
                {
                    int bw = finalBwProp.intValue;
                    if (isBool && bw != 0 && bw != 1)
                        throw new ArgumentOutOfRangeException("bitWidth", $"Bool parameter bitWidth must be 0 or 1; got {bw}.");
                    if (isNumeric && bw != 0 && (bw < 2 || bw > 8))
                        throw new ArgumentOutOfRangeException("bitWidth", $"{finalType} parameter bitWidth must be 0 (default 8) or 2..8; got {bw}.");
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

        private static void EnsureAssetPathWritable(string fullPath, bool overwrite)
        {
            bool occupied = AssetDatabase.LoadMainAssetAtPath(fullPath) != null || File.Exists(Path.GetFullPath(fullPath));
            if (occupied && !overwrite)
            {
                throw new InvalidOperationException(
                    $"Asset path '{fullPath}' is already occupied by an existing asset. Refusing to overwrite (pass overwrite: true or choose a new path).");
            }
            if (occupied && overwrite)
            {
                AssetDatabase.DeleteAsset(fullPath);
            }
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
                var matches = new List<int>();
                for (int i = 0; i < array.arraySize; i++)
                {
                    SerializedProperty np = VrcSerializedHelper.TryFindRelativeProperty(array.GetArrayElementAtIndex(i), nameField);
                    if (np != null && string.Equals(np.stringValue, nameValue, StringComparison.Ordinal))
                        matches.Add(i);
                }
                if (matches.Count == 1) return matches[0];
                if (matches.Count > 1)
                {
                    throw new InvalidOperationException(
                        $"{label} name '{nameValue}' matched duplicate entries at indices [{string.Join(", ", matches)}]; specify index explicitly.");
                }
                throw new InvalidOperationException($"No {label} named '{nameValue}' found (exact case-sensitive match).");
            }
            throw new ArgumentException($"Provide either index or {label} name.");
        }
    }
}
