"""Stage F2.6: сборка low-poly курьера + контейнера из parametr-ов ТЗ.

modeling_questions.md: A1-A5 (low-poly-эстетика, 5+1 материалов, facet,
1 фаска 0.03), B1-B9 (габарит 2.2 x 1.6 x 4.6, яхтенная компоновка:
груз низко в носу, кокпит сзади и выше, шасси - стойки в GLB, gearDrop
0.35), D1-D4 (каюта habitableVolume 2.0 x 1.4 x 1.45, шлюз левый борт
корма, ствол z=-(4.6/2-0.1)), E1-E6 (один GLB, пустоты-якоря вместо
кодовых позиций).

Запуск (headless, GLB в репозитории):
  blender -b --factory-startup -P tools/blender_courier_build.py
Либо в живой сессии MCP-for-Blender. Приёмка - tools/glb_dump.py.

Координаты: примитивы описаны в Godot-центре корпуса (X ширина, Y верх,
Z длина, нос = -Z, центр бокса = origin). В Blender это (x, z, y) -
нос уходит на -Y, то есть ровно та конвенция, что зафиксирована в B1 и
подтверждена пробным экспортом (Blender Y -> Godot Z).
"""
import math
import os
import bpy

ROOT = "F:/petprojects/SpaceCorporation/"
GLB_SHIP = ROOT + "assets/models/courier.glb"
GLB_CARGO = ROOT + "assets/models/cargo_container.glb"
BLEND_OUT = ROOT + "assets/blender/SC_Courier.blend"

TRI_BUDGET = 3000                      # A1
# B4 (ОТВЕТ, см. modeling_questions.md §7): HullSize.Y = 1.6 для 1.8-капсулы
# физически невозможен: генератор палубы (Ship.Decks.cs) берёт пол на
# -hy+0.15 (киль 0.10 под ним), потолок = floorY + HabitableVolume.Y (плита
# 0.1), и просвет = hab.Y - 0.1. Чтобы ходить capsules 1.8 (Player.tscn) с
# запасом на наклон (1.8*cos+0.6*sin), нужен просвет 1.95 => 2*hy = 2.30.
HX, HY, HZ = 1.10, 1.15, 2.30          # B4: HullSize 2.2 x 2.3 x 4.6
GEAR_DROP = 0.35                       # B6
CARGO_SIZE = (2.00, 1.40, 2.60)        # B2: Godot X,Y,Z
CARGO_C = (0.0, -0.25, -0.85)          # B3: НОЗ, стоит НА палубе (низ -0.95)
HAB = (2.00, 2.05, 1.45)               # D1: ответ B4/E6 (просвет 1.95)
FLOOR_Y = -HY + 0.15                   # центр плиты пола каюты (-1.00)
FLOOR_TOP = FLOOR_Y + 0.05             # ВЕРХ плиты (-0.95) - по нему ходят
CEIL_Y = FLOOR_Y + HAB[1]              # центр плиты потолка (1.05), низ 1.00
CAB_AFT = HZ - 0.15                    # D1: кормовая стенка каюты = 2.15
CAB_FORE = CAB_AFT - HAB[2]            # D1: носовой торец каюты = 0.70
MIDZ = (CAB_FORE + CAB_AFT) * 0.5      # центр каюты = 1.425
WALL_X = HAB[0] * 0.5                  # стенка каюты по c = +/-1.00 (0.95..1.05)

PAL = {  # A4: курьер - жёлтый акцент + светло-серый, яркий = полосы
    "M_hull":  (0.70, 0.72, 0.74, 1.0),
    "M_frame": (0.26, 0.28, 0.30, 1.0),
    "M_dark":  (0.055, 0.06, 0.065, 1.0),
    "M_glass": (0.03, 0.07, 0.10, 1.0),
    "M_warn":  (0.95, 0.80, 0.10, 1.0),
    "M_light": (1.00, 0.95, 0.80, 1.0),   # эмиссив (опциональный 6-й)
}

