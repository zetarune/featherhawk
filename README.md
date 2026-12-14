<p align="center">
  <img src="assets/featherhawk-logo.png" alt="FEATHERHAWK — Modern Comanche" width="760">
</p>

# FeatherHawk (v1.5)

**FeatherHawk** is an independent native Windows engine reimplementation based on reverse engineering the original DOS game. It loads original *Comanche: Maximum Overkill* CD data files directly from disk and runs them at native widescreen 4K with Direct3D 11 GPU Voxel Space rendering, modern 48 kHz SoundFont/OPL3 audio, and an authentic continuous single-window menu experience.

> **Note:** The original game data is not bundled. You must supply your own original *Comanche: Maximum Overkill* CD data files (`CMOBASE` and `COMANCHE`).

## What's new

**New in 1.5 — Cockpit inertia and pixel-art lighting.** Bank into a turn and the panel follows with a slight delay, then settles as you level out. Adjust **Cockpit Inertia** from 0% to 100% in **Modern Engine Options**. Sunlight picks out the existing pixels along the canopy rails and buttons. At night the panel darkens while the instruments stay readable. Enhanced enables both effects by default. Original leaves them off.

**New in 1.4 — Smoother flight and target tracking.** Enhanced mode now smooths camera and sprite movement between simulation ticks. The lock reticle follows the same motion as the sprite, including through turns and banking. The engine also spends less time drawing weather and cockpit camera views. New controller dead zones reduce stick drift.

