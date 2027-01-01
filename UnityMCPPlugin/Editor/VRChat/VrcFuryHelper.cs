// Zero-compile-dependency helper for VRCFury 1.x [SerializeReference] FeatureModel components.

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace UnityMCP.VRChatUtils
{
    /// <summary>
    /// Decodes and edits VRCFury components whose feature payloads live in [SerializeReference]
    /// fields (VF.Model.VRCFury.content : FeatureModel).
    /// </summary>
    public static class VrcFuryHelper
    {
        private const string VrcFuryTypeFullName = "VF.Model.VRCFury";

        public static Dictionary<string, object> SummarizeOnAvatar(GameObject avatarRoot)
        {
            var featureCounts = new Dictionary<string, int>();
            var features = new List<Dictionary<string, object>>();
            var otherVrcFuryComponents = new List<Dictionary<string, object>>();
            var componentIndexByGo = new Dictionary<int, int>();
            int totalComponents = 0;
            int skippedEditorOnlyCount = 0;

            if (avatarRoot != null)
            {
                foreach (Component comp in avatarRoot.GetComponentsInChildren<Component>(true))
                {
                    if (comp == null) continue;
                    string fullName = comp.GetType().FullName ?? comp.GetType().Name;
                    if (fullName.IndexOf("VF.", StringComparison.Ordinal) != 0 &&
                        fullName.IndexOf("VRCFury", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }
                    if (VrcSerializedHelper.IsEditorOnlyInHierarchy(comp.transform, avatarRoot.transform))
                    {
                        skippedEditorOnlyCount++;
                        continue;
                    }

                    totalComponents++;
                    string path = VrcSerializedHelper.GetGameObjectPath(comp.gameObject);

                    if (fullName == VrcFuryTypeFullName || comp.GetType().Name == "VRCFury")
                    {
                        int goId = comp.gameObject.GetInstanceID();
                        componentIndexByGo.TryGetValue(goId, out int perObjIdx);
                        componentIndexByGo[goId] = perObjIdx + 1;

                        var so = new SerializedObject(comp);
                        SerializedProperty content = VrcSerializedHelper.TryFindTopLevelProperty(so, "content");
                        bool foundAny = false;

                        if (content != null && content.propertyType == SerializedPropertyType.ManagedReference &&
                            !string.IsNullOrEmpty(content.managedReferenceFullTypename))
                        {
                            foundAny = true;
                            string featureFullType = content.managedReferenceFullTypename;
                            string shortType = ExtractShortTypeName(featureFullType);
                            featureCounts.TryGetValue(shortType, out int cnt);
                            featureCounts[shortType] = cnt + 1;

                            features.Add(SummarizeFeature(path, comp, perObjIdx, featureFullType, shortType, content, isLegacyConfigEntry: false));
                        }

                        // Always inspect legacy config.features as well (VRCFury.GetAllFeatures returns both).
                        SerializedProperty config = VrcSerializedHelper.TryFindTopLevelProperty(so, "config");
                        SerializedProperty legacyFeatures = config != null
                            ? VrcSerializedHelper.TryFindRelativeProperty(config, "features")
                            : null;
                        if (legacyFeatures != null && legacyFeatures.isArray && legacyFeatures.arraySize > 0)
                        {
                            for (int i = 0; i < legacyFeatures.arraySize; i++)
                            {
                                foundAny = true;
                                SerializedProperty lf = legacyFeatures.GetArrayElementAtIndex(i);
                                string fType = lf.propertyType == SerializedPropertyType.ManagedReference
                                    ? lf.managedReferenceFullTypename
                                    : lf.type;
                                string shortType = ExtractShortTypeName(fType);
                                featureCounts.TryGetValue(shortType, out int cnt);
                                featureCounts[shortType] = cnt + 1;

                                var entry = SummarizeFeature(path, comp, perObjIdx, fType, shortType, lf, isLegacyConfigEntry: true);
                                entry["legacyConfigIndex"] = i;
                                features.Add(entry);
                            }
                        }

                        if (!foundAny)
                        {
                            features.Add(new Dictionary<string, object>
                            {
                                { "path", path },
                                { "gameObjectInstanceId", goId },
                                { "componentInstanceId", comp.GetInstanceID() },
                                { "componentIndex", perObjIdx },
                                { "featureType", "(empty)" },
                                { "somethingIsBroken", VrcSerializedHelper.TryFindTopLevelProperty(so, "somethingIsBroken")?.boolValue ?? false }
                            });
                        }
                    }
                    else if (otherVrcFuryComponents.Count < 100)
                    {
                        otherVrcFuryComponents.Add(new Dictionary<string, object>
                        {
                            { "path", path },
                            { "gameObjectInstanceId", comp.gameObject.GetInstanceID() },
                            { "componentInstanceId", comp.GetInstanceID() },
                            { "type", comp.GetType().Name },
                            { "fullType", fullName }
                        });
                    }
                }
            }

            return new Dictionary<string, object>
            {
                { "present", totalComponents > 0 },
                { "componentCount", totalComponents },
                { "skippedEditorOnlyCount", skippedEditorOnlyCount },
                { "featureCounts", featureCounts },
                { "features", features },
                { "otherComponents", otherVrcFuryComponents }
            };
        }

        public static Dictionary<string, object> InspectComponent(string target, int componentIndex = -1, int maxDepth = 6)
        {
            using (VrcSerializedHelper.TargetContext context = VrcSerializedHelper.ResolveTarget(target, includeInactive: true))
            {
                Component comp = VrcSerializedHelper.FindComponent(context.Root, VrcFuryTypeFullName, componentIndex, recursive: false, allowSubstring: false);
                var so = new SerializedObject(comp);
                so.Update();
                SerializedProperty content = VrcSerializedHelper.TryFindTopLevelProperty(so, "content");
                int clampedDepth = Mathf.Clamp(maxDepth, 1, 10);

                var result = new Dictionary<string, object>
                {
                    { "target", target },
                    { "path", context.IsPrefabAsset ? VrcSerializedHelper.GetRelativePath(context.Root, comp.gameObject) : VrcSerializedHelper.GetGameObjectPath(comp.gameObject) },
                    { "gameObjectInstanceId", context.IsPrefabAsset ? (object)null : comp.gameObject.GetInstanceID() },
                    { "componentInstanceId", context.IsPrefabAsset ? (object)null : comp.GetInstanceID() },
                    { "componentIndex", componentIndex >= 0 ? componentIndex : 0 },
                    { "componentType", comp.GetType().FullName },
                    { "somethingIsBroken", VrcSerializedHelper.TryFindTopLevelProperty(so, "somethingIsBroken")?.boolValue ?? false }
                };

                if (content != null && content.propertyType == SerializedPropertyType.ManagedReference)
                {
                    string fType = content.managedReferenceFullTypename;
                    result["featureType"] = ExtractShortTypeName(fType);
                    result["managedReferenceFullTypename"] = fType;
                    result["isLegacyFeatureModel"] = IsLegacyFeatureModelType(fType);
                    result["content"] = VrcSerializedHelper.ReadPropertyValue(content, clampedDepth);
                }

                // Also expose obsolete config.features entries when present so legacy data is never hidden.
                SerializedProperty config = VrcSerializedHelper.TryFindTopLevelProperty(so, "config");
                SerializedProperty legacyFeatures = config != null
                    ? VrcSerializedHelper.TryFindRelativeProperty(config, "features")
                    : null;
                if (legacyFeatures != null && legacyFeatures.isArray && legacyFeatures.arraySize > 0)
                {
                    var legacyList = new List<Dictionary<string, object>>();
                    for (int i = 0; i < legacyFeatures.arraySize; i++)
                    {
                        SerializedProperty lf = legacyFeatures.GetArrayElementAtIndex(i);
                        string lfType = lf.propertyType == SerializedPropertyType.ManagedReference
                            ? lf.managedReferenceFullTypename
                            : lf.type;
                        legacyList.Add(new Dictionary<string, object>
                        {
                            { "index", i },
                            { "featureType", ExtractShortTypeName(lfType) },
                            { "managedReferenceFullTypename", lfType },
                            { "legacy", true },
                            { "isLegacyFeatureModel", IsLegacyFeatureModelType(lfType) },
                            { "value", VrcSerializedHelper.ReadPropertyValue(lf, clampedDepth) }
                        });
                    }
                    result["legacyFeatures"] = legacyList;
                }

                return result;
            }
        }

        /// <summary>
        /// Sets a property inside a VRCFury component's [SerializeReference] content payload.
        /// Automatically prefixes "content." if propertyPath does not start with "content.", "config.", or "somethingIsBroken".
        /// </summary>
        public static Dictionary<string, object> SetFeatureProperty(
            string target,
            string propertyPath,
            object value,
            int componentIndex = -1)
        {
            if (string.IsNullOrWhiteSpace(propertyPath))
                throw new ArgumentException("propertyPath cannot be empty.");

            string trimmed = propertyPath.Trim();
            string fullPath = (trimmed.StartsWith("content.", StringComparison.OrdinalIgnoreCase) ||
                               trimmed.Equals("content", StringComparison.OrdinalIgnoreCase) ||
                               trimmed.StartsWith("config.", StringComparison.OrdinalIgnoreCase) ||
                               trimmed.Equals("somethingIsBroken", StringComparison.OrdinalIgnoreCase))
                ? trimmed
                : "content." + trimmed;

            return VrcSerializedHelper.SetComponentProperty(target, VrcFuryTypeFullName, fullPath, value, componentIndex, recursive: false, allowSubstring: false);
        }

        private static Dictionary<string, object> SummarizeFeature(
            string path,
            Component comp,
            int componentIndex,
            string fullType,
            string shortType,
            SerializedProperty content,
            bool isLegacyConfigEntry)
        {
            bool isLegacyModel = IsLegacyFeatureModelType(fullType);
            var summary = new Dictionary<string, object>
            {
                { "path", path },
                { "gameObjectInstanceId", comp.gameObject.GetInstanceID() },
                { "componentInstanceId", comp.GetInstanceID() },
                { "componentIndex", componentIndex },
                { "featureType", shortType },
                { "managedReferenceFullTypename", fullType }
            };
            if (isLegacyConfigEntry || isLegacyModel)
            {
                summary["legacy"] = true;
                summary["isLegacyFeatureModel"] = isLegacyModel;
            }

            if (string.Equals(shortType, "Toggle", StringComparison.OrdinalIgnoreCase))
            {
                summary["name"] = VrcSerializedHelper.TryFindRelativeProperty(content, "name")?.stringValue;
                summary["saved"] = VrcSerializedHelper.TryFindRelativeProperty(content, "saved")?.boolValue;
                summary["defaultOn"] = VrcSerializedHelper.TryFindRelativeProperty(content, "defaultOn")?.boolValue;
                summary["slider"] = VrcSerializedHelper.TryFindRelativeProperty(content, "slider")?.boolValue;
                summary["defaultSliderValue"] = VrcSerializedHelper.TryFindRelativeProperty(content, "defaultSliderValue")?.floatValue;
                summary["sliderInactiveAtZero"] = VrcSerializedHelper.TryFindRelativeProperty(content, "sliderInactiveAtZero")?.boolValue;
                summary["sliderBitWidthOverride"] = VrcSerializedHelper.TryFindRelativeProperty(content, "sliderBitWidthOverride")?.intValue;
                summary["holdButton"] = VrcSerializedHelper.TryFindRelativeProperty(content, "holdButton")?.boolValue;
                summary["exclusiveOffState"] = VrcSerializedHelper.TryFindRelativeProperty(content, "exclusiveOffState")?.boolValue;
                summary["enableExclusiveTag"] = VrcSerializedHelper.TryFindRelativeProperty(content, "enableExclusiveTag")?.boolValue;
                summary["exclusiveTag"] = VrcSerializedHelper.TryFindRelativeProperty(content, "exclusiveTag")?.stringValue;
                summary["securityEnabled"] = VrcSerializedHelper.TryFindRelativeProperty(content, "securityEnabled")?.boolValue;
                summary["useGlobalParam"] = VrcSerializedHelper.TryFindRelativeProperty(content, "useGlobalParam")?.boolValue;
                summary["globalParam"] = VrcSerializedHelper.TryFindRelativeProperty(content, "globalParam")?.stringValue;
                summary["enableDriveGlobalParam"] = VrcSerializedHelper.TryFindRelativeProperty(content, "enableDriveGlobalParam")?.boolValue;
                summary["driveGlobalParam"] = VrcSerializedHelper.TryFindRelativeProperty(content, "driveGlobalParam")?.stringValue;
                summary["separateLocal"] = VrcSerializedHelper.TryFindRelativeProperty(content, "separateLocal")?.boolValue;
                summary["hasTransition"] = VrcSerializedHelper.TryFindRelativeProperty(content, "hasTransition")?.boolValue;
                summary["useIntNote"] = "Toggle.useInt is [NonSerialized] in VRCFury 1.1565.0 and is absent from serialized asset data.";

                SerializedProperty state = VrcSerializedHelper.TryFindRelativeProperty(content, "state");
                SerializedProperty actions = state != null ? VrcSerializedHelper.TryFindRelativeProperty(state, "actions") : null;
                summary["actionCount"] = actions != null && actions.isArray ? actions.arraySize : 0;
            }
            else if (string.Equals(shortType, "FullController", StringComparison.OrdinalIgnoreCase))
            {
                var controllers = ReadGuidWrapperEntries(content, "controllers", "controller", "type", isEnum: true);
                var menus = ReadGuidWrapperEntries(content, "menus", "menu", "prefix", isEnum: false);
                var paramsAssets = ReadGuidWrapperEntries(content, "prms", "parameters", null, isEnum: false);
                var globalParams = ReadStringArray(content, "globalParams");

                summary["controllerCount"] = controllers.Count;
                summary["controllers"] = controllers;
                summary["menuCount"] = menus.Count;
                summary["menus"] = menus;
                summary["parametersAssetCount"] = paramsAssets.Count;
                summary["parametersAssets"] = paramsAssets;
                summary["globalParamCount"] = globalParams.Count;
                summary["globalParams"] = globalParams;
                summary["toggleParam"] = VrcSerializedHelper.TryFindRelativeProperty(content, "toggleParam")?.stringValue;
            }
            else if (string.Equals(shortType, "ArmatureLink", StringComparison.OrdinalIgnoreCase))
            {
                UnityEngine.Object propBoneObj = VrcSerializedHelper.TryFindRelativeProperty(content, "propBone")?.objectReferenceValue;
                summary["propBone"] = propBoneObj is GameObject pbGo
                    ? new Dictionary<string, object>
                    {
                        { "name", pbGo.name },
                        { "path", VrcSerializedHelper.GetGameObjectPath(pbGo) },
                        { "instanceId", pbGo.GetInstanceID() }
                    }
                    : null;

                var linkToList = new List<Dictionary<string, object>>();
                SerializedProperty linkToArr = VrcSerializedHelper.TryFindRelativeProperty(content, "linkTo");
                if (linkToArr != null && linkToArr.isArray)
                {
                    for (int i = 0; i < linkToArr.arraySize; i++)
                    {
                        SerializedProperty elem = linkToArr.GetArrayElementAtIndex(i);
                        bool useBone = VrcSerializedHelper.TryFindRelativeProperty(elem, "useBone")?.boolValue ?? false;
                        bool useObj = VrcSerializedHelper.TryFindRelativeProperty(elem, "useObj")?.boolValue ?? false;
                        string bone = VrcSerializedHelper.GetEnumName(VrcSerializedHelper.TryFindRelativeProperty(elem, "bone"));
                        UnityEngine.Object refObj = VrcSerializedHelper.TryFindRelativeProperty(elem, "obj")?.objectReferenceValue;
                        string offset = VrcSerializedHelper.TryFindRelativeProperty(elem, "offset")?.stringValue;
                        string mode = useBone ? "Bone" : (useObj ? "ObjectReference" : "ObjectPath");
                        linkToList.Add(new Dictionary<string, object>
                        {
                            { "mode", mode },
                            { "useBone", useBone },
                            { "bone", bone },
                            { "useObj", useObj },
                            { "obj", refObj is GameObject go ? VrcSerializedHelper.GetGameObjectPath(go) : refObj?.name },
                            { "offset", offset }
                        });
                    }
                }
                summary["linkTo"] = linkToList;
                summary["recursive"] = VrcSerializedHelper.TryFindRelativeProperty(content, "recursive")?.boolValue;
                summary["alignPosition"] = VrcSerializedHelper.TryFindRelativeProperty(content, "alignPosition")?.boolValue;
                summary["alignRotation"] = VrcSerializedHelper.TryFindRelativeProperty(content, "alignRotation")?.boolValue;
                summary["alignScale"] = VrcSerializedHelper.TryFindRelativeProperty(content, "alignScale")?.boolValue;
            }
            else
            {
                // Compact generic summary for any other FeatureModel subclass
                summary["fields"] = VrcSerializedHelper.ReadChildProperties(content, depth: 1);
            }

            return summary;
        }

        private static List<Dictionary<string, object>> ReadGuidWrapperEntries(
            SerializedProperty parent,
            string arrayName,
            string wrapperFieldName,
            string extraFieldName,
            bool isEnum)
        {
            var list = new List<Dictionary<string, object>>();
            SerializedProperty arr = VrcSerializedHelper.TryFindRelativeProperty(parent, arrayName);
            if (arr == null || !arr.isArray) return list;

            for (int i = 0; i < arr.arraySize; i++)
            {
                SerializedProperty elem = arr.GetArrayElementAtIndex(i);
                SerializedProperty wrapper = VrcSerializedHelper.TryFindRelativeProperty(elem, wrapperFieldName);
                var entry = new Dictionary<string, object>();
                if (wrapper != null)
                {
                    UnityEngine.Object obj = VrcSerializedHelper.TryFindRelativeProperty(wrapper, "objRef")?.objectReferenceValue;
                    string id = VrcSerializedHelper.TryFindRelativeProperty(wrapper, "id")?.stringValue;
                    entry["path"] = obj != null ? AssetDatabase.GetAssetPath(obj) : null;
                    entry["name"] = obj != null ? obj.name : null;
                    entry["id"] = string.IsNullOrEmpty(id) ? null : id;
                }
                if (!string.IsNullOrEmpty(extraFieldName))
                {
                    SerializedProperty extra = VrcSerializedHelper.TryFindRelativeProperty(elem, extraFieldName);
                    entry[extraFieldName] = extra == null
                        ? null
                        : (isEnum ? (object)VrcSerializedHelper.GetEnumName(extra) : extra.stringValue);
                }
                list.Add(entry);
            }
            return list;
        }

        private static List<string> ReadStringArray(SerializedProperty parent, string childName)
        {
            var list = new List<string>();
            SerializedProperty arr = VrcSerializedHelper.TryFindRelativeProperty(parent, childName);
            if (arr == null || !arr.isArray) return list;
            for (int i = 0; i < arr.arraySize; i++)
            {
                list.Add(arr.GetArrayElementAtIndex(i).stringValue);
            }
            return list;
        }

        private static bool IsLegacyFeatureModelType(string managedRefFullTypename)
        {
            if (string.IsNullOrEmpty(managedRefFullTypename)) return false;
            try
            {
                Type legacyBase = VrcSerializedHelper.FindType("VF.Model.Feature.LegacyFeatureModel");
                if (legacyBase == null) return false;
                int space = managedRefFullTypename.IndexOf(' ');
                string typeName = space >= 0 ? managedRefFullTypename.Substring(space + 1) : managedRefFullTypename;
                Type t = VrcSerializedHelper.FindType(typeName);
                return t != null && legacyBase.IsAssignableFrom(t);
            }
            catch
            {
                return false;
            }
        }

        private static string ExtractShortTypeName(string managedRefFullTypename)
        {
            if (string.IsNullOrEmpty(managedRefFullTypename)) return "(null)";
            // Unity format: "<AssemblyName> <Namespace.TypeName>"
            int space = managedRefFullTypename.IndexOf(' ');
            string typePart = space >= 0 ? managedRefFullTypename.Substring(space + 1) : managedRefFullTypename;
            int dot = typePart.LastIndexOf('.');
            return dot >= 0 ? typePart.Substring(dot + 1) : typePart;
        }
    }
}
