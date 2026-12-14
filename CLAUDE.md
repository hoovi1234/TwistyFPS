# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

TwistyFPS is a client-side BepInEx 5 mod for Gorilla Tag (Unity 6000.2, URP, `net472`, C# `latest`, nullable enabled) that raises frame rate on weak PCs. It shares Twisty's build setup (`../Twisty`), but nothing else.

## Build

- `dotnet build -c Release`. Every build copies the DLL to `Build/TwistyFPS-v<version>.dll` (version from `PluginInfo.cs`) and installs it as `BepInEx/plugins/TwistyFPS.dll` when that folder exists.
- The native helper: `Native/build.sh` writes `Build/TwistyUpscaler.dll` (clang + lld for x86_64-pc-windows-msvc, no SDK, no CRT, `/Brepro` so the SHA-256 is stable). `Native/test/run.sh` tests it on a real D3D11 device under Proton Experimental's Wine + DXVK with a fake `openvr_api.dll`; run it after any change to `Native/`. It must print `upscaled=48 passed=0`, `CS slot 0 restored: yes` and a detail error well below bilinear's.
- `Assembly-CSharp` and `Unity.RenderPipelines.Universal.Runtime` are publicized (the URP asset's shadow setters are internal).
- The game can't be run from here. For the managed side a warning-free build (analyzers and code style are enforced, `.editorconfig`) is the only automated check; say so when reporting changes.

## The rule: no advantage, nothing visible to others

Every change must only make this client draw less. Before adding one, check that it does none of these:

- Sends anything (RPC, Photon property, event, web request). The README promises it sends nothing; the one exception it states is the helper download (`Upscaler/HelperInstaller.cs`), only when the player presses Install.
- Changes timing or physics. `GorillaTagger.LateUpdate` sets `Time.fixedDeltaTime`, `Application.targetFrameRate`, `GTPlayer.velocityHistorySize` and `slideControl` from the headset refresh rate, so refresh rate, frame cap and fixed step are off limits. They are only read (the adaptive budget is `Time.fixedDeltaTime`).
- Removes or thins anything from view: LOD bias or max LOD, layer cull distances, far clip, fog, post-processing or volumes (custom maps can use them for darkness), foliage, map objects. Any of these can make something see-through.
- Alters the FPS other players see (`VRRig.PackCompetitiveData` sends `1/smoothDeltaTime`), or lets it exceed the refresh rate.

## How it works

- `Optimizer/GraphicsTweaks.cs` captures the URP asset's and `QualitySettings`' original values the first time it touches an asset and restores them exactly; every profile value is a ceiling (`Mathf.Min` with the original). Changing render scale, MSAA or HDR re-creates the XR eye textures, so only change them rarely.
- Render scale is `UniversalRenderPipelineAsset.renderScale`: URP writes it into the XR display every frame, so the game's `XRSettings.eyeTextureResolutionScale` has no lasting effect. `XRSettings.renderViewportScale` only works through `ScalableBufferManager` (hardware dynamic resolution, not D3D11/DXVK), so it isn't used.
- Shadows off at runtime is safe: when the shadows-off shader variants are stripped, URP binds an empty shadowmap (`MainLightShadowCasterPass.SetupForEmptyRendering`).
- `Optimizer/ShoulderCamera.cs` disables only the shoulder `Camera` component (never its GameObject; the game finds it with `GetComponentInChildren<Camera>()`), only in VR, and hands it back while the LCK camera is out (`LckBodyCameraSpawner.OnCameraStateChange`) or the private UI room is up (`PrivateUIRoom.instance.inOverlay`).
- Hotkeys read `UnityEngine.InputSystem.Keyboard.current`. `UI/SettingsMenu.cs` (F8) is IMGUI, disabled while closed; its controls write the config entries themselves (sliders in 0.05 steps).
- `UI/SetupPanel.cs` follows Twisty's UI rules so the mods coexist: code-built quads and TMP, no colliders, fingertip hit-tests on `GorillaTagger.left/rightHandTriggerCollider`, faces toward -Z, `fontSize` = cm of cap height at local scale 0.14 (keep text at least 0.75 cm at 0.6 m: it must stay readable at low render scales), layer 27 if the headset camera draws it. `UI/StatsOverlay.cs` is IMGUI and stays disabled until shown, so it costs nothing otherwise.
- Wrap Unity callbacks in try/catch and report with `Log.Once(key, ex)`; per-frame code must not allocate.

## Temporal upscaler

The game's build has none of URP's STP / TAA / FSR / post-processing shaders (checked in the game data), and a mod can't compile Unity shaders, so the upscaling happens outside Unity's pipeline:

- In VR URP renders straight into the OpenVR eye textures; render scale shrinks those (`XRSystem.SetRenderScale`), and SteamVR's compositor stretches them. `Native/upscaler.c` hooks `IVRCompositor_026::Submit` (vtable slot 5 for _026; it moved in _029) and submits its own full-resolution texture per eye (ping-pong pair, so the compositor never reads one being written), preserving flipped bounds and `Submit_TextureWithPose`. Anything unexpected is passed through with a reason code.
- The submitted texture must mirror the game's: the same format family (typeless, so the UAV can write it; sRGB-encoded in the shader when the game's view is sRGB) and the game's own `eColorSpace`, never a value the game doesn't send. Runtimes implement only what games send: xrizer's Vulkan backend `todo!()`-panics on `ColorSpace_Linear` (that crashed 1.1.0 and every launch after it). xrizer reuses its swapchain while the corrected format matches and the size doesn't grow. History is a separate RGBA16F pair so small changes keep accumulating. The test's fake compositor counts linear submits; keep it at 0.
- Video memory: the output is the game's own unmodded size (`FrameInputs.scale` = eye scale / the game's original eye scale), so the runtime never needs a bigger swapchain than for the unmodded game; a new output size must hold for 4 frames (a frame between a render-scale change and the new eye textures would otherwise ask for a huge picture). Before allocating, `EnsureEyeOutputs` checks the DXGI budget (`IDXGIAdapter3::QueryVideoMemoryInfo`) for its textures, a runtime swapchain if the picture is the largest yet, and `TU_MEMORY_MARGIN_MB`; on a refusal it passes through (reason 11) and retries after about 5 s. xrizer panics when WiVRn's swapchain allocation fails, so never hand a runtime a reason to allocate without this check. One output texture per eye (runtimes copy during Submit); the history pair stays RGBA16F.
- Crash guard (`TemporalUpscaler`): a marker file in `BepInEx/TwistyFPS/` is written before the helper is enabled and removed after 20 s of upscaling or on a clean exit; if a launch finds it, the upscaler stays off until Retry. Keep it: the helper runs inside the runtime's Submit, where nothing on our side can catch a runtime's crash.
- D3D11 is called through COM vtable slots checked against mingw-w64's `d3d11.h`; check new slots the same way. The compute shader is HLSL in a C string, compiled at `TU_Init` with `d3dcompiler_47.dll` (Windows and Proton both have it; Proton's uses vkd3d-shader, so keep the HLSL plain cs_5_0). Save and restore every compute binding the hook touches.
- Per frame, `Upscaler/UpscalerPass.cs` (Render Graph unsafe pass; the game runs Render Graph, not compatibility mode) asks for motion vectors, copies them into a persistent texture (no per-frame `GetNativeTexturePtr`, which syncs the render thread), and sends `FrameInputs` (layout shared with the C struct) through `IssuePluginEventAndData`. The event and `Submit` both run on Unity's render thread, in order.
- Jitter: `Upscaler/Jitter.cs` postfixes `TemporalAA.CalculateJitterMatrix` for the headset camera only. Texel (i, j) holds the scene at `(i + 0.5, j + 0.5) - (TextureX, TextureY)`; the test proved the helper's side of that (a wrong sign on either axis is worse than bilinear). The Y sign follows URP's single-pass path, which applies the jitter before the render-into-texture flip; `Upscaler.FlipJitterY` exists because that part couldn't be tested in the game.
- `Upscaler/TemporalUpscaler.cs` only lowers the render scale and turns jitter on while the helper's counters show most frames upscaled (`Upscaling`); otherwise the picture is the normal one. The input scale is the quality's fraction of the preset's scale (`FpsOptimizer.UpscalerInputScale`, floor 0.4), never a replacement for it: 1.1.2 replaced it, so on Performance/Potato the upscaler drew as many pixels or more and only added cost. Adaptive resolution pauses while upscaling (each step re-creates the eye textures and resets history).
- The upscaler's fixed cost: `ConfigureInput(Motion)` makes URP require a depth texture, which (no prepass) forces intermediate color/depth attachments plus a depth copy, the motion-vector pass and a final blit into the eye texture (`UniversalRenderer.RequiresIntermediateAttachments`). It only pays off when GPU-bound.
- The helper API is versioned (`TU_ApiVersion` / `Helper.ApiVersion`, now 2); bump both when an export or the layout or meaning of `FrameInputs` changes. An installed helper with another API is `Helper.Outdated`: the setup screen and F8 offer to update it. The helper lives in `BepInEx/TwistyFPS/`, not `plugins` (BepInEx would try to read it as a managed plugin).

## Releases

- Private repo `hoovi1234/TwistyFPS`; commit directly to `main`.
- Bump `Constants.Version` in `PluginInfo.cs`, update the README, commit as `vX.Y.Z: <summary>`, tag `vX.Y.Z`, push, then `gh release create vX.Y.Z Build/TwistyFPS-vX.Y.Z.dll Build/TwistyUpscaler.dll` with notes like earlier releases (changes, install steps that say to delete older `TwistyFPS*.dll`, SHA-256 of both DLLs).
- Every release ships the helper, and `HelperInstaller.Url` points at this version's release asset. When `Native/` changes, rebuild it, run the test, and set `HelperInstaller.Sha256` to the new hash (and `TU_Version`) before building the mod.
- The repo is public, and the website https://twisty.sea-tf.win has a TwistyFPS section with a download link that follows the latest release (`../twisty-site`; its own rules are in the root `CLAUDE.md`).

To check a game API, decompile with `ilspycmd` into the scratchpad (install it there with `dotnet tool install ilspycmd --tool-path <scratchpad>/tools`, never globally).
