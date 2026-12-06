#!/usr/bin/env python3
"""Ship.tscn: удалить 7 плит-коллайдеров (вложенные CollisionShape3D Godot 4
не регистрирует) и их sub_resource; коллизия корпуса строится кодом
(Ship.BuildHullShell). Корневой CollisionShape3D остаётся — query-форма
(docking/тесты), disabled."""
import re

P = "scenes/Ship.tscn"
t = open(P, encoding="utf-8").read()

# 1) блоки узлов parent="CollisionShape3D" (с предшествующими ;/#-комментариями)
blocks = re.split(r"(?m)(?=^\[node )", t)
kept = []
for b in blocks:
    m = re.match(r'\[node name="[^"]+" type="CollisionShape3D" parent="CollisionShape3D"\]', b)
    if m:
        continue
    kept.append(b)
t = "".join(kept)

# 2) заменить блок корневого CollisionShape3D: форма + disabled
t = re.sub(
    r'\[node name="CollisionShape3D" type="CollisionShape3D" parent="\." unique_id=166731488\]\n'
    r'collision_layer = 1\ncollision_mask = 2\n',
    '[node name="CollisionShape3D" type="CollisionShape3D" parent="." unique_id=166731488]\n'
    'shape = SubResource("BoxShape3D_hull")\n\n'
    '# [fix-shapes] физические плиты корпуса строит код: Ship.BuildHullShell\n'
    '# (Ship.cs) по габариту каталога — вложенных CollisionShape3D в Godot 4\n'
    '# не бывает (физические формы регистрируются только у тела). Этот корневой\n'
    '# CollisionShape3D — отключённая query-форма: по ней стыковка (IntersectShape)\n'
    '# и тесты сверяют габарит HullSize.\n'
    '# shortcut: плиты-оболочка есть только у курьера; у типов с код-каютой\n'
    '# (Hauler/ContainerFreighter) герметичность держит палуба слоя Deck, а\n'
    '# наружная обшивка физически не ловит джетпак — до gerais HullSize-плит.\n',
    t, count=1,
)
assert "BuildHullShell" in t, "root block replacement failed"

# 3) неиспользуемые sub_resource (кроме BoxShape3D_hull/deck*/wall*)
for sid in ("hullport", "hullstbd", "hullfloor", "hullceil", "hullweb", "hullfore", "hullaft"):
    t = re.sub(r'\[sub_resource type="BoxShape3D" id="BoxShape3D_' + sid + r'"\]\nsize = Vector3\([^)]*\)\n\n', "", t)
    assert f'BoxShape3D_{sid}"' not in t, f"{sid} still referenced"

open(P, "w", encoding="utf-8").write(t)
print("Ship.tscn cleaned")
