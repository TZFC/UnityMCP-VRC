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
                        mergeAnimators.Add(SummarizeMergeAnimator(comp, path));
                    }
                    else if (shortName == MaMenuInstallerType)
                    {
                        menuInstallers.Add(SummarizeMenuInstaller(comp, path));
                    }
                    else if (shortName == MaMenuItemType)
                    {
                        menuItems.Add(SummarizeMenuItem(comp, path));
                    }
                    else if (shortName == MaObjectToggleType)
                    {
                        objectToggles.Add(SummarizeObjectToggle(comp, path));
                    }
                    else if (shortName == MaBoneProxyType)
                    {
                        boneProxies.Add(SummarizeBoneProxy(comp, path));
                    }
                    else if (shortName == MaMergeArmatureType)
                    {
                        mergeArmatures.Add(SummarizeMergeArmature(comp, path));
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
                { "syncedBitsNote", "Edit-mode estimate including synced internalParameter entries (which still consume 1/8 bits per instance); deduplicates non-internal names across MA components, and excludes ModularAvatarMenuItem auto-params and custom bit widths." },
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
        /// Collects deduplicated synced MA parameter bit costs across non-EditorOnly components.
        /// Internal parameters are keyed per component instance ID because MA isolates them by
        /// renaming rather than skipping sync; non-internal parameters use remapTo ?? nameOrPrefix.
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
                AccumulateSyncedParameterBits(comp, dump, syncedBitsByKey);
            }
            return syncedBitsByKey;
        }

        private static void AccumulateSyncedParameterBits(
            Component comp,
            List<Dictionary<string, object>> dump,
            Dictionary<string, int> syncedBitsByKey)
        {
            int compId = comp.GetInstanceID();
            foreach (var p in dump)
            {
                int bits = p.TryGetValue("bitCost", out object b) ? Convert.ToInt32(b) : 0;
                if (bits <= 0) continue;

                bool isInternal = p.TryGetValue("internalParameter", out object ip) && ip is bool ipb && ipb;
                string name = p.TryGetValue("nameOrPrefix", out object n) ? n as string : "";
                string remapTo = p.TryGetValue("remapTo", out object r) ? r as string : "";

                string key = isInternal
                    ? $"__internal_{compId}_{name}"
                    : (!string.IsNullOrEmpty(remapTo) ? remapTo : (name ?? ""));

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
                List<Component> comps = VrcSerializedHelper.FindComponentsByTypeName(context.Root, MaParametersType);
                var result = new List<Dictionary<string, object>>();
                for (int i = 0; i < comps.Count; i++)
                {
                    var dump = DumpParameters(comps[i], out int bits);
                    result.Add(new Dictionary<string, object>
                    {
                        { "componentIndex", i },
                        { "path", VrcSerializedHelper.GetGameObjectPath(comps[i].gameObject) },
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
            int componentIndex = 0,
            int parameterIndex = -1)
        {
            using (VrcSerializedHelper.TargetContext context = VrcSerializedHelper.ResolveTarget(target, includeInactive: true))
            {
                Component comp = VrcSerializedHelper.FindComponent(context.Root, MaParametersType, componentIndex);
                Undo.RecordObject(comp, "UnityMCP MA SetParameter");
                var so = new SerializedObject(comp);
                so.Update();
                SerializedProperty parameters = VrcSerializedHelper.FindTopLevelProperty(so, "parameters");

                string act = (action ?? "").Trim().ToLowerInvariant();
                switch (act)
                {
                    case "add":
                        if (parameter == null || !ContainsKeyIgnoreCase(parameter, "nameOrPrefix") && !ContainsKeyIgnoreCase(parameter, "name"))
                            throw new ArgumentException("Adding an MA parameter requires parameter[\"nameOrPrefix\"].");
                        parameters.InsertArrayElementAtIndex(parameters.arraySize);
                        SerializedProperty addedElem = parameters.GetArrayElementAtIndex(parameters.arraySize - 1);
                        ResetMaParameterElement(addedElem);
                        ApplyMaParameterFields(addedElem, parameter);
                        break;
                    case "update":
                        {
                            int idx = ResolveMaParameterIndex(parameters, parameterIndex, nameOrPrefix);
                            ApplyMaParameterFields(parameters.GetArrayElementAtIndex(idx), parameter);
                            break;
                        }
                    case "remove":
                        {
                            int idx = ResolveMaParameterIndex(parameters, parameterIndex, nameOrPrefix);
                            parameters.DeleteArrayElementAtIndex(idx);
                            break;
                        }
                    default:
                        throw new ArgumentException($"Invalid action '{action}' (expected add, update, or remove).");
                }

                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(comp);
                context.MarkDirty();
                context.SaveIfNeeded();

                var updated = DumpParameters(comp, out int bits);
                return new Dictionary<string, object>
                {
                    { "component", comp.GetType().FullName },
                    { "path", VrcSerializedHelper.GetGameObjectPath(comp.gameObject) },
                    { "syncedBits", bits },
                    { "parameters", updated },
                    { "saved", true }
                };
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
            string mergeAnimatorMode = "Append")
        {
            using (VrcSerializedHelper.TargetContext context = VrcSerializedHelper.ResolveTarget(target, includeInactive: true))
            {
                Component comp = EnsureComponent(context.Root, "nadena.dev.modular_avatar.core.ModularAvatarMergeAnimator", MaMergeAnimatorType);
                Undo.RecordObject(comp, "UnityMCP Configure MA MergeAnimator");
                var so = new SerializedObject(comp);
                so.Update();

                if (!string.IsNullOrEmpty(animatorAssetPath))
                {
                    RuntimeAnimatorController ctrl = AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(animatorAssetPath);
                    if (ctrl == null) throw new InvalidOperationException($"AnimatorController not found: '{animatorAssetPath}'.");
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

                return SummarizeMergeAnimator(comp, VrcSerializedHelper.GetGameObjectPath(comp.gameObject));
            }
        }

        public static Dictionary<string, object> ConfigureMenuInstaller(
            string target,
            string menuAssetPath,
            string installTargetMenuAssetPath = null)
        {
            using (VrcSerializedHelper.TargetContext context = VrcSerializedHelper.ResolveTarget(target, includeInactive: true))
            {
                Component comp = EnsureComponent(context.Root, "nadena.dev.modular_avatar.core.ModularAvatarMenuInstaller", MaMenuInstallerType);
                Undo.RecordObject(comp, "UnityMCP Configure MA MenuInstaller");
                var so = new SerializedObject(comp);
                so.Update();

                if (!string.IsNullOrEmpty(menuAssetPath))
                {
                    UnityEngine.Object menu = VrcAvatarHelper.LoadMenuAsset(menuAssetPath);
                    VrcSerializedHelper.FindTopLevelProperty(so, "menuToAppend").objectReferenceValue = menu;
                }

                if (installTargetMenuAssetPath != null)
                {
                    SerializedProperty targetProp = VrcSerializedHelper.TryFindTopLevelProperty(so, "installTargetMenu");
                    if (targetProp != null)
                    {
                        targetProp.objectReferenceValue = string.IsNullOrEmpty(installTargetMenuAssetPath)
                            ? null
                            : VrcAvatarHelper.LoadMenuAsset(installTargetMenuAssetPath);
                    }
                }

                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(comp);
                context.MarkDirty();
                context.SaveIfNeeded();

                return SummarizeMenuInstaller(comp, VrcSerializedHelper.GetGameObjectPath(comp.gameObject));
            }
        }

        public static Dictionary<string, object> ConfigureBoneProxy(
            string target,
            string humanBodyBone,
            string subPath = null,
            string attachmentMode = "AsChildAtRoot",
            bool matchScale = false)
        {
            using (VrcSerializedHelper.TargetContext context = VrcSerializedHelper.ResolveTarget(target, includeInactive: true))
            {
                Component comp = EnsureComponent(context.Root, "nadena.dev.modular_avatar.core.ModularAvatarBoneProxy", MaBoneProxyType);
                Undo.RecordObject(comp, "UnityMCP Configure MA BoneProxy");
                var so = new SerializedObject(comp);
                so.Update();

                VrcSerializedHelper.SetEnumByName(VrcSerializedHelper.FindTopLevelProperty(so, "boneReference"), humanBodyBone);
                if (subPath != null)
                    VrcSerializedHelper.FindTopLevelProperty(so, "subPath").stringValue = subPath;
                VrcSerializedHelper.SetEnumByName(VrcSerializedHelper.FindTopLevelProperty(so, "attachmentMode"), attachmentMode);
                VrcSerializedHelper.FindTopLevelProperty(so, "matchScale").boolValue = matchScale;

                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(comp);
                context.MarkDirty();
                context.SaveIfNeeded();

                return SummarizeBoneProxy(comp, VrcSerializedHelper.GetGameObjectPath(comp.gameObject));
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
                float defVal = VrcSerializedHelper.TryFindRelativeProperty(elem, "defaultValue")?.floatValue ?? 0f;
                bool hasExplicitDefault = VrcSerializedHelper.TryFindRelativeProperty(elem, "hasExplicitDefaultValue")?.boolValue ?? false;
                bool overrideAnimDefaults = VrcSerializedHelper.TryFindRelativeProperty(elem, "m_overrideAnimatorDefaults")?.boolValue ?? false;

                // Per MA's MAParametersIntrospection.cs: WantSynced = !p.localOnly && !animatorOnly.
                // internalParameter only sets IsHidden = true and mangles the name per component
                // instance; it STILL consumes 1 or 8 synced bits when synced.
                bool countsTowardBudget = !localOnly && !isPrefix &&
                                          !string.Equals(syncType, "NotSynced", StringComparison.OrdinalIgnoreCase);
                int bits = countsTowardBudget ? VrcAvatarHelper.BitCostForType(syncType, true) : 0;
                syncedBits += bits;

                list.Add(new Dictionary<string, object>
                {
                    { "index", i },
                    { "nameOrPrefix", name },
                    { "remapTo", remapTo },
                    { "syncType", syncType },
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

        private static Dictionary<string, object> SummarizeMergeAnimator(Component comp, string path)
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
                { "relativePathRoot", relRoot != null ? VrcSerializedHelper.TryFindRelativeProperty(relRoot, "referencePath")?.stringValue : null }
            };
        }

        private static Dictionary<string, object> SummarizeMenuInstaller(Component comp, string path)
        {
            var so = new SerializedObject(comp);
            UnityEngine.Object toAppend = VrcSerializedHelper.TryFindTopLevelProperty(so, "menuToAppend")?.objectReferenceValue;
            UnityEngine.Object installTarget = VrcSerializedHelper.TryFindTopLevelProperty(so, "installTargetMenu")?.objectReferenceValue;
            return new Dictionary<string, object>
            {
                { "path", path },
                { "menuToAppend", toAppend != null ? AssetDatabase.GetAssetPath(toAppend) : null },
                { "installTargetMenu", installTarget != null ? AssetDatabase.GetAssetPath(installTarget) : null }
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

        private static Dictionary<string, object> SummarizeObjectToggle(Component comp, string path)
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
                    string refPath = objRef != null ? VrcSerializedHelper.TryFindRelativeProperty(objRef, "referencePath")?.stringValue : null;
                    bool active = VrcSerializedHelper.TryFindRelativeProperty(elem, "Active")?.boolValue ?? false;
                    objects.Add(new Dictionary<string, object> { { "referencePath", refPath }, { "active", active } });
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

        private static Dictionary<string, object> SummarizeMergeArmature(Component comp, string path)
        {
            var so = new SerializedObject(comp);
            SerializedProperty mergeTarget = VrcSerializedHelper.TryFindTopLevelProperty(so, "mergeTarget");
            return new Dictionary<string, object>
            {
                { "path", path },
                { "mergeTarget", mergeTarget != null ? VrcSerializedHelper.TryFindRelativeProperty(mergeTarget, "referencePath")?.stringValue : null },
                { "prefix", VrcSerializedHelper.TryFindTopLevelProperty(so, "prefix")?.stringValue },
                { "suffix", VrcSerializedHelper.TryFindTopLevelProperty(so, "suffix")?.stringValue },
                { "lockMode", VrcSerializedHelper.GetEnumName(VrcSerializedHelper.TryFindTopLevelProperty(so, "LockMode")) },
                { "mangleNames", VrcSerializedHelper.TryFindTopLevelProperty(so, "mangleNames")?.boolValue }
            };
        }

        private static Component EnsureComponent(GameObject go, string fullTypeName, string shortTypeName)
        {
            Type type = VrcSerializedHelper.FindType(fullTypeName) ?? VrcSerializedHelper.FindType(shortTypeName);
            if (type == null || !typeof(Component).IsAssignableFrom(type))
                throw new InvalidOperationException($"Modular Avatar type '{fullTypeName}' not found. Is Modular Avatar installed?");

            Component existing = go.GetComponent(type);
            if (existing != null) return existing;
            return Undo.AddComponent(go, type);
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
        }

        private static int ResolveMaParameterIndex(SerializedProperty parameters, int parameterIndex, string nameOrPrefix)
        {
            if (parameterIndex >= 0)
            {
                if (parameterIndex >= parameters.arraySize)
                    throw new ArgumentOutOfRangeException(nameof(parameterIndex), $"Index {parameterIndex} out of range (size {parameters.arraySize}).");
                return parameterIndex;
            }
            if (!string.IsNullOrEmpty(nameOrPrefix))
            {
                for (int i = 0; i < parameters.arraySize; i++)
                {
                    SerializedProperty np = VrcSerializedHelper.TryFindRelativeProperty(parameters.GetArrayElementAtIndex(i), "nameOrPrefix")
                                            ?? VrcSerializedHelper.TryFindRelativeProperty(parameters.GetArrayElementAtIndex(i), "name");
                    if (np != null && np.stringValue.Equals(nameOrPrefix, StringComparison.OrdinalIgnoreCase))
                        return i;
                }
                throw new InvalidOperationException($"MA parameter '{nameOrPrefix}' not found.");
            }
            throw new ArgumentException("Provide either parameterIndex or nameOrPrefix.");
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
