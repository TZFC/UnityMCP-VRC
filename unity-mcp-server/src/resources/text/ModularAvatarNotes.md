<!-- description: Modular Avatar 1.x & NDMF non-destructive workflow: exact serialized field names, Write Defaults & pathMode rules, and ModularAvatarHelper C# recipes. -->
# Modular Avatar (1.x) & NDMF Notes

Modular Avatar builds non-destructively at upload/play time via **NDMF** (`nadena.dev.ndmf`). Edit MA components on outfits/gimmicks rather than destructively mutating the base avatar's FX controller or Expression Parameters whenever possible.

## Core Components & Exact Serialized Field Names (MA 1.x)

- **`ModularAvatarParameters`** (`parameters` list of `ParameterConfig`):
  - `nameOrPrefix` (string — legacy MA used `name`)
  - `remapTo` (string)
  - `syncType` (`NotSynced` | `Int` | `Float` | `Bool`)
  - `defaultValue` (float)
  - `saved` (bool)
  - `isPrefix` (bool)
  - `localOnly` (bool — 0 synced bits)
  - `internalParameter` (bool — sets `IsHidden = true` and renames per component instance to avoid collisions; **still consumes 1 or 8 synced bits** unless `localOnly: true` or `syncType: NotSynced`)
  - `hasExplicitDefaultValue` (bool)
  - `m_overrideAnimatorDefaults` (bool)
- **`ModularAvatarMergeAnimator`**:
  - `animator` (`RuntimeAnimatorController`)
  - `layerType` (`Base` | `Additive` | `Gesture` | `Action` | `FX` | etc.)
  - `pathMode` (`Relative` | `Absolute`) — **use `Relative` for outfits/props**, `Absolute` only if paths are authored from avatar root.
  - `matchAvatarWriteDefaults` (bool) — **keep `true`** unless you have a specific reason to preserve mismatched WD.
  - `deleteAttachedAnimator` (bool — typically `true` on sub-prefabs)
  - `layerPriority` (int)
  - `mergeAnimatorMode` (`Append` | `Replace`)
- **`ModularAvatarMenuInstaller`**:
  - `menuToAppend` (`VRCExpressionsMenu`)
  - `installTargetMenu` (`VRCExpressionsMenu`, optional — null installs at root menu)
- **`ModularAvatarMenuItem`**:
  - `label` (string — falls back to GameObject name when empty)
  - `Control` (`VRCExpressionsMenu.Control`), `MenuSource` (`MenuAsset` | `Children`)
  - `isSynced`, `isSaved`, `isDefault`, `automaticValue`
- **`ModularAvatarObjectToggle`**:
  - `m_objects` list of `{ Object: AvatarObjectReference { referencePath }, Active: bool }`
- **`ModularAvatarBoneProxy`**:
  - `boneReference` (`HumanBodyBones`), `subPath` (string), `attachmentMode` (`AsChildAtRoot` | `AsChildKeepWorldPose` | `AsChildKeepRotation` | `AsChildKeepPosition`), `matchScale` (bool)
- **`ModularAvatarMergeArmature`**:
  - `mergeTarget` (`AvatarObjectReference`), `prefix`, `suffix`, `LockMode` (`NotLocked` | `BaseToMerge` | `BidirectionalExact`), `mangleNames`

## `ModularAvatarHelper` C# Recipes
```csharp
using System.Collections.Generic;
using UnityMCP.VRChatUtils;

public class EditorCommand
{
    public static object Execute()
    {
        // Add or update an MA parameter (Undo-safe, works on scene objects and .prefab assets)
        return ModularAvatarHelper.SetParameter(
            "MyAvatar/Outfit",
            "add",
            parameter: new Dictionary<string, object> {
                { "nameOrPrefix", "JacketOn" },
                { "syncType", "Bool" },
                { "defaultValue", 1f },
                { "saved", true },
                { "localOnly", false }
            });
    }
}
```

Other helpers:
- `ModularAvatarHelper.GetParameters(target)`
- `ModularAvatarHelper.ConfigureMergeAnimator(target, animatorPath, layerType: "FX", pathMode: "Relative", matchAvatarWriteDefaults: true, deleteAttachedAnimator: true)`
- `ModularAvatarHelper.ConfigureMenuInstaller(target, menuPath, installTargetMenuPath)`
- `ModularAvatarHelper.ConfigureBoneProxy(target, humanBodyBone: "Head", attachmentMode: "AsChildKeepWorldPose")`
- `ModularAvatarHelper.SummarizeOnAvatar(avatarGameObject)`
