"""Splits the source model into the wand and the tank pack, in the spaces the bundles use (metres).

Wand: the donor weapon's "weapon" bone, forward -Y, up +Z, grips where that weapon's hands are.
Tank: origin on the wearer's back, forward +Z, right +X, up +Y.
"""
import os

import numpy as np
from PIL import Image

import fbx

GUN, METAL, PAINT = "Low_Gun_09 - Default_0", "Low_Metal_03 - Default_0", "Low_PaintedMetal_07 - Default_0"
FABRIC, STRAPS, TUBE = "Low_Fabric_01 - Default_0", "Low_Straps__0", "Low_Tube_08 - Default_0"

WAND_AXES = np.array([[0.4192, 0, 0.9079], [0.9079, 0, -0.4192], [0, 1, 0]])
WAND_OFFSET = np.array([-0.144, -0.361, -0.17])
BACK = np.array([13.05, 35.0, -19.9])
MUZZLE = (0.0045, -0.911, 0.007)

# Where the hose joins each half: position and the direction it leaves in. On the wand, in weapon space,
# that is the back of the coupler's sleeve, which it has to leave straight.
HOSE_WAND = np.array([0.1172, -0.0982, 0.0156]), np.array([0.4025, 0.9138, 0.0536])
HOSE_WAND_EXIT = 0.064
HOSE_TANK_MODEL = (np.array([-14.8, 18.6, -5.9]), np.array([-0.57, 0.0, -0.82]))

# Upright while nobody carries it, with the wand in front of its backboard: tank axes in weapon space, by column.
TANK_AXES = np.array([[0.0, 0, -1], [-1, 0, 0], [0, 1, 0]])
TANK_ORIGIN = np.array([0.13, -0.42, 0.05])

# The hose then hangs below the wand, through these points in weapon space.
RESTING_HOSE = np.array([[0.06, -0.76, -0.27], [0.05, -0.42, -0.35], [0.09, -0.02, -0.25]])

HOSE_RADIUS = 0.015

# The parts of the coupler are apart in the model. This tube runs through all of them.
CORE = np.array([[0.0675, -0.1785, 0.0100], [0.0928, -0.1365, 0.0126], [0.1107, -0.1070, 0.0145], [0.1250, -0.0805, 0.0166]])
CORE_RADIUS = 0.0142

# The release knob: where it sits on the coupler in weapon space, upright, and a plain spot of the metal texture.
VALVE = np.array([0.1018, -0.1217, 0.0136])
VALVE_UV = np.array([0.70, 0.03]), np.array([0.27, 0.20])


def to_wand(p):
    return np.asarray(p) @ WAND_AXES.T / 100 + WAND_OFFSET


def to_tank(p):
    return (np.asarray(p) - BACK) * [-1, 1, -1] / 100


def _unit(v):
    return v / np.linalg.norm(v)


HOSE_TANK = to_tank(HOSE_TANK_MODEL[0]), _unit(HOSE_TANK_MODEL[1] * [-1, 1, -1])


def _pieces(pos):
    """Label of the connected piece each triangle belongs to."""
    _, corner = np.unique(np.round(pos * 200).astype(np.int64), axis=0, return_inverse=True)
    corner = corner.reshape(-1, 3)
    label = np.arange(corner.max() + 1)
    while True:
        low, new = label[corner].min(1), label.copy()
        for c in range(3):
            np.minimum.at(new, corner[:, c], low)
        new = new[new]
        if (new == label).all():
            return label[corner[:, 0]]
        label = new


def _pick(part, wanted):
    """The triangles of the pieces whose centre passes the test, as corners."""
    pos = part[0].reshape(-1, 3, 3)
    pieces = _pieces(part[0])
    mask = np.zeros(len(pos), bool)
    for piece in np.unique(pieces):
        own = pieces == piece
        mask |= own & bool(wanted(pos[own].reshape(-1, 3).mean(0)))
    corners = np.repeat(mask, 3)
    return tuple(a[corners] for a in part)


