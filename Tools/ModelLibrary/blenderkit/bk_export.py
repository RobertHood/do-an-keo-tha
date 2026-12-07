"""One BlenderKit .blend -> web GLB + thumbnail + facts for the catalog. Run by bk_convert.py:

    blender -b --factory-startup --python bk_export.py -- <job.json>

job.json: { source, out_glb, out_thumb, result, max_tris, max_tex, tmp_dir, house }
Steps: open the .blend, turn instances / curves / modifiers into plain meshes, drop what isn't rendered, reduce
triangles to max_tris, put the model's footprint centre at the origin with its base on the ground, shrink textures to
1024 px, export a Draco GLB (same settings as export_glb.py), read it back to check its size, and render a
412 x 240 thumbnail with a transparent background (same view as the existing catalog pictures).
For houses, an object named like a door on the ground floor gives the main door and the front direction.
Sizes and offsets are reported in Unity space: unity = (-blender.x, blender.z, -blender.y).
"""
import bpy, json, math, os, struct, sys, traceback
from mathutils import Vector

job = json.load(open(sys.argv[sys.argv.index("--") + 1:][0], encoding="utf-8"))
MAX_TEX = 1024
GLASS_WORDS = ("glass", "sklo", "window", "water", "voda", "glas", "vidrio", "verre")
WATER_WORDS = ("water", "voda", "agua")  # Not "pond" / "lake": pond borders and rocks are named like that too
WATER_COLOUR = (0.035, 0.11, 0.10, 1.0)  # Linear; a green-teal garden pond
DOOR_WORDS = ("door", "dvere", "dveře", "tur", "tür", "porte", "puerta", "entrance", "vchod")
result = {"ok": False}


def meshes():
    return [o for o in bpy.context.scene.objects if o.type == "MESH"]


def world_bounds(objs):
    lo = Vector((1e9,) * 3); hi = Vector((-1e9,) * 3)
    deps = bpy.context.evaluated_depsgraph_get()
    for o in objs:
        ev = o.evaluated_get(deps)
        for c in ev.bound_box:
            w = o.matrix_world @ Vector(c)
            lo = Vector(map(min, lo, w)); hi = Vector(map(max, hi, w))
    return lo, hi


def to_unity(v):
    return Vector((-v.x, v.z, -v.y))


def select_only(objs):
    bpy.ops.object.select_all(action="DESELECT")
    for o in objs:
        o.select_set(True)
    if objs:
        bpy.context.view_layer.objects.active = objs[0]


def flatten_scene():
    """Instances, curves, text and modifiers become plain meshes; hidden helpers, cameras and lights go."""
    if bpy.context.object and bpy.context.object.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    view = bpy.context.view_layer
    import re
    drop = [re.compile(p) for p in job.get("drop", [])]  # Per-model fixups (bk_convert.py, fixups.json)
    for o in list(bpy.context.scene.objects):
        if any(p.search(o.name) for p in drop):
            bpy.data.objects.remove(o, do_unlink=True)
    if job.get("no_particles"):
        for o in bpy.context.scene.objects:
            for m in [m for m in o.modifiers if m.type == "PARTICLE_SYSTEM"]:
                o.modifiers.remove(m)
    for o in list(bpy.context.scene.objects):
        o.hide_viewport = False
        o.hide_select = False
        if o.name in view.objects:
            o.hide_set(False)
    # Some uploads have the model itself switched off for rendering: then use it anyway
    geometry = [o for o in bpy.context.scene.objects if o.type in ("MESH", "CURVE", "SURFACE", "META", "FONT", "CURVES")]
    if geometry and all(o.hide_render for o in geometry):
        for o in geometry:
            o.hide_render = False

    # Collection instances -> real objects
    for _ in range(4):
        inst = [o for o in bpy.context.scene.objects if o.instance_type == "COLLECTION" and o.instance_collection]
        if not inst:
            break
        select_only(inst)
        bpy.ops.object.duplicates_make_real(use_base_parent=False, use_hierarchy=False)

    # Particle and vertex/face instances -> real objects (once: the instancers are switched off afterwards)
    dupli = [o for o in bpy.context.scene.objects if o.name in view.objects and not o.hide_render and (
        o.instance_type in ("VERTS", "FACES") or
        any(p.settings.render_type in ("OBJECT", "COLLECTION") for p in getattr(o, "particle_systems", [])))]
    if dupli:
        select_only(dupli)
        bpy.ops.object.duplicates_make_real(use_base_parent=False, use_hierarchy=False)
        for o in dupli:
            if o.instance_type in ("VERTS", "FACES"):
                o.instance_type = "NONE"
                o.hide_render = o.hide_render or not o.show_instancer_for_render
            # Blender 2.8+ keeps "render the emitter" on the object (show_instancer_for_render)
            if len(getattr(o, "particle_systems", [])) and not o.show_instancer_for_render:
                o.hide_render = True
            for m in [m for m in o.modifiers if m.type == "PARTICLE_SYSTEM"]:
                o.modifiers.remove(m)

    # Geometry-node instances (scattered leaves, stones) are not made real by convert: realize them first
    gn = [o for o in bpy.context.scene.objects if any(m.type == "NODES" for m in getattr(o, "modifiers", []))]
    if gn:
        tree = bpy.data.node_groups.new("RealizeAll", "GeometryNodeTree")
        tree.interface.new_socket("Geometry", in_out="INPUT", socket_type="NodeSocketGeometry")
        tree.interface.new_socket("Geometry", in_out="OUTPUT", socket_type="NodeSocketGeometry")
        gi, go = tree.nodes.new("NodeGroupInput"), tree.nodes.new("NodeGroupOutput")
        realize = tree.nodes.new("GeometryNodeRealizeInstances")
        tree.links.new(gi.outputs[0], realize.inputs[0])
        tree.links.new(realize.outputs[0], go.inputs[0])
        for o in gn:
            o.modifiers.new("RealizeAll", "NODES").node_group = tree

    # Everything that renders as geometry -> mesh with modifiers applied
    shapes = [o for o in bpy.context.scene.objects
              if o.type in ("MESH", "CURVE", "SURFACE", "META", "FONT", "CURVES") and not o.hide_render
              and o.name in view.objects]
    if shapes:
        select_only(shapes)
        bpy.ops.object.convert(target="MESH")

    # Keep world positions, then drop every non-mesh and every object that isn't rendered (or that the camera
    # can't see: boolean cutters and other helpers are often only switched off for camera rays)
    keep = [o for o in meshes() if not o.hide_render and o.visible_camera and o.name in view.objects]
    select_only(keep)
    bpy.ops.object.parent_clear(type="CLEAR_KEEP_TRANSFORM")
    for o in list(bpy.context.scene.objects):
        if o.type != "MESH" or o.hide_render or o not in keep:
            bpy.data.objects.remove(o, do_unlink=True)
    for o in meshes():
        if len(o.data.polygons) == 0:
            bpy.data.objects.remove(o, do_unlink=True)


