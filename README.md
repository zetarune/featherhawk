<p align="center">
  <img src="assets/featherhawk-logo.png" alt="FEATHERHAWK — Modern Comanche" width="760">
</p>

# FeatherHawk (v1.5)

**FeatherHawk** is an independent native Windows engine reimplementation based on reverse engineering the original DOS game. It loads original *Comanche: Maximum Overkill* CD data files directly from disk and runs them at native widescreen 4K with Direct3D 11 GPU Voxel Space rendering, modern 48 kHz SoundFont/OPL3 audio, and an authentic continuous single-window menu experience.

> **Note:** The original game data is not bundled. You must supply your own original *Comanche: Maximum Overkill* CD data files (`CMOBASE` and `COMANCHE`).

[Quick Start](#quick-start) · [Modern Engine Features](#modern-engine-features) · [Controls](#controls) · [Bonus Gallery](#bonus-gallery)

## Screenshots

![Sunset in Oil Tank Holiday with Minimal HUD, Cinematic lighting, Volumetric fog and bilinear terrain smoothing](assets/screenshots/oiltank-minimal-hud-v15.png)

**Oil Tank Holiday at sunset** with **Minimal HUD**, **Cinematic lighting**, **Volumetric fog** and **Smooth Bilinear Terrain**. Press `Shift+H` in forward view to switch between this layout and the full cockpit.

All gameplay screenshots use **Cinematic lighting** and **Volumetric fog**. Only the Minimal HUD image above uses bilinear smoothing. The gallery below shows traditional voxel terrain.

| | |
| :---: | :---: |
| ![Daylight on the cockpit panel above the valley](assets/screenshots/oiltank-day-v15.png)<br>**Daylight** — Sunlight catches the buttons and canopy rails in *Oil Tank Holiday* | ![Illuminated instruments in the dark cockpit](assets/screenshots/oiltank-night-v15.png)<br>**Night** — The panel dims while the map, camera and gauges stay bright |
| ![Morning mist above the dam](assets/screenshots/oiltank-sunrise-v15.png)<br>**Sunrise** — Passing the dam in early morning mist | ![Oil tanks in the orange light of sunset](assets/screenshots/oiltank-sunset-v15.png)<br>**Sunset** — Long shadows across the depot |
| ![Banking through snowfall over a mountain valley](assets/screenshots/siberian-chill-v15.png)<br>**Siberian Chill** — Banking through snow above a mountain river | ![Desert peaks rising above the water](assets/screenshots/mr-sandman-v15.png)<br>**Mr. Sandman** — Looking across the water toward the desert peaks |
| ![River winding through a misty valley](assets/screenshots/oiltank-river-v15.png)<br>**Panoramic view** — Following the river with the cockpit hidden | ![Modern Engine Options](assets/screenshots/modern-engine-options.png)<br>**Modern Engine Options** — Adjust cockpit inertia and toggle dynamic lighting |

## Bonus Gallery

Select **Main Operations Menu → Bonus Gallery** to explore the original art on your CD. Browse **Artwork**, **Cockpit**, **Skies**, **Terrain** and **Sprites**. The Terrain tab shows only the color maps used by missions. In **Sprites**, step through individual frames to see how the artists drew the same aircraft from different angles.

<p align="center">
  <img src="assets/screenshots/bonus-gallery-v13.png" alt="Bonus Gallery showing frame 8 of 51 from the LH67.RLE helicopter sprite sheet" width="640">
</p>

Click the tabs and on-screen controls, or use the keyboard.

| Keys | Action |
| --- | --- |
| `PgUp` / `PgDn` | Switch categories |
| `←` / `→` | Browse files |
| `↑` / `↓` | Step through frames |
| `Esc` | Return to the main menu |

## Quick Start

1. [Download FeatherHawk for Windows](https://github.com/zetarune/featherhawk/releases/latest), extract the ZIP and run **`FeatherHawk.exe`**. If you cloned the repository, run it from **`release/`**.
2. On first launch (if not auto-detected), select or drag-and-drop your original CD data folder (containing `CMOBASE` and `COMANCHE`).
   - Optional: tick **Copy CD files into local data folder** if you are mounting a CD/ISO so you never need to mount it again.
   - Or simply place your `CMOBASE` and `COMANCHE` folders in a `data/` folder beside the executable.
3. Your data path and all **Modern Engine Options** settings are saved automatically in `featherhawk-config.json` beside the executable.
   - Hold **`Shift`** while launching, run `FeatherHawk.exe --setup`, or click **Modern Engine Options → CD Data Path** to change the data folder anytime.
   - Power users can also set the `FEATHERHAWK_DATA` environment variable or pass a folder path as an argument (`FeatherHawk.exe "D:\path\to\CD"`).

## Modern Engine Features

Choose **Modern Engine Options → Overall Quality → Enhanced** for the full set of effects. **Original** keeps the classic presentation and controls. See the [preset comparison](#overall-quality-presets) for individual settings.

- **Missions and artwork.** Play all 100 missions across 10 campaigns, with original briefings, pilot rosters, demos and debriefs. Browse the CD artwork in the [Bonus Gallery](#bonus-gallery). Menus and flight share one window. Press `Alt+Enter` for borderless fullscreen.
- **Cockpit and HUD.** Choose the original 4:3 cockpit or 16:9 extensions. The panel follows a bank and settles as you level out. Adjust inertia from 0% to 100%. Sunlight picks out individual pixels on rails and buttons, while instruments stay bright at night. Press `Shift+H` for Minimal HUD, which keeps both live displays, gauges and crisp speed and FPS readouts.
- **Motion and controls.** The camera, sprites and lock reticle move together between simulation ticks, even through turns. Controller dead zones reduce stick drift. The renderer reuses unchanged cockpit camera views and limits depth calculations for rain and snow.
- **Terrain and water.** Direct3D 11 renders voxel terrain at up to 4K with three draw distances, optional bilinear smoothing and water reflections. The ground keeps its proportions during pitch and roll. Sprite filtering reduces shimmer on distant objects.
- **Sunlight and fog.** Cinematic lighting casts terrain and object shadows from the mission sun, which also reflects on water. Volumetric mist follows the wind through valleys. Distant objects fade with the terrain as ridges blend into the sky. Right-click in flight and choose **Modern Engine Options → Sun position (this flight)** to try sunset over *Oil Tank Holiday*. Choose **Mission** to restore the original setting.
- **Weather.** Cloud shadows drift across the landscape. Rain and snow gradually thicken the haze, which clears after the weather passes. Try *Siberian Chill* with **GPU Voxel Terrain**, **Clouds** and **Haze** enabled.
- **Spatial audio and music.** Sounds move with your viewpoint, fade with distance and soften behind ridges. Flybys have a subtle Doppler shift and radio calls stay centered. Choose 48 kHz SoundFont playback, Retro OPL3 FM or Windows MIDI. Add your own `.sf2` files to `soundfonts/` beside the executable.

## Controls

### Keyboard

| Action | Keys |
| --- | --- |
| Fullscreen toggle | `Alt+Enter` |
| Collective Up / Down | `E` / `D` (tap) |
| Pitch & Bank (Cyclic) | `Arrow Keys` |
| Yaw Pedals | `Q` / `R` or `Insert` / `Delete` |
| Fire Weapon | `Space` (hold for cannon) |
| Select Weapons | `Z` Cannon, `X` Rockets, `C` Hellfire, `V` Stinger, `B` Artillery, `N` Wingman (or `[` / `]`) |
| Target Lock / Cycle | `Tab` / `Enter` |
| Chaff / Flare | `;` / `'` |
| Views | `1`–`4` Cockpit, `5` Compact, `6` Chase, `7`/`8` Fixed Camera, `Shift+6` Unobstructed |
| Toggle Minimal HUD (forward view) | `Shift+H` |
| Show or hide HUD | `H` |
| MFDs & Map Zoom | `F1`–`F3` / `F9`–`F12`, `,` / `.` zoom |
| Sound Toggle / Diagnostics / Restart | `F7` Sound, `F8` Telemetry, `F5` Restart, `Esc` End/Back |
| In-Flight Settings | Right-click anywhere in flight |

### Controller Flight (XInput Gamepad)

FeatherHawk supports native analog flight via Windows **XInput** (`xinput1_4.dll`, Player 1 / controller slot `0`) for Xbox 360, Xbox One, Xbox Series X\|S, and XInput-compatible gamepads.

With **Enhanced** selected, the left stick uses a circular dead zone of about 24% and horizontal yaw uses about 27%. Travel beyond each dead zone scales linearly to full input. Diagonal cyclic input is limited to the same maximum magnitude as straight input. **Original** and **Custom** retain the previous per-axis response.

**How to enable:**
- Toggle **Modern Engine Options → `Controller Flight: ON`** from the main menu (saved in `featherhawk-config.json`), or
- Right-click in flight and check **Controller flight controls**.

| Input | Action |
| --- | --- |
| **Left Stick (Up / Down)** | Analog cyclic pitch — push forward to nose down / accelerate, pull back to pitch up / slow down (`±512` range) |
| **Left Stick (Left / Right)** | Analog cyclic bank / roll (`±512` range) |
| **Right Stick (Left / Right)** | Analog tail-rotor yaw pedals (`±512` range) |
| **`RB` (Right Bumper)** | Raise collective one step per press (tap to climb / add power) |
| **`LB` (Left Bumper)** | Lower collective one step per press (tap to descend / reduce power) |
| **`A` Button** | Fire selected weapon (hold for continuous 20mm cannon burst, tap for rockets / missiles) |
| **`B` Button** | Cycle / lock next visible target (in cockpit targeting views) |

**Notes:**
- Keyboard controls stay active alongside the gamepad at all times for weapon switching (`Z`–`N` or `[` / `]`), countermeasures (`;` / `'`), camera views (`1`–`8`), and MFD controls.
- Holding `E` or `D` on the keyboard takes precedence over bumper collective taps so inputs never double-step.
- Compatible with the in-flight right-click flight assists (**Altitude stabilizer** and **Mix rotor with cyclic**). Controller input is automatically paused during recorded demo playback (`DEMO0.SCR`–`DEMO3.SCR`).

## Options, Quality Presets & In-Flight Menu

All settings are saved automatically to `featherhawk-config.json` beside the executable and can be changed either from **Main Menu → Modern Engine Options** or live mid-flight via the **right-click context menu**.

**Upgrading?** Keep `featherhawk-config.json` and `pilot-progress.jsonl` beside the executable. Saved settings take priority. Older Enhanced fog settings map to Volumetric. Profiles without a lighting setting use Cinematic unless Original is selected.

### Overall Quality Presets

Fresh installs start with **Enhanced**. Switch presets under **Modern Engine Options → Overall Quality**. With GPU Voxel Terrain enabled, Enhanced smooths movement between 15 Hz simulation ticks, adding about 4.2 ms of visual delay during steady motion at normal speed.

Dynamic Cockpit Lighting and Cockpit Inertia require GPU Voxel Terrain and a full cockpit view (`1`–`4`). Adjusting either preserves your motion smoothing and controller response. Minimal HUD, Compact and external views are unaffected.

| Setting | `ORIGINAL` (Classic DOS, High-Res) | `ENHANCED` (Modern Defaults) |
| --- | --- | --- |
| **Draw Distance** | `DEFAULT` (classic range) | `INFINITE` (horizon range) |
| **Distance Fog** | `ORIGINAL` (classic haze) | `VOLUMETRIC` (wind-driven valley mist) |
| **Lighting (GPU)** | `ORIGINAL` (baked lighting) | `CINEMATIC` (sun, object and terrain shadows, moving cloud shade and lit mist) |
| **CD Quality Artwork** | `OFF` (retro `640×360` blocky sprites) | `ON` (filtered sprites up to 1080p) |
| **Motion (GPU)** | Tick-based sprites and original marker alignment | Moving sprites and the lock marker share an interpolated position between the 15 Hz simulation ticks |
| **Dynamic Cockpit Lighting** | `OFF` | `ON` |
| **Cockpit Inertia** | `0%` | `100%` |
| **Widescreen Cockpit** | `4:3 CLASSIC` (original cockpit only) | `16:9 EXTENDED` (seamless side wings) |
| **Classic-Map & True-Color Water** | `OFF` (original `W` maps only) | `ON` (all maps + true-color reflection) |
| **Smooth Bilinear Terrain** | `OFF` (crisp voxels) | `OFF` (crisp voxels) |
| **Spatial Audio** | `OFF` | `ON` |
| **Music Synth** | `RETRO OPL3 FM` (Sound Blaster) | `SF2 (MELTYSYNTH)` (SoundFont 2) |
| **Smooth Audio & Rotor** | `OFF` (raw DOS samples) | `ON` (48 kHz filtered mixer) |

### Engine Settings

Open **Modern Engine Options** from the main menu or by right-clicking in flight. Terrain detail and render resolution are also available directly in the right-click menu.

| Option | Default | What It Does |
| --- | --- | --- |
| **Terrain Detail** | `Ultra (GPU)` | Selects voxel slice density: original CD `Low` / `Medium` / `High` (`.DTL` tables) or `Ultra (GPU)` (640–1,280 hardware compute-shader slices for smooth slopes with minimal popping). |
| **Render Resolution** | `2160p` | Caps internal 3D render height (`720p`, `1080p`, `1440p`, or native `2160p` 4K). |
| **Draw Distance** | `INFINITE` | 3-stop slider controlling terrain draw range: `DEFAULT` (1.0× classic DOS / 640 GPU slices), `FAR` (2.5× / 960 slices), or `INFINITE` (5.5× / 1,280 slices to the distant horizon). |
| **Distance Fog** | `VOLUMETRIC` | Choose `ORIGINAL` for classic haze, `ENHANCED` for sky-matched distance fog, or `VOLUMETRIC` for wind-driven mist with terrain shadows. Volumetric requires GPU Voxel Terrain and works with either terrain smoothing setting. |
| **Lighting (GPU)** | `CINEMATIC` | `ORIGINAL` preserves the existing rendering. `ENHANCED` adds a visible sun and terrain-cast shadows on the ground and world sprites. `CINEMATIC` also adds object shadows, moving cloud shade, weather effects, lit mist and water highlights. Enable Clouds, Haze, Volumetric fog and Water Reflections for the full effect. |
| **GPU Presentation (Direct3D 11)** | `ON` | Uses Direct3D 11 hardware swapchain presentation with sharp-bilinear/integer cockpit scaling. Turning OFF falls back to WinForms GDI+ software blitting (in-flight menu only). |
| **GPU Voxel Terrain (Direct3D 11)** | `ON` | Runs the Voxel Space raycaster, fog, sprite composite, and water reflections on the GPU via HLSL compute shaders (`cs_5_0`). Turning OFF falls back to the CPU software renderer. |
| **Smooth Bilinear Terrain** | `OFF` | Applies bilinear height & color filtering across terrain cells to soften blocky voxel steps (kept OFF by default to preserve the crisp classic voxel look). |
| **CD Quality Artwork** | `ON` | Uses a sprite layer up to `1920×1080`. Alpha-aware mipmaps preserve transparent edges on distant objects, and finer horizontal placement smooths movement. Choose `OFF` for nearest-neighbor sprites up to `640×360`. This setting is independent of terrain smoothing. |
| **Widescreen Cockpit** | `16:9 EXTENDED` | `16:9 EXTENDED` composites seamless pixel-matched side wings (`release/widescreen/consol1_wings.png`–`consol5_wings.png`) around your untouched 4:3 CD cockpit art across all views. `4:3 CLASSIC` shows only the original unstretched 4:3 CD cockpit. |
| **Dynamic Cockpit Lighting** | `ON` | Sunlight brightens or darkens existing cockpit pixels in discrete steps. At night the panel dims while the displays and indicator lamps stay bright. |
| **Cockpit Inertia** | `100%` | Drag the slider from `0%` (stationary) to `100%` (full movement), or use the left and right arrows in Options for 5% steps. This scales panel movement and rotation while keeping the same settling time. The outside view, projected HUD and lock marker stay independent. |
| **Minimal HUD** | `OFF` | Hides the forward cockpit, places speed and FPS on either side of the compass and keeps flight cues near the sight. Both live displays, ammo, gauges, countermeasures and warnings sit along the bottom. Toggle in flight with `Shift+H` or right-click and select **Minimal HUD**. |
| **VSync** | `ON` | Synchronizes Direct3D 11 frame presentation to monitor refresh rate to eliminate screen tearing. Turn OFF for uncapped framerate benchmarking. |
| **HUD FPS Counter** | `ON` | Displays a live framerate readout in the cockpit HUD using the original phosphor-green bitmap font alongside the speedometer. |
| **Spatial Audio** | `ON` | Tracks sound direction and distance relative to the camera. Turning this on also enables Smooth Audio. |
| **Music Synth** | `SF2 (MELTYSYNTH)` | Chooses MIDI music playback engine: `SF2 (MELTYSYNTH)` (embedded 48 kHz SoundFont 2 synth using `release/soundfonts/*.sf2`), `RETRO OPL3 FM` (authentic AdLib/Sound Blaster FM emulation), or `WINDOWS MIDI` (classic OS MIDI mapper). |
| **Smooth Audio & Rotor** | `ON` | Enables the 48 kHz cubic-Hermite resampled rotor loop (cosine-crossfaded + 4-pole Butterworth filter), phase-coherent monophonic 20mm rotary cannon, and de-aliased SFX/radio mixer. Turning OFF reverts to classic raw zero-order-hold DOS audio playback. |
| **Water Reflections on Classic Maps** (`Classic-Map Water`) | `ON` | Enables animated water surface detection and reflections on earlier missions that lacked a `W` water table on the CD (such as *Oil Tank Holiday*), in addition to maps that originally had water (*Siberian Chill*, etc.). |
| **True-Color Water Reflections** | `ON` | Computes smooth 24-bit RGB water reflections and wave ripples in the GPU shader instead of snapping reflected colors to the 256-color VGA palette (in-flight menu). |

### In-Flight Right-Click Menu — Classic HUD, Flight Assists & Environment

Right-clicking anywhere during flight also exposes the original Comanche simulation and display toggles:

| Category | Option | What It Does |
| --- | --- | --- |
| **HUD & Cameras** | **Horizon cue** | Toggles the artificial horizon pitch/roll indicator bars on the forward HUD. |
| | **Flight instruments** | Toggles cockpit gauges (fuel, collective/lift, engine power, torque, and speed/altitude readouts). |
| | **Compass** | Toggles the top heading compass tape and waypoint bearing caret. |
| | **Missile camera** | Toggles the automatic missile-tracking picture-in-picture MFD camera when firing guided missiles. |
| **Flight & Controls** | **Altitude stabilizer** | Enables automatic hover altitude hold when collective is neutral (original Comanche flight assist). |
| | **Controller flight controls** | Enables live analog XInput gamepad flight controls (see *Controller Flight* above). |
| | **Alternate CD keyboard** | Switches to the original game's alternate keyboard layout (`B`/`W`/`R`/`T`/`C`/`F` weapons, `A` cut collective, `S`/`G` tactical zoom). |
| | **Rotor mixed with cyclic** | Automatically adds mild rotor/pedal yaw coordination when banking with the cyclic stick. |
| | **Stealth mode** | Enables stealth avionics profile (reduces enemy radar detection range as in original Comanche options). |
| **Environment** | **Clouds** | Toggles the panoramic CD clouds and, in Cinematic lighting, moving cloud shadows. Turning it off leaves mission precipitation active. |
| | **Haze** | Master toggle for distance fog/haze (`OFF` disables all three fog modes). |
| | **Water reflections** | Master toggle for water reflections on both classic `W` water maps and modern classic-map water. |

### Main Menu Options Only

| Option | What It Does |
| --- | --- |
| **Sound & Music** | Cycles `ALL ON` → `SFX ONLY` → `OFF` for both menus and flight. |
| **Unlock All Missions** | Bypasses campaign progression gates so all 100 missions across all 10 campaigns can be flown immediately. |
| **Display Mode** | Switches between `WINDOWED` and borderless `FULLSCREEN` (same as `Alt+Enter`). |
| **CD Data Path** | Opens the CD setup dialog to select, drag-and-drop, or copy a different *Comanche: Maximum Overkill* CD folder. |

## Building from Source

Requires only standard Windows with `.NET Framework 4.x` (`csc.exe` is built into Windows — no SDK or Visual Studio required):

```powershell
powershell -ExecutionPolicy Bypass -File .\Build.ps1
```

This compiles `src/*.cs` and `src/MeltySynth/*.cs` into `release/FeatherHawk.exe`.

## Folder Layout

```
featherhawk/
├── .github/workflows/release.yml  Automated Windows build & GitHub Release workflow
├── .gitignore                     Ignores local config, pilot saves, and user CD data copies
├── Build.ps1                      One-command zero-dependency build script
├── README.md                      This file
├── assets/
│   ├── featherhawk-logo.png       Transparent project logo
│   └── screenshots/               README showcase screenshots
├── src/                           Complete standalone C# source
│   └── MeltySynth/                Embedded MIT SoundFont 2 synthesizer (see LICENSE.txt)
└── release/                       Portable ready-to-run Windows build
    ├── FeatherHawk.exe            Main executable
    ├── soundfonts/
    │   └── GeneralUser-GS.sf2     Default General MIDI SoundFont
    └── widescreen/
        └── consol1_wings.png … consol5_wings.png   16:9 cockpit side-wing extensions (zero original CD pixels)
```

## Third-Party Attributions

- **MeltySynth** (`src/MeltySynth/`): MIT License — see `src/MeltySynth/LICENSE.txt`.
- **GeneralUser GS SoundFont** (`release/soundfonts/GeneralUser-GS.sf2`): S. Christian Collins — free open-use SoundFont.
- **Original Game Data:** FeatherHawk is an independent engine project and is not affiliated with or endorsed by NovaLogic or THQ Nordic. Original CD data files are not included.