def _tangents(pos, nrm, uv, tris):
    e1, e2 = pos[tris[:, 1]] - pos[tris[:, 0]], pos[tris[:, 2]] - pos[tris[:, 0]]
    d1, d2 = uv[tris[:, 1]] - uv[tris[:, 0]], uv[tris[:, 2]] - uv[tris[:, 0]]
    det = d1[:, 0] * d2[:, 1] - d2[:, 0] * d1[:, 1]
    det = np.where(np.abs(det) < 1e-12, np.inf, det)[:, None]
    tan, bit = np.zeros_like(pos), np.zeros_like(pos)
    for c in range(3):
        np.add.at(tan, tris[:, c], (e1 * d2[:, 1:] - e2 * d1[:, 1:]) / det)
        np.add.at(bit, tris[:, c], (e2 * d1[:, :1] - e1 * d2[:, :1]) / det)
    tan -= nrm * np.sum(nrm * tan, axis=1, keepdims=True)
    size = np.linalg.norm(tan, axis=1, keepdims=True)
    spare = np.cross(nrm, np.where(np.abs(nrm[:, 1:2]) < 0.9, [[0.0, 1, 0]], [[1.0, 0, 0]]))
    spare /= np.linalg.norm(spare, axis=1, keepdims=True)
    tan = np.where(size > 1e-9, tan / np.maximum(size, 1e-9), spare)
    w = np.where(np.sum(np.cross(nrm, tan) * bit, axis=1) < 0, -1.0, 1.0)
    return np.column_stack([tan, w])


def _mesh(pos, nrm, uv):
    """Indexed mesh from triangle corners."""
    rows, tris = np.unique(np.hstack([pos, nrm, uv]).round(5), axis=0, return_inverse=True)
    tris = tris.reshape(-1, 3)
    pos, nrm, uv = rows[:, :3], rows[:, 3:6], rows[:, 6:]
    return dict(pos=pos, nrm=nrm, uv=uv, tan=_tangents(pos, nrm, uv, tris), tris=tris)


def join(meshes):
    """One vertex buffer, a list of triangles for each material."""
    out = {k: np.vstack([m[k] for m in meshes]) for k in ("pos", "nrm", "uv", "tan")}
    start = np.cumsum([0] + [len(m["pos"]) for m in meshes])
    out["parts"] = [m["tris"] + s for m, s in zip(meshes, start)]
    return out


def tube(points, sides=12, tile=0.4, radius=HOSE_RADIUS):
    """A hose along the points, one texture repeat every `tile` metres."""
    points = np.asarray(points)
    along = np.gradient(points, axis=0)
    along /= np.linalg.norm(along, axis=1, keepdims=True)
    length = np.concatenate([[0], np.cumsum(np.linalg.norm(np.diff(points, axis=0), axis=1))])
    side = _unit(np.cross(along[0], [0.3, 0.8, 0.5]))
    pos, nrm, uv = [], [], []
    for p, a, d in zip(points, along, length):
        side = _unit(side - a * (side @ a))
        up = np.cross(a, side)
        for i in range(sides + 1):
            t = 2 * np.pi * i / sides
            n = side * np.cos(t) + up * np.sin(t)
            pos.append(p + n * radius)
            nrm.append(n)
            uv.append((d / tile, i / sides))
    tris = []
    for r in range(len(points) - 1):
        for i in range(sides):
            a, b = r * (sides + 1) + i, (r + 1) * (sides + 1) + i
            tris += [(a, a + 1, b), (b, a + 1, b + 1)]
    pos, nrm, uv, tris = np.array(pos), np.array(nrm), np.array(uv), np.array(tris)
    return dict(pos=pos, nrm=nrm, uv=uv, tan=_tangents(pos, nrm, uv, tris), tris=tris)


def _valve():
    """A stem with a lobed knob on top, around the z axis."""
    sides = 60
    turn = np.linspace(0, 2 * np.pi, sides + 1)
    lobes = 0.0135 + 0.0022 * np.cos(5 * turn)
    # Outline from the bottom up: radius, height, and how much of the lobes it has.
    outline = [(0.0105, 0.012, 0), (0.0105, 0.021, 0), (0.0055, 0.021, 0), (0.0055, 0.029, 0), (0.75, 0.029, 1),
               (1.0, 0.031, 1), (1.0, 0.041, 1), (0.86, 0.0435, 1), (0.0045, 0.0435, 0), (0.0045, 0.0455, 0), (0.0, 0.0455, 0)]
    rings = [np.column_stack([np.cos(turn) * r, np.sin(turn) * r, np.full(sides + 1, z)])
             for r, z in ((size * lobes if lobed else np.full(sides + 1, size), z) for size, z, lobed in outline)]
    corner, uv = [], []
    for i, (low, high) in enumerate(zip(rings, rings[1:])):
        for j in range(sides):
            quad = [(low, i, j), (low, i, j + 1), (high, i + 1, j), (high, i + 1, j), (low, i, j + 1), (high, i + 1, j + 1)]
            corner += [ring[k] for ring, _, k in quad]
            uv += [VALVE_UV[0] + VALVE_UV[1] * (k / sides, row / len(rings)) for _, row, k in quad]
    pos, uv = np.array(corner), np.array(uv)
    faces = pos.reshape(-1, 3, 3)
    normal = np.cross(faces[:, 1] - faces[:, 0], faces[:, 2] - faces[:, 0])
    whole = np.linalg.norm(normal, axis=1) > 1e-12
    normal = normal[whole] / np.linalg.norm(normal[whole], axis=1, keepdims=True)
    corners = np.repeat(whole, 3)
    return _mesh(pos[corners], np.repeat(normal, 3, axis=0), uv[corners])


