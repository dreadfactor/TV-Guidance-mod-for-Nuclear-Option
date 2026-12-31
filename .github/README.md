# TV Guidance mod for Nuclear Option

Steer a missile from its onboard thermal camera. Switch between missiles in flight, adjust the zoom for each camera, and use the time-to-impact (TTI) readout to judge your approach.

![Thermal view of a tracked vehicle with the diagonal reticle and 28 seconds to impact](diagonal.png)

[**Download TV Guidance 0.6.3 for Windows (.dll)**](https://github.com/dreadfactor/TV-Guidance-mod-for-Nuclear-Option/releases/download/v0.6.3/NuclearOption.TVGuidance.dll)

## Installation

1. Install BepInEx for Nuclear Option on Windows.
2. Copy the downloaded `NuclearOption.TVGuidance.dll` to `Nuclear Option/BepInEx/plugins`.
3. Start the game with Direct3D 11. Play solo or host the session.

## Controls

Select a compatible weapon and clear your target list. Hold **Right Alt** and press your fire key (for example, **Space**) to launch in TV mode.

| Key | Action |
| --- | --- |
| Mouse | Steer the selected missile |
| Mouse wheel | Zoom from 1× to 200× |
| Page Up | Select the previous active missile camera |
| Page Down | Select the next active missile camera |
| Backspace | Hide or restore the camera view |
| F7 | Cycle through reticles while the camera is open |

The camera list wraps around in both directions. Each camera remembers its zoom level.

F7 cycles through brackets and three diagonal reticle sizes (75%, 100%, 135%). The mod saves your choice under `[HUD]` → `Reticle` in `BepInEx/config/local.nuclearoption.tvguidance.cfg`.

![Bracket reticle with a radar trailer visible to the left and 5.5 seconds to impact](brackets.png)

## Build from source

Run `Build.bat` on Windows with the .NET SDK and Visual Studio C++ build tools installed. If needed, pass the game folder as the first argument. The DLL is written to `Release/`.

## Credits

The thermal camera comes from my [DreadX Thermal Vision mod for Nuclear Option](https://github.com/dreadfactor/DreadX-Thermal-Vision-Mod-for-Nuclear-Option).

The HUD uses the [Spleen bitmap font](../Release/Spleen-LICENSE.txt).
