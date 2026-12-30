"""Builds the wand and tank bundles by putting the model into two of the game's own prefabs.

Usage: python -P build_bundles.py <SPT install> <project folder>
Requires UnityPy, etcpak, numpy and Pillow.
"""
import copy
import hashlib
import json
import os
import struct
import sys

import etcpak
import numpy as np
import UnityPy
from PIL import Image
from UnityPy.enums import ClassIDType
from UnityPy.files.ObjectReader import ObjectReader

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import model  # noqa: E402

UNITY = "6000.5."
WEAPON = "assets/content/weapons/m32a1/weapon_milkor_m32a1_msgl_40x46_container.bundle"
CAN = "assets/content/items/barter/item_barter_flam_gasoline/item_barter_flam_gasoline.bundle"
GRIP = "assets/content/items/mods/foregrips/foregrip_all_kac_vertical_grip.bundle"
GRIP_POSE = "Base HumanLPalm 1"

WAND_KEY = "flamethrower/flamethrower_wand_container.bundle"
TANK_KEY = "flamethrower/flamethrower_tank.bundle"

# The left palm on the front grip, in weapon space, and how its fingers bend: the right hand's hold on the rear grip, mirrored.
LEFT_PALM, LEFT_PALM_TURN = (-0.0289, -0.5588, -0.1218), (0.0791, -0.0796, -0.7024, -0.7029)
LEFT_FINGERS = [
    (0.5698, 0.2677, 0.1488, 0.7626), (0.2026, -0.0735, 0.1870, 0.9584), (-0.0000, -0.0000, 0.5407, 0.8412),  # thumb
    (-0.0073, -0.1281, 0.0854, 0.9880), (0.0000, 0.0001, 0.3678, 0.9299), (-0.0000, -0.0001, 0.4571, 0.8894),  # index, on the trigger
    (-0.0488, -0.1297, 0.4723, 0.8704), (-0.0000, 0.0001, 0.6721, 0.7405), (-0.0000, -0.0001, 0.4650, 0.8853),  # middle
    (-0.1119, -0.1426, 0.5427, 0.8201), (-0.0000, 0.0000, 0.5952, 0.8036), (-0.0000, -0.0000, 0.4777, 0.8785),  # ring
    (-0.1993, -0.1575, 0.6153, 0.7462), (-0.0000, -0.0000, 0.5373, 0.8434), (0.0000, 0.0000, 0.3366, 0.9416),  # little
]


def pid(label):
    return struct.unpack("<q", hashlib.sha1(("flamethrower:" + label).encode()).digest()[:8])[0] or 1


def xyz(v, keys="xyz"):
    return {k: float(x) for k, x in zip(keys, v)}


def ref(path_id=0, file_id=0):
    return {"m_FileID": file_id, "m_PathID": path_id}


def quaternion(m):
    """Rotation matrix to x, y, z, w."""
    k = np.array([[m[0, 0] - m[1, 1] - m[2, 2], 0, 0, 0],
                  [m[1, 0] + m[0, 1], m[1, 1] - m[0, 0] - m[2, 2], 0, 0],
                  [m[2, 0] + m[0, 2], m[2, 1] + m[1, 2], m[2, 2] - m[0, 0] - m[1, 1], 0],
                  [m[2, 1] - m[1, 2], m[0, 2] - m[2, 0], m[1, 0] - m[0, 1], np.trace(m)]]) / 3
    values, vectors = np.linalg.eigh(k)
    return vectors[:, np.argmax(values)]


def rotation_x(degrees):
    c, s = np.cos(np.radians(degrees)), np.sin(np.radians(degrees))
    return np.array([[1, 0, 0], [0, c, -s], [0, s, c]])


# A contained item hangs on its bone turned by 90 degrees around x.
ITEM_TURN = rotation_x(90)


