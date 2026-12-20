# Dirt Town Minimap

A minimap for the game [Dirt Town](https://store.steampowered.com/app/5275590/) (Steam), drawn in the style of the game's own map. It sits in the top-left corner of the screen, follows you in real time, and opens a large map with the site's jobs when you press `M`.

![Large map with the job list](docs/big-map.png)

| Minimap | Zoomed in on a job |
|---|---|
| ![Minimap](docs/minimap.png) | ![Zoom](docs/zoom.png) |

*Images made with the site Tamarack Ridges, by MrNiceGuy, from the Steam Workshop.*

## What it does

- **Minimap in the top-left corner**, centered on you, with an arrow showing your heading.
- **Large map on the `M` key**: drag to pan, use the mouse wheel to zoom.
- **Looks like the in-game map**: grass, woods, water, slopes, contour lines, roads and trails.
- **Jobs**: each job shows as a red rectangle with its name. The large map has a list of every contract, its tasks and its pay. Clicking a contract centers the map on it and shows its description.
- **Location grid**: the map is divided into square cells named by a letter and a number (A1, H12...), columns A to Z from the west and rows from the north. The cell you are in shows on the minimap and at the top of the large map, and every job in the list shows its cell.
- **Resources**: deposits of gravel, sand, road mix and ore are tinted and named on the map, with their cell. Press `R` to turn them on and off.
- **Waypoint**: right-click the large map to mark a spot. It shows on the minimap with the distance to it.
- **Trail**: an orange line shows where you have been in the last 15 seconds.
- **Machines and signs** of the site show on the map.

## Before you install: what it does not do

Read this first, so you are not disappointed.

- **Position on foot and in stock machines depends on the game version.** It is read from the game's memory and was made for game version 0.2.0. After a game update it may stop working until the program is updated; the tracker for Workshop machines keeps working.
- **In a stock machine the arrow moves once the machine moves.** Until then it stays where you boarded. The heading comes from the direction of travel, so it does not turn while you stand still.
- **Only Workshop sites have a picture.** On the stock sites (Valley and Flower Hill) you get a plain grid with your trail.
- **The terrain shown is the site's original terrain.** Dirt you have moved does not show, and a deposit you have dug out still shows as a resource.
- **Machines show where they spawned**, not where they are now.
- **A job turns green** only if it was finished in the current game session.
- **It is not on the Steam Workshop** and cannot be published there, because it is a separate program from the game.
- **Windows only**, and the game must run in borderless fullscreen or in a window.

## What you need

- Windows 10 or 11
- Dirt Town on Steam
- [Python 3](https://www.python.org/downloads/) (only to install the tracker, which is optional)

## How to install

### One command

Open PowerShell and paste:

```powershell
irm https://raw.githubusercontent.com/rcoan/dirt-town-minimap/main/install.ps1 | iex
```

It downloads the source, builds it with the compiler that ships with Windows, installs it in `%LOCALAPPDATA%\DirtTownMinimap` with a Start Menu shortcut, starts the minimap and starts Dirt Town through Steam. It changes nothing in the game's folders. Run it again to update.

To pass options, fetch the script as a block:

```powershell
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/rcoan/dirt-town-minimap/main/install.ps1))) -Uninstall
```

| Option | What it does |
|---|---|
| `-Uninstall` | Removes the program and its shortcuts |
| `-Startup` | Also starts the minimap when you sign in to Windows |
| `-NoGame` | Does not start Dirt Town |
| `-NoRun` | Installs only |

### Other ways

You can also download `DirtTownMinimap.exe` from the [latest release](https://github.com/rcoan/dirt-town-minimap/releases/latest) and run it (it is not code-signed, so Windows may warn about it), or build it by hand:

#### 1. Download this repository

Click **Code > Download ZIP** and extract it to any folder, or use `git clone`.

#### 2. Build the program

Double-click `build.cmd`. It creates `DirtTownMinimap.exe` with the compiler that ships with Windows. There is nothing to install.

#### 3. Optional: install the tracker into your mods

The tracker gives an exact position and heading while you drive a Workshop vehicle mod, and it keeps working after game updates. With the game closed, open a terminal in the folder and run:

```powershell
python install_tracker.py
```

This copies your Workshop vehicle mods into the game's `mods` folder and adds a few lines to each one, so the machine reports its position. The original Workshop mods are not changed.

#### 4. Start the minimap and the game

Double-click `DirtTownMinimap.exe` (it sits in the Windows tray, near the clock) and start Dirt Town. Load a Workshop site: the red arrow appears a few seconds after you start moving.

## How to use

The minimap only shows while Dirt Town is the active window.

| Key or action | What it does |
|---|---|
| `M` | Opens and closes the large map |
| `Esc` | Closes the large map |
| Drag with the mouse | Pans the map |
| Mouse wheel, `+` and `-` | Zoom |
| `F`, `Space` or double-click | Follows you again |
| Right-click | Sets or removes the waypoint |
| Click a job in the list | Centers the map on it and shows its description |
| `[` and `]` | Minimap zoom |
| `R` | Shows or hides the resources |
| `Delete` | Removes the waypoint and the selection |
| `H` and `V` | Mirrors the map, if it shows flipped on some site |

To quit, right-click the tray icon and choose **Quit**.

## After a mod updates

The tracked copies do not update on their own. When a mod gets an update on the Workshop, run this again:

```powershell
python install_tracker.py
```

To track only some mods, pass their ids (the `id` in `mod.toml`):

```powershell
python install_tracker.py jk_k8 jk_k11_giant
```

## How to uninstall

If you used the one-command install, run it with `-Uninstall` (see above). If you installed the tracker:

```powershell
python install_tracker.py --remove
```

This deletes the tracked copies, and the game goes back to the Workshop mods. Then quit the minimap from the tray and delete the folder.

## Settings

When it closes, the program writes a `minimap.ini` file next to the `.exe`. You can edit:

| Key | What it is | Default |
|---|---|---|
| `mini_size` | Minimap size, in pixels | 320 |
| `margin_x`, `margin_y` | Distance from the screen corner | 16 |
| `mini_zoom` | Minimap zoom, in pixels per meter | 2 |
| `teleport` | `on` enables teleporting on foot (see below) | off |
| `fill` | `on` enables filling a truck bed with `G` (see below) | off |
| `fill_material` | What `G` fills the bed with: `gravel`, `sand`, `roadmix`, `rock`, `dirt`, `asphalt`, `concrete` or an ore of the site | gravel |
| `fill_height` | Height of material in each cell of the bed, in meters (0 to 3) | 1.2 |

### Teleport (optional, off by default)

With `teleport = on` in `minimap.ini`, hold `Ctrl` and click a spot on the large map to move there. It works only on foot, after you have walked a few steps since the overlay started, and it drops you 1.5 m above the site's original terrain: where you dug you fall a little, where you filled you may land inside the dirt. Save first. Meant for solo play only.

### Fill a truck bed (optional, off by default)

With `fill = on` in `minimap.ini`, open the large map and press `G`: the truck bed nearest to you (within 15 m) is filled with `fill_material`. The first use takes a few seconds while the overlay finds the game's list of containers; after that it is instant. A tall `fill_height` spills over the sides. It depends on game version 0.2.0 and is meant for solo play only.

Teleport and fill are the only two features that write to the running game.

## Common problems

- **"no position" on the minimap:** walk a few steps, and give it up to ten seconds after the site loads. If it never shows, the game was probably updated: install the tracker and use a Workshop machine.
- **The minimap does not show:** check that the icon is in the tray and that the game runs in borderless fullscreen or in a window.
- **The map is blank, with only a grid:** the site is one of the stock ones, or it has no height image the program can read.
- **Pressing `M` in a text box in the game opens the map:** expected in this version; press `M` again to close it.
- **A mod stopped loading:** open `%APPDATA%\Dirt Town\dirttown.log` and look for `mod: refused`. If the copy is the problem, run `python install_tracker.py --remove`.

## How it works

Dirt Town's official mod system only lets you add vehicles, and their scripts cannot draw anything on screen. So the map is a separate program, and it learns where you are in two ways:

1. **The tracker** (`install_tracker.py`) adds a snippet to each mod machine's script. While someone sits in it, the machine writes its position to the log about 7 times a second.
2. **Memory reading.** The overlay reads the position of your figure on foot straight from the running game, about 20 times a second. It only reads. The exceptions are the optional teleport and bed fill, which are off unless you turn them on.
3. **The overlay** (`DirtTownMinimap.exe`) sits on top of the game. It follows the log to find out which site was loaded and to read the tracker's positions.
4. **The map** is drawn from the site's own files: the height image, trees, water, roads, jobs, machines and signs.

The program does not change the game or its files. It reads the log, the site files and, for your position, the game's memory.

## For people who want to change the code

| File | What it is |
|---|---|
| `Minimap.cs` | The whole overlay, in C# 5 with WinForms, no dependencies |
| `install_tracker.py` | Installs and removes the tracker in the mods |
| `build.cmd` | Builds the overlay |
| `test/*.log` | Sample logs with a simulated position |

To make test images without starting the game (you need the matching site downloaded):

```powershell
.\DirtTownMinimap.exe --log test\tamarack.log --shot test\out --pick 0
```

## Notes

- Fan project, not affiliated with the developers of Dirt Town.
- The vehicle mods still belong to their authors. The tracker only makes copies on your computer; do not redistribute those copies.
- The game uses the host's mods in online games, so the tracker may not work in multiplayer. Position on foot was only tested in single player.
- Reading another program's memory is something anti-cheat systems can object to. Dirt Town showed no problem with it in testing, but use it at your own risk.
- Game updates can change the site or log format and break the minimap.
