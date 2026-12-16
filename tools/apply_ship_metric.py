#!/usr/bin/env python3
"""E6: привести scenes/ships/Ship.tscn к метрике корпуса/палубы курьера (B4).

Метрика — одна для модели, каталога и сцены; числа берём из
tools/blender_courier_build.py, приёмка — tools/glb_dump.py.

Корпус (B4-ответ): HullSize = 2.2 x 2.3 x 4.6 (HX 1.10, HY 1.15, HZ 2.30).
Коллизия корпуса — ровно один бокс HullSize (B4), но на СЛОЕ Ship (1), а не
палубном (256): иначе он входил бы в габарит жилой палубы (DeckCabin — AABB
палубных тел) и каюта курьера измерялась бы высотой всего корпуса.

Палуба каюты (плиты, слой Deck 256), локальные оси корпуса:
  DeckHull     2.2 x 0.1 x 4.6 в y=0        (обшивка-коробка: ботинки держат
                                             по внутренней грани днища -1.05)
  DeckInterior 2.0 x 0.1 x 1.45 в y=-1.00, z=+1.425   пол каюты: верх y=-0.95
  WallFore     2.0 x 1.95 x 0.1 в y=+0.025, z=+0.70   носовая переборка
  Ceiling      2.0 x 0.1 x 1.45 в y=+1.05, z=+1.425   потолок: низ y=+1.00
  Wall 0.1 x 1.95 x 0.725 по x=+-1.00, y=+0.025, z=+1.0625/+1.7875 (срез под
                                             шлюзы бортов)
Просвет каюты: -0.95 .. +1.00 = 1.95 м (B4: под капсулу 1.8 с запасом на
наклон 1.8*cos+0.6*sin).

Шлюзы (Airlock.tscn: пол local y=-0.05, ВЕРХ -0.00, потолок local y=+2.05):
ставим бокс на верху палубы — y_шлюза = -0.95, z = +-2.15; пол шлюза = пол
каюты, потолок шлюза +1.10 на 0.10 выше низа плиты потолка каюты (+1.00),
проём в стенке перекрывается.

Кресло (D2) = метка `Seat` модели: низ = верх пола +0.90 → y = -0.05, z=+0.55
(в габарите каюты, лицом в нос).

Использование: python tools/apply_ship_metric.py
"""
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TSCN = os.path.join(ROOT, "scenes", "Ship.tscn")

# Метрика (см. tools/blender_courier_build.py: HX/HY/HZ, FLOOR_Y, CEIL_Y...)
HX, HY, HZ = 1.10, 1.15, 2.30
FLOOR_Y = -HY + 0.15            # центр плиты пола каюты = -1.00
FLOOR_TOP = FLOOR_Y + 0.05      # верх пола = -0.95 (по нему ходят ботинками)
CEIL_Y = FLOOR_Y + 2.05         # центр плиты потолка = +1.05 (низ +1.00)
CAB_AFT = HZ - 0.15             # кормовая стенка каюты = +2.15
CAB_FORE = CAB_AFT - 1.45       # носовой торец каюты = +0.70
MIDZ = (CAB_FORE + CAB_AFT) * 0.5
WALL_X = 1.00
HAB_H = 2.05                    # habitableVolume.Y (плиты пол+потолок 0.1)

SUB = """[sub_resource type="BoxShape3D" id="BoxShape3D_hull"]
size = Vector3({2*sx}, {2*hy}, {2*hz})

[sub_resource type="BoxShape3D" id="BoxShape3D_deckhull"]
size = Vector3({2*sx}, 0.1, {2*hz})

[sub_resource type="BoxShape3D" id="BoxShape3D_deckint"]
size = Vector3({2*wx - t}, 0.1, {cab_len})

[sub_resource type="BoxShape3D" id="BoxShape3D_wallfa"]
size = Vector3({2*wx - t}, {hab_h - t}, {t})

[sub_resource type="BoxShape3D" id="BoxShape3D_wallfa_port"]
size = Vector3({2*wx - t}, {t}, {cab_len})

[sub_resource type="BoxShape3D" id="BoxShape3D_wallside"]
size = Vector3({t}, {hab_h - t}, {cab_len / 2})"""

