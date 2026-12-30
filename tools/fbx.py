"""Reads the mesh parts out of the source .fbx, in Unity's axes and centimetres. Needs only numpy."""
import struct
import zlib

import numpy as np

SCALARS = {"Y": "<h", "C": "<b", "I": "<i", "F": "<f", "D": "<d", "L": "<q"}
ARRAYS = {"f": "<f4", "d": "<f8", "l": "<i8", "i": "<i4", "b": "<i1"}


def _node(d, p):
    end, count, _ = struct.unpack_from("<III", d, p)  # 32 bit headers: FBX before 7.5
    p += 12
    name = d[p + 1:p + 1 + d[p]].decode()
    p += 1 + d[p]
    if end == 0:
        return None, p
    props, children = [], []
    for _ in range(count):
        t = chr(d[p])
        p += 1
        if t in SCALARS:
            props.append(struct.unpack_from(SCALARS[t], d, p)[0])
            p += struct.calcsize(SCALARS[t])
        elif t in "SR":
            size = struct.unpack_from("<I", d, p)[0]
            props.append(d[p + 4:p + 4 + size])
            p += 4 + size
        else:
            length, packed, size = struct.unpack_from("<III", d, p)
            p += 12
            size = size if packed else length * np.dtype(ARRAYS[t]).itemsize
            raw = d[p:p + size]
            props.append(np.frombuffer(zlib.decompress(raw) if packed else raw, ARRAYS[t]))
            p += size
    while p < end:
        child, p = _node(d, p)
        if child is None:
            break
        children.append(child)
    return (name, props, children), end


def _find(node, name):
    return next(c for c in node[2] if c[0] == name)


def load(path):
    """{part: (corner positions, corner normals, corner uvs)}, three corners to a triangle."""
    with open(path, "rb") as f:
        d = f.read()
    p, nodes = 27, {}
    while p < len(d):
        node, p = _node(d, p)
        if node is None:
            break
        nodes[node[0]] = node
    objects = nodes["Objects"][2]
    models = {n[1][0]: n for n in objects if n[0] == "Model"}
    parent = {c[1][1]: c[1][2] for c in nodes["Connections"][2] if c[0] == "C" and c[1][0] == b"OO"}

    def matrix(model):
        """Translation, rotation (XYZ, degrees) and scale of a model node."""
        lcl = {q[1][0]: np.array(q[1][4:7], float) for q in _find(model, "Properties70")[2] if q[1][0].startswith(b"Lcl")}
        x, y, z = np.radians(lcl.get(b"Lcl Rotation", np.zeros(3)))
        rx = np.array([[1, 0, 0], [0, np.cos(x), -np.sin(x)], [0, np.sin(x), np.cos(x)]])
        ry = np.array([[np.cos(y), 0, np.sin(y)], [0, 1, 0], [-np.sin(y), 0, np.cos(y)]])
        rz = np.array([[np.cos(z), -np.sin(z), 0], [np.sin(z), np.cos(z), 0], [0, 0, 1]])
        m = np.eye(4)
        m[:3, :3] = rz @ ry @ rx @ np.diag(lcl.get(b"Lcl Scaling", np.ones(3)))
        m[:3, 3] = lcl.get(b"Lcl Translation", np.zeros(3))
        return m

    parts = {}
    for geometry in (n for n in objects if n[0] == "Geometry"):
        node, m = parent[geometry[1][0]], np.eye(4)
        name = models[node][1][1].split(b"\0")[0].decode()
        while node in models:
            m = matrix(models[node]) @ m
            node = parent[node]
        points = _find(geometry, "Vertices")[1][0].reshape(-1, 3)
        index = _find(geometry, "PolygonVertexIndex")[1][0]
        corners = np.where(index < 0, ~index, index)
        assert (index.reshape(-1, 3)[:, 2] < 0).all(), f"{name} is not triangulated"
        layer = _find(geometry, "LayerElementNormal")
        normals = _find(layer, "Normals")[1][0].reshape(-1, 3)
        layer = _find(geometry, "LayerElementUV")
        uv = _find(layer, "UV")[1][0].reshape(-1, 2)[_find(layer, "UVIndex")[1][0]]
        pos = points[corners] @ m[:3, :3].T + m[:3, 3]
        nrm = normals @ np.linalg.inv(m[:3, :3])
        nrm /= np.maximum(np.linalg.norm(nrm, axis=1, keepdims=True), 1e-9)
        # Right-handed to left-handed: mirror x and flip the winding.
        flip = np.arange(len(corners)).reshape(-1, 3)[:, [0, 2, 1]].ravel()
        parts[name] = tuple(a[flip] for a in (pos * [-1, 1, 1], nrm * [-1, 1, 1], uv))
    return parts
