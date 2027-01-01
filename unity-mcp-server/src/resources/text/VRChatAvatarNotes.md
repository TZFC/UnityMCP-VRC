<!-- description: VRChat Avatars 3.0 workflow: Playable Layers, Write Defaults, 256-bit parameter budget, PC vs Quest limits, safe backups, and VrcAvatarHelper recipes. -->
# VRChat Avatar 3.0 Notes

## Inspection First
Use the read-only `inspect_avatar` tool before editing an avatar. It reports `inspectionMode` (`EditMode`, `PlayMode`, or `PrefabAsset`); Edit-mode and Prefab-asset inspections reflect pre-build state prior to NDMF / Modular Avatar / VRCFury / AAO passes. It reports:
- `customExpressions`: whether `VRCAvatarDescriptor.customExpressions` is enabled (menus and parameters are inactive while `false`).
- `playableLayers`: `customizeAnimationLayers`, `baseAnimationLayers` (Base, Additive, Gesture, Action, FX), and `specialAnimationLayers` (Sitting, TPose, IKPose) from `VRCAvatarDescriptor`, unwrapping `AnimatorOverrideController` to audit the underlying controller.
- `writeDefaultsSummary`: checks per-controller `wdConsistency` (`AllOn`, `AllOff`, `Mixed`, `Empty`, `SdkDefaultOff`) and reports `hasMixedWithinController` separately from `hasCrossLayerMismatch`. Built-in VRChat SDK default controllers (`vrc_AvatarV3*.controller`) have **100% WD-Off** states in `AnimatorController.layers` at runtime (`SdkDefaultOff`; raw YAML contains unreferenced legacy `m_WriteDefaultValues: 1` blocks). `customizeAnimationLayers = false` causes Unity/VRChat to use SDK default layers instead of custom controllers.
- `expressionParameters` & `syncedParameterBudgetSummary`: reports `bitWidth`, `flippedRepresentation`, `useCustomLerpDuration`, `customLerpDuration`, and separates the raw `descriptor` budget from the `ndmfPreview` subtotal (from **NDMF `ParameterInfo.ForUI`**, including a `ConflictHandler` conflict list). VRCFury and other non-NDMF generators are outside NDMF preview scope, so when VRCFury is present final built cost is reported as unknown until a processed build runs.
- `performance`: SDK `AvatarPerformance` stats when available (with `sdkFallbackReason` when falling back), or separate PC vs Android/Quest partial rank estimates (excluding `EditorOnly` objects).
- `textureInfo`: deduplicated renderer-material GPU memory estimate (`TextureUtil.GetStorageMemorySizeLong` with Bpp/mipmap/array fallback) across all texture types (`Texture2D`, `Cubemap`, `RenderTexture`, `CustomRenderTexture`). `totalEstimatedMemoryMB` covers assigned renderer-material slots (excluding non-renderer/animation-only textures), while `activeNonDormantMemoryMB` excludes static disabled lilToon module slots (which may still be toggled by `AnimationClip`s at runtime).
- `plugins`: Modular Avatar 1.x component inventory and decoded VRCFury `[SerializeReference]` + legacy `config.features` entries (excluding `EditorOnly`).

## Synced Parameter Budget (256 bits)
- `Bool`: **1 bit** (when synced)
- `Int`: **2–8 bits** (`bitWidth == 0` defaults to **8 bits**; clamped to `2..8` when synced)
- `Float`: **2–8 bits** (`bitWidth == 0` defaults to **8 bits**; clamped to `2..8` when synced)
- Unsynced (`NotSynced` / `networkSynced = false` / `localOnly = true`): **0 bits**
- **Important (`internalParameter`)**: In Modular Avatar, `internalParameter = true` only sets `IsHidden = true` and renames the parameter per component instance — if synced (`!localOnly && syncType != NotSynced`), **it still consumes its synced bits (1 or 2–8)** per instance.
- Remember to combine `VRCExpressionParameters` synced bits **and** Modular Avatar / VRCFury generated synced parameters (deduplicating non-internal names) when estimating total budget.

## Official VRChat Performance Rank Limits (key metrics)
| Metric | PC (Ex / Good / Med / Poor) | Android / Quest (Ex / Good / Med / Poor) |
| --- | --- | --- |
| Triangles | 32k / 70k / 70k / 70k | 7.5k / 10k / 15k / 20k |
| Skinned/Mesh Bones | 75 / 150 / 256 / 400 | 75 / 90 / 150 / 150 |
| Material Slots | 4 / 8 / 16 / 32 | 1 / 1 / 2 / 4 |
| PhysBone Components | 4 / 8 / 16 / 32 | 0 / 4 / 6 / 8 |

## Safe Backup Workflow
Before non-trivial avatar edits, create an Undo-safe hidden scene backup:
```csharp
using UnityMCP.VRChatUtils;

public class EditorCommand
{
    public static object Execute()
    {
        // Safe hierarchy snapshot backup (external menu/parameter/controller/material assets stay shared)
return VrcAvatarHelper.BackupAvatar(); // or BackupAvatar("MyAvatar")
    }
}
```

## Common `VrcAvatarHelper` & `VrcSerializedHelper` Recipes
All helpers use zero-compile-dependency reflection + `SerializedObject` + `Undo`.

```csharp
// Add a Bool parameter to a VRCExpressionParameters asset (use bitWidth 2-8 for Int/Float).
// "add" rejects exact-case duplicate names; use "upsert" to update if present or add if missing.
// Returns explicit receipt fields: applied, assetSaved, sceneDirty.
VrcAvatarHelper.SetParameter(
    "Assets/MyAvatar/Parameters.asset",
    "add", // or "upsert" / "update" / "remove"
    parameter: new System.Collections.Generic.Dictionary<string, object> {
        { "name", "MyToggle" },
        { "valueType", "Bool" },
        { "defaultValue", 0 },
        { "saved", true },
        { "networkSynced", true },
        { "bitWidth", 1 },
        { "flippedRepresentation", false },
        { "useCustomLerpDuration", false },
        { "customLerpDuration", 0f }
    });

// Add a Toggle control to a VRCExpressionsMenu asset
VrcAvatarHelper.SetMenuControl(
    "Assets/MyAvatar/MainMenu.asset",
    "add",
    control: new System.Collections.Generic.Dictionary<string, object> {
        { "name", "My Toggle" },
        { "type", "Toggle" },
        { "parameter", "MyToggle" },
        { "value", 1 }
    });

// Generic component property edit (supports scene path, "#instanceId", "Assets/...prefab",
// Array.data[i], and ManagedReference paths)
VrcSerializedHelper.SetComponentProperty(
    "MyAvatar/Hair",
    "VRCPhysBone",
    "pull",
    0.25f);
```
