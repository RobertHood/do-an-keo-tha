"""Downloads the chosen BlenderKit models with the account that is logged in to the BlenderKit add-on.

    "E:/Blender/blender.exe" -b --python bk_download.py -- <selection.json> <ModelSources/blenderkit dir>

Run WITHOUT --factory-startup so the add-on (and its login) is loaded. The API key is read from the add-on's
preferences inside this Blender process and is only sent to BlenderKit; it is never printed or written to disk.
Each model goes to <dir>/<Category>/<slug>_<id8>/source.blend with info.json (same layout as the earlier models).
The 1K-texture variant is preferred (the app caps textures at 1024 px), else the full .blend.
Models that already have a source.blend are skipped.
"""
import json, os, re, sys, time, urllib.request, uuid

import bpy

argv = sys.argv[sys.argv.index("--") + 1:]
selection_path, out_root = argv[0], argv[1]
UA = "suburbsim-model-tool"
PREFERRED = ("resolution_1K", "resolution_2K", "blend")


def api_key():
    for name, addon in bpy.context.preferences.addons.items():
        if "blenderkit" in name.lower():
            key = getattr(addon.preferences, "api_key", "") or ""
            if key:
                return key
    return ""


def slug(name):
    s = re.sub(r"[^a-z0-9]+", "_", name.lower()).strip("_")
    return s[:40] or "model"


def request(url, key=None, timeout=120):
    headers = {"User-Agent": UA}
    if key:
        headers["Authorization"] = "Bearer " + key
    return urllib.request.urlopen(urllib.request.Request(url, headers=headers), timeout=timeout)


def download(model, key, folder):
    files = {f["fileType"]: f["downloadUrl"] for f in model["files"] if f.get("downloadUrl")}
    kind = next((k for k in PREFERRED if k in files), None)
    if kind is None:
        raise RuntimeError("no blend file")
    # 1. Ask BlenderKit for a signed link (this is where the account / premium plan is checked)
    with request(files[kind] + "?scene_uuid=" + str(uuid.uuid4()), key) as r:
        link = json.load(r).get("filePath")
    if not link:
        raise RuntimeError("no download link (not allowed for this account?)")
    # 2. Fetch the file itself
    tmp = os.path.join(folder, "source.blend.part")
    with request(link, None, timeout=900) as r, open(tmp, "wb") as f:
        while True:
            chunk = r.read(1 << 20)
            if not chunk:
                break
            f.write(chunk)
    head = open(tmp, "rb").read(8)
    if not (head.startswith(b"BLENDER") or head.startswith(b"\x28\xb5\x2f\xfd") or head.startswith(b"\x1f\x8b")):
        os.remove(tmp)
        raise RuntimeError("downloaded file is not a .blend (%s)" % kind)
    os.replace(tmp, os.path.join(folder, "source.blend"))
    return kind, os.path.getsize(os.path.join(folder, "source.blend"))


def main():
    key = api_key()
    if not key:
        print("NO_KEY: log in to BlenderKit in Blender (Edit > Preferences > Add-ons > BlenderKit) and run again.")
        return
    print("BlenderKit login found.")

    models = json.load(open(selection_path, encoding="utf-8"))
    report = []
    for m in models:
        folder = os.path.join(out_root, m["category"], "%s_%s" % (slug(m["name"]), m["id"][:8]))
        os.makedirs(folder, exist_ok=True)
        info = dict(m)
        info.pop("files", None)
        if os.path.exists(os.path.join(folder, "source.blend")):
            report.append((m["name"], "skipped (exists)"))
            continue
        try:
            kind, size = download(m, key, folder)
            info["downloadedFile"] = kind
            json.dump(info, open(os.path.join(folder, "info.json"), "w", encoding="utf-8"), ensure_ascii=False, indent=1)
            report.append((m["name"], "ok %s %.1f MB" % (kind, size / 1e6)))
        except Exception as e:  # noqa: BLE001 - keep going with the rest
            msg = str(e).replace(key, "***")
            report.append((m["name"], "FAILED " + msg[:200]))
        print("%-45s %s" % report[-1], flush=True)
        time.sleep(0.5)

    failed = [r for r in report if r[1].startswith("FAILED")]
    print("\n%d downloaded or present, %d failed" % (len(report) - len(failed), len(failed)))


main()