# ---------------------------------------------------------------- примитивы
def box_g(cx, cy, cz, sx, sy, sz):
    """Куб в Godot-метрике (X вправо, Y вверх, Z в длину, нос = -Z)."""
    hx2, hy2, hz2 = sx / 2, sy / 2, sz / 2
    v = [(cx - hx2, cy - hy2, cz - hz2), (cx + hx2, cy - hy2, cz - hz2),
         (cx + hx2, cy + hy2, cz - hz2), (cx - hx2, cy + hy2, cz - hz2),
         (cx - hx2, cy - hy2, cz + hz2), (cx + hx2, cy - hy2, cz + hz2),
         (cx + hx2, cy + hy2, cz + hz2), (cx - hx2, cy + hy2, cz + hz2)]
    f = [(0, 3, 2, 1), (4, 5, 6, 7), (0, 1, 5, 4),
         (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)]
    return v, f


# B4/E6: габарит модели обязан вписаться в HullSize 2.2 x 1.6 x 4.6
# (боковые дюза/баки/стекло - по E6 "до +/-0.25"), потому что коллизия
# корабля - ОДИН бокс HullSize и захват CaptureTuning считает по нему.
CLIP = (-HX, HX, -HY, HY, -HZ, HZ)
CLIP_ON = os.environ.get("COURIER_NOCLIP") != "1"


def clip_part(vv, ff):
    """Срезает примитив прямоугольником габарита (в Godot-метрике)."""
    x0, x1, y0, y1, z0, z1 = CLIP
    out, cut = [], []
    for face in ff:
        pts = [vv[i] for i in face]
        # Sutherland-Hodgman по 6 плоскостям
        for axis, lo, hi in ((0, x0, x1), (1, y0, y1), (2, z0, z1)):
            if not pts:
                break
            prev = pts[-1]
            pin = lo <= prev[axis] <= hi
            nxt = []
            for p in pts:
                fin = lo <= p[axis] <= hi
                if fin:
                    if not pin:
                        # вход снаружи->внутри: плоскость по prev
                        t = (lo if prev[axis] < lo else hi)
                        k = (t - prev[axis]) / (p[axis] - prev[axis])
                        nxt.append(tuple(prev[i] + (p[i] - prev[i]) * k
                                         for i in range(3)))
                    nxt.append(p)
                elif pin:
                    # выход внутри->снаружи: плоскость по p
                    t = (lo if p[axis] < lo else hi)
                    k = (t - prev[axis]) / (p[axis] - prev[axis])
                    nxt.append(tuple(prev[i] + (p[i] - prev[i]) * k
                                     for i in range(3)))
                prev, pin = p, fin
            pts = nxt
        if len(pts) >= 3:
            b = len(out)
            out += pts
            cut.append(tuple(b + i for i in range(len(pts))))
    return out, cut


def merge(parts):
    """parts: [(verts, faces, mat), ...] -> один меш с per-face материалами."""
    v, f, m = [], [], []
    for (vv, ff, mm) in parts:
        if CLIP_ON:
            vv, ff = clip_part(vv, ff)
        b = len(v)
        v += list(vv)
        f += [tuple(i + b for i in face) for face in ff]
        m += [mm] * len(ff)
    return v, f, m


def prism_x(x0, x1, prof):
    """Призма вдоль X: профиль (y,z) замкнутый - бобышка/бак/крьенка."""
    v, f = [], []
    for x in (x0, x1):
        v += [(x, y, z) for (y, z) in prof]
    n = len(prof)
    for i in range(n):
        j = (i + 1) % n
        f.append((i, j, n + j, n + i))
    f.append(tuple(range(n))[::-1])
    f.append(tuple(range(n, 2 * n)))
    return v, f


