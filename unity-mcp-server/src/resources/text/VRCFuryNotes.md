<!-- description: VRCFury 1.x [SerializeReference] architecture: decoding FeatureModel payloads, common feature types, MA/NDMF interop, and VrcFuryHelper C# recipes. -->
# VRCFury Notes

## Why Plain Reflection Misses VRCFury Settings
Modern VRCFury stores each feature inside `VF.Model.VRCFury.content` decorated with **`[SerializeReference]`** (`VF.Model.Feature.FeatureModel`), rather than plain typed fields on the component.
- Calling `get_object_details` with `includeSerialized: false` will not expand private/reference payloads.
- Use **`inspect_avatar`** (for a full avatar summary of all decoded VRCFury features), **`get_object_details`** with `includeSerialized: true` (which traverses `SerializedPropertyType.ManagedReference` and prints `managedReferenceFullTypename`), or **`VrcFuryHelper`** inside `execute_editor_command`.

## Common `FeatureModel` Subclasses
- **`Toggle`**: `name`, `saved`, `defaultOn`, `slider`, `sliderInactiveAtZero`, `defaultSliderValue`, `holdButton`, `exclusiveOffState`, `enableExclusiveTag`, `exclusiveTag`, `useGlobalParam`, `globalParam`, `state.actions` (polymorphic `StateAction` list)
- **`FullController`**: `controllers` (`controller`, `type`), `menus` (`menu`, `prefix`), `prms` (`parameters`), `globalParams`, `smoothedPrms`, `allNonsyncedAreGlobal`, `ignoreSaved`, `toggleParam`, `rootObjOverride`, `rewriteBindings`
- **`ArmatureLink`**, **`BlendshapeOptimizer`**, **`UnlimitedParameters`**, **`Modes`**, **`Puppet`**, **`SpsOptions`**, **`FixWriteDefaults`**, **`MakeWriteDefaultsOff`**, **`AvatarScale`**, **`DeleteDuringUpload`**, **`ApplyDuringUpload`**
- Standalone components under `VF.Component`: `VRCFuryHapticPlug`, `VRCFuryHapticSocket`, `VRCFuryGlobalCollider`, `VRCFurySpsGreenScreenFix`, etc.

## MA / NDMF Interoperability
- VRCFury and Modular Avatar can coexist on the same avatar via NDMF build hooks.
- Watch out for duplicate synced parameters and conflicting Write Defaults fixers (`MakeWriteDefaultsOff` / `FixWriteDefaults` vs MA `matchAvatarWriteDefaults`).
- Prefer editing existing `Toggle` / `FullController` settings in place rather than stacking duplicate toggles.

## `VrcFuryHelper` C# Recipes
```csharp
using UnityMCP.VRChatUtils;

public class EditorCommand
{
    public static object Execute()
    {
        // Inspect the full [SerializeReference] tree of the first VRCFury component under a target
        return VrcFuryHelper.InspectComponent("MyAvatar/JacketToggle", componentIndex: 0, maxDepth: 6);
    }
}
```

To edit a field inside `VF.Model.VRCFury.content` (automatically prefixes `"content."` and records `Undo`):
```csharp
VrcFuryHelper.SetFeatureProperty("MyAvatar/JacketToggle", "defaultOn", true, componentIndex: 0);
VrcFuryHelper.SetFeatureProperty("MyAvatar/JacketToggle", "saved", true, componentIndex: 0);
// Or full path including nested ManagedReference / array elements:
VrcFuryHelper.SetFeatureProperty("MyAvatar/JacketToggle", "content.exclusiveTag", "Outfits", componentIndex: 0);
```