DECKS = """[node name="Decks" type="Node3D" parent="." unique_id=1704235298]

[node name="DeckHull" type="StaticBody3D" parent="Decks" unique_id=1773675643]
collision_layer = 256
collision_mask = 0

[node name="Shape" type="CollisionShape3D" parent="Decks/DeckHull" unique_id=480775160]
shape = SubResource("BoxShape3D_deckhull")

[node name="DeckInterior" type="StaticBody3D" parent="Decks" unique_id=1546988731]
collision_layer = 256
collision_mask = 0

[node name="Shape" type="CollisionShape3D" parent="Decks/DeckInterior" unique_id=532775660]
{tr1}
shape = SubResource("BoxShape3D_deckint")

[node name="CabinWalls" type="Node3D" parent="Decks" unique_id=1574296157]

[node name="WallFore" type="StaticBody3D" parent="Decks/CabinWalls" unique_id=1816623106]
collision_layer = 256
collision_mask = 0

[node name="Shape" type="CollisionShape3D" parent="Decks/CabinWalls/WallFore" unique_id=693071719]
{trWallFore}
shape = SubResource("BoxShape3D_wallfa")

[node name="Ceiling" type="StaticBody3D" parent="Decks/CabinWalls" unique_id=1065572043]
collision_layer = 256
collision_mask = 0

[node name="Shape" type="CollisionShape3D" parent="Decks/CabinWalls/Ceiling" unique_id=1318849505]
{trCeil}
shape = SubResource("BoxShape3D_wallfa_port")

[node name="WallPortAft" type="StaticBody3D" parent="Decks/CabinWalls" unique_id=181997798]
collision_layer = 256
collision_mask = 0

[node name="Shape" type="CollisionShape3D" parent="Decks/CabinWalls/WallPortAft" unique_id=2102219006]
{trWpa}
shape = SubResource("BoxShape3D_wallside")

[node name="WallPortFore" type="StaticBody3D" parent="Decks/CabinWalls" unique_id=901661302]
collision_layer = 256
collision_mask = 0

[node name="Shape" type="CollisionShape3D" parent="Decks/CabinWalls/WallPortFore" unique_id=1723879801]
{trWpf}
shape = SubResource("BoxShape3D_wallside")

[node name="WallStbdAft" type="StaticBody3D" parent="Decks/CabinWalls" unique_id=1605669897]
collision_layer = 256
collision_mask = 0

[node name="Shape" type="CollisionShape3D" parent="Decks/CabinWalls/WallStbdAft" unique_id=1847617716]
{trWsa}
shape = SubResource("BoxShape3D_wallside")

[node name="WallStbdFore" type="StaticBody3D" parent="Decks/CabinWalls" unique_id=2137157809]
collision_layer = 256
collision_mask = 0

[node name="Shape" type="CollisionShape3D" parent="Decks/CabinWalls/WallStbdFore" unique_id=637157309]
{trWsf}
shape = SubResource("BoxShape3D_wallside")

# D4 (B4-метрика): шлюзы — на том же полу каюты (верх палубы y=-0.95), левый
# борт кормы (NetId 1) и зеркально правый (NetId 2). Пол инстанса
# Airlock.tscn имеет ВЕРХ на local y=0, поэтому y инстанса — верх палубы.
[node name="Airlock" parent="Decks" unique_id=219975767 instance=ExtResource("9_airlock")]
{trHatch}

[node name="AirlockR" parent="Decks" unique_id=1198437035 instance=ExtResource("9_airlock")]
{trHatchR}

[node name="HatchPoint" parent="Decks/AirlockR" index="6"]
NetId = 2
"""


def g(v):
    return ("%g" % round(v, 6))


def tr(x, y, z):
    return "transform = Transform3D(1, 0, 0, 0, 1, 0, 0, 0, 1, %s, %s, %s)" % (g(x), g(y), g(z))