def prism_y(y0, y1, prof):
    """Призма вдоль Y (стойки шасси)."""
    v, f = [], []
    for y in (y0, y1):
        v += [(x, y, z) for (x, z) in prof]
    n = len(prof)
    for i in range(n):
        j = (i + 1) % n
        f.append((i, j, n + j, n + i))
    f.append(tuple(range(n))[::-1])
    f.append(tuple(range(n, 2 * n)))
    return v, f


def prism_z(z0, z1, prof):
    """Призма вдоль Z (баки): профиль (x,y) замкнутый."""
    v, f = [], []
    for z in (z0, z1):
        v += [(x, y, z) for (x, y) in prof]
    n = len(prof)
    for i in range(n):
        j = (i + 1) % n
        f.append((i, j, n + j, n + i))
    f.append(tuple(range(n))[::-1])
    f.append(tuple(range(n, 2 * n)))
    return v, f


def cone_y(cx, cz, y0, y1, r0, r1, sides=6):
    """Конус вдоль Y (сопла RCS, 6 граней)."""
    v, f = [], []
    for i in range(sides):
        a = 2 * math.pi * i / sides
        v.append((cx + r0 * math.cos(a), y0, cz + r0 * math.sin(a)))
        v.append((cx + r1 * math.cos(a), y1, cz + r1 * math.sin(a)))
    for i in range(sides):
        j = (i + 1) % sides
        f.append((2 * i, 2 * j, 2 * j + 1, 2 * i + 1))
    f.append(tuple(2 * i for i in range(sides))[::-1])
    if r1 > 1e-4:
        f.append(tuple(2 * i + 1 for i in range(sides)))
    return v, f


def loft_z(stations, prof):
    """Loft сечениями (z, масштаб) по замкнутому профилю (x,y) - «лодка».

    Ни один станций не повторяет другой: Loft-грань не должно быть
    вырожденной, иначе нормаль не считается. Нормали afterwards
    пересчитываются наружу через bmesh - порядок обхода не важен.
    """
    v, f = [], []
    for (z, s) in stations:
        v += [(px * s, py * s, z) for (px, py) in prof]
    n = len(prof)
    for k in range(len(stations) - 1):
        a = k * n
        b = (k + 1) * n
        for i in range(n):
            j = (i + 1) % n
            f.append((a + i, a + j, b + j, b + i))
    f.append(tuple(range(n)))                 # корма
    f.append(tuple(range((len(stations) - 1) * n,
                         (len(stations) - 1) * n + n))[::-1])   # нос
    return v, f


def cone_between(p0, p1, r0, r1, sides=6):
    """Конус/цилиндр между двумя точками Godot-метрики (сопла RCS)."""
    import mathutils
    a = mathutils.Vector(p0)
    b = mathutils.Vector(p1)
    axis = b - a
    if axis.length < 1e-6:
        return [], []
    axis.normalize()
    # базис перпендикулярный оси
    up = mathutils.Vector((0, 0, 1)) if abs(axis.z) < 0.9 else mathutils.Vector((1, 0, 0))
    u = axis.cross(up).normalized()
    w = axis.cross(u).normalized()
    v, f = [], []
    for t, r in ((a, r0), (b, r1)):
        for i in range(sides):
            ang = 2 * math.pi * i / sides
            v.append(tuple(t + u * (r * math.cos(ang)) + w * (r * math.sin(ang))))
    for i in range(sides):
        j = (i + 1) % sides
        f.append((i, j, sides + j, sides + i))
    f.append(tuple(range(sides)))
    if r1 > 1e-4:
        f.append(tuple(range(sides, 2 * sides))[::-1])
    return v, f


# ============================================================== геометрия
# Примитивы описаны в Godot-метрике корпуса (X ширина, Y верх, Z длина,
# нос = -Z, центр HullSize = origin). Ниже они становятся мешами.
parts = []                       # [(verts, faces, material), ...]


def add(vf, m):
    parts.append((vf[0], vf[1], m))