def _resting_hose():
    """The hose while nobody carries the pack, in tank space."""
    def to_rest(p):
        return (np.asarray(p) - TANK_ORIGIN) @ TANK_AXES

    a, a_dir = HOSE_TANK
    end, b_dir = to_rest(HOSE_WAND[0]), HOSE_WAND[1] @ TANK_AXES
    b = end + b_dir * HOSE_WAND_EXIT
    points = np.vstack([a, to_rest(RESTING_HOSE), b])
    speed = np.vstack([a_dir * 0.4, (points[2:] - points[:-2]) / 2, -b_dir * 0.55])
    t = np.linspace(0, 1, 14, endpoint=False)[:, None]
    curve = [(2 * t**3 - 3 * t**2 + 1) * p + (t**3 - 2 * t**2 + t) * u + (3 * t**2 - 2 * t**3) * q + (t**3 - t**2) * v
             for p, q, u, v in zip(points, points[1:], speed, speed[1:])]
    return np.vstack([*curve, b, end])


def load(path):
    parts = fbx.load(path)

    def is_coupler(c):
        return c[0] > 26 and c[1] < 22 and c[2] > 5

    def wand(part):
        return _mesh(to_wand(part[0]), part[1] @ WAND_AXES.T, part[2])

    def tank(part):
        return _mesh(to_tank(part[0]), part[1] * [-1, 1, -1], part[2])

    return {
        "wand": {"gun": wand(parts[GUN]), "metal": wand(_pick(parts[METAL], is_coupler)),
                 "hose": tube(CORE, radius=CORE_RADIUS)},
        "valve": {"metal": _valve()},
        "tank": {"paint": tank(parts[PAINT]), "fabric": tank(parts[FABRIC]), "straps": tank(parts[STRAPS]),
                 "metal": tank(_pick(parts[METAL], lambda c: not is_coupler(c)))},
        "hose": {"hose": tube(_resting_hose())},
    }


SOURCES = {  # material: (base colour and normal, metallic and roughness, size)
    "gun": ("Gun_09___Default", "Low_Gun_09_-_Default_0_MR", 2048),
    "paint": ("PaintedMetal_07___Default", "Low_PaintedMetal_07_-_Default_0_MR", 2048),
    "metal": ("Metal_03___Default", "Low_Metal_03_-_Default_0_MR", 1024),
    "fabric": ("Fabric_01___Default", "Low_Fabric_01_-_Default_0_MR", 1024),
    "straps": ("Straps_wire_115115115", "Low_Straps__0_MR", 512),
    "hose": ("Tube_08___Default", "Low_Tube_08_-_Default_0_MR", 512),
}


def textures(folder, material):
    """Base colour + reflectivity, gloss and packed normal map, as the game's reflective shader wants them."""
    base, surface, size = SOURCES[material]

    def read(name, size):
        image = Image.open(os.path.join(folder, name + ".png")).convert("RGB")
        if material == "hose":  # one strip of its sheet, so it can repeat
            image = image.crop((60, 60, 1990, 640))
            return np.asarray(image.resize((size, size // 2), Image.LANCZOS)).astype(float)
        return np.asarray(image.resize((size, size), Image.LANCZOS)).astype(float)

    def pack(*channels):
        return np.dstack(channels).clip(0, 255).astype(np.uint8)

    colour = read(base + "_BaseColor", size) * (0.45 if material == "hose" else 1.1)
    metal = read(surface + "_metallic", size)[..., 0] * (0 if material == "hose" else 1)
    half = size // 2
    smooth = 255 - read(surface + "_roughness", half)[..., 0]
    normal = read(base + "_Normal", size)
    shine = np.asarray(Image.fromarray(smooth.astype(np.uint8)).resize(metal.shape[::-1]))
    gloss = 40 + smooth * 0.7
    full = np.full(gloss.shape, 255.0)
    return {
        "_MainTex": pack(colour, 6 + metal * 0.4 + shine * 0.08),
        "_SpecMap": pack(gloss, gloss, gloss, full),
        "_BumpMap": pack(np.full(metal.shape, 255.0), normal[..., 1], normal[..., 1], normal[..., 0]),
    }