def enabled_input(node, name):
    return next(s for s in node.inputs if s.name == name and s.enabled)


def thin_foliage(spec):
    """Very dense trees / shrubs: collapse-decimating them shrinks every leaf card to nothing (bare trees). Instead
    keep a random share of the small loose parts (leaves) and scale each kept one up so the crown stays full; big
    parts (trunk, branches: at least min_island_faces faces) are kept as they are."""
    import re
    pattern = re.compile(spec["pattern"])
    objs = [o for o in meshes() if pattern.search(o.name)]
    if not objs:
        return
    tree = bpy.data.node_groups.new("ThinFoliage", "GeometryNodeTree")
    tree.interface.new_socket("Geometry", in_out="INPUT", socket_type="NodeSocketGeometry")
    tree.interface.new_socket("Geometry", in_out="OUTPUT", socket_type="NodeSocketGeometry")
    N = tree.nodes.new
    gi, go = N("NodeGroupInput"), N("NodeGroupOutput")
    island = N("GeometryNodeInputMeshIsland")
    count = N("GeometryNodeAccumulateField"); count.data_type = "INT"; count.domain = "FACE"
    enabled_input(count, "Value").default_value = 1
    tree.links.new(island.outputs["Island Index"], count.inputs[1])  # Group ID / Group Index
    big = N("FunctionNodeCompare"); big.data_type = "INT"; big.operation = "GREATER_EQUAL"
    tree.links.new(count.outputs["Total"], enabled_input(big, "A"))
    enabled_input(big, "B").default_value = int(spec.get("min_island_faces", 300))
    rnd = N("FunctionNodeRandomValue"); rnd.data_type = "BOOLEAN"
    enabled_input(rnd, "Probability").default_value = float(spec["keep"])
    tree.links.new(island.outputs["Island Index"], enabled_input(rnd, "ID"))
    keep = N("FunctionNodeBooleanMath"); keep.operation = "OR"
    tree.links.new(big.outputs["Result"], keep.inputs[0])
    tree.links.new(next(s for s in rnd.outputs if s.enabled), keep.inputs[1])
    drop = N("FunctionNodeBooleanMath"); drop.operation = "NOT"
    tree.links.new(keep.outputs[0], drop.inputs[0])
    delete = N("GeometryNodeDeleteGeometry"); delete.domain = "FACE"
    tree.links.new(gi.outputs[0], delete.inputs["Geometry"])
    tree.links.new(drop.outputs[0], delete.inputs["Selection"])
    small = N("FunctionNodeBooleanMath"); small.operation = "NOT"
    tree.links.new(big.outputs["Result"], small.inputs[0])
    scale = N("GeometryNodeScaleElements"); scale.domain = "FACE"
    tree.links.new(delete.outputs["Geometry"], scale.inputs["Geometry"])
    tree.links.new(small.outputs[0], scale.inputs["Selection"])
    scale.inputs["Scale"].default_value = float(spec.get("scale", 1.0))
    tree.links.new(scale.outputs["Geometry"], go.inputs[0])
    for o in objs:
        if o.data.users > 1:
            o.data = o.data.copy()  # Copies of one shrub share their mesh
        select_only([o])
        mod = o.modifiers.new("Thin", "NODES")
        mod.node_group = tree
        bpy.ops.object.modifier_apply(modifier=mod.name)
    result["thinned"] = sorted(set(result.get("thinned", [])) | {o.name for o in objs})