# --- корпус: loft-"лодка" сечениями вдоль Z (B3: яхтенная компоновка).
# Нижние грани профиля 30-46 deg - проходимы магнитным ботинком (SuitModel
# шаг 15 принимает до 60 deg), борта вертикальны, носовой/кормовой завал
# ~80 deg - по ним ступать нельзя.
#
# C3/E6: kernel of the answer - the hull is the ONLY volume. Ship collision
# is one box = HullSize 2.15 x 1.60 x 4.60 (B4/E6), and the code-generated
# cabin of the courier (D1) must fit inside it. Ship.Decks builds that cabin
# as: floorY = -HullSize.Y/2 + 0.15 = -0.65, ceilY = floorY + hab.Y,
# halfW = min(hab.X/2, HullSize.X/2 - 0.05), cabinAft = HullSize.Z/2 - 0.15
# = 2.15, cabinFore = cabinAft - hab.Z. So the cabin ceiling is NOT above the
# hull roof: hab.Y = 1.40 (floor -0.65, ceiling 0.75, roof 0.80) and hab.X =
# 2.0 fits the 1.075 side walls. There is no separate "cabin hump": a 1.4 m
# cargo slot plus a 1.4 m cockpit would need 2.8 m of a 1.6 m hull. That IS
# the answer to B4: ONE deck level, cargo stands ON the deck, the cockpit
# sits above the same deck inside the same cabin.
# Высота борта (py1) на 50 мм выше потолка каюты (низ плиты потолка 1.00):
# 30 мм плиты + 20 мм запаса. Киль (py0) = -1.05: 100 мм плиты пола, 100 мм
# «киля» под ним — по ним магнитный ботинок не ходит (скос 60 deg).
PROF = [(-(HX - 0.004), -0.35), (-(HX - 0.004), 0.70), (-0.55, HY), (0.55, HY),
        (HX - 0.004, 0.70), (HX - 0.004, -0.35), (0.60, -HY), (-0.60, -HY)]
STATIONS = [(HZ, 0.88), (HZ - 0.30, 1.00), (0.30, 1.00),
            (-1.30, 0.98), (-HZ + 0.25, 0.80), (-HZ, 0.55)]
add(loft_z(STATIONS, PROF), "M_hull")

# --- cockpit glazing (B3): 40 mm glass skins on the fore and side faces of
# the cabin box, i.e. where the pilot looks out.
CAB_Z0, CAB_Z1 = CAB_FORE, CAB_AFT       # габарит каюты = habitableVolume.Z
CAB_C = (0.0, 0.05, (CAB_Z0 + CAB_Z1) * 0.5)
CAB_S = (2.04, 1.50, CAB_Z1 - CAB_Z0 + 0.10)
cx, cy, cz = CAB_C
sx, sy, sz = CAB_S
# стекло-фонарь кокпита: накладки 0.04 на 3 борта каюты (B3: пилот в корме,
# смотрит в нос - передняя грань каюты полностью светопрозрачная зона, плюс
# боковые стёкла по бортам рубки)
add(box_g(cx, cy, cz - sz / 2 - 0.02, sx - 0.10, sy - 0.10, 0.04), "M_glass")
add(box_g(cx - sx / 2 - 0.02, cy, cz, 0.04, sy - 0.10, sz * 0.45), "M_glass")
add(box_g(cx + sx / 2 + 0.02, cy, cz, 0.04, sy - 0.10, sz * 0.45), "M_glass")

# --- жёлтые полосы спец-техники (A4) вдоль бортов + эмиссивные фары
add(box_g(-(HX - 0.02), 0.10, -0.70, 0.04, 0.50, 2.50), "M_warn")
add(box_g(HX - 0.02, 0.10, -0.70, 0.04, 0.50, 2.50), "M_warn")
add(box_g(-0.86, 0.30, -HZ + 0.06, 0.16, 0.14, 0.06), "M_light")
add(box_g(0.86, 0.30, -HZ + 0.06, 0.16, 0.14, 0.06), "M_light")

