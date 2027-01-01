// Adapted from vrchat-project-mcp (MIT License) and expanded for modern Modular Avatar 1.x / NDMF.
// See THIRD_PARTY_NOTICES.md.

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace UnityMCP.VRChatUtils
{
    /// <summary>
    /// Zero-compile-dependency helpers for inspecting and configuring Modular Avatar 1.x components
    /// (Parameters, MergeAnimator, MenuInstaller, MenuItem, ObjectToggle, BoneProxy, MergeArmature)
    /// and summarizing NDMF-compatible components on an avatar.
    /// </summary>
    public static class ModularAvatarHelper
    {
        private const string MaParametersType = "ModularAvatarParameters";
        private const string MaMergeAnimatorType = "ModularAvatarMergeAnimator";
        private const string MaMenuInstallerType = "ModularAvatarMenuInstaller";
        private const string MaMenuItemType = "ModularAvatarMenuItem";
        private const string MaObjectToggleType = "ModularAvatarObjectToggle";
        private const string MaBoneProxyType = "ModularAvatarBoneProxy";
        private const string MaMergeArmatureType = "ModularAvatarMergeArmature";

        // ==================================================================
        // Avatar-Wide Inventory
        // ==================================================================

        public static Dictionary<string, object> SummarizeOnAvatar(GameObject avatarRoot)
        {
            var counts = new Dictionary<string, int>();
            var parametersList = new List<Dictionary<string, object>>();
            var mergeAnimators = new List<Dictionary<string, object>>();
            var menuInstallers = new List<Dictionary<string, object>>();
            var menuItems = new List<Dictionary<string, object>>();
            var objectToggles = new List<Dictionary<string, object>>();
            var boneProxies = new List<Dictionary<string, object>>();
            var mergeArmatures = new List<Dictionary<string, object>>();
            var otherComponents = new List<Dictionary<string, object>>();

            var syncedBitsByKey = new Dictionary<string, int>(StringComparer.Ordinal);
            int rawSyncedBitsBeforeDedup = 0;
            int skippedEditorOnlyCount = 0;
            int maComponentCount = 0;
            int ndmfComponentCount = 0;

            var menuInstallTargetReroutes = CollectMenuInstallTargetReroutes(avatarRoot);

            if (avatarRoot != null)
            {
                foreach (Component comp in avatarRoot.GetComponentsInChildren<Component>(true))
                {
                    if (comp == null) continue;
                    string fullName = comp.GetType().FullName ?? comp.GetType().Name;
                    bool isMa = fullName.IndexOf("modular_avatar", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                fullName.IndexOf("ModularAvatar", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool isNdmf = fullName.IndexOf("nadena.dev.ndmf", StringComparison.OrdinalIgnoreCase) >= 0;

                    if (!isMa && !isNdmf) continue;
                    if (VrcSerializedHelper.IsEditorOnlyInHierarchy(comp.transform, avatarRoot.transform))
                    {
                        skippedEditorOnlyCount++;
                        continue;
                    }

                    if (isMa) maComponentCount++;
                    if (isNdmf) ndmfComponentCount++;

                    string shortName = comp.GetType().Name;
                    counts.TryGetValue(shortName, out int existing);
                    counts[shortName] = existing + 1;

                    string path = VrcSerializedHelper.GetGameObjectPath(comp.gameObject);

                    if (shortName == MaParametersType)
                    {
                        var dump = DumpParameters(comp, out int compBits);
                        rawSyncedBitsBeforeDedup += compBits;
                        AccumulateSyncedParameterBits(comp, dump, syncedBitsByKey);
                        parametersList.Add(new Dictionary<string, object>
                        {
                            { "path", path },
                            { "syncedBits", compBits },
                            { "parameters", dump }
                        });
                    }
                    else if (shortName == MaMergeAnimatorType)
                    {
                        mergeAnimators.Add(SummarizeMergeAnimator(comp, path, avatarRoot));
                    }
                    else if (shortName == MaMenuInstallerType)
                    {
                        menuInstallers.Add(SummarizeMenuInstaller(comp, path, menuInstallTargetReroutes));
                    }
                    else if (shortName == MaMenuItemType)
                    {
                        menuItems.Add(SummarizeMenuItem(comp, path));
                    }
                    else if (shortName == MaObjectToggleType)
                    {
                        objectToggles.Add(SummarizeObjectToggle(comp, path, avatarRoot));
                    }
                    else if (shortName == MaBoneProxyType)
                    {
                        boneProxies.Add(SummarizeBoneProxy(comp, path));
                    }
                    else if (shortName == MaMergeArmatureType)
                    {
                        mergeArmatures.Add(SummarizeMergeArmature(comp, path, avatarRoot));
                    }
                    else if (otherComponents.Count < 100)
                    {
                        otherComponents.Add(new Dictionary<string, object>
                        {
                            { "path", path },
                            { "type", shortName }
                        });
                    }
                }
            }

            int dedupedSyncedBits = 0;
            foreach (int bits in syncedBitsByKey.Values) dedupedSyncedBits += bits;

            return new Dictionary<string, object>
            {
                { "present", maComponentCount > 0 },
                { "componentCount", maComponentCount },
                { "ndmfComponentCount", ndmfComponentCount },
                { "skippedEditorOnlyCount", skippedEditorOnlyCount },
                { "counts", counts },
                { "estimatedSyncedBits", dedupedSyncedBits },
                { "rawSyncedBitsBeforeDedup", rawSyncedBitsBeforeDedup },
                { "syncedBitsNote", "Edit-mode estimate including synced internalParameter entries (which still consume their synced bits per instance) and numeric bitWidth (2-8, default 8). Deduplicates non-internal names across MA components; excludes ModularAvatarMenuItem auto-params." },
                { "parametersComponents", parametersList },
                { "mergeAnimators", mergeAnimators },
                { "menuInstallers", menuInstallers },
                { "menuItems", menuItems },
                { "objectToggles", objectToggles },
                { "boneProxies", boneProxies },
                { "mergeArmatures", mergeArmatures },
                { "otherComponents", otherComponents }
            };
        }

        /// <summary>
        /// Collects deduplicated synced MA parameter bit costs across non-EditorOnly components,
        /// honoring ancestor ModularAvatarParameters remaps (exact name and isPrefix rules) and
        /// numeric bit widths (2-8, default 8). Internal parameters are keyed per component
        /// instance ID because MA isolates them by renaming rather than skipping sync.
        /// </summary>
        internal static Dictionary<string, int> CollectSyncedParameterBits(GameObject avatarRoot)
        {
            var syncedBitsByKey = new Dictionary<string, int>(StringComparer.Ordinal);
            if (avatarRoot == null) return syncedBitsByKey;

            foreach (Component comp in avatarRoot.GetComponentsInChildren<Component>(true))
            {
                if (comp == null) continue;
                if (comp.GetType().Name != MaParametersType) continue;
                if (VrcSerializedHelper.IsEditorOnlyInHierarchy(comp.transform, avatarRoot.transform)) continue;

                var dump = DumpParameters(comp, out _);
                var ancestorRemaps = CollectAncestorRemaps(comp.transform, avatarRoot.transform);
                AccumulateSyncedParameterBits(comp, dump, syncedBitsByKey, ancestorRemaps);
            }
            return syncedBitsByKey;
        }

        private static List<(string nameOrPrefix, string remapTo, bool isPrefix)> CollectAncestorRemaps(
            Transform node,
            Transform avatarRoot)
        {
            var chain = new List<Transform>();
            Transform cur = node.parent;
            while (cur != null)
            {
                chain.Add(cur);
                if (cur == avatarRoot) break;
                cur = cur.parent;
            }
            chain.Reverse();

            var remaps = new List<(string, string, bool)>();
            foreach (Transform t in chain)
            {
                foreach (Component c in t.GetComponents<Component>())
                {
                    if (c == null || c.GetType().Name != MaParametersType) continue;
                    var so = new SerializedObject(c);
                    SerializedProperty arr = VrcSerializedHelper.TryFindTopLevelProperty(so, "parameters");
                    if (arr == null || !arr.isArray) continue;
                    for (int i = 0; i < arr.arraySize; i++)
                    {
                        SerializedProperty elem = arr.GetArrayElementAtIndex(i);
                        string nameOrPrefix = (VrcSerializedHelper.TryFindRelativeProperty(elem, "nameOrPrefix")
                                               ?? VrcSerializedHelper.TryFindRelativeProperty(elem, "name"))?.stringValue;
                        string remapTo = VrcSerializedHelper.TryFindRelativeProperty(elem, "remapTo")?.stringValue;
                        bool isPrefix = VrcSerializedHelper.TryFindRelativeProperty(elem, "isPrefix")?.boolValue ?? false;
                        if (!string.IsNullOrEmpty(nameOrPrefix) && !string.IsNullOrEmpty(remapTo))
                        {
                            remaps.Add((nameOrPrefix, remapTo, isPrefix));
                        }
                    }
                }
            }
            return remaps;
        }

        private static string ApplyAncestorRemaps(string name, List<(string nameOrPrefix, string remapTo, bool isPrefix)> remaps)
        {
            if (string.IsNullOrEmpty(name) || remaps == null || remaps.Count == 0) return name;
            string current = name;
            foreach (var r in remaps)
            {
                if (r.isPrefix)
                {
                    if (current.StartsWith(r.nameOrPrefix, StringComparison.Ordinal))
                        current = r.remapTo + current.Substring(r.nameOrPrefix.Length);
                }
                else if (string.Equals(current, r.nameOrPrefix, StringComparison.Ordinal))
                {
                    current = r.remapTo;
                }
            }
            return current;
        }

        private static void AccumulateSyncedParameterBits(
            Component comp,
            List<Dictionary<string, object>> dump,
            Dictionary<string, int> syncedBitsByKey,
            List<(string nameOrPrefix, string remapTo, bool isPrefix)> ancestorRemaps = null)
        {
            int compId = comp.GetInstanceID();
            foreach (var p in dump)
            {
                int bits = p.TryGetValue("bitCost", out object b) ? Convert.ToInt32(b) : 0;
                if (bits <= 0) continue;

                bool isInternal = p.TryGetValue("internalParameter", out object ip) && ip is bool ipb && ipb;
                string name = p.TryGetValue("nameOrPrefix", out object n) ? n as string : "";
                string remapTo = p.TryGetValue("remapTo", out object r) ? r as string : "";

                string effective = !string.IsNullOrEmpty(remapTo) ? remapTo : (name ?? "");
                if (!isInternal)
                {
                    effective = ApplyAncestorRemaps(effective, ancestorRemaps);
                }

                string key = isInternal
                    ? $"__internal_{compId}_{name}"
                    : effective;

                if (string.IsNullOrEmpty(key)) continue;

                if (syncedBitsByKey.TryGetValue(key, out int existing))
                {
                    if (bits > existing) syncedBitsByKey[key] = bits;
                }
                else
                {
                    syncedBitsByKey[key] = bits;
                }
            }
        }

        // ==================================================================
        // MA Parameters Read / Write
        // ==================================================================

        public static List<Dictionary<string, object>> GetParameters(string target)
        {
            using (VrcSerializedHelper.TargetContext context = VrcSerializedHelper.ResolveTarget(target, includeInactive: true))
            {
                List<Component> comps = VrcSerializedHelper.FindComponentsByTypeName(context.Root, MaParametersType, recursive: true, allowSubstring: false);
                var result = new List<Dictionary<string, object>>();
                for (int i = 0; i < comps.Count; i++)
                {
                    var dump = DumpParameters(comps[i], out int bits);
                    result.Add(new Dictionary<string, object>
                    {
                        { "componentIndex", i },
                        { "path", context.IsPrefabAsset ? VrcSerializedHelper.GetRelativePath(context.Root, comps[i].gameObject) : VrcSerializedHelper.GetGameObjectPath(comps[i].gameObject) },
                        { "syncedBits", bits },
                        { "parameters", dump }
                    });
                }
                return result;
            }
        }

        public static Dictionary<string, object> SetParameter(
            string target,
            string action,
            string nameOrPrefix = null,
            IDictionary<string, object> parameter = null,
            int componentIndex = -1,
            int parameterIndex = -1,
            bool? isPrefix = null)
        {
            using (VrcSerializedHelper.TargetContext context = VrcSerializedHelper.ResolveTarget(target, includeInactive: true))
            {
                Component comp = VrcSerializedHelper.FindComponent(context.Root, MaParametersType, componentIndex, recursive: false, allowSubstring: false);
                Undo.RecordObject(comp, "UnityMCP MA SetParameter");
                var so = new SerializedObject(comp);
                so.Update();
                SerializedProperty parameters = VrcSerializedHelper.FindTopLevelProperty(so, "parameters");

                string act = (action ?? "").Trim().ToLowerInvariant();
                switch (act)
                {
                    case "add":
                        {
                            string addName = GetStringIgnoreCase(parameter, "nameOrPrefix") ?? GetStringIgnoreCase(parameter, "name");
                            if (parameter == null || string.IsNullOrEmpty(addName))
                                throw new ArgumentException("Adding an MA parameter requires parameter[\"nameOrPrefix\"].");
                            bool addIsPrefix = isPrefix ?? GetBoolIgnoreCase(parameter, "isPrefix") ?? false;
                            var dupes = FindMaParameterMatches(parameters, addName, addIsPrefix);
                            if (dupes.Count > 0)
                            {
                                throw new InvalidOperationException(
                                    $"MA parameter '{addName}' (isPrefix={addIsPrefix}) already exists at index [{string.Join(", ", dupes)}]. Use action 'update' or 'upsert'.");
                            }
                            parameters.InsertArrayElementAtIndex(parameters.arraySize);
                            SerializedProperty addedElem = parameters.GetArrayElementAtIndex(parameters.arraySize - 1);
                            ResetMaParameterElement(addedElem);
                            ApplyMaParameterFields(addedElem, parameter);
                            break;
                        }
                    case "upsert":
                        {
                            string upsertName = !string.IsNullOrEmpty(nameOrPrefix)
                                ? nameOrPrefix
                                : (GetStringIgnoreCase(parameter, "nameOrPrefix") ?? GetStringIgnoreCase(parameter, "name"));
                            if (parameter == null && parameterIndex < 0)
                                throw new ArgumentException("Upserting an MA parameter requires parameter dictionary.");
                            if (parameterIndex >= 0)
                            {
                                int idx = ResolveMaParameterIndex(parameters, parameterIndex, upsertName, isPrefix);
                                ApplyMaParameterFields(parameters.GetArrayElementAtIndex(idx), parameter);
                            }
                            else
                            {
                                if (string.IsNullOrEmpty(upsertName))
                                    throw new ArgumentException("Upserting an MA parameter requires nameOrPrefix.");
                                bool upsertIsPrefix = isPrefix ?? GetBoolIgnoreCase(parameter, "isPrefix") ?? false;
                                var matches = FindMaParameterMatches(parameters, upsertName, upsertIsPrefix);
                                if (matches.Count > 1)
                                {
                                    throw new InvalidOperationException(
                                        $"MA parameter '{upsertName}' (isPrefix={upsertIsPrefix}) matched duplicate indices [{string.Join(", ", matches)}]; specify parameterIndex.");
                                }
                                if (matches.Count == 1)
                                {
                                    ApplyMaParameterFields(parameters.GetArrayElementAtIndex(matches[0]), parameter);
                                }
                                else
                                {
                                    parameters.InsertArrayElementAtIndex(parameters.arraySize);
                                    SerializedProperty addedElem = parameters.GetArrayElementAtIndex(parameters.arraySize - 1);
                                    ResetMaParameterElement(addedElem);
                                    ApplyMaParameterFields(addedElem, parameter);
                                }
                            }
                            break;
                        }
                    case "update":
                        {
                            int idx = ResolveMaParameterIndex(parameters, parameterIndex, nameOrPrefix, isPrefix);
                            ApplyMaParameterFields(parameters.GetArrayElementAtIndex(idx), parameter);
                            break;
                        }
                    case "remove":
                        {
                            int idx = ResolveMaParameterIndex(parameters, parameterIndex, nameOrPrefix, isPrefix);
                            parameters.DeleteArrayElementAtIndex(idx);
                            break;
                        }
                    default:
                        throw new ArgumentException($"Invalid action '{action}' (expected add, update, upsert, or remove).");
                }

                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(comp);
                context.MarkDirty();
                context.SaveIfNeeded();

                var updated = DumpParameters(comp, out int bits);
                var receipt = new Dictionary<string, object>
                {
                    { "component", comp.GetType().FullName },
                    { "path", context.IsPrefabAsset ? VrcSerializedHelper.GetRelativePath(context.Root, comp.gameObject) : VrcSerializedHelper.GetGameObjectPath(comp.gameObject) },
                    { "syncedBits", bits },
                    { "parameters", updated }
                };
                context.ApplyReceiptFields(receipt, comp.gameObject);
                return receipt;
            }
        }

        // ==================================================================
        // MA Component Configuration Helpers (Undo-safe)
        // ==================================================================

        public static Dictionary<string, object> ConfigureMergeAnimator(
            string target,
            string animatorAssetPath,
            string layerType = "FX",
            string pathMode = "Relative",
            bool matchAvatarWriteDefaults = true,
            bool deleteAttachedAnimator = true,
            int layerPriority = 0,
            string mergeAnimatorMode = "Append",
            int? componentIndex = null,
            bool createNew = false)
        {
            // Validate all inputs and assets BEFORE creating/ensuring any component.
            RuntimeAnimatorController ctrl = null;
            if (!string.IsNullOrEmpty(animatorAssetPath))
            {
                ctrl = AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(animatorAssetPath);
                if (ctrl == null) throw new InvalidOperationException($"AnimatorController not found: '{animatorAssetPath}'.");
            }

            using (VrcSerializedHelper.TargetContext context = VrcSerializedHelper.ResolveTarget(target, includeInactive: true))
            {
                Type type = ResolveMaType("nadena.dev.modular_avatar.core.ModularAvatarMergeAnimator", MaMergeAnimatorType);
                ValidateEnumValue(type, "layerType", layerType);
                ValidateEnumValue(type, "pathMode", pathMode);
                ValidateEnumValue(type, "mergeAnimatorMode", mergeAnimatorMode, required: false);

                Component comp = EnsureOrSelectComponent(context.Root, type, componentIndex, createNew);
                Undo.RecordObject(comp, "UnityMCP Configure MA MergeAnimator");
                var so = new SerializedObject(comp);
                so.Update();

                if (ctrl != null)
                {
                    VrcSerializedHelper.FindTopLevelProperty(so, "animator").objectReferenceValue = ctrl;
                }

                VrcSerializedHelper.SetEnumByName(VrcSerializedHelper.FindTopLevelProperty(so, "layerType"), layerType);
                VrcSerializedHelper.SetEnumByName(VrcSerializedHelper.FindTopLevelProperty(so, "pathMode"), pathMode);
                VrcSerializedHelper.FindTopLevelProperty(so, "matchAvatarWriteDefaults").boolValue = matchAvatarWriteDefaults;
                VrcSerializedHelper.FindTopLevelProperty(so, "deleteAttachedAnimator").boolValue = deleteAttachedAnimator;

                SerializedProperty prio = VrcSerializedHelper.TryFindTopLevelProperty(so, "layerPriority");
                if (prio != null) prio.intValue = layerPriority;

                SerializedProperty mode = VrcSerializedHelper.TryFindTopLevelProperty(so, "mergeAnimatorMode");
                if (mode != null) VrcSerializedHelper.SetEnumByName(mode, mergeAnimatorMode);

                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(comp);
                context.MarkDirty();
                context.SaveIfNeeded();

                string path = context.IsPrefabAsset ? VrcSerializedHelper.GetRelativePath(context.Root, comp.gameObject) : VrcSerializedHelper.GetGameObjectPath(comp.gameObject);
                GameObject avatarRoot = FindAvatarRootFor(comp.gameObject, context.Root);
                var result = SummarizeMergeAnimator(comp, path, avatarRoot);
                context.ApplyReceiptFields(result, comp.gameObject);
                return result;
            }
        }

        public static Dictionary<string, object> ConfigureMenuInstaller(
            string target,
            string menuAssetPath,
            string installTargetMenuAssetPath = null,
            int? componentIndex = null,
            bool createNew = false)
        {
            // Validate assets BEFORE creating/ensuring any component.
            // Pass menuAssetPath: "" to explicitly clear menuToAppend to null.
            UnityEngine.Object menuObj = null;
            bool setMenu = menuAssetPath != null;
            if (!string.IsNullOrEmpty(menuAssetPath))
            {
                menuObj = VrcAvatarHelper.LoadMenuAsset(menuAssetPath);
            }

            UnityEngine.Object installTargetObj = null;
            bool setInstallTarget = installTargetMenuAssetPath != null;
            if (!string.IsNullOrEmpty(installTargetMenuAssetPath))
            {
                installTargetObj = VrcAvatarHelper.LoadMenuAsset(installTargetMenuAssetPath);
            }

            using (VrcSerializedHelper.TargetContext context = VrcSerializedHelper.ResolveTarget(target, includeInactive: true))
            {
                Type type = ResolveMaType("nadena.dev.modular_avatar.core.ModularAvatarMenuInstaller", MaMenuInstallerType);
                Component comp = EnsureOrSelectComponent(context.Root, type, componentIndex, createNew);
                Undo.RecordObject(comp, "UnityMCP Configure MA MenuInstaller");
                var so = new SerializedObject(comp);
                so.Update();

                if (setMenu)
                {
                    VrcSerializedHelper.FindTopLevelProperty(so, "menuToAppend").objectReferenceValue = menuObj;
                }

                if (setInstallTarget)
                {
                    SerializedProperty targetProp = VrcSerializedHelper.TryFindTopLevelProperty(so, "installTargetMenu");
                    if (targetProp != null)
                    {
                        targetProp.objectReferenceValue = installTargetObj;
                    }
                }

                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(comp);
                context.MarkDirty();
                context.SaveIfNeeded();

                var reroutes = CollectMenuInstallTargetReroutes(context.Root);
                string path = context.IsPrefabAsset ? VrcSerializedHelper.GetRelativePath(context.Root, comp.gameObject) : VrcSerializedHelper.GetGameObjectPath(comp.gameObject);
                var result = SummarizeMenuInstaller(comp, path, reroutes);
                context.ApplyReceiptFields(result, comp.gameObject);
                return result;
            }
        }

        public static Dictionary<string, object> ConfigureBoneProxy(
            string target,
            string humanBodyBone,
            string subPath = null,
            string attachmentMode = "AsChildAtRoot",
            bool matchScale = false,
            int? componentIndex = null,
            bool createNew = false)
        {
            using (VrcSerializedHelper.TargetContext context = VrcSerializedHelper.ResolveTarget(target, includeInactive: true))
            {
                // Validate enums BEFORE creating/ensuring any component.
                Type type = ResolveMaType("nadena.dev.modular_avatar.core.ModularAvatarBoneProxy", MaBoneProxyType);
                ValidateEnumValue(type, "boneReference", humanBodyBone);
                ValidateEnumValue(type, "attachmentMode", attachmentMode);

                Component comp = EnsureOrSelectComponent(context.Root, type, componentIndex, createNew);
                Undo.RecordObject(comp, "UnityMCP Configure MA BoneProxy");
                var so = new SerializedObject(comp);
                so.Update();

                SerializedProperty boneProp = VrcSerializedHelper.FindTopLevelProperty(so, "boneReference");
                string prevBone = VrcSerializedHelper.GetEnumName(boneProp);
                VrcSerializedHelper.SetEnumByName(boneProp, humanBodyBone);
                string newBone = VrcSerializedHelper.GetEnumName(boneProp);

                SerializedProperty subPathProp = VrcSerializedHelper.FindTopLevelProperty(so, "subPath");
                if (subPath != null)
                {
                    subPathProp.stringValue = subPath;
                }
                else if (!string.Equals(prevBone, newBone, StringComparison.Ordinal))
                {
                    // Reset stale subPath when changing boneReference without an explicit replacement.
                    subPathProp.stringValue = "";
                }

                VrcSerializedHelper.SetEnumByName(VrcSerializedHelper.FindTopLevelProperty(so, "attachmentMode"), attachmentMode);
                VrcSerializedHelper.FindTopLevelProperty(so, "matchScale").boolValue = matchScale;

                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(comp);
                context.MarkDirty();
                context.SaveIfNeeded();

                string path = context.IsPrefabAsset ? VrcSerializedHelper.GetRelativePath(context.Root, comp.gameObject) : VrcSerializedHelper.GetGameObjectPath(comp.gameObject);
                var result = SummarizeBoneProxy(comp, path);
                context.ApplyReceiptFields(result, comp.gameObject);
                return result;
            }
        }

        // ==================================================================
        // Internal Summaries
        // ==================================================================

        private static List<Dictionary<string, object>> DumpParameters(Component comp, out int syncedBits)
        {
            syncedBits = 0;
            var list = new List<Dictionary<string, object>>();
            var so = new SerializedObject(comp);
            SerializedProperty parameters = VrcSerializedHelper.TryFindTopLevelProperty(so, "parameters");
            if (parameters == null) return list;

            for (int i = 0; i < parameters.arraySize; i++)
            {
                SerializedProperty elem = parameters.GetArrayElementAtIndex(i);
                string name = (VrcSerializedHelper.TryFindRelativeProperty(elem, "nameOrPrefix")
                               ?? VrcSerializedHelper.TryFindRelativeProperty(elem, "name"))?.stringValue;
                string remapTo = VrcSerializedHelper.TryFindRelativeProperty(elem, "remapTo")?.stringValue;
                string syncType = VrcSerializedHelper.GetEnumName(VrcSerializedHelper.TryFindRelativeProperty(elem, "syncType"));
                bool saved = VrcSerializedHelper.TryFindRelativeProperty(elem, "saved")?.boolValue ?? false;
                bool isPrefix = VrcSerializedHelper.TryFindRelativeProperty(elem, "isPrefix")?.boolValue ?? false;
                bool localOnly = VrcSerializedHelper.TryFindRelativeProperty(elem, "localOnly")?.boolValue ?? false;
                bool internalParam = (VrcSerializedHelper.TryFindRelativeProperty(elem, "internalParameter")
                                      ?? VrcSerializedHelper.TryFindRelativeProperty(elem, "internal"))?.boolValue ?? false;
                int rawBitWidth = VrcSerializedHelper.TryFindRelativeProperty(elem, "bitWidth")?.intValue ?? 0;
                int effectiveBitWidth = string.Equals(syncType, "Bool", StringComparison.OrdinalIgnoreCase)
                    ? 1
                    : (rawBitWidth == 0 ? 8 : Mathf.Clamp(rawBitWidth, 2, 8));
                string representation = VrcSerializedHelper.GetEnumName(VrcSerializedHelper.TryFindRelativeProperty(elem, "representation")) ?? "Default";
                bool useCustomLerp = VrcSerializedHelper.TryFindRelativeProperty(elem, "useCustomLerpDuration")?.boolValue ?? false;
                float customLerpDuration = VrcSerializedHelper.TryFindRelativeProperty(elem, "customLerpDuration")?.floatValue ?? 0f;
                float defVal = VrcSerializedHelper.TryFindRelativeProperty(elem, "defaultValue")?.floatValue ?? 0f;
                bool hasExplicitDefault = VrcSerializedHelper.TryFindRelativeProperty(elem, "hasExplicitDefaultValue")?.boolValue ?? false;
                bool overrideAnimDefaults = VrcSerializedHelper.TryFindRelativeProperty(elem, "m_overrideAnimatorDefaults")?.boolValue ?? false;

                // Per MA's MAParametersIntrospection.cs: WantSynced = !p.localOnly && !animatorOnly.
                // internalParameter only sets IsHidden = true and mangles the name per component
                // instance; it STILL consumes its synced bits (1 or 2..8) when synced.
                bool countsTowardBudget = !localOnly && !isPrefix &&
                                          !string.Equals(syncType, "NotSynced", StringComparison.OrdinalIgnoreCase);
                int bits = countsTowardBudget ? VrcAvatarHelper.BitCostForType(syncType, true, rawBitWidth) : 0;
                syncedBits += bits;

                list.Add(new Dictionary<string, object>
                {
                    { "index", i },
                    { "nameOrPrefix", name },
                    { "remapTo", remapTo },
                    { "syncType", syncType },
                    { "bitWidth", rawBitWidth },
                    { "effectiveBitWidth", effectiveBitWidth },
                    { "representation", representation },
                    { "useCustomLerpDuration", useCustomLerp },
                    { "customLerpDuration", customLerpDuration },
                    { "defaultValue", defVal },
                    { "saved", saved },
                    { "isPrefix", isPrefix },
                    { "localOnly", localOnly },
                    { "internalParameter", internalParam },
                    { "hasExplicitDefaultValue", hasExplicitDefault },
                    { "overrideAnimatorDefaults", overrideAnimDefaults },
                    { "bitCost", bits }
                });
            }
            return list;
        }

        private static Dictionary<int, List<string>> CollectMenuInstallTargetReroutes(GameObject avatarRoot)
        {
            var map = new Dictionary<int, List<string>>();
            if (avatarRoot == null) return map;

            foreach (Component comp in avatarRoot.GetComponentsInChildren<Component>(true))
            {
                if (comp == null || comp.GetType().Name != "ModularAvatarMenuInstallTarget") continue;
                var so = new SerializedObject(comp);
                UnityEngine.Object target = VrcSerializedHelper.TryFindTopLevelProperty(so, "installer")?.objectReferenceValue;
                if (target == null) continue;
                int id = target.GetInstanceID();
                if (!map.TryGetValue(id, out var list))
                {
                    list = new List<string>();
                    map[id] = list;
                }
                string label = VrcSerializedHelper.GetGameObjectPath(comp.gameObject);
                if (comp is Behaviour b && !b.enabled) label += " (disabled, still reroutes)";
                list.Add(label);
            }
            return map;
        }

        private static Dictionary<string, object> ResolveAvatarObjectReference(SerializedProperty objRefProp, GameObject avatarRoot)
        {
            if (objRefProp == null) return null;

            string refPath = VrcSerializedHelper.TryFindRelativeProperty(objRefProp, "referencePath")?.stringValue ?? "";
            GameObject targetObj = VrcSerializedHelper.TryFindRelativeProperty(objRefProp, "targetObject")?.objectReferenceValue as GameObject;
            bool isSentinel = string.Equals(refPath, "$$$AVATAR_ROOT$$$", StringComparison.Ordinal);

            GameObject resolved = null;
            string resolutionSource = "unresolved";
            if (avatarRoot != null && targetObj != null && targetObj.transform.IsChildOf(avatarRoot.transform))
            {
                resolved = targetObj;
                resolutionSource = "targetObject";
            }
            else if (avatarRoot != null && isSentinel)
            {
                resolved = avatarRoot;
                resolutionSource = "avatarRootSentinel";
            }
            else if (avatarRoot != null && !string.IsNullOrEmpty(refPath))
            {
                Transform t = avatarRoot.transform.Find(refPath);
                if (t != null)
                {
                    resolved = t.gameObject;
                    resolutionSource = "referencePath";
                }
            }

            bool disagreement = false;
            if (avatarRoot != null && targetObj != null && !string.IsNullOrEmpty(refPath))
            {
                if (isSentinel)
                {
                    disagreement = targetObj != avatarRoot;
                }
                else
                {
                    Transform byPath = avatarRoot.transform.Find(refPath);
                    string targetRel = VrcSerializedHelper.GetRelativePath(avatarRoot, targetObj);
                    disagreement = (byPath == null || byPath.gameObject != targetObj) &&
                                   !string.Equals(targetRel, refPath, StringComparison.Ordinal);
                }
            }

            return new Dictionary<string, object>
            {
                { "referencePath", refPath },
                { "targetObjectPath", targetObj != null ? VrcSerializedHelper.GetGameObjectPath(targetObj) : null },
                { "targetObjectInstanceId", targetObj != null ? (object)targetObj.GetInstanceID() : null },
                { "resolvedPath", resolved != null ? VrcSerializedHelper.GetGameObjectPath(resolved) : null },
                { "resolutionSource", resolutionSource },
                { "isAvatarRootSentinel", isSentinel },
                { "disagreement", disagreement }
            };
        }

        private static GameObject FindAvatarRootFor(GameObject go, GameObject fallback)
        {
            if (go == null) return fallback;
            Type descType = VrcAvatarHelper.DescriptorType;
            Type legacyType = VrcAvatarHelper.LegacyDescriptorType;
            Transform cur = go.transform;
            while (cur != null)
            {
                if ((descType != null && cur.GetComponent(descType) != null) ||
                    (legacyType != null && cur.GetComponent(legacyType) != null))
                {
                    return cur.gameObject;
                }
                cur = cur.parent;
            }
            return fallback;
        }

        private static Dictionary<string, object> SummarizeMergeAnimator(Component comp, string path, GameObject avatarRoot)
        {
            var so = new SerializedObject(comp);
            UnityEngine.Object anim = VrcSerializedHelper.TryFindTopLevelProperty(so, "animator")?.objectReferenceValue;
            SerializedProperty relRoot = VrcSerializedHelper.TryFindTopLevelProperty(so, "relativePathRoot");
            return new Dictionary<string, object>
            {
                { "path", path },
                { "animator", anim != null ? AssetDatabase.GetAssetPath(anim) : null },
                { "layerType", VrcSerializedHelper.GetEnumName(VrcSerializedHelper.TryFindTopLevelProperty(so, "layerType")) },
                { "pathMode", VrcSerializedHelper.GetEnumName(VrcSerializedHelper.TryFindTopLevelProperty(so, "pathMode")) },
                { "matchAvatarWriteDefaults", VrcSerializedHelper.TryFindTopLevelProperty(so, "matchAvatarWriteDefaults")?.boolValue },
                { "deleteAttachedAnimator", VrcSerializedHelper.TryFindTopLevelProperty(so, "deleteAttachedAnimator")?.boolValue },
                { "layerPriority", VrcSerializedHelper.TryFindTopLevelProperty(so, "layerPriority")?.intValue },
                { "mergeAnimatorMode", VrcSerializedHelper.GetEnumName(VrcSerializedHelper.TryFindTopLevelProperty(so, "mergeAnimatorMode")) },
                { "relativePathRoot", ResolveAvatarObjectReference(relRoot, avatarRoot) }
            };
        }

        private static Dictionary<string, object> SummarizeMenuInstaller(Component comp, string path, Dictionary<int, List<string>> reroutes)
        {
            var so = new SerializedObject(comp);
            UnityEngine.Object toAppend = VrcSerializedHelper.TryFindTopLevelProperty(so, "menuToAppend")?.objectReferenceValue;
            UnityEngine.Object installTarget = VrcSerializedHelper.TryFindTopLevelProperty(so, "installTargetMenu")?.objectReferenceValue;

            var menuSources = new List<string>();
            foreach (Component sibling in comp.gameObject.GetComponents<Component>())
            {
                if (sibling == null) continue;
                string sn = sibling.GetType().Name;
                if (sn == "ModularAvatarMenuItem" || sn == "ModularAvatarMenuGroup")
                {
                    menuSources.Add(sn);
                }
            }

            List<string> reroutedBy = null;
            if (reroutes != null && reroutes.TryGetValue(comp.GetInstanceID(), out var list))
            {
                reroutedBy = list;
            }

            return new Dictionary<string, object>
            {
                { "path", path },
                { "enabled", comp is Behaviour b ? b.enabled : true },
                { "menuToAppend", toAppend != null ? AssetDatabase.GetAssetPath(toAppend) : null },
                { "installTargetMenu", installTarget != null ? AssetDatabase.GetAssetPath(installTarget) : null },
                { "menuSources", menuSources },
                { "reroutedByInstallTargets", reroutedBy ?? new List<string>() },
                { "installTargetOverriddenByReroute", reroutedBy != null && reroutedBy.Count > 0 }
            };
        }

        private static Dictionary<string, object> SummarizeMenuItem(Component comp, string path)
        {
            var so = new SerializedObject(comp);
            string label = VrcSerializedHelper.TryFindTopLevelProperty(so, "label")?.stringValue;
            SerializedProperty ctrl = VrcSerializedHelper.TryFindTopLevelProperty(so, "Control");
            string ctrlType = null, paramName = null;
            float val = 0f;
            if (ctrl != null)
            {
                ctrlType = VrcSerializedHelper.GetEnumName(VrcSerializedHelper.TryFindRelativeProperty(ctrl, "type"));
                SerializedProperty paramProp = VrcSerializedHelper.TryFindRelativeProperty(ctrl, "parameter");
                if (paramProp != null)
                    paramName = VrcSerializedHelper.TryFindRelativeProperty(paramProp, "name")?.stringValue;
                val = VrcSerializedHelper.TryFindRelativeProperty(ctrl, "value")?.floatValue ?? 0f;
            }
            return new Dictionary<string, object>
            {
                { "path", path },
                { "label", string.IsNullOrEmpty(label) ? comp.gameObject.name : label },
                { "controlType", ctrlType },
                { "parameter", paramName },
                { "value", val },
                { "menuSource", VrcSerializedHelper.GetEnumName(VrcSerializedHelper.TryFindTopLevelProperty(so, "MenuSource")) },
                { "isSynced", VrcSerializedHelper.TryFindTopLevelProperty(so, "isSynced")?.boolValue },
                { "isSaved", VrcSerializedHelper.TryFindTopLevelProperty(so, "isSaved")?.boolValue },
                { "isDefault", VrcSerializedHelper.TryFindTopLevelProperty(so, "isDefault")?.boolValue },
                { "automaticValue", VrcSerializedHelper.TryFindTopLevelProperty(so, "automaticValue")?.boolValue }
            };
        }

        private static Dictionary<string, object> SummarizeObjectToggle(Component comp, string path, GameObject avatarRoot)
        {
            var so = new SerializedObject(comp);
            var objects = new List<Dictionary<string, object>>();
            SerializedProperty arr = VrcSerializedHelper.TryFindTopLevelProperty(so, "m_objects");
            if (arr != null && arr.isArray)
            {
                for (int i = 0; i < arr.arraySize; i++)
                {
                    SerializedProperty elem = arr.GetArrayElementAtIndex(i);
                    SerializedProperty objRef = VrcSerializedHelper.TryFindRelativeProperty(elem, "Object");
                    bool active = VrcSerializedHelper.TryFindRelativeProperty(elem, "Active")?.boolValue ?? false;
                    objects.Add(new Dictionary<string, object>
                    {
                        { "object", ResolveAvatarObjectReference(objRef, avatarRoot) },
                        { "referencePath", objRef != null ? VrcSerializedHelper.TryFindRelativeProperty(objRef, "referencePath")?.stringValue : null },
                        { "active", active }
                    });
                }
            }
            return new Dictionary<string, object>
            {
                { "path", path },
                { "objects", objects }
            };
        }

        private static Dictionary<string, object> SummarizeBoneProxy(Component comp, string path)
        {
            var so = new SerializedObject(comp);
            return new Dictionary<string, object>
            {
                { "path", path },
                { "boneReference", VrcSerializedHelper.GetEnumName(VrcSerializedHelper.TryFindTopLevelProperty(so, "boneReference")) },
                { "subPath", VrcSerializedHelper.TryFindTopLevelProperty(so, "subPath")?.stringValue },
                { "attachmentMode", VrcSerializedHelper.GetEnumName(VrcSerializedHelper.TryFindTopLevelProperty(so, "attachmentMode")) },
                { "matchScale", VrcSerializedHelper.TryFindTopLevelProperty(so, "matchScale")?.boolValue }
            };
        }

        private static Dictionary<string, object> SummarizeMergeArmature(Component comp, string path, GameObject avatarRoot)
        {
            var so = new SerializedObject(comp);
            SerializedProperty mergeTarget = VrcSerializedHelper.TryFindTopLevelProperty(so, "mergeTarget");
            return new Dictionary<string, object>
            {
                { "path", path },
                { "mergeTarget", ResolveAvatarObjectReference(mergeTarget, avatarRoot) },
                { "prefix", VrcSerializedHelper.TryFindTopLevelProperty(so, "prefix")?.stringValue },
                { "suffix", VrcSerializedHelper.TryFindTopLevelProperty(so, "suffix")?.stringValue },
                { "lockMode", VrcSerializedHelper.GetEnumName(VrcSerializedHelper.TryFindTopLevelProperty(so, "LockMode")) },
                { "mangleNames", VrcSerializedHelper.TryFindTopLevelProperty(so, "mangleNames")?.boolValue }
            };
        }

        private static Type ResolveMaType(string fullTypeName, string shortTypeName)
        {
            Type type = VrcSerializedHelper.FindType(fullTypeName) ?? VrcSerializedHelper.FindType(shortTypeName);
            if (type == null || !typeof(Component).IsAssignableFrom(type))
                throw new InvalidOperationException($"Modular Avatar type '{fullTypeName}' not found. Is Modular Avatar installed?");
            return type;
        }

        private static void ValidateEnumValue(Type componentType, string fieldName, string value, bool required = true)
        {
            var field = componentType.GetField(fieldName, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            if (field == null || !field.FieldType.IsEnum)
            {
                if (required) throw new InvalidOperationException($"Enum field '{fieldName}' not found on '{componentType.Name}'.");
                return;
            }
            if (string.IsNullOrWhiteSpace(value))
                throw new ArgumentException($"Enum value for '{fieldName}' cannot be empty. Valid values: {string.Join(" | ", Enum.GetNames(field.FieldType))}");
            string trimmed = value.Trim();
            foreach (string name in Enum.GetNames(field.FieldType))
            {
                if (string.Equals(name, trimmed, StringComparison.OrdinalIgnoreCase)) return;
            }
            throw new ArgumentException($"Invalid '{fieldName}' value '{value}'. Valid values: {string.Join(" | ", Enum.GetNames(field.FieldType))}");
        }

        private static Component EnsureOrSelectComponent(GameObject go, Type type, int? componentIndex, bool createNew)
        {
            if (createNew)
            {
                return Undo.AddComponent(go, type);
            }

            Component[] existing = go.GetComponents(type);
            if (existing == null || existing.Length == 0)
            {
                return Undo.AddComponent(go, type);
            }

            if (componentIndex.HasValue)
            {
                int idx = componentIndex.Value;
                if (idx < 0 || idx >= existing.Length)
                    throw new ArgumentOutOfRangeException(nameof(componentIndex), $"Component index {idx} out of range (found {existing.Length} '{type.Name}' components on '{go.name}').");
                return existing[idx];
            }

            if (existing.Length > 1)
            {
                throw new InvalidOperationException(
                    $"GameObject '{go.name}' has {existing.Length} '{type.Name}' components; pass explicit componentIndex (0..{existing.Length - 1}) or createNew=true.");
            }
            return existing[0];
        }

        // Unity's InsertArrayElementAtIndex clones the previous element in non-empty arrays.
        // Reset every field explicitly before applying caller-supplied values.
        private static void ResetMaParameterElement(SerializedProperty elem)
        {
            SerializedProperty nameProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "nameOrPrefix")
                                          ?? VrcSerializedHelper.TryFindRelativeProperty(elem, "name");
            if (nameProp != null) nameProp.stringValue = "";

            SerializedProperty remapProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "remapTo");
            if (remapProp != null) remapProp.stringValue = "";

            SerializedProperty internalProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "internalParameter")
                                              ?? VrcSerializedHelper.TryFindRelativeProperty(elem, "internal");
            if (internalProp != null) internalProp.boolValue = false;

            SerializedProperty prefixProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "isPrefix");
            if (prefixProp != null) prefixProp.boolValue = false;

            SerializedProperty syncProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "syncType");
            if (syncProp != null && syncProp.propertyType == SerializedPropertyType.Enum)
                syncProp.enumValueIndex = 0; // ParameterSyncType.NotSynced

            SerializedProperty localProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "localOnly");
            if (localProp != null) localProp.boolValue = false;

            SerializedProperty bitWidthProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "bitWidth");
            if (bitWidthProp != null) bitWidthProp.intValue = 0;

            SerializedProperty repProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "representation");
            if (repProp != null && repProp.propertyType == SerializedPropertyType.Enum)
                repProp.enumValueIndex = 0; // ParameterRepresentation.Default

            SerializedProperty useLerpProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "useCustomLerpDuration");
            if (useLerpProp != null) useLerpProp.boolValue = false;

            SerializedProperty lerpProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "customLerpDuration");
            if (lerpProp != null) lerpProp.floatValue = 0f;

            SerializedProperty defaultProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "defaultValue");
            if (defaultProp != null) defaultProp.floatValue = 0f;

            SerializedProperty savedProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "saved");
            if (savedProp != null) savedProp.boolValue = true;

            SerializedProperty explicitDefaultProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "hasExplicitDefaultValue");
            if (explicitDefaultProp != null) explicitDefaultProp.boolValue = false;

            SerializedProperty overrideAnimProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "m_overrideAnimatorDefaults");
            if (overrideAnimProp != null) overrideAnimProp.boolValue = false;
        }

        private static void ApplyMaParameterFields(SerializedProperty elem, IDictionary<string, object> param)
        {
            if (param == null) throw new ArgumentNullException(nameof(param));
            bool hasExplicitFlagProvided = ContainsKeyIgnoreCase(param, "hasExplicitDefaultValue");
            bool defaultValueProvided = ContainsKeyIgnoreCase(param, "defaultValue") || ContainsKeyIgnoreCase(param, "default");

            foreach (KeyValuePair<string, object> kv in param)
            {
                switch (kv.Key.ToLowerInvariant())
                {
                    case "nameorprefix":
                    case "name":
                        {
                            SerializedProperty p = VrcSerializedHelper.TryFindRelativeProperty(elem, "nameOrPrefix")
                                                   ?? VrcSerializedHelper.FindRelativeProperty(elem, "name");
                            p.stringValue = VrcSerializedHelper.ToText(kv.Value) ?? "";
                            break;
                        }
                    case "remapto":
                        VrcSerializedHelper.FindRelativeProperty(elem, "remapTo").stringValue = VrcSerializedHelper.ToText(kv.Value) ?? "";
                        break;
                    case "synctype":
                        VrcSerializedHelper.SetEnumByName(VrcSerializedHelper.FindRelativeProperty(elem, "syncType"), VrcSerializedHelper.ToText(kv.Value));
                        break;
                    case "bitwidth":
                        {
                            int bw = (int)VrcSerializedHelper.ToLong(kv.Value);
                            if (bw != 0 && bw != 1 && (bw < 2 || bw > 8))
                                throw new ArgumentOutOfRangeException("bitWidth", $"bitWidth must be 0 (default 8), 1 (Bool), or 2..8 (Int/Float); got {bw}.");
                            SerializedProperty p = VrcSerializedHelper.FindRelativeProperty(elem, "bitWidth");
                            p.intValue = bw;
                            break;
                        }
                    case "representation":
                        {
                            SerializedProperty p = VrcSerializedHelper.FindRelativeProperty(elem, "representation");
                            VrcSerializedHelper.SetEnumByName(p, VrcSerializedHelper.ToText(kv.Value));
                            break;
                        }
                    case "usecustomlerpduration":
                        {
                            SerializedProperty p = VrcSerializedHelper.FindRelativeProperty(elem, "useCustomLerpDuration");
                            p.boolValue = VrcSerializedHelper.ToBool(kv.Value);
                            break;
                        }
                    case "customlerpduration":
                        {
                            float dur = (float)VrcSerializedHelper.ToDouble(kv.Value);
                            if (dur < 0f || dur > 300f)
                                throw new ArgumentOutOfRangeException("customLerpDuration", $"customLerpDuration must be in range 0..300; got {dur}.");
                            SerializedProperty p = VrcSerializedHelper.FindRelativeProperty(elem, "customLerpDuration");
                            p.floatValue = dur;
                            break;
                        }
                    case "defaultvalue":
                    case "default":
                        VrcSerializedHelper.FindRelativeProperty(elem, "defaultValue").floatValue = (float)VrcSerializedHelper.ToDouble(kv.Value);
                        break;
                    case "saved":
                        VrcSerializedHelper.FindRelativeProperty(elem, "saved").boolValue = VrcSerializedHelper.ToBool(kv.Value);
                        break;
                    case "isprefix":
                        VrcSerializedHelper.FindRelativeProperty(elem, "isPrefix").boolValue = VrcSerializedHelper.ToBool(kv.Value);
                        break;
                    case "localonly":
                        VrcSerializedHelper.FindRelativeProperty(elem, "localOnly").boolValue = VrcSerializedHelper.ToBool(kv.Value);
                        break;
                    case "internalparameter":
                    case "internal":
                        {
                            SerializedProperty p = VrcSerializedHelper.TryFindRelativeProperty(elem, "internalParameter")
                                                   ?? VrcSerializedHelper.FindRelativeProperty(elem, "internal");
                            p.boolValue = VrcSerializedHelper.ToBool(kv.Value);
                            break;
                        }
                    case "hasexplicitdefaultvalue":
                        {
                            SerializedProperty p = VrcSerializedHelper.TryFindRelativeProperty(elem, "hasExplicitDefaultValue");
                            if (p != null) p.boolValue = VrcSerializedHelper.ToBool(kv.Value);
                            break;
                        }
                    case "m_overrideanimatordefaults":
                    case "overrideanimatordefaults":
                        {
                            SerializedProperty p = VrcSerializedHelper.TryFindRelativeProperty(elem, "m_overrideAnimatorDefaults");
                            if (p != null) p.boolValue = VrcSerializedHelper.ToBool(kv.Value);
                            break;
                        }
                    default:
                        throw new ArgumentException($"Unknown MA parameter field '{kv.Key}'.");
                }
            }

            if (defaultValueProvided && !hasExplicitFlagProvided)
            {
                SerializedProperty explicitDefaultProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "hasExplicitDefaultValue");
                if (explicitDefaultProp != null) explicitDefaultProp.boolValue = true;
            }

            // Validate final bitWidth vs syncType combination
            string finalSync = VrcSerializedHelper.GetEnumName(VrcSerializedHelper.TryFindRelativeProperty(elem, "syncType"));
            SerializedProperty finalBwProp = VrcSerializedHelper.TryFindRelativeProperty(elem, "bitWidth");
            if (finalBwProp != null)
            {
                int finalBw = finalBwProp.intValue;
                bool isBool = string.Equals(finalSync, "Bool", StringComparison.OrdinalIgnoreCase);
                bool isNumeric = string.Equals(finalSync, "Int", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(finalSync, "Float", StringComparison.OrdinalIgnoreCase);
                if (isBool && finalBw != 0 && finalBw != 1)
                    throw new ArgumentOutOfRangeException("bitWidth", $"Bool parameter bitWidth must be 0 or 1; got {finalBw}.");
                if (isNumeric && finalBw != 0 && (finalBw < 2 || finalBw > 8))
                    throw new ArgumentOutOfRangeException("bitWidth", $"{finalSync} parameter bitWidth must be 0 (default 8) or 2..8; got {finalBw}.");
            }
        }

        private static List<int> FindMaParameterMatches(SerializedProperty parameters, string nameOrPrefix, bool? isPrefix)
        {
            var matches = new List<int>();
            for (int i = 0; i < parameters.arraySize; i++)
            {
                SerializedProperty elem = parameters.GetArrayElementAtIndex(i);
                SerializedProperty np = VrcSerializedHelper.TryFindRelativeProperty(elem, "nameOrPrefix")
                                        ?? VrcSerializedHelper.TryFindRelativeProperty(elem, "name");
                if (np == null || !string.Equals(np.stringValue, nameOrPrefix, StringComparison.Ordinal))
                    continue;
                if (isPrefix.HasValue)
                {
                    bool elemPrefix = VrcSerializedHelper.TryFindRelativeProperty(elem, "isPrefix")?.boolValue ?? false;
                    if (elemPrefix != isPrefix.Value) continue;
                }
                matches.Add(i);
            }
            return matches;
        }

        private static int ResolveMaParameterIndex(SerializedProperty parameters, int parameterIndex, string nameOrPrefix, bool? isPrefix)
        {
            if (parameterIndex >= 0)
            {
                if (parameterIndex >= parameters.arraySize)
                    throw new ArgumentOutOfRangeException(nameof(parameterIndex), $"Index {parameterIndex} out of range (size {parameters.arraySize}).");
                return parameterIndex;
            }
            if (!string.IsNullOrEmpty(nameOrPrefix))
            {
                var matches = FindMaParameterMatches(parameters, nameOrPrefix, isPrefix);
                if (matches.Count == 1) return matches[0];
                if (matches.Count > 1)
                {
                    throw new InvalidOperationException(
                        $"MA parameter '{nameOrPrefix}' matched {matches.Count} entries at indices [{string.Join(", ", matches)}]; specify parameterIndex or isPrefix.");
                }
                throw new InvalidOperationException($"MA parameter '{nameOrPrefix}' not found (exact case-sensitive match).");
            }
            throw new ArgumentException("Provide either parameterIndex or nameOrPrefix.");
        }

        private static string GetStringIgnoreCase(IDictionary<string, object> dict, string key)
        {
            if (dict == null) return null;
            foreach (KeyValuePair<string, object> kv in dict)
            {
                if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
                    return VrcSerializedHelper.ToText(kv.Value);
            }
            return null;
        }

        private static bool? GetBoolIgnoreCase(IDictionary<string, object> dict, string key)
        {
            if (dict == null) return null;
            foreach (KeyValuePair<string, object> kv in dict)
            {
                if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
                    return VrcSerializedHelper.ToBool(kv.Value);
            }
            return null;
        }

        private static bool ContainsKeyIgnoreCase(IDictionary<string, object> dict, string key)
        {
            foreach (string k in dict.Keys)
            {
                if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
    }
}
