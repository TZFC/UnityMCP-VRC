# Third-Party Notices

This repository incorporates designs and adapted code from the following open-source projects:

## vrchat-project-mcp

- License: MIT License
- Copyright (c) 2025 vrchat-project-mcp
- Areas adapted (and extended with `ManagedReference` support, `Undo` safety, Avatars 3.0 Playable Layers + Write Defaults checks, 256-bit synced parameter budget tracking, and accurate PC/Android performance thresholds):
  - `UnityMCPPlugin/Editor/VRChat/VrcSerializedHelper.cs` (TargetContext, SerializedProperty path/enum/object-reference helpers, `Editor.log` tail reader)
  - `UnityMCPPlugin/Editor/VRChat/VrcAvatarHelper.cs` (reflection-based avatar inspection, menu/parameter CRUD, texture/VRAM audit, backup workflow, package scanning)
  - `UnityMCPPlugin/Editor/VRChat/ModularAvatarHelper.cs` (reflection-based Modular Avatar parameters helper, expanded to MA 1.x components)
  - `UnityMCPConnection.cs` / `UnityMCPWindow.cs` (per-project FNV-1a `EditorPrefs` Read-Only mode toggle concept)

```text
MIT License

Copyright (c) 2025 vrchat-project-mcp

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