# --- грузовая рамка слота (B3: контейнер 2.0 x 1.4 x 2.6 низко в носу).
# Лонжероны по бортам + поперечины торцов; сам контейнер - отдельный GLB.
gx, gy, gz = (s * 0.5 for s in CARGO_SIZE)
for side in (-1, 1):
    add(box_g(side * (gx + 0.05), CARGO_C[1] - gy - 0.06, CARGO_C[2],
              0.10, 0.12, gz * 2 + 0.20), "M_frame")
    add(box_g(side * (gx + 0.05), CARGO_C[1] + gy + 0.06, CARGO_C[2],
              0.10, 0.12, gz * 2 + 0.20), "M_frame")
for zc in (CARGO_C[2] - gz - 0.06, CARGO_C[2] + gz + 0.06):
    add(box_g(0, CARGO_C[1] - gy - 0.06, zc, gx * 2 + 0.20, 0.12, 0.12),
        "M_frame")
    add(box_g(0, CARGO_C[1] + gy + 0.06, zc, gx * 2 + 0.20, 0.12, 0.12),
        "M_frame")


# ============================================================== сборка
# (loft-корпус, каюта и полосы уже в parts - см. выше)


# --- RCS: 8 сопел Mk1 (6 граней) со скобами, корма + нос (D4/B5: дюзы
# торчат из борта/кормы, сопло смотрит в сторону, противоположную тяге).
# Боковые уходят в стороны (тяга к оси), торцевые - вдоль Z.
R = 0.075                                        # диаметр дюз Mk1 ~0.15
NOZZLE = ((-HX, 0.35, -1, 0), (HX, 0.35, 1, 0),      # борт у грузовой рамки
          (-HX, 2.05, -1, 0), (HX, 2.05, 1, 0),      # борт у кокпита (выше люка)
          (-0.75, HZ - 0.09, 0, 1), (0.75, HZ - 0.09, 0, 1),      # корма
          (-0.75, -HZ + 0.09, 0, -1), (0.75, -HZ + 0.09, 0, -1))  # нос
for (px, pz, dx, dz) in NOZZLE:
    py = 0.45 if dx else 0.05        # боковые выше линии шлюза (люк 0.1..1.7)
    # сопло: узкое основание в корпусе, раструб наружу (тянет к центру)
    p0 = (px, py, pz)
    p1 = (px + dx * (0.07 if dx else 0.0), py,
          pz + dz * (0.10 if dz else 0.0))   # кончик ровно в габарите
    add(cone_between(p0, p1, R * 0.6, R), "M_dark")
    # скоба-крепление у основания
    b = (px + dx * 0.05, py, pz + dz * 0.02)
    add(box_g(b[0], b[1], b[2], 0.05 + abs(dx) * 0.06, 0.13,
              0.11 + abs(dz) * 0.04), "M_frame")


# --- баки-цилиндры по бортам в корме (B5: навесное оборудование) +
# буферы-шкивы вдоль шасси + рейлинг каюты
TANK_PROF = [(math.cos(2 * math.pi * i / 8) * 0.17,
              math.sin(2 * math.pi * i / 8) * 0.17) for i in range(8)]
for side in (-1, 1):                                 # баки реактивной массы
    add(prism_z(2.22, HZ - 0.06, [(side * 0.85 + y, -0.45 + z)
                for (y, z) in TANK_PROF]), "M_frame")
    # 2 канистры балласта (B3: техотсек под кокпитом) - срезанные углы
    for bz in (1.85, 2.14):
        add(box_g(side * 0.42, -0.62, bz, 0.30, 0.36, 0.28), "M_dark")

# буферы: 6 cylinders along the belly rail, 6-sided
for bx in (-0.88, 0.88):        # на скосе днища, за габарит не выходят
    for bz in (-1.20, 0.00, 1.20):
        add(cone_between((bx, -0.55, bz - 0.18), (bx, -0.55, bz + 0.18),
                         0.10, 0.10), "M_dark")

