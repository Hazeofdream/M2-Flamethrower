"""Checks the built bundles: references resolve, the bones and meshes are in place, textures decode.

Usage: python -P verify_bundles.py <project folder>
"""
import os
import sys

import UnityPy

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from build_bundles import TANK_KEY, WAND_KEY, references  # noqa: E402


def check(path, wanted, visible):
    file = UnityPy.load(path).file
    sf = next(f for f in file.files.values() if hasattr(f, "objects"))
    trees = {p: o.read_typetree() for p, o in sf.objects.items()}
    kind = {p: o.type.name for p, o in sf.objects.items()}
    dangling = [(kind[p], r) for p, t in trees.items() for r in references(t) if r not in trees]
    assert not dangling, f"dangling references: {dangling[:5]}"
    names = [t["m_Name"] for p, t in trees.items() if kind[p] == "GameObject"]
    for name, count in wanted.items():
        assert names.count(name) == count, f"{name}: {names.count(name)} of {count}"
    shown = set()
    for p, t in trees.items():
        if kind[p] == "Transform":
            for child in t["m_Children"]:
                assert trees[child["m_PathID"]]["m_Father"]["m_PathID"] == p, "broken hierarchy"
        if kind[p] != "MeshRenderer":
            continue
        go = trees[t["m_GameObject"]["m_PathID"]]
        pointer = next(trees[c["component"]["m_PathID"]]["m_Mesh"] for c in go["m_Component"]
                       if kind.get(c["component"]["m_PathID"]) == "MeshFilter")
        if not pointer["m_PathID"]:
            continue
        assert pointer["m_FileID"] == 0, f"{go['m_Name']} still shows the donor's mesh"
        mesh = trees[pointer["m_PathID"]]
        if t["m_Enabled"]:
            shown.add(mesh["m_Name"])
            assert len(t["m_Materials"]) == len(mesh["m_SubMeshes"]), f"{go['m_Name']}: materials"
    assert shown == visible, shown
    for p, o in sf.objects.items():
        if kind[p] == "Texture2D":
            assert o.read().image.size[0] >= 256
    for path_id, script in ((p, t["m_Script"]) for p, t in trees.items() if kind[p] == "MonoBehaviour"):
        own = sf.script_types[sf.objects[path_id].serialized_type.script_type_index]
        assert own.local_identifier_in_file == script["m_PathID"], "script table does not match"
    table = next(t for p, t in trees.items() if kind[p] == "AssetBundle")
    listed = {e["m_PathID"] for e in table["m_PreloadTable"] if not e["m_FileID"]}
    late = [t["m_ClassName"] for p, t in trees.items() if kind[p] == "MonoScript" and p not in listed]
    assert not late, f"scripts that are not preloaded: {late}"
    print("OK", os.path.basename(path), len(trees), "objects", sf.name)


folder = os.path.join(sys.argv[1], "bundles")
check(os.path.join(folder, *WAND_KEY.split("/")),
      {"flamethrower_wand_container": 1, "mod_tank": 2, "hose_end": 2, "valve": 2, "front_grip": 2, "Base HumanLPalm 1": 2, "fireport": 2},
      {"flamethrower_wand", "flamethrower_valve"})
check(os.path.join(folder, *TANK_KEY.split("/")), {"flamethrower_tank": 1, "hose": 1, "hose_start": 1},
      {"flamethrower_tank", "flamethrower_tank_far", "flamethrower_tank_shadow", "flamethrower_hose"})