def triangles(o):
    o.data.calc_loop_triangles()
    return len(o.data.loop_triangles)


def reduce_triangles(max_tris):
    for o in meshes():
        if o.data.users > 1:
            o.data = o.data.copy()  # Shared meshes: decimate each copy on its own
    counts = {o.name: triangles(o) for o in meshes()}
    total = sum(counts.values())
    result["trisBefore"] = total
    if total <= max_tris:
        result["tris"] = total
        return
    thinned = set(result.get("thinned", []))  # Already reduced leaf by leaf: decimating them again kills the leaves
    fixed = lambda name: counts[name] < 300 or name in thinned
    small = sum(c for n, c in counts.items() if fixed(n))
    large = total - small
    ratio = max(0.05, min(1.0, (max_tris - small) / max(1, large)))
    for o in meshes():
        if fixed(o.name):
            continue
        select_only([o])
        mod = o.modifiers.new("Reduce", "DECIMATE")
        mod.decimate_type = "COLLAPSE"
        mod.ratio = ratio
        mod.use_collapse_triangulate = True
        bpy.ops.object.modifier_apply(modifier=mod.name)
    result["tris"] = sum(triangles(o) for o in meshes())
    result["decimateRatio"] = round(ratio, 3)


def recentre():
    """Footprint centre on the origin, lowest point on the ground."""
    lo, hi = world_bounds(meshes())
    offset = Vector((-(lo.x + hi.x) / 2, -(lo.y + hi.y) / 2, -lo.z))
    for o in meshes():
        o.location += offset
    bpy.context.view_layer.update()


def alpha_images():
    """Images whose alpha is used (leaves, decals): they stay PNG. Everything else can be JPEG."""
    used = set()
    for mat in bpy.data.materials:
        if not mat.use_nodes or not mat.node_tree:
            continue
        for node in mat.node_tree.nodes:
            if node.type == "TEX_IMAGE" and node.image and node.outputs["Alpha"].is_linked:
                used.add(node.image.name)
    return used


COLOR_INPUTS = ("diffuse", "base color", "basecolor", "albedo", "color", "colour", "main", "material shader")
ALPHA_INPUTS = ("alpha", "opacity", "mask", "transparen")
NORMAL_INPUTS = ("normal",)
NORMAL_NAMES = ("normal", "nrm", "_nm", "nor_gl", "_nor", "_n.")


DATA_NAMES = ("mask", "rough", "metal")  # Images left in sRGB but holding data (e.g. RGB channel masks)


def is_data_image(img):
    cs = img.colorspace_settings.name.lower()
    if any(k in img.name.lower() for k in DATA_NAMES):
        return True
    return "non-color" in cs or cs in ("raw", "generic data") or cs.startswith("linear")


def upstream(sock, seen=None):
    """Image nodes feeding a socket (depth first, first inputs first), through any nodes except vector inputs."""
    seen = set() if seen is None else seen
    found = []
    for link in sock.links:
        node = link.from_node
        if node in seen:
            continue
        seen.add(node)
        if node.type == "TEX_IMAGE" and node.image:
            found.append((node, link.from_socket.name))
        for s in node.inputs:
            if s.type != "VECTOR" or node.type in ("NORMAL_MAP", "BUMP"):
                found += upstream(s, seen)
    return found


def surface_nodes(sock):
    """Shader nodes behind Mix/Add shaders and reroutes."""
    nodes = []
    for link in sock.links:
        node = link.from_node
        if node.type == "REROUTE":
            nodes += surface_nodes(node.inputs[0])
        elif node.type in ("MIX_SHADER", "ADD_SHADER"):
            nodes.append(node)
            for s in node.inputs:
                if s.type == "SHADER":
                    nodes += surface_nodes(s)
        else:
            nodes.append(node)
    return nodes


def active_output(tree):
    outs = [n for n in tree.nodes if n.type == "OUTPUT_MATERIAL"]
    active = [n for n in outs if n.is_active_output]
    return (active or outs or [None])[0]


def procedural_colour(sock):
    """A flat colour standing in for a procedural one (glTF has no ramps or noise): the average colour of the most
    saturated Colour Ramp / RGB node feeding the socket. None if there is none."""
    candidates, seen, stack = [], set(), [sock]
    while stack:
        s = stack.pop()
        for link in s.links:
            node = link.from_node
            if node in seen:
                continue
            seen.add(node)
            if node.type == "VALTORGB":
                els = node.color_ramp.elements
                candidates.append(tuple(sum(e.color[c] for e in els) / len(els) for c in range(3)))
            elif node.type == "RGB":
                candidates.append(tuple(node.outputs[0].default_value[:3]))
            elif node.type == "GROUP" and node.node_tree:
                inner = next((n for n in node.node_tree.nodes if n.type == "GROUP_OUTPUT"), None)
                if inner is not None:
                    stack += [i for i in inner.inputs if i.is_linked]
                for i in node.inputs:  # Colours set on the group itself
                    if i.type == "RGBA" and not i.is_linked and any(w in i.name.lower() for w in COLOR_INPUTS):
                        candidates.append(tuple(i.default_value[:3]))
            stack += [i for i in node.inputs if i.type != "VECTOR" and i.is_linked]
    if not candidates:
        return None
    return max(candidates, key=lambda c: max(c) - min(c)) + (1.0,)