# шасси B6: три стойки (носовая + две основные), опора = -HY - GEAR_DROP
GEAR = ((0.0, -1.55), (-0.80, 1.45), (0.80, 1.45))
for (gx_, gz_) in GEAR:
    add(box_g(gx_, -HY - GEAR_DROP * 0.5 + 0.02, gz_, 0.12, GEAR_DROP - 0.02,
              0.12), "M_frame")
    # B6: низ стопы ровно на -HY - GEAR_DROP (-1.15) - правило для замерщика
    add(box_g(gx_, -HY - GEAR_DROP + 0.04, gz_, 0.26, 0.08, 0.26), "M_dark")

# рейлинг каюты вдоль левого борта (A2: facet-эстетика, 6 стоек + 2 нити)
RAIL_Z = (MIDZ - 0.60, MIDZ, MIDZ + 0.60)
for rz in RAIL_Z:
    add(box_g(-0.95, -0.02 + 0.30, rz, 0.04, 0.30, 0.04), "M_frame")
for z0, z1 in ((MIDZ - 0.62, MIDZ + 0.62),):
    for ry in (0.20, 0.42):
        add(cone_between((-0.95, ry, z0), (-0.95, ry, z1), 0.02, 0.02),
            "M_frame")


# --- груз: юнит-контейнер (B2: отдельный GLB) - гофрированные борта
# (поперечные рёбра facet'ом) + шеврон M_warn на носовой торце
def cargo_box():
    """Контейнер CARGO_SIZE с рёбрами жёсткости; в Godot-метрике."""
    v, f = box_g(*CARGO_C, *CARGO_SIZE)
    mats = ["M_frame"] * 6
    gx2, gy2, gz2 = (s * 0.5 for s in CARGO_SIZE)
    rib_v, rib_f, rib_m = [], [], []
    for k in range(1, 5):                       # 4 ребра вдоль Z на бортах
        z = CARGO_C[2] - gz2 + CARGO_SIZE[2] * k / 5
        for side in (-1, 1):
            b = len(rib_v)
            rib_v += [(side * (gx2 + 0.015), CARGO_C[1] - gy2 + 0.06, z - 0.05),
                      (side * (gx2 + 0.015), CARGO_C[1] + gy2 - 0.06, z - 0.05),
                      (side * (gx2 + 0.015), CARGO_C[1] + gy2 - 0.06, z + 0.05),
                      (side * (gx2 + 0.015), CARGO_C[1] - gy2 + 0.06, z + 0.05)]
            rib_f.append((b, b + 1, b + 2, b + 3))
            rib_m.append("M_dark")
    return (v + rib_v, f + rib_f, mats + rib_m)




# ============================================================== выход
# Godot-метрика (X ширина, Y верх, Z длина, нос = -Z) -> Blender
# (x, y, z)_b = (X_g, -Z_g, Y_g): нос Godot -Z становится Blender -Y,
# что glTF-импорт Godot (Y -> -Z) возвращает как Godot -Z. Конвенция B1,
# подтверждена пробным экспортом (probe: Blender +Y -> Godot +Z).
def swap(p):
    x, y, z = p
    return (x, -z, y)


def build_mesh(name, vv, ff, mm):
    """Один меш,Godot-координаты -> Blender; per-face материалы слотами PAL."""
    mesh = bpy.data.meshes.new(name)
    mesh.from_pydata([swap(p) for p in vv], [], [tuple(f) for f in ff])
    mesh.validate()
    for m in MATS:
        mesh.materials.append(MATS[m])
    if len(mm) != len(ff):
        mm = ["M_hull"] * len(ff)
    for poly, mname in zip(mesh.polygons, mm):
        poly.material_index = MATS.index(mname) if isinstance(MATS, list) \
            else list(PAL).index(mname)
    for p in mesh.polygons:
        p.use_smooth = False                     # A2: facet по умолчанию
    return mesh


