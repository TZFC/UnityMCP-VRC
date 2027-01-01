import { ErrorCode, McpError } from "@modelcontextprotocol/sdk/types.js";
import { pageText } from "./commandResultCache.js";
import { Tool, ToolContext, ToolDefinition } from "./types.js";

export class InspectAvatarTool implements Tool {
  getDefinition(): ToolDefinition {
    return {
      name: "inspect_avatar",
      description:
        "Read-only Edit/Play/Prefab-mode inspection of a VRChat Avatar 3.0 object in one call: descriptor & blueprint metadata (incl. customExpressions), Playable Layers (unwrapping AnimatorOverrideController, respecting customizeAnimationLayers, flagging per-layer and cross-layer Write Defaults incl. SdkDefaultOff), Expressions Menu tree (DAG-safe), Expression Parameters (incl. bitWidth, flippedRepresentation, custom lerp duration) + raw descriptor budget vs NDMF ParameterInfo.ForUI preview subtotal (capturing parameter conflicts and noting VRCFury/non-NDMF generators are excluded; manual fallback when NDMF is absent), Performance Stats (SDK preferred with sdkFallbackReason, PC & Android/Quest partial fallback excluding EditorOnly), Render/Mesh summary, Renderer-material Texture/VRAM & compression audit across all Texture types (Texture2D, Cubemap, RenderTexture, CustomRenderTexture) reporting full assigned VRAM alongside activeNonDormantMemoryMB for static lilToon slots, installed VRChat/NDMF/shader packages, Modular Avatar 1.x summary, and decoded VRCFury [SerializeReference] & legacy config.features entries. Omit target to auto-select the sole active scene avatar (or list candidates if 0 or >1). Oversized results are paged via get_command_page.",
      category: "VRChat Avatars",
      tags: [
        "unity",
        "vrchat",
        "avatar",
        "modular-avatar",
        "vrcfury",
        "ndmf",
        "performance",
        "textures",
      ],
      inputSchema: {
        type: "object",
        properties: {
          target: {
            type: "string",
            description:
              "Optional avatar target: scene name, hierarchy path ('Root/Avatar'), '#instanceId', or prefab asset path ('Assets/Avatars/MyAvatar.prefab'). Omit to auto-inspect the single active scene avatar or list candidates.",
          },
          includeMenu: {
            type: "boolean",
            description: "Include recursive Expressions Menu tree (default true).",
            default: true,
          },
          includeParameters: {
            type: "boolean",
            description:
              "Include Expression Parameters and 256-bit synced budget calculation (default true).",
            default: true,
          },
          includeLayers: {
            type: "boolean",
            description:
              "Include VRCAvatarDescriptor base/special Playable Layers and Write Defaults consistency (default true).",
            default: true,
          },
          includeStats: {
            type: "boolean",
            description:
              "Include performance stats via SDK AvatarPerformance or PC/Android fallback estimate (default true).",
            default: true,
          },
          includeTextures: {
            type: "boolean",
            description:
              "Include deduplicated texture dimensions, compression, platform overrides, and VRAM estimates (default true).",
            default: true,
          },
          includePlugins: {
            type: "boolean",
            description:
              "Include Modular Avatar 1.x and decoded VRCFury [SerializeReference] feature summaries (default true).",
            default: true,
          },
          menuDepth: {
            type: "number",
            description: "Maximum recursion depth for submenus (0-8, default 4).",
            minimum: 0,
            maximum: 8,
            default: 4,
          },
          includePrefabAvatars: {
            type: "boolean",
            description:
              "When target is omitted and listing candidates, also scan project prefab assets (slower; default false).",
            default: false,
          },
        },
        additionalProperties: false,
      },
      returns: {
        type: "object",
        description:
          "Structured Avatar 3.0 audit report JSON (or candidate avatar list when target is omitted and 0 or multiple active avatars exist).",
        format: "JSON avatar inspection report",
      },
      examples: [
        {
          description: "Auto-inspect the active avatar in the scene",
          input: {},
          output:
            '{ "name": "MyAvatar", "playableLayers": { ... }, "expressionParameters": { "syncedBitsUsed": 92, "maxSyncedBits": 256 }, "plugins": { "modularAvatar": { ... }, "vrcFury": { ... } } }',
        },
        {
          description: "Quick plugin & parameter audit of a prefab avatar",
          input: {
            target: "Assets/Avatars/MyAvatar.prefab",
            includeTextures: false,
            includeStats: false,
          },
          output:
            '{ "name": "MyAvatar", "isPrefabAsset": true, "plugins": { ... } }',
        },
      ],
    };
  }

  async execute(args: any, context: ToolContext) {
    const payload = {
      target: typeof args?.target === "string" ? args.target.trim() || undefined : undefined,
      includeMenu: args?.includeMenu !== false,
      includeParameters: args?.includeParameters !== false,
      includeLayers: args?.includeLayers !== false,
      includeStats: args?.includeStats !== false,
      includeTextures: args?.includeTextures !== false,
      includePlugins: args?.includePlugins !== false,
      menuDepth:
        typeof args?.menuDepth === "number"
          ? Math.min(8, Math.max(0, Math.round(args.menuDepth)))
          : 4,
      includePrefabAvatars: args?.includePrefabAvatars === true,
    };

    try {
      const report = await context.unityConnection.sendRequest(
        "inspectAvatar",
        payload,
        60_000,
      );

      if (report?.error && !report?.avatars) {
        return {
          isError: true,
          content: [
            {
              type: "text",
              text: pageText(JSON.stringify(report, null, 2)),
            },
          ],
        };
      }

      return {
        content: [
          {
            type: "text",
            text: pageText(JSON.stringify(report, null, 2)),
          },
        ],
      };
    } catch (error) {
      if (error instanceof Error && error.message.includes("timed out")) {
        throw new McpError(ErrorCode.InternalError, error.message);
      }

      throw new McpError(
        ErrorCode.InternalError,
        `Failed to inspect avatar: ${
          error instanceof Error ? error.message : "Unknown error"
        }`,
      );
    }
  }
}