def is_water(mat):
    name = mat.name.lower()
    if any(w in name for w in WATER_WORDS):
        return True
    trees, seen = [mat.node_tree], set()
    while trees:
        t = trees.pop()
        if t in seen:
            continue
        seen.add(t)
        for n in t.nodes:
            if n.type in ("VOLUME_ABSORPTION", "VOLUME_SCATTER"):
                return True
            if n.type == "GROUP" and n.node_tree:
                if "water" in n.node_tree.name.lower():
                    return True
                trees.append(n.node_tree)
    return False


def flat_material(tree, out, colour, roughness, metallic=0.0):
    for link in list(out.inputs["Surface"].links) + list(out.inputs["Volume"].links) + list(out.inputs["Displacement"].links):
        tree.links.remove(link)
    p = tree.nodes.new("ShaderNodeBsdfPrincipled")
    tree.links.new(p.outputs["BSDF"], out.inputs["Surface"])
    p.inputs["Base Color"].default_value = colour
    p.inputs["Roughness"].default_value = roughness
    p.inputs["Metallic"].default_value = metallic


def combine_alpha(base, alpha, from_alpha_channel, invert, tmp_dir):
    """New RGBA image: colour of base, alpha from another image (glTF only reads alpha from the colour texture)."""
    import numpy as np
    w, h = base.size
    a = alpha.copy()
    if tuple(a.size) != (w, h):
        a.scale(w, h)
    bp = np.empty(w * h * 4, np.float32); base.pixels.foreach_get(bp)
    ap = np.empty(w * h * 4, np.float32); a.pixels.foreach_get(ap)
    channel = ap[3::4] if from_alpha_channel else ap[0::4]
    bp[3::4] = 1.0 - channel if invert else channel
    bpy.data.images.remove(a)
    os.makedirs(tmp_dir, exist_ok=True)
    path = os.path.join(tmp_dir, "rgba_%s.png" % bpy.path.clean_name(os.path.splitext(base.name)[0]))
    new = bpy.data.images.new("rgba_" + base.name, w, h, alpha=True)
    new.pixels.foreach_set(bp)
    new.filepath_raw = path
    new.file_format = "PNG"
    new.save()
    bpy.data.images.remove(new)
    img = bpy.data.images.load(path)
    img.colorspace_settings.name = base.colorspace_settings.name
    return img


TINT_BLENDS = ("MULTIPLY", "DARKEN", "LIGHTEN", "MIX")


def tint_ops(sock, target, seen=None):
    """Colour Mix nodes with a fixed colour between the image node target and the socket (e.g. grey painted wood
    darkened to red), innermost first, as (blend, colour, factor, image_is_a). None if target doesn't feed sock."""
    seen = set() if seen is None else seen
    for link in sock.links:
        node = link.from_node
        if node == target:
            return []
        if node in seen:
            continue
        seen.add(node)
        if node.type == "MIX" and node.data_type == "RGBA":
            a, b, fac = enabled_input(node, "A"), enabled_input(node, "B"), enabled_input(node, "Factor")
            for inp, other, image_is_a in ((a, b, True), (b, a, False)):
                sub = tint_ops(inp, target, seen)
                if sub is None:
                    continue
                if not other.is_linked and not fac.is_linked and node.blend_type in TINT_BLENDS:
                    sub.append((node.blend_type, tuple(other.default_value[:3]), fac.default_value, image_is_a))
                return sub
        else:
            for inp in node.inputs:
                if inp.type != "VECTOR":
                    sub = tint_ops(inp, target, seen)
                    if sub is not None:
                        return sub
    return None


def bake_tint(ops, image, tag, tmp_dir):
    """The image with the fixed-colour Mix nodes applied (glTF only has one colour factor, multiplied)."""
    import numpy as np
    w, h = image.size
    px = np.empty(w * h * 4, np.float32); image.pixels.foreach_get(px)
    rgb = [px[c::4].copy() for c in range(3)]
    if not is_data_image(image):
        rgb = [np.where(v <= 0.04045, v / 12.92, ((v + 0.055) / 1.055) ** 2.4) for v in rgb]
    for blend, colour, fac, image_is_a in ops:  # Blender: result = lerp(A, blend(A, B), factor)
        for c in range(3):
            k = np.full_like(rgb[c], colour[c])
            a, b = (rgb[c], k) if image_is_a else (k, rgb[c])
            if blend == "MULTIPLY":
                res = a * b
            elif blend == "DARKEN":
                res = np.minimum(a, b)
            elif blend == "LIGHTEN":
                res = np.maximum(a, b)
            else:
                res = b
            rgb[c] = a + (res - a) * fac
    for c in range(3):
        lin = np.clip(rgb[c], 0.0, 1.0)
        px[c::4] = np.where(lin <= 0.0031308, lin * 12.92, 1.055 * lin ** (1 / 2.4) - 0.055)
    os.makedirs(tmp_dir, exist_ok=True)
    path = os.path.join(tmp_dir, "tint_%s.png" % bpy.path.clean_name(tag))
    new = bpy.data.images.new("tint_" + tag, w, h, alpha=True)
    new.pixels.foreach_set(px)
    new.filepath_raw = path
    new.file_format = "PNG"
    new.save()
    bpy.data.images.remove(new)
    return bpy.data.images.load(path)


