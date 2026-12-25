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
                        var so = new SerializedObject(comp);
                        SerializedProperty content = VrcSerializedHelper.TryFindTopLevelProperty(so, "content");
                        if (content != null && content.propertyType == SerializedPropertyType.ManagedReference &&
                            !string.IsNullOrEmpty(content.managedReferenceFullTypename))
                        {
                            string featureFullType = content.managedReferenceFullTypename;
                            string shortType = ExtractShortTypeName(featureFullType);
                            featureCounts.TryGetValue(shortType, out int cnt);
                            featureCounts[shortType] = cnt + 1;

                            features.Add(SummarizeFeature(path, comp, featureFullType, shortType, content));
                        }
                        else
                        {
                            // Check legacy config.features list if present
                            SerializedProperty config = VrcSerializedHelper.TryFindTopLevelProperty(so, "config");
                            SerializedProperty legacyFeatures = config != null
                                ? VrcSerializedHelper.TryFindRelativeProperty(config, "features")
                                : null;
                            if (legacyFeatures != null && legacyFeatures.isArray && legacyFeatures.arraySize > 0)
                            {
                                for (int i = 0; i < legacyFeatures.arraySize; i++)
                                {
                                    SerializedProperty lf = legacyFeatures.GetArrayElementAtIndex(i);
                                    string fType = lf.propertyType == SerializedPropertyType.ManagedReference
                                        ? lf.managedReferenceFullTypename
                                        : lf.type;
                                    string shortType = ExtractShortTypeName(fType);
                                    featureCounts.TryGetValue(shortType, out int cnt);
                                    featureCounts[shortType] = cnt + 1;
                                    features.Add(new Dictionary<string, object>
                                    {
                                        { "path", path },
                                        { "featureType", shortType },
                                        { "managedReferenceFullTypename", fType },
                                        { "legacy", true }
                                    });
                                }
                            }
                            else
                            {
                                features.Add(new Dictionary<string, object>
                                {
                                    { "path", path },
                                    { "featureType", "(empty)" },
                                    { "somethingIsBroken", VrcSerializedHelper.TryFindTopLevelProperty(so, "somethingIsBroken")?.boolValue ?? false }
                                });
                            }
                        }
                    }
                    else if (otherVrcFuryComponents.Count < 100)
                    {
                        otherVrcFuryComponents.Add(new Dictionary<string, object>
                        {
                            { "path", path },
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

        public static Dictionary<string, object> InspectComponent(string target, int componentIndex = 0, int maxDepth = 6)
        {
            using (VrcSerializedHelper.TargetContext context = VrcSerializedHelper.ResolveTarget(target, includeInactive: true))
            {
                Component comp = VrcSerializedHelper.FindComponent(context.Root, VrcFuryTypeFullName, componentIndex);
                var so = new SerializedObject(comp);
                so.Update();
                SerializedProperty content = VrcSerializedHelper.TryFindTopLevelProperty(so, "content");

                var result = new Dictionary<string, object>
                {
                    { "target", target },
                    { "path", VrcSerializedHelper.GetGameObjectPath(comp.gameObject) },
                    { "componentIndex", componentIndex },
                    { "componentType", comp.GetType().FullName },
                    { "somethingIsBroken", VrcSerializedHelper.TryFindTopLevelProperty(so, "somethingIsBroken")?.boolValue ?? false }
                };

                if (content != null && content.propertyType == SerializedPropertyType.ManagedReference)
                {
                    result["featureType"] = ExtractShortTypeName(content.managedReferenceFullTypename);
                    result["managedReferenceFullTypename"] = content.managedReferenceFullTypename;
                    result["content"] = VrcSerializedHelper.ReadPropertyValue(content, Mathf.Clamp(maxDepth, 1, 10));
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
            int componentIndex = 0)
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

            return VrcSerializedHelper.SetComponentProperty(target, VrcFuryTypeFullName, fullPath, value, componentIndex);
        }

        private static Dictionary<string, object> SummarizeFeature(
            string path,
            Component comp,
            string fullType,
            string shortType,
            SerializedProperty content)
        {
            var summary = new Dictionary<string, object>
            {
                { "path", path },
                { "instanceId", comp.gameObject.GetInstanceID() },
                { "featureType", shortType },
                { "managedReferenceFullTypename", fullType }
            };

            if (string.Equals(shortType, "Toggle", StringComparison.OrdinalIgnoreCase))
            {
                summary["name"] = VrcSerializedHelper.TryFindRelativeProperty(content, "name")?.stringValue;
                summary["saved"] = VrcSerializedHelper.TryFindRelativeProperty(content, "saved")?.boolValue;
                summary["defaultOn"] = VrcSerializedHelper.TryFindRelativeProperty(content, "defaultOn")?.boolValue;
                summary["slider"] = VrcSerializedHelper.TryFindRelativeProperty(content, "slider")?.boolValue;
                summary["holdButton"] = VrcSerializedHelper.TryFindRelativeProperty(content, "holdButton")?.boolValue;
                summary["exclusiveTag"] = VrcSerializedHelper.TryFindRelativeProperty(content, "exclusiveTag")?.stringValue;
                summary["useGlobalParam"] = VrcSerializedHelper.TryFindRelativeProperty(content, "useGlobalParam")?.boolValue;
                summary["globalParam"] = VrcSerializedHelper.TryFindRelativeProperty(content, "globalParam")?.stringValue;

                SerializedProperty state = VrcSerializedHelper.TryFindRelativeProperty(content, "state");
                SerializedProperty actions = state != null ? VrcSerializedHelper.TryFindRelativeProperty(state, "actions") : null;
                summary["actionCount"] = actions != null && actions.isArray ? actions.arraySize : 0;
            }
            else if (string.Equals(shortType, "FullController", StringComparison.OrdinalIgnoreCase))
            {
                summary["controllerCount"] = GetArraySize(content, "controllers");
                summary["menuCount"] = GetArraySize(content, "menus");
                summary["parametersAssetCount"] = GetArraySize(content, "prms");
                summary["globalParamCount"] = GetArraySize(content, "globalParams");
                summary["toggleParam"] = VrcSerializedHelper.TryFindRelativeProperty(content, "toggleParam")?.stringValue;
            }
            else
            {
                // Compact generic summary for any other FeatureModel subclass
                summary["fields"] = VrcSerializedHelper.ReadChildProperties(content, depth: 1);
            }

            return summary;
        }

        private static int GetArraySize(SerializedProperty parent, string childName)
        {
            SerializedProperty arr = VrcSerializedHelper.TryFindRelativeProperty(parent, childName);
            return arr != null && arr.isArray ? arr.arraySize : 0;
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