class Bundle:
    def __init__(self, game, key):
        self.file = UnityPy.load(os.path.join(game, "EscapeFromTarkov_Data", "StreamingAssets", "Windows", key)).file
        self.sf = next(f for f in self.file.files.values() if hasattr(f, "objects"))
        if not self.sf.unity_version.startswith(UNITY):
            raise SystemExit(f"Built for Unity {UNITY}x, this install has {self.sf.unity_version}")
        self.edits = {}  # UnityPy re-reads an edited object as it was, so edits are kept here

    def read(self, path_id):
        if path_id not in self.edits:
            self.edits[path_id] = self.sf.objects[path_id].read_typetree()
        return self.edits[path_id]

    def of(self, kind):
        return [p for p, o in self.sf.objects.items() if o.type.name == kind]

    def add(self, source, source_id, tree, path_id):
        """A new object with the type of one in another (or this) file."""
        wanted = source.sf.objects[source_id].serialized_type
        index = next((i for i, t in enumerate(self.sf.types)
                      if (t.class_id, t.script_id) == (wanted.class_id, wanted.script_id)), None)
        if index is None:
            index = len(self.sf.types)
            kind = copy.copy(wanted)
            if source.sf.objects[source_id].type.name == "MonoBehaviour":
                script = copy.copy(source.sf.script_types[wanted.script_type_index])
                kind.script_type_index = len(self.sf.script_types)
                self.sf.script_types.append(script)
            self.sf.types.append(kind)
        class_id = wanted.class_id
        self.sf.objects[path_id] = ObjectReader(
            assets_file=self.sf, reader=next(iter(self.sf.objects.values())).reader, path_id=path_id, type_id=index,
            serialized_type=self.sf.types[index], class_id=class_id, type=ClassIDType(class_id), byte_start=0,
            byte_size=0, is_destroyed=None, is_stripped=None)
        self.edits[path_id] = tree
        return path_id

    def external(self, source, pointer):
        """The same outside object, seen from this file."""
        entry = source.sf.externals[pointer["m_FileID"] - 1]
        paths = [e.path for e in self.sf.externals]
        if entry.path not in paths:
            self.sf.externals.append(entry)
            paths.append(entry.path)
        return ref(pointer["m_PathID"], paths.index(entry.path) + 1)

    def components(self, game_object):
        for c in self.read(game_object)["m_Component"]:
            path_id = c["component"]["m_PathID"]
            if path_id in self.sf.objects:
                yield self.sf.objects[path_id].type.name, path_id

    def component(self, game_object, kind):
        return next((p for k, p in self.components(game_object) if k == kind), None)

    def name_of(self, component):
        return self.read(self.read(component)["m_GameObject"]["m_PathID"])["m_Name"]

    def child(self, label, name, parent, position, rotation):
        """A new empty game object. `parent` is a transform; returns (game object, transform)."""
        like = self.read(parent)["m_GameObject"]["m_PathID"]
        go, transform = pid(label), pid(label + ":transform")
        tree = copy.deepcopy(self.read(like))
        tree.update(m_Name=name, m_Component=[{"component": ref(transform)}], m_IsActive=True)
        self.add(self, like, tree, go)
        tree = copy.deepcopy(self.read(parent))
        tree.update(m_GameObject=ref(go), m_Father=ref(parent), m_Children=[], m_LocalScale=xyz((1, 1, 1)),
                    m_LocalPosition=xyz(position), m_LocalRotation=xyz(rotation, "xyzw"))
        self.add(self, parent, tree, transform)
        self.read(parent)["m_Children"].append(ref(transform))
        return go, transform

    def attach(self, game_object, source, source_id, label, tree):
        path_id = self.add(source, source_id, dict(tree, m_GameObject=ref(game_object)), pid(label))
        self.read(game_object)["m_Component"].append({"component": ref(path_id)})
        return path_id

    def finish(self, key, renames, added, path):
        """Drops what nothing uses any more, gives the bundle its own identity and writes it."""
        name = os.path.splitext(os.path.basename(key))[0]
        table_id = self.of("AssetBundle")[0]
        table = self.read(table_id)
        keep, queue = {table_id}, [info["asset"]["m_PathID"] for _, info in table["m_Container"]]
        while queue:
            path_id = queue.pop()
            if path_id not in keep and path_id in self.sf.objects:
                keep.add(path_id)
                queue.extend(references(self.read(path_id)))
        for path_id in [p for p in self.sf.objects if p not in keep]:
            del self.sf.objects[path_id]

        # Unity only finds a script that is loaded before the objects that use it.
        listed = {e["m_PathID"] for e in table["m_PreloadTable"] if not e["m_FileID"]}
        added = [p for p in self.of("MonoScript") if p not in listed] + added
        preload, container = [], []
        for asset, info in table["m_Container"]:
            start = info["preloadIndex"]
            entries = [e for e in table["m_PreloadTable"][start:start + info["preloadSize"]]
                       if e["m_FileID"] or e["m_PathID"] in self.sf.objects]
            if asset.endswith(".prefab"):
                entries += [ref(p) for p in added]
            asset = asset.lower()
            for old, new in renames:
                asset = asset.replace(old, new)
            container.append((asset, dict(info, preloadIndex=len(preload), preloadSize=len(entries))))
            preload += entries
        table.update(m_Name=name, m_AssetBundleName=key, m_PreloadTable=preload, m_Container=container)

        old, new = self.sf.name, "CAB-" + hashlib.md5(name.encode()).hexdigest()
        streamed = False
        for path_id, obj in self.sf.objects.items():
            if obj.type.name in ("AudioClip", "Texture2D", "Mesh"):
                tree = self.read(path_id)
                for field, inner in (("m_Resource", "m_Source"), ("m_StreamData", "path")):
                    if tree.get(field) and old in tree[field].get(inner, ""):
                        tree[field][inner] = tree[field][inner].replace(old, new)
                        streamed |= field == "m_StreamData"
        for path_id, tree in self.edits.items():
            if path_id in self.sf.objects:
                self.sf.objects[path_id].save_typetree(tree)
        self.file.files = {n.replace(old, new): f for n, f in self.file.files.items()
                           if streamed or not n.endswith(".resS")}
        self.sf.name = new
        os.makedirs(os.path.dirname(path), exist_ok=True)
        data = self.file.save(packer="lz4")
        with open(path, "wb") as f:
            f.write(data)
        print(f"Wrote {path} ({len(data) / 1e6:.1f} MB, {len(self.sf.objects)} objects)")