def bake_ramp(ramp_node, image, tmp_dir):
    """Colour Ramp on a (grey) image -> a new colour image with the ramp applied (glTF has no ramps)."""
    import numpy as np
    w, h = image.size
    px = np.empty(w * h * 4, np.float32); image.pixels.foreach_get(px)
    rgb = [px[c::4] for c in range(3)]
    if not is_data_image(image):  # The shader works on linear values
        rgb = [np.where(v <= 0.04045, v / 12.92, ((v + 0.055) / 1.055) ** 2.4) for v in rgb]
    grey = 0.2126 * rgb[0] + 0.7152 * rgb[1] + 0.0722 * rgb[2]
    elements = sorted(ramp_node.color_ramp.elements, key=lambda e: e.position)
    pos = [e.position for e in elements]
    for c in range(3):
        lin = np.clip(np.interp(grey, pos, [e.color[c] for e in elements]), 0.0, 1.0)
        px[c::4] = np.where(lin <= 0.0031308, lin * 12.92, 1.055 * lin ** (1 / 2.4) - 0.055)  # Stored as sRGB
    px[3::4] = 1.0
    os.makedirs(tmp_dir, exist_ok=True)
    path = os.path.join(tmp_dir, "ramp_%s.png" % bpy.path.clean_name(os.path.splitext(image.name)[0]))
    new = bpy.data.images.new("ramp_" + image.name, w, h)
    new.pixels.foreach_set(px)
    new.filepath_raw = path
    new.file_format = "PNG"
    new.save()
    bpy.data.images.remove(new)
    return bpy.data.images.load(path)


