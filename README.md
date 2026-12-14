# TwistyFPS

A client-side frame-rate mod for Gorilla Tag (BepInEx 5) for weak PCs. It lowers how much work your own game does to draw each frame, and changes nothing about how the game plays.

## Features

- **Temporal upscaling in VR.** The game renders at 67% of your headset's resolution (adjustable), and a small helper rebuilds the picture at the game's normal resolution from several frames before your VR runtime shows it. That's sharper than simply rendering smaller; the rebuild itself costs a little GPU time. The first time, a setup screen in the game offers to install the helper. [How it works](#temporal-upscaler).
- **No second render in VR.** The game draws the whole scene twice on PC: once for your headset and once more for a third-person view in the desktop window. TwistyFPS turns that extra camera off while you're in VR, which is the biggest single saving. The game gets it back whenever it needs it.
- **Adaptive resolution.** When frames start missing your headset's refresh rate, the render scale drops a little at a time. It climbs back when your PC catches up, so you keep the sharpest picture your PC can hold.
- **Three presets plus Custom.** Balanced, Performance (default) and Potato trim render scale, MSAA, shadows, lights, texture size, HDR, filtering and skinning. Custom lets you set each one yourself.
- **Only ever lowers.** Every value is a ceiling on the game's own setting, so nothing gets more expensive than it was.
- **Zero advantage.** It sends nothing, leaves physics, timing and the frame cap alone, never removes fog or objects, and never fakes the FPS other players see. [Details below](#fair-by-design).
- **Settings menu on F8.** Change the preset, the upscaler's quality and sharpness, and everything else from the desktop window, with no restart.
- **Compare live.** **F9** switches between the mod's settings and the game's own. **F10** shows FPS, frame time, GPU time and the current render scale.
- **Clean undo.** Turning it off puts back the game's exact original settings.
- **Works alongside Twisty.**

## Fair by design

TwistyFPS only changes how your client **draws** the picture. It does not:

- **send anything.** No RPCs, no custom properties, nothing to other players or the game's servers, so nothing TwistyFPS does is visible to anyone else. The one network request is the upscaler helper's download, from this project's GitHub release, and only when you press Install.
- **touch movement or physics.** The game derives its physics step, hand velocity history and slide control from your headset's refresh rate. TwistyFPS never changes the refresh rate, the frame cap (`Application.targetFrameRate`), `Time.fixedDeltaTime` or anything on your player.
- **make anything disappear.** No LOD, culling distance, fog, post-processing, far clip plane or map object is touched, so nothing becomes see-through and no one becomes easier to spot. Lower resolution and no shadows make the picture slightly worse, never more revealing. The upscaler only rebuilds the picture the game drew; its sub-pixel camera jitter changes the projection, never where your head or camera is, and nothing about it is sent.
- **fake your FPS.** The game sends your real FPS to other players (it is part of your rig's "competitive data", and scoreboard mods show it). TwistyFPS leaves that number alone. A higher FPS from this mod is the same as having a faster PC, and it can never exceed your headset's refresh rate because the game's own cap is kept.

## What it does

| | Balanced | **Performance** (default) | Potato |
|---|---|---|---|
| Render scale (per axis) | 0.90 | 0.80 | 0.65 |
| MSAA (most samples) | 2× | 2× | off |
| Realtime shadows | sun only, hard, 1 cascade, 25 m | off | off |
| Extra lights per object | 4 | 2 | 1 |
| Texture size | full | half | quarter |
| HDR | kept | kept | off |
| Anisotropic filtering | kept | off | off |
| Skinning | game | 2 bones | 2 bones |

All presets also turn off realtime reflection probes (baked ones still work) and cap the particle collision budget at 64. Every value is a ceiling: if the game's own setting is already lower, it stays as it is.

On top of the preset:

- **Third-person camera off in VR.** On PC the game renders the whole scene a second time, from behind your gorilla, just for the desktop window. TwistyFPS switches that camera off while a headset is active, so the window shows your VR view instead. That saves the largest single amount of work. The camera stays on when the game needs it: while the LCK camera tablet is out (it shows its view on the monitor) and during the account/age-check screens. If you stream or record the desktop window (OBS, Twisty's screen REC), set `Desktop.ThirdPersonView = true`.
- **Adaptive resolution** (on by default). While frames miss your headset's refresh rate, the render scale drops in 0.05 steps, down to `Resolution.MinRenderScale` (0.6). When there is headroom again it climbs back, never above the preset's scale. Each change briefly re-creates the eye textures, so changes are at least 3 seconds apart. If the game exposes GPU timings it follows those, and leaves the resolution alone when the CPU is the bottleneck. Otherwise it counts missed frames and probes upward after quiet stretches. It pauses while the temporal upscaler runs.

## Temporal upscaler

In VR the game renders straight into your headset's eye textures, and SteamVR stretches them to the display. With the upscaler on:

1. The game renders at a fraction of what your preset alone would draw (Balanced: 67% of it per axis), and the camera shifts by a different fraction of a pixel each frame, so consecutive frames see different detail.
2. TwistyFPS asks the game's renderer for motion vectors (how each pixel moved since the last frame) and hands them, with that frame's shift, to the helper.
3. The helper, `TwistyUpscaler.dll`, sits where the game hands each eye's picture to the VR runtime (SteamVR or xrizer). It combines the new low-resolution frame with its own history (moved along the motion vectors and clamped to the new frame's colours, so moving things don't leave trails), sharpens a little, and hands over the result at the resolution the game would draw without TwistyFPS, in the game's own format, so the runtime never needs more than it would for the unmodded game.

The game itself can't do this: its build leaves out the shaders Unity's own upscaler (STP) needs, and a mod can't compile shaders. So the helper is a small native DLL that compiles its own shader when it starts, with the `d3dcompiler_47.dll` that comes with Windows (and with Proton). It runs inside the game rather than as a separate program, because passing every frame to another process would add latency, which is bad in VR.

| Quality | Renders at (per axis, of the preset's scale) |
|---|---|
| Quality | 77% |
| **Balanced** (default) | 67% |
| Performance | 58% |
| UltraPerformance | 50% |

For example, the Performance preset draws 80% per axis; with the upscaler on Balanced it draws 54% and the headset gets the game's full size. It never goes below 40%. The F8 menu shows both numbers. Adaptive resolution pauses while the upscaler runs: each of its steps would re-create the eye textures and restart the upscaler's history.

- **When it helps.** The upscaler has a fixed cost: asking for motion vectors makes the game's renderer draw into extra buffers and copy depth, and the helper rebuilds both eyes at full size. It pays off when the graphics card is what holds the frame rate back. When the processor is (the frame rate doesn't rise when you pick a lower preset), it costs frames instead: leave it off. (1.1.2 replaced the preset's scale instead of going below it, so on Performance or Potato it drew as many pixels or more, and only added its cost.)

- **Setup.** When the upscaler is on and the helper isn't installed, a screen appears in front of you a few seconds after you spawn: **INSTALL** downloads it (27 KB, from this project's release, checked against a fixed SHA-256) into `BepInEx/TwistyFPS/`. **NOT NOW** hides it until the next start, **DON'T ASK** turns the screen off. The F8 menu has the same Install button.
- **Safe by default.** The render scale only drops and the camera only jitters while the helper is confirmed to be upscaling frames. If it can't (another graphics API, an OpenVR version it doesn't know, an unusual eye-texture format), it passes frames through untouched, the game keeps its normal picture, and the F8 menu says why.
- **Video memory check.** Before it allocates anything, the helper checks how much video memory is free. If there isn't room for its images, the VR runtime's and a safety margin, it doesn't upscale, and the F8 menu shows the numbers (it checks again every few seconds). On 4 GB cards, closing other programs that use the graphics card (browser, Discord, streaming) can make room. 1.1.1 didn't check, and on a full 4 GB card WiVRn ran out of memory, which xrizer doesn't survive.
- **Crash guard.** The helper runs inside your VR runtime's frame hand-off, so a runtime that rejects what it's given can close the game. If the game closes while the upscaler is starting, the next launch leaves it off and the F8 menu offers **Retry**, so a crash can't repeat every launch. (1.1.0 crashed [xrizer](https://github.com/Supreeeme/xrizer), which doesn't handle a linear colour space; since 1.1.1 the helper hands over its picture in exactly the game's own format and colour space.)
- **Requirements.** Direct3D 11 (the game's default) and the game's OpenVR path: SteamVR, or xrizer on Linux. It's built to work under Proton on Linux too: the helper is tested on Proton's Wine and DXVK, with a stand-in for SteamVR.
- **The desktop window** shows the low-resolution, jittered frame, not the upscaled one; your headset gets the upscaled one.
- **It works out the directions itself.** Which way the game's motion vectors and the camera's jitter point depends on how its renderer flips textures, which could only be read from its code, not tested in the game. If either is followed the wrong way, the picture shakes, and badly so for the motion vectors (1.1.3 and earlier shook hard in the game). So the helper checks: on a sample of pixels it compares how well each possible direction lines its history up with the new frame, and switches to one only when it is clearly better. The F8 menu shows what it found, and `BepInEx/LogOutput.log` records it (please include that line if you report a problem).
- **Steady while moving.** In Gorilla Tag the picture is almost always moving. 1.1.3 and earlier leaned more and more on the new frame the faster things moved, which at Gorilla Tag speeds meant showing the raw jittered frames. Now it keeps blending through motion: slightly soft while moving fast, but steady. If the picture still shimmers, lower the sharpness.

## Keys (desktop window focused)

- **F8**: opens the settings menu.
- **F9**: turns the optimizations on or off, so you can compare. Off restores the game's exact settings.
- **F10**: shows or hides a frame-time readout in the window: FPS, frame time, the frame budget, GPU time (when available), missed frames, the current render scale, and whether the third-person camera is off.

## Install

1. Install [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) (x64) in your Gorilla Tag folder and start the game once.
2. Download `TwistyFPS-v<version>.dll` from Releases, put it in `Gorilla Tag/BepInEx/plugins` and delete any older `TwistyFPS*.dll` there.
3. Start the game. In VR, the setup screen offers to install the upscaler helper (or put `TwistyUpscaler.dll` from the same release in `Gorilla Tag/BepInEx/TwistyFPS/` yourself; not in `plugins`).
4. `BepInEx/LogOutput.log` shows a line like `Applied Performance (game -> now): render scale 1.00 -> 0.80, MSAA 4 -> 2, ...`, which tells you what changed.

It works alongside Twisty.

## Settings

`BepInEx/config/com.hoovi1234.twistyfps.cfg`, created on first start. The F8 menu and configuration managers apply changes immediately; edits to the file apply on the next start.

| Section | Key | Default | |
|---|---|---|---|
| General | `Enabled` | `true` | Apply the optimizations (F9 flips this). |
| General | `Preset` | `Performance` | `Balanced`, `Performance`, `Potato` or `Custom`. |
| General | `MenuKey` / `ToggleKey` / `StatsKey` | `F8` / `F9` / `F10` | Input System key names; `None` disables. |
| Resolution | `Adaptive` | `true` | Adaptive resolution (see above). |
| Resolution | `MinRenderScale` | `0.6` | Lowest scale adaptive mode uses (0.4 to 1). |
| Desktop | `ThirdPersonView` | `false` | Keep the third-person desktop camera in VR. |
| Upscaler | `Enabled` | `true` | Temporal upscaling in VR (needs the helper). |
| Upscaler | `Quality` | `Balanced` | `Quality`, `Balanced`, `Performance` or `UltraPerformance` (table above): a fraction of the preset's render scale. |
| Upscaler | `Sharpness` | `0.25` | Edge sharpening, 0 to 1. |
| Upscaler | `SetupPrompt` | `true` | Show the setup screen in VR while the helper is missing. |
| Upscaler | `FlipJitterY` | `false` | Troubleshooting only: the helper finds the jitter's direction itself (see above); this only changes its starting guess. |
| Custom | `RenderScale`, `Msaa`, `Shadows`, `LightsPerObject`, `TextureReduction`, `Hdr`, `AnisotropicFiltering`, `TwoBoneSkinning` | | Used only with `Preset = Custom`. |

## Build

```
dotnet build -c Release
```

Game assemblies are referenced from `$(GamePath)/Gorilla Tag_Data/Managed` (the Steam path on Linux or Windows by default; override with `-p:GamePath=...`). The build writes `Build/TwistyFPS-v<version>.dll` and, when `BepInEx/plugins` exists, installs `BepInEx/plugins/TwistyFPS.dll`.

The helper is C without a C runtime, built with clang and lld (no Windows SDK needed), reproducibly:

```
Native/build.sh        # writes Build/TwistyUpscaler.dll
Native/test/run.sh     # tests it on a real D3D11 device under Proton's Wine + DXVK
```

The test drives the helper like the game would, with a fake OpenVR compositor: the shader compiles, the hook installs, frames come out at 2x, the game's GPU state is restored, and jittered frames recover detail (about half the error of a bilinear upscale). A scrolling pattern at 0 to 36 pixels per frame checks that the picture stays steady while moving (about half the frame-to-frame change of showing the raw frames), and runs where the reported motion or jitter direction is wrong check that the helper finds the right one by itself. Video memory refusals are tested too, including room for only one eye (both eyes must be refused together).