**New in 1.3 — Objects, weather, spatial audio and bonus gallery.** Aircraft, vehicles and scenery cast shadows across the terrain. Cloud shadows drift with the wind, and visibility changes gradually as rain and snow move in. Improved sprite filtering reduces shimmer on distant objects. Spatial audio follows your viewpoint, and the [Bonus Gallery](#bonus-gallery) lets you browse the original artwork on your CD.

**New in 1.2 — Cinematic lighting and Volumetric fog.** A visible sun lights the ridges and reflects on water. Wind carries mist through valleys, and distant objects fade into the same fog as the terrain. You can change the sun position during flight.

**New in 1.1 — Minimal HUD and Enhanced fog.** Press `Shift+H` to hide the cockpit while keeping both live displays and essential gauges. Speed and FPS text scales more evenly, distant ridges blend into the sky, and the ground no longer stretches when pitching or banking.

Choose **Overall Quality → Enhanced** with **GPU Voxel Terrain**, **Clouds** and **Haze** enabled. Try *Oil Tank Holiday* at sunset to see the long shadows, or *Siberian Chill* for snowfall.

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

## Key Features

- **1:1 Original Gameplay & Mission Parity:** Reads all 100 missions across 10 campaigns (`0.MIS`–`9.MIS`), briefings, pilot rosters (`COMANCHE.NAM`), demos (`DEMO0.SCR`–`DEMO3.SCR`), flight physics, weapons, countermeasures, targeting, weather, and debriefs directly from the original CD assets.
- **Minimal HUD** keeps the compass, flight cues and both live cockpit displays visible while opening up the forward view. Toggle it with `Shift+H`, in Options or from the in-flight right-click menu.
- **Bilinear terrain smoothing** blends the height and color of neighboring terrain cells for smoother slopes and ridgelines. Enable **Smooth Bilinear Terrain** in Options with GPU Voxel Terrain active. Both quality presets leave it off by default.
- **Volumetric fog** is the default for the Enhanced quality preset. It follows the terrain and mission wind. Low mist gathers in valleys, with cooler shadows behind ridges and brighter haze toward the sun. Select **Distance Fog → Volumetric** in Options or the in-flight **Modern Engine Options** menu with GPU Voxel Terrain and Haze enabled.
- **Object shadows** follow the sun and terrain in Cinematic lighting. The renderer uses the original sprite silhouettes to approximate the shadows of scenery, vehicles and your helicopter. Higher aircraft cast softer shadows.
- **Weather** affects sunlight, mist and visibility. The cloud shadows use a moving pattern independent of the painted CD sky. In Cinematic lighting, rain and snow thicken the haze over about three seconds. It clears over about five seconds. The original mission controls precipitation timing.
- **Solar lighting** uses **Cinematic** by default with Enhanced quality. Enable GPU Voxel Terrain to see it. In flight, right-click and open **Modern Engine Options → Sun position (this flight)** to compare Sunrise, Morning, Midday, Sunset and Night. Choose Mission to restore the automatic setting. The renderer estimates the light direction from the terrain artwork and the elevation from the mission sky and night setting. The sun stays fixed during flight. Changing the sun position preserves the mission's original palette.
- **Enhanced fog** blends distant ridges into the sky and adds drifting mist to valleys. This is the previous default from v1.1.
- **Direct3D 11 Voxel Space rendering** supports up to 4K in `Ultra (GPU)` mode, up to 1,280 terrain slices, three draw distances and water reflections. Choose `ENHANCED` or `ORIGINAL` quality, or customize individual settings such as **CD Quality Artwork** for smoother sprites.
- **Authentic 4:3 & Extended 16:9 Cockpits + Crisp HUD Scaling:** Includes original unstretched 4:3 cockpits plus seamless pixel-matched 16:9 side-wing extensions (`release/widescreen/consol1_wings.png`–`consol5_wings.png`, composited live around your untouched original CD cockpit art — toggleable anytime between **16:9 Extended** and **4:3 Classic**), hardware sharp-bilinear / exact-integer pixel scaling, authentic phosphor-green HUD symbology, MFD overhead terrain map, live forward optical camera, and optional HUD FPS counter.
- **Modern 48 kHz Stereo Audio Engine:**
  - **Spatial Audio** positions world effects and the external rotor in stereo as you turn. Distant sounds fade, ridges muffle sounds behind them and external flybys have a subtle Doppler shift. Radio calls stay centered.
  - **Music:** Embedded MIT **MeltySynth** SoundFont 2 synthesizer bundled with `soundfonts/GeneralUser-GS.sf2` (drop any `.sf2` or MT-32 SoundFont into `release/soundfonts/` to customize), with live switching to **Retro OPL3 FM** or **Classic Windows MIDI**.
  - **Smooth Rotor, Cannon & SFX:** 48 kHz cubic-Hermite resampled rotor (cosine-crossfaded loop + 4-pole Butterworth filter), monophonic phase-coherent 20mm rotary cannon, de-aliased SFX/radio mixer, and a classic raw audio fallback toggle.
- **Authentic Continuous Menu Shell:** Single-window flow (Splash → Select Pilot → Main Operations Menu → Campaign/Mission Select → Mission Briefing → Embedded 4K Flight → Debrief → Mission Select) with `Alt+Enter` borderless fullscreen.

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

### Upgrading to v1.5

**Enhanced** is the default on a fresh install. Motion smoothing runs automatically with Enhanced and GPU Voxel Terrain enabled. The simulation still runs at 15 Hz. At normal game speed, the smoothing adds about 4.2 ms of visual delay during steady motion.

Upgrades keep your saved settings. If the menu shows **Custom**, select **Modern Engine Options → Overall Quality → Enhanced** to enable both cockpit effects along with motion smoothing and enhanced controller response. **Original** retains the previous sprite movement, reticle alignment and controller response.

Keep your existing `featherhawk-config.json` and `pilot-progress.jsonl` when updating the portable build. The old Enhanced fog setting maps to Volumetric, and Original stays Original. Saved lighting choices take priority. Older profiles without a lighting setting get Cinematic lighting unless they use the Original quality preset.

Both cockpit effects require GPU Voxel Terrain and a full cockpit view (`1`–`4`). They leave Minimal HUD, Compact and external views unchanged. Adjust each effect separately in **Modern Engine Options** from the main menu or by right-clicking in flight. Changing just these two settings preserves your existing motion smoothing and controller response.

### Overall Quality Presets

Select **Overall Quality** at the top of *Modern Engine Options* (or **Right-click → Modern Engine Options → Overall quality preset**) to switch all enhancements in one click. Both presets preserve **`Ultra (GPU)`** and your chosen **Render Resolution (`2160p`)** so the display always stays crisp and high-resolution. Changing any individual toggle afterward automatically labels the preset **`CUSTOM`**.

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

### Modern Engine & Visual/Audio Enhancements

Available in **Modern Engine Options** and **Right-click → Modern Engine Options** (plus top-level *Terrain detail* and *Render resolution limit*):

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