def normalize_materials(tmp_dir):
    """The glTF exporter only reads a Principled BSDF wired straight to the output with plain image links. Many
    BlenderKit materials use node groups (plants), Mix/Add shaders (translucent leaves, cut-out via Transparent BSDF)
    or colour tweaks in between, which export as plain white. Those are rebuilt as one Principled BSDF with the
    colour image, the cut-out (moved into the colour image's alpha when it is a separate map) and the normal map."""
    tmp_dir = os.path.abspath(tmp_dir)
    used = {s.material for o in meshes() for s in o.material_slots if s.material}
    rebuilt, water = [], []
    for mat in used:
        if not mat.use_nodes or not mat.node_tree:
            continue
        tree = mat.node_tree
        out = active_output(tree)
        if out is None or not out.inputs["Surface"].is_linked:
            continue
        top = out.inputs["Surface"].links[0].from_node
        nodes = surface_nodes(out.inputs["Surface"])
        principled = next((n for n in nodes if n.type == "BSDF_PRINCIPLED"), None)
        group = next((n for n in nodes if n.type == "GROUP" and n.node_tree), None)
        images = [n for n in tree.nodes if n.type == "TEX_IMAGE" and n.image]

        colour_sock = principled.inputs["Base Color"] if principled is not None else next(
            (n.inputs["Color"] for n in nodes if n.type in ("BSDF_DIFFUSE", "BSDF_GLOSSY", "BSDF_TOON", "BSDF_GLASS")),
            None)
        if not images and is_water(mat):  # Volume / wave-texture water: a flat, mostly opaque pond colour
            colour = procedural_colour(colour_sock) if colour_sock is not None else None  # Glass / tint defaults
            flat_material(tree, out, colour or WATER_COLOUR, 0.05)
            water.append(mat.name)
            rebuilt.append(mat.name)
            continue

        if top.type == "BSDF_PRINCIPLED":
            base_links = top.inputs["Base Color"].links
            alpha_links = top.inputs["Alpha"].links
            base_img = base_links[0].from_node if base_links else None
            if (base_img is None or base_img.type == "TEX_IMAGE") and \
                    (not alpha_links or alpha_links[0].from_node == base_img):
                continue  # Already what the exporter understands
        if top.type in ("EMISSION", "BSDF_GLASS", "BSDF_TRANSPARENT"):
            continue  # Lamps, glass, water: the exporter / fix_alpha handle these
        if not images and any(w in mat.name.lower() for w in GLASS_WORDS):
            continue
        if not images and colour_sock is not None and colour_sock.is_linked:  # Ramps / noise colours
            colour = procedural_colour(colour_sock)
            if colour is not None:
                rough, metal = 0.7, 0.0
                if principled is not None:
                    if not principled.inputs["Roughness"].is_linked:
                        rough = principled.inputs["Roughness"].default_value
                    if not principled.inputs["Metallic"].is_linked:
                        metal = principled.inputs["Metallic"].default_value
                flat_material(tree, out, colour, rough, metal)
                rebuilt.append(mat.name)
                continue
        if not images and principled is None and group is None:
            if colour_sock is not None:  # Diffuse / Glossy with a set colour (the exporter only reads Principled)
                flat_material(tree, out, tuple(colour_sock.default_value), 0.7)
                rebuilt.append(mat.name)
            continue
        if not images and principled is None and group is None:
            continue

        # Colour, cut-out and normal sockets to follow
        color_socks, alpha_socks, normal_socks = [], [], []
        if principled is not None:
            color_socks.append(principled.inputs["Base Color"])
            alpha_socks.append((principled.inputs["Alpha"], False))
            normal_socks.append(principled.inputs["Normal"])
        if group is not None:
            for s in group.inputs:
                name = s.name.lower()
                if any(w in name for w in ALPHA_INPUTS):
                    alpha_socks.append((s, False))
                elif any(w in name for w in NORMAL_INPUTS):
                    normal_socks.append(s)
                elif any(w in name for w in COLOR_INPUTS):
                    color_socks.append(s)
        for n in nodes:  # Mix with a Transparent BSDF: the mix factor is the cut-out
            if n.type == "MIX_SHADER":
                if n.inputs[1].is_linked and n.inputs[1].links[0].from_node.type == "BSDF_TRANSPARENT":
                    alpha_socks.append((n.inputs[0], False))
                elif n.inputs[2].is_linked and n.inputs[2].links[0].from_node.type == "BSDF_TRANSPARENT":
                    alpha_socks.append((n.inputs[0], True))

        base = next((node for s in color_socks for node, _ in upstream(s) if not is_data_image(node.image)), None)
        if base is None and group is None and principled is None:
            base = next((n for n in images if not is_data_image(n.image)), None)
        if base is None and group is not None:
            inner = [n for n in group.node_tree.nodes if n.type == "TEX_IMAGE" and n.image and not is_data_image(n.image)]
            if inner:
                base = tree.nodes.new("ShaderNodeTexImage")
                base.image = inner[0].image
        ramp = next((s.links[0].from_node for s in color_socks
                     if s.is_linked and s.links[0].from_node.type == "VALTORGB"), None)
        if ramp is not None and ramp.inputs[0].is_linked and ramp.inputs[0].links[0].from_node.type == "TEX_IMAGE" \
                and ramp.inputs[0].links[0].from_node.image:
            src = ramp.inputs[0].links[0].from_node
            base = tree.nodes.new("ShaderNodeTexImage")
            base.image = bake_ramp(ramp, src.image, tmp_dir)
            if src.inputs["Vector"].is_linked:
                tree.links.new(src.inputs["Vector"].links[0].from_socket, base.inputs["Vector"])
        if base is not None:  # Fixed-colour tints between the image and the shader (painted wood -> red)
            ops = next((o for o in (tint_ops(s, base) for s in color_socks) if o), None)
            if ops:
                tinted = tree.nodes.new("ShaderNodeTexImage")
                tinted.image = bake_tint(ops, base.image, mat.name, tmp_dir)
                if base.inputs["Vector"].is_linked:
                    tree.links.new(base.inputs["Vector"].links[0].from_socket, tinted.inputs["Vector"])
                base = tinted
        const = (0.6, 0.6, 0.6, 1.0)
        if principled is not None and not principled.inputs["Base Color"].is_linked:
            const = tuple(principled.inputs["Base Color"].default_value)
        elif group is not None:
            const = next((tuple(s.default_value) for s in group.inputs if s.type == "RGBA" and not s.is_linked
                          and any(w in s.name.lower() for w in COLOR_INPUTS)), const)

        alpha_out = None
        for sock, invert in alpha_socks:
            src = upstream(sock)
            if not src:
                continue
            node, out_name = src[0]
            if base is not None and node.image == base.image and out_name == "Alpha" and not invert:
                alpha_out = base.outputs["Alpha"]
            elif base is not None:
                combined = combine_alpha(base.image, node.image, out_name == "Alpha", invert, tmp_dir)
                rgba = tree.nodes.new("ShaderNodeTexImage")
                rgba.image = combined
                if base.inputs["Vector"].is_linked:
                    tree.links.new(base.inputs["Vector"].links[0].from_socket, rgba.inputs["Vector"])
                base, alpha_out = rgba, rgba.outputs["Alpha"]
            break

        normal = next((node for s in normal_socks for node, _ in upstream(s)
                       if any(w in node.image.name.lower() for w in NORMAL_NAMES)), None)

        metallic, roughness = 0.0, 0.7
        if principled is not None:
            if not principled.inputs["Metallic"].is_linked:
                metallic = principled.inputs["Metallic"].default_value
            if not principled.inputs["Roughness"].is_linked:
                roughness = principled.inputs["Roughness"].default_value

        for link in list(out.inputs["Surface"].links) + list(out.inputs["Volume"].links) + list(out.inputs["Displacement"].links):
            tree.links.remove(link)
        p = tree.nodes.new("ShaderNodeBsdfPrincipled")
        tree.links.new(p.outputs["BSDF"], out.inputs["Surface"])
        if base is not None:
            tree.links.new(base.outputs["Color"], p.inputs["Base Color"])
        else:
            p.inputs["Base Color"].default_value = const
        if alpha_out is not None:
            tree.links.new(alpha_out, p.inputs["Alpha"])
        if normal is not None:
            normal.image.colorspace_settings.name = "Non-Color"
            nmap = tree.nodes.new("ShaderNodeNormalMap")
            tree.links.new(normal.outputs["Color"], nmap.inputs["Color"])
            tree.links.new(nmap.outputs["Normal"], p.inputs["Normal"])
        p.inputs["Metallic"].default_value = metallic
        p.inputs["Roughness"].default_value = roughness
        rebuilt.append(mat.name)
    result["rebuiltMaterials"] = sorted(rebuilt)
    result["waterMaterials"] = sorted(water)


