# BSFR: foveated rendering for Beat Saber

A Beat Saber mod for PC VR that shades less of the image away from where you look. With a headset that tracks your eyes
(like the Steam Frame over Steam Link), the full-detail area follows your gaze; without one, it stays in the center.

It works on any Direct3D 11 GPU, from any vendor, because it doesn't need variable rate shading: it uses **density
masking**. Before the scene draws, it marks most 2×2 pixel blocks away from the gaze as already covered, so the GPU skips
shading them. After the scene, it fills those blocks from their neighbors:

- inside the inner radius around the gaze: everything is drawn
- between the inner and outer radius: every other block is skipped
- outside the outer radius: three blocks in four are skipped (optional)

> **Status: early, not yet tested in the game.** The rendering code is tested on NVIDIA and AMD GPUs outside the game
> (see [Tools/MaskBench](Tools/MaskBench)); the game integration is waiting for its first in-headset test.

## Supported versions

| Beat Saber | Renderer | Build |
|---|---|---|
| 1.44.1 (and likely 1.41.1–1.44.x) | Unity built-in pipeline | `BeatSaberVersion=1.44.1` |
| 1.46.0 (and likely 1.45.1–1.45.x) | URP render graph | `BeatSaberVersion=1.46.0` |

Requirements:

- PC Beat Saber on Direct3D 11 (the default), rendering with Single Pass Instanced stereo (the default)
- [BSIPA](https://github.com/bsmg/BeatSaber-IPA-Reloaded) 4.3.7 or later
- [OpenXR Feature Manager](https://github.com/nicoco007/BeatSaber-ExtraOpenXRFeatures/tree/main/OpenXRFeatureManager) 1.0.1 or later, which BSFR uses to turn on the OpenXR eye gaze extension (`XR_EXT_eye_gaze_interaction`)
- For eye tracking: a runtime that reports gaze through that extension. With the Steam Frame over Steam Link, turn on eye tracking on the headset and **Share eye tracking data to other apps on this PC** in Steam Link's settings on the PC.

## Installing

Copy `BSFR.dll` into the game's `Plugins` folder, next to OpenXR Feature Manager.

## In the headset

**Click both thumbsticks** to open or close BSFR's panel. It opens in front of you and stays there, and it's never
foveated itself, so it stays readable wherever you look. It shows:

- whether it's foveating, and if not, why (not in a song, no 2-layer eye texture, an error)
- where the gaze is and where it comes from
- GPU time of the headset camera's frame and of BSFR's passes, measured on the GPU; with the camera timed while
  foveation is off too, **A** switches foveation off and back on to compare
- every setting: **right thumbstick** up and down to pick one, left and right to change it
- BSFR's last log messages

Two settings are only for checking BSFR, and aren't saved:

- **Gaze**: `eye tracking`, or an override: `right controller` (point the controller to move the foveated area),
  `sweep` (it circles on its own) or `center`. With an override, you can look at the periphery and see it.
- **Overlay**: `regions` tints each region over the image (yellow: every other block skipped, red: three in four),
  draws their edges and the gaze point; `skipped pixels` paints skipped pixels magenta instead of filling them.

If the foveated area moves down when the gaze goes up, change **Orientation**.

## Settings

In the panel, or in `UserData/BSFR.json`, created on the first start. Changes apply while the game runs.

| Setting | Default | |
|---|---|---|
| `Mode` | `EyeTracked` | `EyeTracked`, `Fixed` (always centered) or `Off` |
| `InnerRadiusDegrees` | 20 | Full detail inside this angle from the gaze |
| `OuterRadiusDegrees` | 35 | Beyond it, three blocks in four are skipped if `SkipMoreOutside` is on |
| `FixedInnerRadiusDegrees`, `FixedOuterRadiusDegrees` | 30, 45 | The same, without gaze data |
| `SkipMoreOutside` | true | |
| `InMenus` | false | Also foveate menus, which are mostly text |
| `Orientation` | `Auto` | If the foveated area moves down when the gaze goes up, set `Flipped` or `NotFlipped` |

## How it works

- **Gaze:** BSFR registers Unity's own `EyeGazeInteraction` OpenXR feature through OpenXR Feature Manager, which the game
  wasn't built with, then reads the gaze pose from the Input System and projects it into each eye's image.
- **Mask and fill:** on Unity's render thread, through command buffer plugin events, BSFR draws into the bound eye
  texture with Direct3D 11 directly: shaders are compiled at startup with Windows' `d3dcompiler_47.dll`, and every piece
  of pipeline state it changes is restored for Unity afterwards. The mask writes near-plane depth into skipped blocks,
  which makes the scene's draws fail the depth test there; the fill copies the image and rebuilds those blocks from the
  nearest drawn pixels.
- **Hooks:** on 1.44.1, camera command buffers before the forward opaque pass and after the transparent one; on 1.46.0,
  unsafe render graph passes before opaques and after transparents.

Measured outside the game, 2048×2048 per eye with an expensive test shader: 64% of pixels skipped, pixel shader work down
to 36%, the gaze area unchanged pixel for pixel. On an RTX 4060 Laptop GPU the frame got 16% faster; on the AMD Radeon
780M (integrated, shared memory) it got 13% slower, because the fill is memory-bound. The gain grows with how expensive
the game's own shading is, so the game itself still has to be measured.

## Limitations and plans

- Multi-pass stereo isn't supported (Unity uses it on GPUs that can't pick the render target layer in the vertex shader).
- Effects that read the depth texture see near-plane depth in skipped pixels, in the periphery.
- **Planned:** a second mode that renders a low-resolution full view plus a full-resolution inset at the gaze, blended
  together before post-processing.
- **Parked:** NVIDIA's NVAPI variable rate shading, which only covers RTX GPUs; in [Tools/VrsProbe](Tools/VrsProbe) the
  driver accepted every call but applied no shading rate.

## Building

```sh
dotnet build BSFR -c Release -p:BeatSaberVersion=1.44.1 -p:BeatSaberDir=<Beat Saber 1.44.1 folder>
dotnet build BSFR -c Release -p:BeatSaberVersion=1.46.0 -p:BeatSaberDir=<Beat Saber 1.46.0 folder>
```

If OpenXR Feature Manager isn't installed in that folder, add `-p:OpenXRFeatureManagerPath=<path to OpenXRFeatureManager.dll>`.
Builds aren't copied into the game unless you add `-p:DisableCopyToGame=false`.

Tools, all run on Windows except LoadCheck:

- [Tools/MaskBench](Tools/MaskBench): runs the mask and fill on every GPU in the machine, outside the game, and reports
  savings, image differences and whether the pipeline state was restored.
- [Tools/LoadCheck](Tools/LoadCheck): JIT-compiles every method of a build against one game version's assemblies, to
  catch members that don't exist in it.
- [Tools/VrsProbe](Tools/VrsProbe): checks NVAPI variable rate shading on render target arrays.

## License

MIT. NVAPI function IDs and struct layouts come from NVIDIA's MIT-licensed [nvapi](https://github.com/NVIDIA/nvapi)
headers. OpenXR Feature Manager (GPL-3.0) is a separate mod that BSFR calls, not part of this repository.
