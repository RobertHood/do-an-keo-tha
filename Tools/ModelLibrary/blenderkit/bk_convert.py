"""Converts the downloaded BlenderKit models into the model library and adds them to the catalog.

    python bk_convert.py <blender.exe> <ModelSources/blenderkit dir> <ModelLibrary dir> <work dir>

For every model folder that has source.blend + info.json and an entry in names_vi.json (Vietnamese name, phong thủy
type, description), runs bk_export.py in background Blender, then writes:
- <ModelLibrary>/models/<Category>/<id>.glb and <ModelLibrary>/thumbnails/<id>.png,
- catalog_blenderkit.json next to this script (these models' catalog entries; write_catalog.py adds them too),
- <ModelLibrary>/catalog.json with the entries added or replaced (other models are kept).
Models whose GLB and thumbnail already exist are not converted again (add --redo to convert everything again).
"""
import io, json, os, subprocess, sys

HERE = os.path.dirname(os.path.abspath(__file__))
blender, sources, library, work = sys.argv[1:5]
work = os.path.abspath(work)
REDO = "--redo" in sys.argv[5:]  # Convert again even if the GLB and thumbnail exist
ONLY = sys.argv[sys.argv.index("--only") + 1] if "--only" in sys.argv else None  # Redo just this model id

# Triangle budget per category (keeps downloads small for the web)
MAX_TRIS = {"House": 120000, "Plants": 80000, "GardenFurniture": 50000, "Decor": 40000,
            "Lighting": 40000, "FenceGate": 40000, "PathWater": 60000, "Pond": 80000}
MAX_TEX = {"House": 1024, "PathWater": 1024, "Pond": 1024}  # Others: 512 px
LICENSES = {"royalty_free": "Royalty-Free", "cc_zero": "CC0"}

def card_thumbnail(path):
    """Puts the transparent render on the same rounded light-grey card as the other catalog thumbnails."""
    from PIL import Image, ImageDraw
    render = Image.open(path).convert("RGBA")
    card = Image.new("RGBA", render.size, (0, 0, 0, 0))
    mask = Image.new("L", render.size, 0)
    ImageDraw.Draw(mask).rounded_rectangle((0, 0, render.size[0] - 1, render.size[1] - 1), radius=16, fill=255)
    card.paste((244, 244, 245, 255), (0, 0), mask)
    card.alpha_composite(render)
    card.save(path)


names = json.load(io.open(os.path.join(HERE, "names_vi.json"), encoding="utf-8"))
# Per-model fixes (key = first 8 characters of the asset id): "drop" object name patterns (regex), "no_particles"
# (skip particle scatter such as 15000 grass clumps), "max_tris" (own triangle budget)
fixups_path = os.path.join(HERE, "fixups.json")
fixups = json.load(io.open(fixups_path, encoding="utf-8")) if os.path.exists(fixups_path) else {}
entries_path = os.path.join(HERE, "catalog_blenderkit.json")
entries = {e["id"]: e for e in (json.load(io.open(entries_path, encoding="utf-8")) if os.path.exists(entries_path) else [])}
os.makedirs(work, exist_ok=True)
report = []

for category in sorted(os.listdir(sources)):
    cat_dir = os.path.join(sources, category)
    if not os.path.isdir(cat_dir):
        continue
    for folder in sorted(os.listdir(cat_dir)):
        src = os.path.join(cat_dir, folder, "source.blend")
        info_path = os.path.join(cat_dir, folder, "info.json")
        if not (os.path.exists(src) and os.path.exists(info_path)):
            continue
        info = json.load(io.open(info_path, encoding="utf-8"))
        vi = names.get(info["id"][:8])
        if vi is None:
            continue  # Not one of the models picked for the catalog (or converted by the older Unity route)

        model_id = folder
        glb = os.path.join(library, "models", category, model_id + ".glb")
        thumb = os.path.join(library, "thumbnails", model_id + ".png")
        result_path = os.path.join(work, model_id + ".result.json")
        if REDO or ONLY == model_id or not (os.path.exists(glb) and os.path.exists(thumb) and os.path.exists(result_path)):
            job = {"source": src, "out_glb": glb, "out_thumb": thumb, "result": result_path,
                   "max_tris": MAX_TRIS.get(category, 50000), "max_tex": MAX_TEX.get(category, 512),
                   "tmp_dir": os.path.join(work, "tmp", model_id),
                   "house": category == "House"}
            job.update(fixups.get(info["id"][:8], {}))
            job_path = os.path.join(work, model_id + ".job.json")
            json.dump(job, io.open(job_path, "w", encoding="utf-8"), indent=1)
            try:
                subprocess.run([blender, "-b", "--factory-startup", "--python", os.path.join(HERE, "bk_export.py"),
                                "--", job_path], capture_output=True, text=True, encoding="utf-8", errors="replace",
                               timeout=1800)
            except subprocess.TimeoutExpired:
                json.dump({"ok": False, "error": "timeout"}, io.open(result_path, "w", encoding="utf-8"))

            if os.path.exists(thumb):
                card_thumbnail(thumb)

        r = json.load(io.open(result_path, encoding="utf-8")) if os.path.exists(result_path) else {"ok": False, "error": "no result"}
        if not r.get("ok"):
            report.append((model_id, "FAILED " + (r.get("error") or "").strip().splitlines()[-1][:150] if r.get("error") else "FAILED"))
            entries.pop(model_id, None)
            print(*report[-1], flush=True)
            continue

        entries[model_id] = {
            "id": model_id,
            "category": category,
            "displayName": vi[0],
            "description": vi[2],
            "listedPrice": 0.0,
            "offers": [],
            "loai": vi[1],
            "frontYawOffset": r.get("frontYawOffset", 0.0),
            "hasDoor": bool(r.get("hasDoor")),
            "doorOffset": r.get("doorOffset", {"x": 0.0, "y": 0.0, "z": 0.0}),
            "baseSize": r["baseSize"],
            "modelUrl": "models/%s/%s.glb" % (category, model_id),
            "thumbnailUrl": "thumbnails/%s.png" % model_id,
            "author": info.get("author", ""),
            "license": LICENSES.get(info.get("license"), info.get("license", "")),
            "sourceUrl": info.get("url", ""),
            "fileSize": r["bytes"],
        }
        note = "tris %s->%s" % (r.get("trisBefore"), r.get("tris"))
        if category == "House":
            note += " door" if r.get("hasDoor") else " NO DOOR FOUND"
        if not r.get("roundTripOk", True):
            note += " ROUND TRIP SIZE MISMATCH"
        report.append((model_id, "ok %.1f MB %s" % (r["bytes"] / 1e6, note)))
        print(*report[-1], flush=True)

ordered = sorted(entries.values(), key=lambda e: (e["category"], e["id"]))
with io.open(entries_path, "w", encoding="utf-8", newline="\n") as f:
    f.write(json.dumps(ordered, ensure_ascii=False, indent=2) + "\n")

catalog_path = os.path.join(library, "catalog.json")
catalog = json.load(io.open(catalog_path, encoding="utf-8"))
ids = {e["id"] for e in ordered}
catalog["models"] = [m for m in catalog["models"] if m["id"] not in ids] + ordered
with io.open(catalog_path, "w", encoding="utf-8", newline="\n") as f:
    f.write(json.dumps(catalog, ensure_ascii=False, indent=2) + "\n")

failed = [r for r in report if r[1].startswith("FAILED")]
print("\n%d converted, %d failed; catalog now has %d models" % (len(report) - len(failed), len(failed), len(catalog["models"])))