def shrink_textures(tmp_dir, max_tex):
    """Textures at most max_tex px; ones without used alpha are saved as JPEG (much smaller GLB)."""
    tmp_dir = os.path.abspath(tmp_dir)  # Blender does not resolve relative image paths against the working folder
    os.makedirs(tmp_dir, exist_ok=True)
    try:
        bpy.ops.file.unpack_all(method="WRITE_LOCAL")
    except Exception:  # noqa: BLE001 - nothing packed
        pass
    keep_alpha = alpha_images()
    missing, resized, recoded = [], 0, 0
    for i, img in enumerate(list(bpy.data.images)):
        if img.source != "FILE":
            continue
        w, h = img.size
        if w == 0 or h == 0:
            missing.append(img.name)
            continue
        jpeg = img.name not in keep_alpha
        was_jpeg = os.path.splitext(img.filepath)[1].lower() in (".jpg", ".jpeg")
        if max(w, h) <= max_tex and jpeg == was_jpeg:
            continue
        if max(w, h) > max_tex:
            s = max_tex / max(w, h)
            img.scale(max(1, round(w * s)), max(1, round(h * s)))
            resized += 1
        else:
            recoded += 1
        out = os.path.join(tmp_dir, "%02d_%s%s" % (i, bpy.path.clean_name(os.path.splitext(img.name)[0]), ".jpg" if jpeg else ".png"))
        img.file_format = "JPEG" if jpeg else "PNG"
        try:
            img.save(filepath=out, quality=85)
        except TypeError:
            img.filepath_raw = out
            img.save()
        img.filepath = out
    result["missingTextures"], result["resizedTextures"], result["recodedTextures"] = missing, resized, recoded


def find_door():
    """Ground-floor object named like a door, farthest from the middle (the outside door). Unity space."""
    lo, hi = world_bounds(meshes())
    centre = (lo + hi) / 2
    best, best_d = None, -1.0
    for o in meshes():
        mats = " ".join(s.material.name for s in o.material_slots if s.material)
        name = (o.name + " " + (o.data.name or "") + " " + mats).lower()
        if not any(w in name for w in DOOR_WORDS) or "indoor" in name or "outdoor" in name:
            continue
        dlo, dhi = world_bounds([o])
        if dlo.z > lo.z + 1.0 or (dhi.z - dlo.z) < 1.5:
            continue  # Upper floor, or too small to be a door
        mid = (dlo + dhi) / 2
        d = Vector((mid.x - centre.x, mid.y - centre.y)).length
        if d > best_d:
            best, best_d = Vector((mid.x, mid.y, lo.z)), d
    if best is None:
        return None
    u, c = to_unity(best), to_unity(centre)
    yaw = math.degrees(math.atan2(u.x - c.x, u.z - c.z))
    yaw = (round(yaw / 90.0) * 90.0) % 360.0  # Houses face one of their sides
    return {"doorOffset": {"x": round(u.x, 3), "y": 0.0, "z": round(u.z, 3)}, "frontYawOffset": yaw}


def export_glb(path, all_jpeg):
    """all_jpeg: no texture needs alpha, so every texture (also the ones the exporter builds, like the packed
    roughness/metal maps) can be JPEG."""
    os.makedirs(os.path.dirname(path), exist_ok=True)
    opts = dict(filepath=path, export_format="GLB", export_yup=True, export_apply=True,
                export_animations=False, export_cameras=False, export_lights=False,
                export_image_format="JPEG" if all_jpeg else "AUTO", export_image_quality=85,
                export_draco_mesh_compression_enable=True, export_draco_mesh_compression_level=6,
                export_draco_position_quantization=14, export_draco_normal_quantization=10,
                export_draco_texcoord_quantization=12)
    for drop in ([], ["export_image_quality"], ["export_image_quality", "export_animations"],
                 ["export_image_quality", "export_animations", "export_lights", "export_cameras"]):
        try:
            bpy.ops.export_scene.gltf(**{k: v for k, v in opts.items() if k not in drop})
            return
        except TypeError:
            continue
    raise RuntimeError("glTF exporter rejected the options")