def references(node):
    if isinstance(node, dict):
        if node.keys() == {"m_FileID", "m_PathID"}:
            if node["m_FileID"] == 0 and node["m_PathID"]:
                yield node["m_PathID"]
            return
        node = node.values()
    elif not isinstance(node, (list, tuple)):
        return
    for child in node:
        yield from references(child)


class Art:
    """Adds the model's meshes, textures and materials to a bundle, using the fuel can's as templates."""

    def __init__(self, bundle, can, folder):
        self.bundle, self.can, self.folder, self.added = bundle, can, folder, []
        self.mesh_id = next(p for p in can.of("Mesh") if can.read(p)["m_Name"].endswith("SHADOW_LOD0"))
        self.material_id = can.of("Material")[0]

    def mesh(self, name, m):
        template = self.can.sf.objects[self.mesh_id].read_typetree()
        vertices = np.hstack([m["pos"], m["nrm"], m["tan"], m["uv"]]).astype("<f4")
        assert len(vertices) < 65536, f"{name} needs 32 bit indices"
        low, high = m["pos"].min(0), m["pos"].max(0)
        box = {"m_Center": xyz((low + high) / 2), "m_Extent": xyz((high - low) / 2)}
        subs, first = [], 0
        for part in m["parts"]:
            subs.append(dict(template["m_SubMeshes"][0], firstByte=first * 2, indexCount=int(part.size), topology=0,
                             baseVertex=0, firstVertex=int(part.min()), localAABB=box,
                             vertexCount=int(part.max() - part.min() + 1)))
            first += part.size
        indices = np.concatenate([p.ravel() for p in m["parts"]]).astype("<u2").tobytes()
        template.update(
            m_Name=name, m_SubMeshes=subs, m_LocalAABB=box, m_BakedConvexCollisionMesh=[], m_BakedTriangleCollisionMesh=[],
            m_IndexBuffer=indices if isinstance(template["m_IndexBuffer"], (bytes, bytearray)) else list(indices),
            m_VertexData=dict(template["m_VertexData"], m_VertexCount=len(vertices), m_DataSize=vertices.tobytes()))
        return self._add(self.mesh_id, template, "mesh:" + name)

    def material(self, name):
        tree = self.can.sf.objects[self.material_id].read_typetree()
        pixels = model.textures(self.folder, name)
        slots = []
        for slot, env in tree["m_SavedProperties"]["m_TexEnvs"]:
            if slot in pixels:
                env["m_Texture"] = ref(self._texture(env["m_Texture"]["m_PathID"], name + slot, pixels[slot]))
            elif env["m_Texture"]["m_FileID"]:
                env["m_Texture"] = self.bundle.external(self.can, env["m_Texture"])
            slots.append((slot, env))
        tree["m_SavedProperties"]["m_TexEnvs"] = slots
        tree.update(m_Name="flamethrower_" + name, m_Shader=self.bundle.external(self.can, tree["m_Shader"]))
        return self._add(self.material_id, tree, "material:" + name)

    def _texture(self, template_id, name, rgba):
        tree = self.can.sf.objects[template_id].read_typetree()
        data, mips = mip_chain(np.ascontiguousarray(rgba[::-1]), tree["m_TextureFormat"])
        tree.update({"m_Name": "flamethrower_" + name, "m_Width": rgba.shape[1], "m_Height": rgba.shape[0],
                     "m_MipCount": mips, "m_CompleteImageSize": len(data), "m_StreamingMipmaps": False,
                     "image data": data, "m_StreamData": {"offset": 0, "size": 0, "path": ""}})
        return self._add(template_id, tree, "texture:" + name)

    def _add(self, template_id, tree, label):
        self.added.append(self.bundle.add(self.can, template_id, tree, pid(label)))
        return self.added[-1]


