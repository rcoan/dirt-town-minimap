"""Adds a position tracker to Dirt Town vehicle mods, for the minimap overlay.

For each subscribed Workshop vehicle mod it makes a local copy in the game's own
"mods" folder (the game reads a local mod in place of the Workshop item of the
same id) and adds a few lines to each machine's physics script (or its render script, if it
has no physics script). While you sit in
the machine, those lines print its position to the game log about seven times a second:

    mod <id>: print: MMPOS x y z fx fz

Usage:
    python install_tracker.py            patch every subscribed vehicle mod
    python install_tracker.py jk_k8 ...  patch only the mods with these ids
    python install_tracker.py --remove   delete the patched copies again

The Workshop originals are never touched. Run it again after a mod updates.
"""
import os
import re
import shutil
import sys
from pathlib import Path

APP_ID = "5275590"
SUFFIX = "_mmtrack"
MARK = "-- minimap tracker (DirtTownMinimap)"

HOOK = MARK + """
do
\tlocal mmOk, mmBody = pcall(machine.body, "%BODY%")
\tlocal mmPrev, mmWait = %FUNC%, 0
\tfunction %FUNC%(dt)
\t\tif mmPrev then mmPrev(dt) end
\t\tmmWait -= dt
\t\tif mmWait > 0 or not mmOk then return end
\t\tmmWait = 0.15
\t\tpcall(function()
\t\t\tlocal okSeat, seated = pcall(machine.occupied)
\t\t\tif okSeat and not seated then return end
\t\t\tlocal p, f = mmBody:position(), mmBody:forward()
\t\t\tprint(string.format("MMPOS %.2f %.2f %.2f %.3f %.3f", p.x, p.y, p.z, f.x, f.z))
\t\tend)
\tend
end
"""


def game_home() -> Path:
    root = Path(os.environ["APPDATA"]) / "Dirt Town"
    homes = [p for p in root.iterdir() if p.is_dir() and p.name.isdigit()]
    if not homes:
        sys.exit(f"No account folder found in {root}. Start the game once first.")
    return max(homes, key=lambda p: p.stat().st_mtime)


def workshop_dirs(home: Path):
    """Folders of subscribed vehicle mods: Steam's own copies, else the game's snapshots."""
    found = {}
    candidates = []
    for drive in "CDEFGH":
        for base in (r"Program Files (x86)\Steam", r"Steam", r"SteamLibrary", r"Games\Steam"):
            candidates.append(Path(f"{drive}:\\") / base / "steamapps" / "workshop" / "content" / APP_ID)
    candidates.append(home / "workshop-mods")
    for base in candidates:
        if not base.is_dir():
            continue
        for d in base.iterdir():
            if (d / "mod.toml").is_file():
                found.setdefault(d.name, d)
    return list(found.values())


def mod_id(text: str) -> str:
    head = text.split("[[item]]")[0]
    m = re.search(r'(?m)^id\s*=\s*"([^"]+)"', head)
    return m.group(1) if m else ""


def patch_item(folder: Path, item_file: str) -> str:
    path = folder / item_file
    if not path.is_file():
        return "missing"
    text = path.read_text(encoding="utf-8")
    if "[[seat]]" not in text:
        return "no seat"
    body = re.search(r'\[\[body\]\][^\[]*?\bname\s*=\s*"([^"]+)"', text, re.S)
    if not body:
        return "no body"
    seat = re.search(r'\[\[seat\]\][^\[]*?\bbody\s*=\s*"([^"]+)"', text, re.S)
    name = seat.group(1) if seat else body.group(1)
    scripts = re.search(r"(?m)^\[scripts\][^\[]*", text)
    block = scripts.group(0) if scripts else ""
    # step(dt) can ask whether the seat is taken; render(dt) cannot, so it is second choice
    for func in ("step", "render"):
        m = re.search(r'(?m)^%s\s*=\s*"([^"]+)"' % func, block)
        if m:
            script = folder / m.group(1)
            src = script.read_text(encoding="utf-8")
            if MARK not in src:
                hook = HOOK.replace("%BODY%", name).replace("%FUNC%", func)
                script.write_text(src.rstrip("\n") + "\n\n" + hook, encoding="utf-8", newline="\n")
            return f"hooked {func} in {m.group(1)}, body '{name}'"
    extra = Path(item_file).stem + "_mmtrack.luau"
    (folder / extra).write_text(HOOK.replace("%BODY%", name).replace("%FUNC%", "render"), encoding="utf-8", newline="\n")
    line = f'render = "{extra}"\n'
    if scripts:
        at = scripts.start() + len("[scripts]\n")
        text = text[:at] + line + text[at:]
    else:
        text = text.rstrip("\n") + "\n\n[scripts]\n" + line
    path.write_text(text, encoding="utf-8", newline="\n")
    return f"added {extra}, body '{name}'"


def main():
    args = sys.argv[1:]
    home = game_home()
    mods = home / "mods"
    mods.mkdir(exist_ok=True)

    if "--remove" in args:
        for d in mods.iterdir():
            if d.is_dir() and d.name.endswith(SUFFIX):
                shutil.rmtree(d)
                print("removed", d.name)
        return

    wanted = set(a for a in args if not a.startswith("-"))
    done = 0
    for src in workshop_dirs(home):
        manifest = (src / "mod.toml").read_text(encoding="utf-8")
        mid = mod_id(manifest)
        if not mid or (wanted and mid not in wanted):
            continue
        dst = mods / (mid + SUFFIX)
        if dst.exists():
            shutil.rmtree(dst)
        shutil.copytree(src, dst)
        print(f"{mid}  (Workshop item {src.name})")
        for item in re.findall(r'(?m)^file\s*=\s*"([^"]+)"', manifest):
            print(f"    {item}: {patch_item(dst, item)}")
        done += 1
    print(f"\n{done} mod(s) patched into {mods}")
    print("In the game: main menu, mods, press reload (or restart the game).")


if __name__ == "__main__":
    main()
