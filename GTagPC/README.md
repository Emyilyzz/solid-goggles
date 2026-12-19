# GTag PC: keyboard and mouse controls and a mod manager for Gorilla Tag

There are two tools here:

| File | What it does |
|---|---|
| `release/GTagPC.dll` | A BepInEx plugin that lets you play Gorilla Tag with a keyboard and mouse, without a VR headset. **It only works offline or in private (code) rooms.** In a public lobby it pauses itself. |
| `release/GTagModManager.exe` | A Windows app that installs BepInEx, installs mods from your Downloads folder, and turns mods on and off with checkboxes. |

## Setup (Windows)

1. Download `release/GTagModManager.exe` and run it. It needs .NET Framework 4.7.2, which Windows 10 and 11 already have.
2. It looks for your Gorilla Tag folder on Steam (or Oculus) by itself. If it doesn't find it, click **Browse…**.
3. Click **Install BepInEx**. Then start Gorilla Tag once and close it, so BepInEx can finish setting up.
4. Download `release/GTagPC.dll` into your **Downloads** folder.
5. In the manager, open the **Downloads folder** tab, select `GTagPC.dll` and click **Install selected**.
6. Click **▶ Launch Gorilla Tag**. Join a private code and play.

### Mod manager
- **Installed mods** tab: tick a box to enable a mod and untick it to disable it. Disabled mods move to `BepInEx/plugins_disabled` and are not deleted. Restart the game after a change.
- **Downloads folder** tab: lists every `.dll` and `.zip` in your Downloads folder. It installs a `.dll` straight into the plugins folder. If a `.zip` already has a `BepInEx/...` folder inside, it goes to the game root. Any other `.zip` goes into its own folder under `plugins`.
- Your game folder is saved in `%APPDATA%\GTagModManager`.

## PC controls

| Key | Action |
|---|---|
| **Tab** | Lock or unlock the mouse (mouse look works only while locked) |
| **W A S D** | Move |
| **Shift** | Sprint |
| **Space** | Jump |
| **Left / Right mouse** | Reach out with the left / right hand (tag people, press buttons) |
| **Q / E** | Left / right grip (grab) |
| **Z / C** | Left / right trigger |
| **F** | Free fly (Space up, Ctrl down) |
| **F1** | Show or hide the overlay (speed and sensitivity sliders) |
| **F2** | Turn PC controls on or off |

You can change the keys, speeds and sensitivity in `Gorilla Tag/BepInEx/config/local.gtagpc.controls.cfg`. That file appears after the game has run once with the mod.

**Private-room lock:** the mod reads Photon's room state. It runs when you are not in a room or when the room is hidden (a private code). In a public lobby it shows "Paused" and does nothing.

## Building from source (optional)

You need the .NET 8 SDK on any OS.

```
cd GTagPC.Plugin
dotnet build -c Release -p:GamePath="C:\Path\To\Gorilla Tag"   # the folder must have BepInEx installed
cd ../GTagModManager
dotnet build -c Release
```

The plugin finds the game's classes through reflection (`GTPlayer` or the older `Player`, `ControllerInputPoller`, `PhotonNetwork`). Because of that it does not link against the game's DLLs, and small game updates are less likely to break it. If something stops working after an update, check `BepInEx/LogOutput.log` for the line starting with `Player found:`. It shows which parts were found.