# --- материалы (A3: 5 flat + эмиссивный 6-й, без текстур и атласа)
MATS = {}
for name, rgba in PAL.items():
    mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    bsdf = mat.node_tree.nodes.get("Principled BSDF")
    bsdf.inputs["Base Color"].default_value = rgba
    bsdf.inputs["Roughness"].default_value = 0.85
    bsdf.inputs["Metallic"].default_value = 0.1
    if name == "M_glass":                        # тонированное стекло кокпита
        bsdf.inputs["Roughness"].default_value = 0.15
        bsdf.inputs["Metallic"].default_value = 0.6
        bsdf.inputs["Alpha"].default_value = 0.45
        try:
            mat.blend_method = "BLEND"
        except TypeError:                        # EEVEE Next в 4.x/5.x
            mat.blend_method = "HASHED"
    if name == "M_light":                        # опциональный эмиссив (фары)
        bsdf.inputs["Emission Color"].default_value = rgba
        bsdf.inputs["Emission Strength"].default_value = 4.0
    MATS[name] = mat


def new_coll(name):
    c = bpy.data.collections.new(name)
    bpy.context.scene.collection.children.link(c)
    return c


def make_obj(name, mesh, coll):
    o = bpy.data.objects.new(name, mesh)
    coll.objects.link(o)
    return o


# --- чистка старой сборки (скрипт идемпотентен и в живой сессии MCP)
for cname in ("SC_Courier", "SC_Cargo"):
    c = bpy.data.collections.get(cname)
    if c:
        bpy.data.collections.remove(c)
coll_ship = new_coll("SC_Courier")
coll_cargo = new_coll("SC_Cargo")

vv, ff, mm = merge(parts)
if os.environ.get("COURIER_DEBUG"):
    for k, nm in enumerate("XYZ"):
        print("merged G-%s: %+.3f .. %+.3f" % (nm, min(p[k] for p in vv),
                                               max(p[k] for p in vv)))
    print("CLIP_ON =", CLIP_ON, " parts =", len(parts))
ship_mesh = build_mesh("SC_Courier", vv, ff, mm)
ship_obj = make_obj("SC_Courier", ship_mesh, coll_ship)

cvv, cff, cmm = cargo_box()
cargo_mesh = build_mesh("SC_CargoContainer", cvv, cff, cmm)
cargo_obj = make_obj("SC_CargoContainer", cargo_mesh, coll_cargo)


# --- метки-якоря (E5: пустоты вместо кодовых позиций; NetId не трогаем)
def empty_at(name, coll, godot_xyz):
    e = bpy.data.objects.new(name, None)
    e.location = swap(godot_xyz)
    coll.objects.link(e)
    return e


# D2: кресло пилота в кокпите (центр habitableVolume, пол Y=-0.60, стой
# capsule-центр над полом 0.95); D4: шлюз №1 левый борт кормы, №2 зеркало.
HATCH_L = (0.0, FLOOR_TOP, 2.15)       # Decks/Airlock (NetId 1) = сцена
HATCH_R = (0.0, FLOOR_TOP, -2.15)      # Decks/AirlockR (NetId 2) = сцена
SEAT_POS = (0.0, FLOOR_TOP + 0.90, 0.55)   # кокпит (внутри каюты), лицом в нос
empty_at("Seat", coll_ship, SEAT_POS)
empty_at("AirlockL", coll_ship, HATCH_L)
empty_at("AirlockR", coll_ship, HATCH_R)


# ============================================================== отчёт/экспорт
def tri_count(obj):
    obj.data.calc_loop_triangles()
    return len(obj.data.loop_triangles)


