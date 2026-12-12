# TwistyFPS

A client-side frame-rate mod for Gorilla Tag (BepInEx 5) for weak PCs. It lowers how much work your own game does to draw each frame, and changes nothing about how the game plays.

## Features

- **No second render in VR.** The game draws the whole scene twice on PC: once for your headset and once more for a third-person view in the desktop window. TwistyFPS turns that extra camera off while you're in VR, which is the biggest single saving. The game gets it back whenever it needs it.
- **Adaptive resolution.** When frames start missing your headset's refresh rate, the render scale drops a little at a time. It climbs back when your PC catches up, so you keep the sharpest picture your PC can hold.
- **Three presets plus Custom.** Balanced, Performance (default) and Potato trim render scale, MSAA, shadows, lights, texture size, HDR, filtering and skinning. Custom lets you set each one yourself.
- **Only ever lowers.** Every value is a ceiling on the game's own setting, so nothing gets more expensive than it was.
- **Zero advantage.** It sends nothing, leaves physics, timing and the frame cap alone, never removes fog or objects, and never fakes the FPS other players see. [Details below](#fair-by-design).
- **Compare live.** **F9** switches between the mod's settings and the game's own. **F10** shows FPS, frame time, GPU time and the current render scale.
- **Clean undo.** Turning it off puts back the game's exact original settings.
- **Works alongside Twisty.**

## Fair by design

TwistyFPS only changes how your client **draws** the picture. It does not:

- **send anything.** No RPCs, no custom properties, no network calls of any kind, so nothing TwistyFPS does is visible to other players.
- **touch movement or physics.** The game derives its physics step, hand velocity history and slide control from your headset's refresh rate. TwistyFPS never changes the refresh rate, the frame cap (`Application.targetFrameRate`), `Time.fixedDeltaTime` or anything on your player.
- **make anything disappear.** No LOD, culling distance, fog, post-processing, far clip plane or map object is touched, so nothing becomes see-through and no one becomes easier to spot. Lower resolution and no shadows make the picture slightly worse, never more revealing.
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
- **Adaptive resolution** (on by default). While frames miss your headset's refresh rate, the render scale drops in 0.05 steps, down to `Resolution.MinRenderScale` (0.6). When there is headroom again it climbs back, never above the preset's scale. Each change briefly re-creates the eye textures, so changes are at least 3 seconds apart. If the game exposes GPU timings it follows those, and leaves the resolution alone when the CPU is the bottleneck. Otherwise it counts missed frames and probes upward after quiet stretches.

## Keys (desktop window focused)

- **F9**: turns the optimizations on or off, so you can compare. Off restores the game's exact settings.
- **F10**: shows or hides a frame-time readout in the window: FPS, frame time, the frame budget, GPU time (when available), missed frames, the current render scale, and whether the third-person camera is off.

## Install

1. Install [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) (x64) in your Gorilla Tag folder and start the game once.
2. Download `TwistyFPS-v<version>.dll` from Releases, put it in `Gorilla Tag/BepInEx/plugins` and delete any older `TwistyFPS*.dll` there.
3. Start the game. `BepInEx/LogOutput.log` shows a line like `Applied Performance (game -> now): render scale 1.00 -> 0.80, MSAA 4 -> 2, ...`, which tells you what changed.

It works alongside Twisty.

## Settings

`BepInEx/config/com.hoovi1234.twistyfps.cfg`, created on first start. Changes made through a configuration manager apply immediately; edits to the file apply on the next start.

| Section | Key | Default | |
|---|---|---|---|
| General | `Enabled` | `true` | Apply the optimizations (F9 flips this). |
| General | `Preset` | `Performance` | `Balanced`, `Performance`, `Potato` or `Custom`. |
| General | `ToggleKey` / `StatsKey` | `F9` / `F10` | Input System key names; `None` disables. |
| Resolution | `Adaptive` | `true` | Adaptive resolution (see above). |
| Resolution | `MinRenderScale` | `0.6` | Lowest scale adaptive mode uses (0.4 to 1). |
| Desktop | `ThirdPersonView` | `false` | Keep the third-person desktop camera in VR. |
| Custom | `RenderScale`, `Msaa`, `Shadows`, `LightsPerObject`, `TextureReduction`, `Hdr`, `AnisotropicFiltering`, `TwoBoneSkinning` | | Used only with `Preset = Custom`. |

## Build

```
dotnet build -c Release
```

Game assemblies are referenced from `$(GamePath)/Gorilla Tag_Data/Managed` (the Steam path on Linux or Windows by default; override with `-p:GamePath=...`). The build writes `Build/TwistyFPS-v<version>.dll` and, when `BepInEx/plugins` exists, installs `BepInEx/plugins/TwistyFPS.dll`.