def fix_alpha(path):
    """Leaves/grass: BLEND sorts badly in real time, use MASK. Glass and water stay BLEND."""
    data = open(path, "rb").read()
    magic, version, _ = struct.unpack_from("<4sII", data, 0)
    jlen, jtype = struct.unpack_from("<II", data, 12)
    gltf = json.loads(data[20:20 + jlen].decode("utf-8"))
    rest = data[20 + jlen:]
    changed = []
    water_names = set(result.get("waterMaterials", []))
    for m in gltf.get("materials", []):
        name = (m.get("name") or "").lower()
        water = m.get("name") in water_names
        glass = water or any(w in name for w in GLASS_WORDS)
        pbr = m.setdefault("pbrMetallicRoughness", {})
        if glass and "baseColorTexture" not in pbr:
            color = pbr.get("baseColorFactor", [0.8, 0.8, 0.8, 1.0])
            if water:
                pbr["baseColorFactor"] = color[:3] + [0.85]  # Mostly opaque: ponds have no modelled bottom detail
            elif color[3] > 0.6:
                pbr["baseColorFactor"] = color[:3] + [0.35]
            m["alphaMode"] = "BLEND"
            m.pop("alphaCutoff", None)
            changed.append(m.get("name"))
        elif m.get("alphaMode") == "BLEND" and not glass:
            m["alphaMode"] = "MASK"
            m["alphaCutoff"] = 0.5
            changed.append(m.get("name"))
    if changed:
        js = json.dumps(gltf, separators=(",", ":")).encode("utf-8")
        js += b" " * ((4 - len(js) % 4) % 4)
        total = 12 + 8 + len(js) + len(rest)
        open(path, "wb").write(struct.pack("<4sII", magic, version, total) + struct.pack("<II", len(js), jtype) + js + rest)
    result["materials"], result["images"] = len(gltf.get("materials", [])), len(gltf.get("images", []))


def render_thumbnail(glb, png):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    scene.render.engine = "BLENDER_EEVEE"
    scene.render.resolution_x, scene.render.resolution_y = 412, 240
    scene.render.film_transparent = True
    scene.render.image_settings.file_format = "PNG"
    scene.render.image_settings.color_mode = "RGBA"
    world = bpy.data.worlds.new("w"); scene.world = world
    world.use_nodes = True
    world.node_tree.nodes["Background"].inputs[0].default_value = (0.75, 0.8, 0.88, 1)
    world.node_tree.nodes["Background"].inputs[1].default_value = 0.8
    scene.view_settings.view_transform = "Standard"  # Closer to how Unity shows the colours than AgX
    bpy.ops.import_scene.gltf(filepath=glb)
    lo, hi = world_bounds(meshes())
    centre, radius = (lo + hi) / 2, (hi - lo).length / 2
    sun = bpy.data.objects.new("sun", bpy.data.lights.new("sun", "SUN"))
    sun.data.energy = 2.6
    sun.rotation_euler = (math.radians(50), 0, math.radians(30))
    scene.collection.objects.link(sun)
    cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam"))
    scene.collection.objects.link(cam); scene.camera = cam
    cam.data.lens = 50
    d = Vector((-1.0, -1.2, 0.7)).normalized()  # Front-left, from above (Blender -Y is the model front)
    # Fit the bounding sphere in the (narrower) vertical view, with a margin like the other thumbnails
    aspect = scene.render.resolution_y / scene.render.resolution_x
    half_v = math.atan(cam.data.sensor_width * aspect / (2 * cam.data.lens))
    cam.location = centre + d * (radius / math.sin(half_v)) * 1.12
    cam.rotation_euler = (centre - cam.location).to_track_quat("-Z", "Y").to_euler()
    scene.render.filepath = png
    os.makedirs(os.path.dirname(png), exist_ok=True)
    bpy.ops.render.render(write_still=True)


try:
    bpy.ops.wm.open_mainfile(filepath=job["source"])
    flatten_scene()
    if not meshes():
        raise RuntimeError("no meshes in the file")
    for spec in job.get("thin", []):
        thin_foliage(spec)
    reduce_triangles(job["max_tris"])
    recentre()
    if job.get("house"):
        door = find_door()
        if door:
            result.update(door)
            result["hasDoor"] = True
    normalize_materials(job["tmp_dir"])
    shrink_textures(job["tmp_dir"], job.get("max_tex", 1024))
    lo, hi = world_bounds(meshes())
    ulo, uhi = to_unity(lo), to_unity(hi)
    size = Vector(map(abs, uhi - ulo))
    result["baseSize"] = {"x": round(size.x, 3), "y": round(size.y, 3), "z": round(size.z, 3)}
    export_glb(job["out_glb"], not alpha_images())
    fix_alpha(job["out_glb"])
    result["bytes"] = os.path.getsize(job["out_glb"])

    # Round trip: the GLB must come back the same size
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.gltf(filepath=job["out_glb"])
    glo, ghi = world_bounds(meshes())
    back = ghi - glo
    result["roundTripOk"] = abs(back.x - (hi - lo).x) < 0.05 + 0.01 * back.x and abs(back.z - (hi - lo).z) < 0.05 + 0.01 * back.z

    render_thumbnail(job["out_glb"], job["out_thumb"])
    result["ok"] = True
except Exception:  # noqa: BLE001
    result["error"] = traceback.format_exc()[-1500:]

json.dump(result, open(job["result"], "w", encoding="utf-8"), indent=1)
print("BK_EXPORT", "ok" if result["ok"] else "FAILED", result.get("bytes"))
