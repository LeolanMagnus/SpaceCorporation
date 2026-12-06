#!/usr/bin/env python3
"""Валидатор .tscn: ищет вложенные CollisionShape3D (Godot такие формы НЕ
регистрирует в физике) и висящие ссылки на SubResource/ExtResource."""
import re
import sys
import glob


def parse(path):
    text = open(path, encoding="utf-8").read()
    subs = set()
    exts = {}
    for m in re.finditer(r'^\[sub_resource type="[^"]+" id="([^"]+)"\]', text, re.M):
        subs.add(m.group(1))
    for m in re.finditer(r'^\[ext_resource [^\]]*\]', text, re.M):
        pairs = dict(re.findall(r'(\w+)="([^"]*)"', m.group(0)))
        if "id" in pairs:
            exts[pairs["id"]] = pairs
    nodes = []  # (name, type, parent)
    for m in re.finditer(r'^\[node name="([^"]+)"(?: type="([^"]+)")?(?: parent="([^"]*)")?[^\]]*\]', text, re.M):
        name, ntype, parent = m.group(1), m.group(2), m.group(3)
        nodes.append((name, ntype, parent))
    return subs, exts, nodes, text


def check(path):
    subs, exts, nodes, text = parse(path)
    bad = []
    types = {}
    parents = {}
    for name, ntype, parent in nodes:
        # имя узла в .tscn может содержать @<NetId> (сетевой инстанс) — не важно
        if parent is None:
            full = "root"
        elif parent == ".":
            full = "root/" + name
        else:
            full = f"root/{parent}/{name}"
        types[full] = ntype
        parents[full] = "root" if parent is None or parent == "." else f"root/{parent}"
    for full, ntype in types.items():
        if ntype and ntype.startswith("CollisionShape"):
            chain = parents.get(full)
            while chain and chain != "root":
                if types.get(chain, "").startswith("CollisionShape"):
                    bad.append(f"NESTED {ntype}: {full} (под {chain})")
                    break
                chain = parents.get(chain)
    for m in re.finditer(r'SubResource\("([^"]+)"\)', text):
        if m.group(1) not in subs:
            bad.append(f"DANGLING SubResource: {m.group(1)}")
    for m in re.finditer(r'ExtResource\("([^"]+)"\)', text):
        if m.group(1) not in exts:
            bad.append(f"DANGLING ExtResource: {m.group(1)}")
    return bad


if __name__ == "__main__":
    files = sys.argv[1:] or sorted(glob.glob("scenes/**/*.tscn", recursive=True) + glob.glob("tests/**/*.tscn", recursive=True))
    problems = 0
    for f in files:
        for b in check(f):
            print(f"{f}: {b}")
            problems += 1
    print(f"checked {len(files)} scenes, problems={problems}")
    sys.exit(0)