def bbox_godot(obj):
    # Blender (x, -Z_g, Y_g) -> Godot (X, Y_вверх, Z_длина)
    xs = [v.co for v in obj.data.vertices]   # bound_box устаревает после clip
    
    lo = [min(p[i] for p in xs) for i in range(3)]
    hi = [max(p[i] for p in xs) for i in range(3)]
    sx, sy, sz = hi[0] - lo[0], hi[2] - lo[2], hi[1] - lo[1]
    return ((lo[0] + hi[0]) * 0.5, (lo[2] + hi[2]) * 0.5,
            -(lo[1] + hi[1]) * 0.5), (sx, sy, sz)


def select_only(objs):
    # В фоне ops.object.select_all без UI-контекста падает - снимаем
    # выделение вручную.
    keep = set(id(o) for o in objs)
    for o in bpy.data.objects:
        o.select_set(id(o) in keep)
    bpy.context.view_layer.objects.active = objs[0]


# замер по частям (для приёмки B4/B6): COURIER_DEBUG=1 blender ...
if os.environ.get("COURIER_DEBUG"):
    for i, (vv, ff, mm) in enumerate(parts):
        lo0 = [min(p[k] for p in vv) for k in range(3)]
        hi0 = [max(p[k] for p in vv) for k in range(3)]
        print("part %2d %-9s nv%3d  raw x %+.3f..%+.3f y %+.3f..%+.3f z %+.3f..%+.3f"
              % (i, mm, len(vv), lo0[0], hi0[0], lo0[1], hi0[1], lo0[2], hi0[2]))
        cv, cf = clip_part(vv, ff)
        if not cf:
            continue
        lo = [min(p[k] for p in cv) for k in range(3)]
        hi = [max(p[k] for p in cv) for k in range(3)]
        if max(abs(lo[0]), hi[0]) > HX + 1e-4 or hi[1] > HY + 1e-4                 or -lo[1] > HY + 1e-4 or hi[2] > HZ + 1e-4 or -lo[2] > HZ + 1e-4:
            print("LEAK part %2d %-8s x %+.3f..%+.3f y %+.3f..%+.3f z %+.3f..%+.3f"
                  % (i, mm[0], lo[0], hi[0], lo[1], hi[1], lo[2], hi[2]))

tris = tri_count(ship_obj)
print("courier tri count      :", tris, "/ budget", TRI_BUDGET)
print("courier bbox (Godot)   :", bbox_godot(ship_obj))
print("cargo  tri count       :", tri_count(cargo_obj))
print("cargo  bbox (Godot)    :", bbox_godot(cargo_obj))
print("materials              :", [m.name for m in ship_obj.data.materials])
print("labels                 :", [o.name for o in coll_ship.objects
                                   if o.type == "EMPTY"])
if tris > TRI_BUDGET:
    raise SystemExit("TRI BUDGET EXCEEDED: %d > %d" % (tris, TRI_BUDGET))

# центр масс по вершинам ~ центр габарита (B4: центр масс = центр модели)
vs = [v.co for v in ship_obj.data.vertices]
print("courier vert centroid  : (%.3f, %.3f, %.3f)" % (
    sum(c.x for c in vs) / len(vs), sum(c.y for c in vs) / len(vs),
    sum(c.z for c in vs) / len(vs)))

bpy.ops.wm.save_as_mainfile(filepath=BLEND_OUT)

select_only([o for o in coll_ship.objects])
bpy.ops.export_scene.gltf(filepath=GLB_SHIP, export_format="GLB",
                          use_selection=True, export_yup=True,
                          export_apply=True, export_extras=True,
                          export_materials="EXPORT")
select_only([cargo_obj])
bpy.ops.export_scene.gltf(filepath=GLB_CARGO, export_format="GLB",
                          use_selection=True, export_yup=True,
                          export_apply=True, export_extras=True,
                          export_materials="EXPORT")
print("exported:\n  " + GLB_SHIP + "\n  " + GLB_CARGO + "\n  " + BLEND_OUT)

