"""Picks BlenderKit models for the app's catalog with the public search API (no login needed).

    python bk_search.py <out dir>

Writes <out dir>/candidates.json (chosen models with their BlenderKit data) and <out dir>/sheet_<Category>.jpg
contact sheets of their thumbnails for a visual check. Models already in the library (ModelSources/blenderkit or
ModelLibrary/catalog.json) are skipped. Edit QUERIES / LIMITS below to change the selection.
"""
import io, json, os, sys, time, urllib.parse, urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.abspath(os.path.join(HERE, "..", "..", ".."))
API = "https://www.blenderkit.com/api/v1/search/"
UA = {"User-Agent": "suburbsim-model-tool"}

# Category -> (how many to pick, [search terms]). Each term is "words" or "words|blenderkit-category"
# (category_subtree filter, see https://www.blenderkit.com/api/v1/categories/). Terms are used round-robin.
QUERIES = {
    "House": (12, ["|house", "modern house|house", "villa|house", "contemporary|house", "family house|house",
                   "two story|house", "bungalow|house", "minimalist|house", "suburban|house", "modern|building"]),
    "Plants": (18, ["palm|tree", "|tree", "bamboo|nature-outdoor", "bush|nature-outdoor", "shrub|nature-outdoor",
                    "banana|tree", "flower|nature-outdoor", "hedge|nature-outdoor", "fruit|tree", "frangipani|tree",
                    "bonsai", "potted plant|nature-outdoor", "fern|nature-outdoor"]),
    "GardenFurniture": (10, ["garden chair", "outdoor table", "garden bench|bench", "patio furniture", "hammock",
                             "parasol", "sun lounger", "gazebo", "pergola", "outdoor sofa", "picnic table"]),
    "Decor": (10, ["garden|sculpture", "planter|nature-outdoor", "bird bath", "garden gnome", "flower pot|nature-outdoor",
                   "mailbox", "wheelbarrow", "bird house", "garden rock|landscape", "stone lantern"]),
    "Lighting": (6, ["|outdoor-light", "garden|outdoor-light", "bollard|outdoor-light", "lamp post|street",
                     "lantern|outdoor-light"]),
    "FenceGate": (8, ["|fence", "gate|fence", "wooden|fence", "metal|fence", "brick|fence", "garden gate", "arbor"]),
    "PathWater": (6, ["|fountain", "|swimming-pool", "pond", "koi pond", "stepping stones", "paving|cityspace",
                      "garden path"]),
    "Pond": (60, ["pond", "garden pond", "koi pond", "fish pond", "lily pond", "pond|nature-outdoor",
                  "pond|landscape", "pond|exterior", "japanese pond", "small lake", "lake|landscape", "water lily",
                  "pond rocks", "pond waterfall", "garden waterfall", "stream|landscape", "water feature",
                  "duck pond", "pond stones", "natural pool", "lotus pond", "garden water"]),
}

# Category -> (max faces, (min, max) largest side in m, (min, max) height in m)
LIMITS = {
    "House": (250000, (5, 40), (2.5, 20)),
    "Plants": (120000, (0.3, 25), (0.3, 25)),
    "GardenFurniture": (80000, (0.4, 8), (0.3, 5)),
    "Decor": (60000, (0.15, 4), (0.15, 4)),
    "Lighting": (60000, (0.1, 3), (0.3, 8)),
    "FenceGate": (60000, (0.8, 12), (0.4, 4)),
    "PathWater": (120000, (0.8, 20), (0.0, 5)),
    "Pond": (200000, (0.8, 30), (0.0, 6)),
}

LICENSES = ("royalty_free", "cc_zero")


def search(term, page_size=40):
    words, _, category = term.partition("|")
    q = ("%s asset_type:model" % words).strip()
    if category:
        q += " category_subtree:%s" % category
    if not words:
        q += " order:-score"
    url = API + "?" + urllib.parse.urlencode({"query": q, "page_size": page_size})
    req = urllib.request.Request(url, headers=UA)
    with urllib.request.urlopen(req, timeout=60) as r:
        return json.load(r).get("results", [])


def existing_ids():
    ids = set()
    src = os.path.join(PROJECT, "ModelSources", "blenderkit")
    for root, _, files in os.walk(src):
        if "info.json" in files:
            info = json.load(open(os.path.join(root, "info.json"), encoding="utf-8"))
            ids.add(info.get("id"))
            ids.add(info.get("assetBaseId"))
    catalog = os.path.join(PROJECT, "ModelLibrary", "catalog.json")
    if os.path.exists(catalog):
        for m in json.load(open(catalog, encoding="utf-8"))["models"]:
            url = m.get("sourceUrl") or ""
            if "asset-gallery-detail/" in url:
                ids.add(url.split("asset-gallery-detail/")[1].strip("/"))
    ids.discard(None)
    return ids