def mip_chain(rgba, fmt):
    compress = etcpak.compress_bc1 if fmt == 10 else etcpak.compress_bc3
    image, out, mips = Image.fromarray(rgba, "RGBA"), b"", 0
    while True:
        w, h = image.size
        padded = image if min(w, h) >= 4 else image.resize((max(w, 4), max(h, 4)), Image.NEAREST)
        out += compress(padded.tobytes(), *padded.size)
        mips += 1
        if w == 1 and h == 1:
            return out, mips
        image = image.resize((max(w // 2, 1), max(h // 2, 1)), Image.BOX)


def shifted(mesh, by):
    return dict(mesh, pos=mesh["pos"] - by)


def build_wand(game, folder, meshes, valve, output):
    bundle, can, grip = Bundle(game, WEAPON), Bundle(game, CAN), Bundle(game, GRIP)
    art = Art(bundle, can, folder)
    materials = [ref(art.material(name)) for name in meshes]
    wand = model.join(list(meshes.values()))
    back = "weapon_milkor_m32a1_msgl_40x46_back_LOD0"
    transforms = {p: bundle.name_of(p) for p in bundle.of("Transform")}
    at = bundle.read(next(p for p, n in transforms.items() if n == back))["m_LocalPosition"]
    wand_mesh = art.mesh("flamethrower_wand", shifted(wand, [at[k] for k in "xyz"]))
    # The donor's other parts get an empty mesh: the game turns renderers back on when a dropped item is picked up.
    empty = art.mesh("flamethrower_empty", dict(
        pos=np.zeros((3, 3)), nrm=np.tile([0.0, 0, 1], (3, 1)), tan=np.tile([1.0, 0, 0, 1], (3, 1)),
        uv=np.zeros((3, 2)), parts=[np.array([[0, 1, 2]])]))
    valve_mesh = art.mesh("flamethrower_valve", model.join([valve]))

    shown = []
    for renderer in bundle.of("MeshRenderer"):
        go = bundle.read(renderer)["m_GameObject"]["m_PathID"]
        name = bundle.read(go)["m_Name"]
        if name == "MuzzleJetCombinedMesh":
            continue
        filter_id = bundle.component(go, "MeshFilter")
        if name == back:
            bundle.read(renderer)["m_Materials"] = materials
            shown.append(renderer)
        else:
            bundle.read(renderer).update(m_Enabled=False, m_Materials=materials[:1])
        bundle.read(filter_id)["m_Mesh"] = ref(wand_mesh if name == back else empty)

    low, high = wand["pos"].min(0), wand["pos"].max(0)
    for collider in bundle.of("BoxCollider"):
        big = bundle.name_of(collider) == "weapon_milkor_m32a1_msgl_40x46_back_LOD1"
        bundle.read(collider).update(
            m_Center=xyz((low + high) / 2 - [at[k] for k in "xyz"] if big else (0, 0, 0)),
            m_Size=xyz(high - low if big else (0.01, 0.01, 0.01)))

    # Pose of the tank's bone while it lies next to the wand.
    bone = model.TANK_AXES @ ITEM_TURN.T
    valves = {}
    weapons = [p for p, n in transforms.items() if n == "weapon"]
    assert len(weapons) == 2, "expected the full and the simple prefab"
    for i, weapon in enumerate(weapons):
        bundle.child(f"tank{i}", "mod_tank", weapon, model.TANK_ORIGIN, quaternion(bone))
        point, along = model.HOSE_WAND
        side = np.cross([0, 0, 1.0], along)
        side /= np.linalg.norm(side)
        bundle.child(f"hose{i}", "hose_end", weapon, point,
                     quaternion(np.column_stack([side, np.cross(along, side), along])))
        copy_grip(bundle, grip, i, bundle.child(f"grip{i}", "front_grip", weapon, (0, 0, 0), (0, 0, 0, 1))[1])
        go, _ = bundle.child(f"valve{i}", "valve", weapon, model.VALVE, (0, 0, 0, 1))
        look = bundle.read(shown[0])
        part = bundle.attach(go, bundle, shown[0], f"valve{i}:renderer", dict(look, m_Materials=[materials[list(meshes).index("metal")]]))
        filter_id = bundle.component(bundle.read(shown[0])["m_GameObject"]["m_PathID"], "MeshFilter")
        bundle.attach(go, bundle, filter_id, f"valve{i}:filter", dict(bundle.read(filter_id), m_Mesh=ref(valve_mesh)))
        valves[root_of(bundle, weapon)] = part
    for p, n in transforms.items():
        if n == "fireport":
            bundle.read(p)["m_LocalPosition"] = xyz(model.MUZZLE)

    for group in bundle.of("LODGroup"):
        tree = bundle.read(group)
        first = tree["m_LODs"][0]
        own = [r for r in shown if any(e["renderer"]["m_PathID"] == r for lod in tree["m_LODs"] for e in lod["renderers"])]
        assert len(own) == 1
        valve = valves[root_of(bundle, bundle.component(tree["m_GameObject"]["m_PathID"], "Transform"))]
        first.update(renderers=[{"renderer": ref(own[0])}, {"renderer": ref(valve)}], screenRelativeHeight=0.004)
        tree.update(m_LODs=[first], m_Size=1.0)

    for p in bundle.of("MonoBehaviour"):
        tree = bundle.read(p)
        if "pivotPosition" in tree:
            tree["pivotPosition"] = xyz((0.34, -0.02, 0.42))
            # Seen from the side, a little from the front.
            turn = np.radians(-80) / 2
            tree["Icon"].update(boundsScale=0.95, rotation=xyz((0, np.sin(turn), 0, np.cos(turn)), "xyzw"))
    root = bundle.read(next(p for p in bundle.of("GameObject")
                            if bundle.read(p)["m_Name"] == "weapon_milkor_m32a1_msgl_40x46_container"))
    root["m_Name"] = "flamethrower_wand_container"
    bundle.finish(WAND_KEY, [("assets/content/weapons/m32a1", "assets/content/weapons/flamethrower"),
                             ("weapon_milkor_m32a1_msgl_40x46", "flamethrower_wand")], art.added, output)


def root_of(bundle, transform):
    while father := bundle.read(transform)["m_Father"]["m_PathID"]:
        transform = father
    return transform


def copy_grip(bundle, grip, index, mount):
    """The left hand's pose: the palm and finger bones of a foregrip's, turned to fit this grip."""
    poses = {grip.name_of(p): p for p in grip.of("MonoBehaviour") if "GripType" in grip.read(p)}
    pose = poses[GRIP_POSE]
    script = grip.read(pose)["m_Script"]["m_PathID"]
    if script not in bundle.sf.objects:
        bundle.add(grip, script, grip.read(script), script)

    turns = iter([LEFT_PALM_TURN, *LEFT_FINGERS])

    def walk(transform, parent, path):
        tree = grip.read(transform)
        name = grip.name_of(transform)
        go, copied = bundle.child(f"grip{index}{path}/{name}", name, parent, (0, 0, 0), (0, 0, 0, 1))
        bundle.read(copied).update(
            m_LocalPosition=tree["m_LocalPosition"] if path else xyz(LEFT_PALM),
            m_LocalRotation=xyz(next(turns), "xyzw"), m_LocalScale=tree["m_LocalScale"])
        for child in tree["m_Children"]:
            walk(child["m_PathID"], copied, f"{path}/{name}")
        return go

    palm = grip.read(pose)["m_GameObject"]["m_PathID"]
    # The game only uses poses of the common type (0).
    bundle.attach(walk(grip.component(palm, "Transform"), mount, ""), grip, pose, f"grip{index}:pose", dict(grip.read(pose), GripType=0))


def build_tank(game, folder, meshes, hose, output):
    bundle = Bundle(game, CAN)
    art = Art(bundle, Bundle(game, CAN), folder)
    material = {name: ref(art.material(name)) for name in (*meshes, "hose")}
    far = ["paint", "fabric"]
    whole = art.mesh("flamethrower_tank", model.join(list(meshes.values())))
    simple = art.mesh("flamethrower_tank_far", model.join([meshes[n] for n in far]))
    joined = model.join([meshes[n] for n in far])
    joined["parts"] = [np.vstack(joined["parts"])]
    shadow = art.mesh("flamethrower_tank_shadow", joined)
    looks = {"_SHADOW_LOD0": (shadow, None), "_LOD0": (whole, [material[n] for n in meshes]),
             "_LOD1": (simple, [material[n] for n in far])}

    root = None
    for go in bundle.of("GameObject"):
        tree = bundle.read(go)
        suffix = tree["m_Name"].removeprefix("item_barter_flam_gasoline")
        tree["m_Name"] = "flamethrower_tank" + suffix
        if not suffix:
            root = go
        if suffix in looks:
            mesh, materials = looks[suffix]
            bundle.read(bundle.component(go, "MeshFilter"))["m_Mesh"] = ref(mesh)
            if materials:
                bundle.read(bundle.component(go, "MeshRenderer"))["m_Materials"] = materials
            if suffix == "_LOD0":
                template = bundle.component(go, "MeshRenderer"), bundle.component(go, "MeshFilter")
    low, high = meshes["paint"]["pos"].min(0), meshes["paint"]["pos"].max(0)
    centre = (low + high) / 2
    for collider in bundle.of("BoxCollider"):
        bundle.read(collider).update(m_Center=xyz(centre), m_Size=xyz(high - low))

    top = bundle.component(root, "Transform")
    go, _ = bundle.child("hose", "hose", top, (0, 0, 0), (0, 0, 0, 1))
    mesh = art.mesh("flamethrower_hose", model.join([hose]))
    renderer = bundle.attach(go, bundle, template[0], "hose:renderer", dict(
        bundle.read(template[0]), m_Materials=[material["hose"]], m_CastShadows=1))
    bundle.attach(go, bundle, template[1], "hose:filter", dict(bundle.read(template[1]), m_Mesh=ref(mesh)))
    point, along = model.HOSE_TANK
    side = np.cross([0, 1.0, 0], along)
    side /= np.linalg.norm(side)
    bundle.child("hose_start", "hose_start", top, point,
                 quaternion(np.column_stack([side, np.cross(along, side), along])))

    group = bundle.read(bundle.of("LODGroup")[0])
    for lod, height in zip(group["m_LODs"], (0.12, 0.004)):
        lod["screenRelativeHeight"] = height
        lod["renderers"].append({"renderer": ref(renderer)})
    group.update(m_LocalReferencePoint=xyz(centre), m_Size=float((high - low).max()))
    pivot = next(bundle.read(p) for p in bundle.of("MonoBehaviour") if "pivotPosition" in bundle.read(p))
    pivot["pivotPosition"] = xyz(centre)
    bundle.finish(TANK_KEY, [("assets/content/items/barter/item_barter_flam_gasoline", "assets/content/weapons/flamethrower"),
                             ("item_barter_flam_gasoline", "flamethrower_tank")], art.added, output)


def write_manifest(game, path):
    with open(os.path.join(game, "EscapeFromTarkov_Data", "StreamingAssets", "Windows", "Windows.json"), encoding="utf8") as f:
        known = json.load(f)
    weapon = known[WEAPON]["Dependencies"]
    entries = [{"key": WAND_KEY, "dependencyKeys": sorted(set(weapon) | set(known[CAN]["Dependencies"]))},
               {"key": TANK_KEY, "dependencyKeys": known[CAN]["Dependencies"]}]
    with open(path, "w", encoding="utf8", newline="\n") as f:
        json.dump({"manifest": entries}, f, indent=4)
        f.write("\n")


def main():
    game, project = sys.argv[1:3]
    source = os.path.join(project, "assets", "model")
    meshes, folder = model.load(os.path.join(source, "Flamethrower M2.fbx")), os.path.join(source, "textures")
    build_wand(game, folder, meshes["wand"], meshes["valve"]["metal"], os.path.join(project, "bundles", *WAND_KEY.split("/")))
    build_tank(game, folder, meshes["tank"], meshes["hose"]["hose"], os.path.join(project, "bundles", *TANK_KEY.split("/")))
    os.makedirs(os.path.join(project, "Server"), exist_ok=True)
    write_manifest(game, os.path.join(project, "Server", "bundles.json"))


if __name__ == "__main__":
    main()
