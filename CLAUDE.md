# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

TwistyFPS is a client-side BepInEx 5 mod for Gorilla Tag (Unity 6000.2, URP, `net472`, C# `latest`, nullable enabled) that raises frame rate on weak PCs. It shares Twisty's build setup (`../Twisty`), but nothing else.

## Build

- `dotnet build -c Release`. Every build copies the DLL to `Build/TwistyFPS-v<version>.dll` (version from `PluginInfo.cs`) and installs it as `BepInEx/plugins/TwistyFPS.dll` when that folder exists.
- `Assembly-CSharp` and `Unity.RenderPipelines.Universal.Runtime` are publicized (the URP asset's shadow setters are internal).
- There are no tests and the game can't be run from here. A warning-free build (analyzers and code style are enforced, `.editorconfig`) is the only automated check; say so when reporting changes.

## The rule: no advantage, nothing visible to others

Every change must only make this client draw less. Before adding one, check that it does none of these:

- Sends anything (RPC, Photon property, event, web request). The README promises it sends nothing.
- Changes timing or physics. `GorillaTagger.LateUpdate` sets `Time.fixedDeltaTime`, `Application.targetFrameRate`, `GTPlayer.velocityHistorySize` and `slideControl` from the headset refresh rate, so refresh rate, frame cap and fixed step are off limits. They are only read (the adaptive budget is `Time.fixedDeltaTime`).
- Removes or thins anything from view: LOD bias or max LOD, layer cull distances, far clip, fog, post-processing or volumes (custom maps can use them for darkness), foliage, map objects. Any of these can make something see-through.
- Alters the FPS other players see (`VRRig.PackCompetitiveData` sends `1/smoothDeltaTime`), or lets it exceed the refresh rate.

## How it works

- `Optimizer/GraphicsTweaks.cs` captures the URP asset's and `QualitySettings`' original values the first time it touches an asset and restores them exactly; every profile value is a ceiling (`Mathf.Min` with the original). Changing render scale, MSAA or HDR re-creates the XR eye textures, so only change them rarely.
- Render scale is `UniversalRenderPipelineAsset.renderScale`: URP writes it into the XR display every frame, so the game's `XRSettings.eyeTextureResolutionScale` has no lasting effect. `XRSettings.renderViewportScale` only works through `ScalableBufferManager` (hardware dynamic resolution, not D3D11/DXVK), so it isn't used.
- Shadows off at runtime is safe: when the shadows-off shader variants are stripped, URP binds an empty shadowmap (`MainLightShadowCasterPass.SetupForEmptyRendering`).
- `Optimizer/ShoulderCamera.cs` disables only the shoulder `Camera` component (never its GameObject; the game finds it with `GetComponentInChildren<Camera>()`), only in VR, and hands it back while the LCK camera is out (`LckBodyCameraSpawner.OnCameraStateChange`) or the private UI room is up (`PrivateUIRoom.instance.inOverlay`).
- Hotkeys read `UnityEngine.InputSystem.Keyboard.current`. `UI/StatsOverlay.cs` is IMGUI and stays disabled until shown, so it costs nothing otherwise.
- Wrap Unity callbacks in try/catch and report with `Log.Once(key, ex)`; per-frame code must not allocate.

## Releases

- Private repo `hoovi1234/TwistyFPS`; commit directly to `main`.
- Bump `Constants.Version` in `PluginInfo.cs`, update the README, commit as `vX.Y.Z: <summary>`, tag `vX.Y.Z`, push, then `gh release create vX.Y.Z Build/TwistyFPS-vX.Y.Z.dll` with notes like earlier releases (changes, install steps that say to delete older `TwistyFPS*.dll`, SHA-256 of the DLL).

To check a game API, decompile with `ilspycmd` into the scratchpad (install it there with `dotnet tool install ilspycmd --tool-path <scratchpad>/tools`, never globally).