def main():
    src = open(TSCN, encoding="utf-8", newline="").read()
    crlf = "\r\n" in src
    if crlf:
        src = src.replace("\r\n", "\n")

    t = 0.1
    cab_len = CAB_AFT - CAB_FORE

    sub = SUB.format(2 * 0 + 2 * HX, 2 * HY, 2 * HZ, 2 * WALL_X, t,
                     cab_len=g(cab_len), hab_h=g(HAB_H)).format_map(
        {"t": g(t)}) if False else SUB.format(
        **{"2*sx": g(2 * HX), "2*hy": g(2 * HY), "2*hz": g(2 * HZ),
           "2*wx - t": g(2 * WALL_X - t), "2*wx": g(2 * WALL_X),
           "cab_len": g(cab_len), "hab_h - 2*t": g(HAB_H - 2 * t), "hab_h - t": g(HAB_H - t),
           "t": g(t), "cab_len / 2": g(cab_len / 2)})

    decks = DECKS.format(
        tr1=tr(0, FLOOR_Y, MIDZ),
        trWallFore=tr(0, FLOOR_Y + t + (HAB_H - t) / 2, CAB_FORE),
        trCeil=tr(0, CEIL_Y, MIDZ),
        trWpa=tr(-WALL_X, FLOOR_Y + t + (HAB_H - t) / 2, CAB_AFT - cab_len / 4),
        trWpf=tr(-WALL_X, FLOOR_Y + t + (HAB_H - t) / 2, CAB_FORE + cab_len / 4),
        trWsa=tr(WALL_X, FLOOR_Y + t + (HAB_H - t) / 2, CAB_FORE + cab_len / 4),
        trWsf=tr(WALL_X, FLOOR_Y + t + (HAB_H - t) / 2, CAB_AFT - cab_len / 4),
        trHatch=tr(0, FLOOR_TOP, CAB_AFT),
        trHatchR="transform = Transform3D(-1, 0, 0, 0, 1, 0, 0, 0, -1, %s, %s, %s)"
                 % (g(0), g(FLOOR_TOP), g(-2.15)))

    # 1) блоки sub_resource: заменяем все шесть палубных коробок одним
    i = src.index('[sub_resource type="BoxShape3D" id="BoxShape3D_hull"]')
    j = src.index('[node name="Ship" type="RigidBody3D"')
    src = src[:i] + sub + "\n\n" + src[j:]

    # 2) коллайдер корпуса: слой Ship (не палубный) — каюта измеряется плитами
    i = src.index('[node name="CollisionShape3D" type="CollisionShape3D" parent="."')
    j = src.index('\n\n', i)
    src = src[:i] + ('[node name="CollisionShape3D" type="CollisionShape3D" parent="." '
                     'unique_id=166731488]\ncollision_layer = 1\ncollision_mask = 2\n'
                     'shape = SubResource("BoxShape3D_hull")') + src[j:]

    # 3) кресло = метка Seat модели (низ = верх пола + 0.90)
    i = src.index('[node name="Seat" parent="ShipHull/AttachPoints"')
    j = src.index('\n', src.index('transform = Transform3D(', i))
    seat_y = FLOOR_TOP + 0.90
    src = src[:i] + ('# D2 (метрика B4): кресло пилота — метка `Seat` модели courier.glb: '
                     'низ кресла — верх\n# пола каюты (y=-0.95) + 0.90, внутри габарита '
                     'каюты, лицом в нос (-Z).\n[node name="Seat" parent="ShipHull/'
                     'AttachPoints" unique_id=1342600605 instance=ExtResource("11_seat")]\n'
                     + tr(0, seat_y, 0.55)) + src[j:]

    # 4) палубный блок целиком (Decks/*)
    i = src.index('[node name="Decks" type="Node3D" parent="."')
    k = src.index('[node name="HatchPoint" parent="Decks/AirlockR" index="6"]')
    j = src.index('NetId = 2', k) + len('NetId = 2')
    src = src[:i] + decks + src[j:]

    # 5) панель управления: пульт каюты перед креслом, выше пола
    i = src.index('[node name="ControlPanel" parent="."')
    j = src.index('SeatPath')
    src = src[:i] + ('[node name="ControlPanel" parent="." unique_id=147663745 '
                     'instance=ExtResource("12_panelscene")]\n'
                     + tr(0, FLOOR_TOP + 1.30, 0.95) + '\n') + src[j:]

    if crlf:
        src = src.replace("\n", "\r\n")
# Страховка: парсер .tscn принимает строку '# ...' за свойство, если в ней есть
    # «слово = слово» (правая часть — буква). Комментарии с таким шаблоном ломают
    # сцену («Parse error» в строке за комментарием), поэтому проверяем вывод.
    risky = [n for n, line in enumerate(src.split("\n"), 1)
             if line.startswith("#") and re.search(r"\w\s*=\s*[A-Za-zА-Яа-я]", line)]
    if risky:
        sys.exit("comment lines parsed as properties (breaks .tscn): lines %s" % risky)
    # (проверка до записи: битую сцену не оставляем)
    open(TSCN, "w", encoding="utf-8", newline="").write(src)

    print("applied metric to scenes/ships/Ship.tscn")
    print("  HullSize  = %s %s %s" % (g(2 * HX), g(2 * HY), g(2 * HZ)))
    print("  floor top = %s  ceiling bottom = %s  clear = %s"
          % (g(FLOOR_TOP), g(CEIL_Y - 0.05), g(CEIL_Y - 0.05 - FLOOR_TOP)))
    print("  hatch     = y %s z +-%s" % (g(FLOOR_TOP), g(2.15)))
    print("  seat low  = %s" % g(seat_y))
    return 0


if __name__ == "__main__":
    sys.exit(main())
