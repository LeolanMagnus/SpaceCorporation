"""Quick GLB inspector: prints node tree, meshes (verts/tris), materials.

Usage: python tools/glb_dump.py path/to/file.glb [...]
"""
import json
import struct
import sys


def load_gltf(path):
    with open(path, "rb") as f:
        data = f.read()
    magic, version, length = struct.unpack("<III", data[:12])
    assert magic == 0x46546C67, "not a GLB"
    off = 12
    json_chunk = None
    bin_chunk = None
    while off < len(data):
        clen, ctype = struct.unpack("<II", data[off:off + 8])
        off += 8
        chunk = data[off:off + clen]
        if ctype == 0x4E4F534A:
            json_chunk = chunk
        elif ctype == 0x004E4942:
            bin_chunk = chunk
        off += clen
    return json.loads(json_chunk.decode("utf-8")), bin_chunk or b""


def prim_counts(gltf, binchunk, mesh_idx):
    mesh = gltf["meshes"][mesh_idx]
    out = []
    for prim in mesh.get("primitives", []):
        acc = gltf["accessors"][prim["attributes"]["POSITION"]]
        tris = 0
        if "indices" in prim:
            iacc = gltf["accessors"][prim["indices"]]
            tris = iacc["count"] // 3
        else:
            tris = acc["count"] // 3
        mat = prim.get("material")
        out.append((acc["count"], tris,
                    gltf["materials"][mat]["name"] if mat is not None else None))
    return out


def walk(gltf, binchunk, node_idx, depth, path):
    node = gltf["nodes"][node_idx]
    name = node.get("name", "?")
    line = "  " * depth + name
    extras = []
    if "translation" in node:
        extras.append("pos=" + ",".join("%.3f" % v for v in node["translation"]))
    if "scale" in node:
        extras.append("scale=" + ",".join("%.3f" % v for v in node["scale"]))
    if "rotation" in node:
        extras.append("quat=" + ",".join("%.3f" % v for v in node["rotation"]))
    if "mesh" in node:
        for vi, ti, mname in prim_counts(gltf, binchunk, node["mesh"]):
            extras.append("mesh[%s] verts=%d tris=%d" % (mname, vi, ti))
    if extras:
        line += "  (" + "; ".join(extras) + ")"
    print(line)
    # node bbox from accessors
    for ch in node.get("children", []):
        walk(gltf, binchunk, ch, depth + 1, path + "/" + name)


def main(paths):
    for p in paths:
        gltf, binchunk = load_gltf(p)
        print("=" * 70)
        print(p)
        print("  scene nodes:", [s.get("name") for s in gltf.get("scenes", [])])
        print("  meshes: %d, materials: %d, total bin: %d bytes" %
              (len(gltf.get("meshes", [])), len(gltf.get("materials", [])), len(binchunk)))
        for m in gltf.get("meshes", []):
            tot_v = tot_t = 0
            for vi, ti, mname in prim_counts(gltf, binchunk, gltf["meshes"].index(m)):
                tot_v += vi
                tot_t += ti
            print("    mesh %-24s verts=%-7d tris=%d" % (m.get("name", "?"), tot_v, tot_t))
        roots = gltf["scenes"][0]["nodes"]
        for r in roots:
            walk(gltf, binchunk, r, 1, "")


if __name__ == "__main__":
    main(sys.argv[1:])
