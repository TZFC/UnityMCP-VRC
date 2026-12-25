<!-- description: VRChat Avatars 3.0 workflow: Playable Layers, Write Defaults, 256-bit parameter budget, PC vs Quest limits, safe backups, and VrcAvatarHelper recipes. -->
# VRChat Avatar 3.0 Notes

## Inspection First
Use the read-only `inspect_avatar` tool before editing an avatar. Note that it inspects **Edit-mode** state (prior to NDMF / Modular Avatar / VRCFury / AAO build passes). It reports:
- `playableLayers`: `customizeAnimationLayers`, `baseAnimationLayers` (Base, Additive, Gesture, Action, FX), and `specialAnimationLayers` (Sitting, TPose, IKPose) from `VRCAvatarDescriptor` — NOT just `Animator.runtimeAnimatorController`, which is usually empty on Avatars 3.0.
- `writeDefaultsSummary`: checks per-controller `wdConsistency` (`AllOn`, `AllOff`, `Mixed`, `Empty`, `SdkDefaultOff`) and cross-layer mismatches. Built-in VRChat SDK default controllers (`vrc_AvatarV3*.controller`) have **100% WD-Off** states in `AnimatorController.layers` at runtime (`SdkDefaultOff`; raw YAML contains unreferenced legacy `m_WriteDefaultValues: 1` blocks). `customizeAnimationLayers = false` causes Unity/VRChat to ignore custom controllers completely.
- `expressionParameters` & `syncedParameterBudgetSummary`: `syncedBitsUsed` / `maxSyncedBits` (256), using **NDMF `ParameterInfo.ForUI`** ground truth when NDMF is installed (matching MA Information, including `ModularAvatarMenuItem` auto-params and third-party NDMF providers), with a manual deduplicated fallback when NDMF is absent.
- `performance`: SDK `AvatarPerformance` stats when available, or separate PC vs Android/Quest rank estimates (excluding `EditorOnly` objects).
- `textureInfo`: deduplicated GPU memory estimate (`TextureUtil.GetStorageMemorySizeLong`) across all texture types (`Texture2D`, `Cubemap`, `RenderTexture`, `CustomRenderTexture`). `totalEstimatedMemoryMB` reports full assigned VRAM (matching bundle/SDK accounting), while `activeNonDormantMemoryMB` excludes static disabled lilToon module slots (which may still be toggled by `AnimationClip`s at runtime).
- `plugins`: Modular Avatar 1.x component inventory and decoded VRCFury `[SerializeReference]` features (excluding `EditorOnly`).

## Synced Parameter Budget (256 bits)
- `Bool`: **1 bit** (when synced)
- `Int` (0–255): **8 bits**
- `Float` (-1..1): **8 bits**
- Unsynced (`NotSynced` / `networkSynced = false` / `localOnly = true`): **0 bits**
- **Important (`internalParameter`)**: In Modular Avatar, `internalParameter = true` only sets `IsHidden = true` and renames the parameter per component instance — if synced (`!localOnly && syncType != NotSynced`), **it still consumes 1 or 8 synced bits** per instance.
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
        return VrcAvatarHelper.BackupAvatar(); // or BackupAvatar("MyAvatar")
    }
}
```

## Common `VrcAvatarHelper` & `VrcSerializedHelper` Recipes
All helpers use zero-compile-dependency reflection + `SerializedObject` + `Undo`.

```csharp
// Add a Bool parameter to a VRCExpressionParameters asset
VrcAvatarHelper.SetParameter(
    "Assets/MyAvatar/Parameters.asset",
    "add",
    parameter: new System.Collections.Generic.Dictionary<string, object> {
        { "name", "MyToggle" },
        { "valueType", "Bool" },
        { "defaultValue", 0 },
        { "saved", true },
        { "networkSynced", true }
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