def acceptable(r, category):
    p = r.get("dictParameters") or {}
    faces, side, height = LIMITS[category]
    if r.get("assetType") != "model" or r.get("license") not in LICENSES:
        return False
    if r.get("isForSale") or r.get("isPrivate") or p.get("rig") or p.get("simulation") or p.get("procedural"):
        return False
    if r.get("verificationStatus") not in ("validated", None):
        return False
    types = {f.get("fileType") for f in r.get("files", [])}
    if "blend" not in types:
        return False
    fc = p.get("faceCount") or 0
    if fc <= 0 or fc > faces:
        return False
    dx, dy, dz = p.get("dimensionX") or 0, p.get("dimensionY") or 0, p.get("dimensionZ") or 0
    if not (side[0] <= max(dx, dy) <= side[1] and height[0] <= dz <= height[1]):
        return False
    if (p.get("objectCount") or 0) > 400:
        return False
    return True


def main():
    """bk_search.py <out dir> [--exclude ids.json ...] [--want Category=N ...] [--only Category ...]"""
    out = sys.argv[1]
    os.makedirs(out, exist_ok=True)
    skip = existing_ids()
    args = sys.argv[2:]
    only = set()
    for i, a in enumerate(args):
        if a == "--exclude":
            skip.update(json.load(open(args[i + 1], encoding="utf-8")))
        if a == "--want":
            category, n = args[i + 1].split("=")
            QUERIES[category] = (int(n), QUERIES[category][1])
        if a == "--only":
            only.add(args[i + 1])
    chosen, seen = [], set(skip)

    for category, (want, terms) in QUERIES.items():
        if only and category not in only:
            continue
        picked = []
        # Round-robin over the terms so one search term doesn't fill the whole category
        pools = []
        for term in terms:
            try:
                results = [r for r in search(term) if acceptable(r, category)]
            except Exception as e:  # noqa: BLE001 - keep going with the other terms
                print("search failed:", term, e)
                results = []
            results.sort(key=lambda r: -(r.get("score") or 0))
            pools.append((term, results))
            time.sleep(0.3)
        while len(picked) < want and any(p for _, p in pools):
            for term, pool in pools:
                while pool:
                    r = pool.pop(0)
                    key = r.get("assetBaseId") or r["id"]
                    if key in seen or r["id"] in seen:
                        continue
                    seen.update((key, r["id"]))
                    r["_category"], r["_term"] = category, term
                    picked.append(r)
                    break
                if len(picked) >= want:
                    break
        print("%-16s %d picked" % (category, len(picked)))
        chosen.extend(picked)

    slim = []
    for r in chosen:
        p = r.get("dictParameters") or {}
        slim.append({
            "id": r["id"], "assetBaseId": r.get("assetBaseId"), "name": r["name"], "category": r["_category"],
            "term": r["_term"], "license": r["license"], "access": r.get("access"), "faces": p.get("faceCount"),
            "size": [p.get("dimensionX"), p.get("dimensionY"), p.get("dimensionZ")],
            "author": ((r.get("author") or {}).get("fullName") or "").strip(),
            "description": r.get("description") or "",
            "url": "https://www.blenderkit.com/asset-gallery-detail/%s/" % r["id"],
            "thumbnail": r.get("thumbnailMiddleUrl") or r.get("thumbnailSmallUrl"),
            "files": [{"fileType": f.get("fileType"), "downloadUrl": f.get("downloadUrl")} for f in r.get("files", [])],
            "score": r.get("score"),
        })
    json.dump(slim, io.open(os.path.join(out, "candidates.json"), "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    print("total", len(slim))
    contact_sheets(slim, out)


def contact_sheets(models, out):
    try:
        from PIL import Image, ImageDraw
    except ImportError:
        return
    by_cat = {}
    for i, m in enumerate(models):
        by_cat.setdefault(m["category"], []).append((i, m))
    for category, items in by_cat.items():
        cols, cell = 6, 200
        rows = (len(items) + cols - 1) // cols
        sheet = Image.new("RGB", (cols * cell, rows * (cell + 30)), "white")
        draw = ImageDraw.Draw(sheet)
        for k, (i, m) in enumerate(items):
            x, y = (k % cols) * cell, (k // cols) * (cell + 30)
            try:
                req = urllib.request.Request(m["thumbnail"], headers=UA)
                img = Image.open(io.BytesIO(urllib.request.urlopen(req, timeout=60).read())).convert("RGB")
                img.thumbnail((cell, cell))
                sheet.paste(img, (x, y))
            except Exception:  # noqa: BLE001
                pass
            draw.text((x + 4, y + cell + 2), "%d %s" % (i, m["name"][:28]), fill="black")
            draw.text((x + 4, y + cell + 15), "%s faces %s" % (m["access"], m["faces"]), fill="gray")
        sheet.save(os.path.join(out, "sheet_%s.jpg" % category), quality=80)


if __name__ == "__main__":
    main()
