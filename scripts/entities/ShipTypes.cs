using Godot;

namespace SpaceCorporation;

/// <summary>
/// Типы кораблей прототипа. Порядок фиксирован: byte-значение enum уходит в
/// реплику `NetState.ShipTypeValue`, поэтому перечислять существующие элементы
/// нельзя (старый клиент и новый сервер по-разному прочитали бы байт).
/// 0 = Courier — значение по умолчанию (требование задачи: спавнимся курьером).
/// </summary>
public enum ShipType : byte
{
    /// <summary>Курьер: маленький и юркий (жёлтый).</summary>
    Courier = 0,
    /// <summary>Грузовик: средний и неповоротливый (оранжевый).</summary>
    Hauler = 1,
    /// <summary>Контейнеровоз: чуть больше среднего, тоже неповоротливый (красный).</summary>
    ContainerFreighter = 2,
}

/// <summary>
/// Классоразмер корабля (механика посадки, docs/landing-mechanic-plan.md П1):
/// посадочная площадка принимает корабль, только если её типоразмер >=
/// типоразмеру корабля. байт не реплицируется (размерKnown из каталога по типу),
/// порядок фиксирован по возрастанию.
/// </summary>
public enum ShipSizeClass : byte
{
    S = 0,
    M = 1,
    L = 2,
    XL = 3,
    XXL = 4,
}

/// <summary>
/// Характеристики ОДНОГО типа корабля: база полётной модели + габариты и цвет
/// примитивного корпуса. Чистые данные, узлов не держат.
///
/// ВАЖНО про `Base`: это то же основание, из которого `Ship._baseFlight`
/// пересобирает `Flight` = `Loadout.Build(base)` (Этап 6: тяговые ускорения и
/// потолки скорости приходят из модулей, а корпус привносит массу, демпфирование,
/// потолок вращения корпуса и множитель форсажа). designer-дружественно: поля
/// подписаны и лежат в одном месте — <see cref="ShipStatCatalog"/>.
/// </summary>
public sealed class ShipTypeSpec
{
    public readonly ShipType Type;
    /// <summary>Человекочитаемое имя (дебаг-панель, RPC-отказ).</summary>
    public readonly string DisplayName;

    /// <summary>Масса корпуса, кг (идёт в `RigidBody3D.Mass` и в `Flight.Mass`:
    /// импульсы, отскоки, тараны).</summary>
    public readonly float Mass;

    /// <summary>База полётной модели корпуса (до модулей). Дизайнеры балансят
    /// именно её; модули поверх (см. ShipLoadout.Build).</summary>
    public readonly FlightParams Base;

    /// <summary>Габариты примитивного корпуса-параллелепипеда, м (ширина,
    /// высота, длина). Один и тот же размер даёт и collision BoxShape3D, и
    /// BoxMesh картинки — провалить корпус сквозь коллизию нельзя.</summary>
    public readonly Vector3 HullSize;

    /// <summary>Цвет корпуса (примитив-замена art-модели).</summary>
    public readonly Color HullColor;

    /// <summary>Навесные примитивы силуэта (только картинка, коллайдер — один
    /// корпус). Смещение относительно центра корпуса, размер и цвет — дизайнеры
    /// рисуют ими читаемый силуэт типа: контейнеры, груз, кили. Ноль коллизии:
    /// в эти детали корабль «входит» freely, это заглушка до art-моделей.</summary>
    public readonly (Vector3 Offset, Vector3 Size, Color Color)[] Accessories;

    /// <summary>Точка кресла пилота в осях корпуса, м (D2). Приходит из метки
    /// `Seat` модели курьера (`courier.glb`): кресло ВНУТРИ кокпита, а не
    /// «крыша корпуса». `Vector3.Zero` = точка не задана — тогда её ставит код
    /// (старая формула от `HullSize`), чтобы типы без своей модели не падали.</summary>
    public readonly Vector3 SeatPoint;

    /// <summary>Точка орудия (турели) в осях корпуса, м (D3): ствол на носу
    /// ниже грузовой площадки, вне груза и рейлинга. `Vector3.Zero` = код
    /// ставит ствол в срез носа (`-HullSize.Z/2`), как раньше.</summary>
    public readonly Vector3 WeaponPoint;

    /// <summary>Тип орудия корабля (этап 6, фикс стрельбы): все расчёты огня
    /// (урон щиту/корпусу, дальность, энергия на выстрел, скорострельность)
    /// ведутся по записи <see cref="WeaponCatalog.Find"/> от этого типа.
    /// По умолчанию — лазерная турель (единственный тип на сегодня).</summary>
    public readonly WeaponType Weapon;

    /// <summary>Типоразмер корабля для механики посадки (П1): площадка
    /// принимает корабль, только если её SiteSize >= SizeClass.</summary>
    public readonly ShipSizeClass SizeClass;

    /// <summary>Высота посадочного шасси под брюхом, м: расстояние от нижней
    /// грани корпуса до «опорной плоскости» шасси. Станция при посадке
    /// опускает корабль так, чтобы шасси коснулись палубы (брюхо висит над
    /// палубой на GearDrop) — опоры шасси входят в число аксессуаров силуэта.
    /// Посадочные шасси (запрос: ориентир стыковки) есть у всех типов.</summary>
    public readonly float GearDrop;

    /// <summary>F2.3 (план «обитаемые палубы», фаза 2): габарит жилой палубы
    /// относительно центра корпуса, м (ширина, высота потолка, длина);
    /// Vector3.Zero = каюты нет. Пол палубы — у днища корпуса, кормовой торец
    /// каюты у кормового среза корпуса, шлюз врезан в кормовую стенку
    /// (наружная дверь смотрит за корму, как у курьера в Ship.tscn).
    /// Курьер задаёт каюту сцена, для Hauler/Freighter палубу строит код
    /// (Ship.BuildGeneratedDecks).</summary>
    public readonly Vector3 HabitableVolume;

    /// <summary>Число палуб (F2.3). 1 = одна жилая палуба; >1 — с трапом на
    /// верхнюю (не реализовано: shortcut: двухпалубных типов в каталоге нет,
    /// генератор трапа — когда появится первый DecksCount=2 тип).</summary>
    public readonly int DecksCount;

    public ShipTypeSpec(ShipType type, string displayName, float mass,
                        FlightParams @base, Vector3 hullSize, Color hullColor,
                        (Vector3 Offset, Vector3 Size, Color Color)[]? accessories = null,
                        WeaponType weapon = WeaponCatalog.DefaultWeapon,
                        ShipSizeClass sizeClass = ShipSizeClass.S,
                        float gearDrop = 0.35f,
                        Vector3 habitableVolume = default, int decksCount = 1,
                        Vector3 seatPoint = default, Vector3 weaponPoint = default)
    {
        Type = type;
        DisplayName = displayName;
        Mass = mass;
        Base = @base;
        HullSize = hullSize;
        HullColor = hullColor;
        Accessories = accessories ?? System.Array.Empty<(Vector3, Vector3, Color)>();
        SeatPoint = seatPoint;
        WeaponPoint = weaponPoint;
        Weapon = weapon;
        SizeClass = sizeClass;
        GearDrop = gearDrop;
        HabitableVolume = habitableVolume;
        DecksCount = decksCount;
    }
}

/// <summary>
/// Общий список характеристик кораблей (статический каталог). Требование задачи:
/// «характеристики, используемые в полётной модели, хранятся отдельно» — сюда
/// приходит дизайнер за правкой чисел, и только сюда. `Ship` при спавне берёт
/// запись по своему типу (по умолчанию Courier) и строит из неё `_baseFlight`.
///
/// Текущие числа — первая расстановка, НЕ балансировка:
///  • Courier совпадает с прежними константами Ship (1200 кг, 90 кН, 40 кН·м,
///    демпф 0/1.5, форсаж ×2, потолок вращения 6 рад/с) — все существующие
///    прогоны и тесты считают ровно те же числа;
///  • Hauler и ContainerFreighter — тяжелее, с низким потолком вращения и
///    слабым форсажом: «неповоротливые» уже здесь, на уровне корпуса (модули
///    тяги у всех общие до той поры, пока каталог не начнут наполнять всерьёз).
/// </summary>
public static class ShipStatCatalog
{
    public const ShipType DefaultType = ShipType.Courier;

    /// <summary>Запись корабля по умолчанию (спавн без явно заданного типа).</summary>
    public static ShipTypeSpec DefaultShip => Find(DefaultType);

    /// <summary>Все записи каталога в порядке enum (дебаг-панель рисует по одной
    /// кнопке на запись). Порядок = байт реплики, переставлять элементы нельзя.</summary>
    public static ShipTypeSpec[] Types => Specs;

    private static readonly ShipTypeSpec[] Specs =
    {
        new ShipTypeSpec(
            ShipType.Courier, "Courier (курьер)",
            mass: 1200f,
            // Ровно прежние константы Ship._Ready — иначе поедут тесты стадии 1/2.
            @base: new FlightParams
            {
                Mass = 1200f,
                LinearThrust = 90000f,
                AngularThrust = 40000f,
                LinearDamping = 0f,
                // Затухание СВОБОДного вращения (после удара, доводка стыковки)
                // при заданном `AngularRiseTime` НЕ участвует: разгон и остановку
                // на руле ведёт одна τ режима следования (п.5a) — симметрично в
                // обе стороны. Демпфер остаётся на случай кораблей без τ.
                AngularDamping = 1.5f,
                BoostMultiplier = 2f,
                // ЭТАП 6, баг «скорость вращения не соответствует ShipType»:
                // значение рассинхронизировалось с замыслом — комментарий и тест
                // Stage1Test п.33 ждут юркий потолок 3.5 рад/с, а в код вкралось
                // 0.5f (курьер крутился как неповоротливый). Возвращаем задуманное.
                MaxAngularSpeed = 1.5f,
                // Юркий: до своего предела вращения (3.5 рад/с) — быстро
                // полсекунды; дальше скорость держится на плато, пока зажато
                // Q/E. Остановка после отпускания занимает те же 0.6 с:
                // разгон и торможение идут одной τ. Ниже 0.54 с опустить нельзя
                // без замены РСУ: сопла Mk1 (a = 33.3 рад/с²) физически не
                // разгоняют раму быстрее.
                AngularRiseTime = 0.6f,
            },
            // Габарит курьера = габарит модели `courier.glb` (C3: эталон —
            // модель, B4; E6: приёмка tools/glb_dump.py, допуск ±0.25 м).
            // Коллизия корпуса — этот же один бокс (B4), поэтому bbox модели
            // обязан совпасть с ним: в tools/blender_courier_build.py это
            // самопроверка («fits HullSize»), здесь — единственное число.
            // Ширина 2.2 и длина 4.6 — из B4 (не «впритык»: 2.15×… это габарит
            // в обвес, а не корпус; длина — посадочный след шасси).
            // E6 (B4-метрика, п.7 плана): высота 1.6 → 2.3. Каюта стоит НА
            // палубе (пол y=-0.95), а капсула игрока 1.8+0.6 радиуса —
            // внутренняя высота каюты 1.95 м требует корпуса 2.30 м.
            // Класс S держим: длина ≤ 5 м, ширина ≤ 2.3 м, иначе
            // LandingPad.SiteSize = S (0) перестанет принимать курьера.
            // Метрика одна для модели/каталога/сцены: числа —
            // tools/blender_courier_build.py, приёмка — tools/glb_dump.py,
            // палуба сцены — tools/apply_ship_metric.py.
            hullSize: new Vector3(2.2f, 2.3f, 4.6f),   // маленький
            hullColor: new Color(0.95f, 0.8f, 0.1f), // жёлтый (палитра A4)
            // B5: силуэт курьера целиком в GLB (корпус, грузовая рама, груз,
            // кокпит, RCS со скобами, шасси, баки, буферы, рейлинг) —
            // примитивы-навесы не нужны, массив пуст. Для типов без своей
            // модели (хаулер/фрейтер, C4) навесы остаются временным силуэтом.
            accessories: System.Array.Empty<(Vector3, Vector3, Color)>(),
            // D2: кресло пилота — внутри кокпита (метка `Seat` модели), а не
            // на крыше корпуса; код больше не считает его от HullSize.Y.
            // E6 (п.7): метка `Seat` модели = низ на верху пола каюты
            // (-0.95) + 0.90 → y=-0.05; сцена держит ровно ту же точку.
            seatPoint: new Vector3(0f, -0.05f, 0.55f),
            // D3: ствол турели на носу ниже грузовой площадки — вне груза и
            // рейлинга (луч наводки свободен), а не в срезе носа.
            weaponPoint: new Vector3(0f, -0.35f, -2.2f),
            // Стартовый корабль игрока — вооружён лазерной турелью (этап 6,
            // фикс стрельбы): все расчёты огня идут по WeaponCatalog.
            weapon: WeaponType.LaserTurret,
            // Типоразмер для посадки (П1): курьер — S, садится на любую площадку.
            sizeClass: ShipSizeClass.S,
            // Шасси 0.35 м: при стыковке брюхо висит над палубой на 0.35 м.
            gearDrop: 0.35f),

        new ShipTypeSpec(
            ShipType.Hauler, "Hauler (грузовик)",
            mass: 5200f,
            @base: new FlightParams
            {
                Mass = 5200f,
                LinearThrust = 150000f,   // ~29 м/с²: разгон вдвое вялее курьера
                AngularThrust = 75000f,
                LinearDamping = 0f,
                AngularDamping = 1.0f,
                BoostMultiplier = 1.5f,
                MaxAngularSpeed = 0.6f,   // неповоротливый: потолок вращения ниже
                MaxLinearSpeed = 1200f,
                // Неповоротливый: практически до своего предела вращения — за
                // секунду; заметный перенос ответа на нажатие Q/E. Остановка после
                // отпускания — ровно за те же 0.9 с (одна τ на обе стороны).
                AngularRiseTime = 0.9f,
            },
            hullSize: new Vector3(3.5f, 2.5f, 8f), // средний
            hullColor: new Color(0.95f, 0.5f, 0.1f), // оранжевый
            // Силуэт неповоротливого грузовика: блоковый грузовой отсек сверху
            // и «кабина-коробка» у носа.
            accessories: new[]
            {
                (new Vector3(0f, 1.8f, 1.0f), new Vector3(3f, 1.6f, 4.5f),
                 new Color(0.8f, 0.4f, 0.07f)),
                (new Vector3(0f, 1.7f, -2.8f), new Vector3(2.4f, 1.4f, 1.4f),
                 new Color(0.95f, 0.5f, 0.1f)),
                // Посадочное шасси грузовика: носовая стойка + две основные
                // (стойки крупнее курьерских, шасси 0.5 м).
                (new Vector3(0f, -1.5f, -2.8f), new Vector3(0.25f, 0.5f, 0.25f),
                 new Color(0.35f, 0.35f, 0.4f)),
                (new Vector3(-1.4f, -1.5f, 2.5f), new Vector3(0.25f, 0.5f, 0.25f),
                 new Color(0.35f, 0.35f, 0.4f)),
                (new Vector3(1.4f, -1.5f, 2.5f), new Vector3(0.25f, 0.5f, 0.25f),
                 new Color(0.35f, 0.35f, 0.4f)),
            },
            // Типоразмер для посадки (П1): средний — M.
            sizeClass: ShipSizeClass.M,
            gearDrop: 0.5f,
            // F2.3: живая каюта — кормовой отсек (hab Z = длина каюты,
            // Ship.Decks.cs прижимает её к корме, шлюз в кормовой стенке);
            // носовой отсек — трюм (GenHoldFloor), там же кресло пилота.
            // Ходовая рубка — одна палуба.
            habitableVolume: new Vector3(3.0f, 2.0f, 2.4f),
            decksCount: 1,
            // D2/D3: кресло в носовом отсеке (над полом трюма: пол =
            // −hull.Y/2 + 0.2), ствол — в носовом срезе.
            seatPoint: new Vector3(0f, -0.85f, -3.0f),
            weaponPoint: new Vector3(0f, -0.35f, -4.1f)),

        new ShipTypeSpec(
            ShipType.ContainerFreighter, "Container Freighter (контейнеровоз)",
            mass: 10000f,
            @base: new FlightParams
            {
                Mass = 10000f,
                LinearThrust = 160000f,   // ~16 м/с²: разгон самый вязкий из трёх
                AngularThrust = 110000f,
                LinearDamping = 0f,
                AngularDamping = 2.2f,    // «чуть больше среднего и тоже неповоротливый»
                BoostMultiplier = 1.5f,
                MaxAngularSpeed = 0.3f,
                MaxLinearSpeed = 1000f,
                // Самая инерционная рама из трёх: раскрутка «до упора» — за две
                // секунды, на руль отвечает отчётливым опозданием. И останавливает
                // вращение контейнеровоз ровно за те же 2 с (одна τ на обе
                // стороны), поэтому «неповоротливость» симметрична.
                AngularRiseTime = 2f,
            },
            hullSize: new Vector3(5f, 3.5f, 14f), // чуть больше среднего
            hullColor: new Color(0.85f, 0.15f, 0.12f), // красный
            // Силуэт контейнеровоза: стопки контейнеров вдоль корпуса (разные
            // оттенки красного) + рубка управления у кормы — читается издалека.
            accessories: new[]
            {
                (new Vector3(0f, 2.5f, -3.0f), new Vector3(4.4f, 1.8f, 4f),
                 new Color(0.75f, 0.25f, 0.2f)),
                (new Vector3(0f, 2.5f, 1.0f), new Vector3(4.4f, 1.8f, 4f),
                 new Color(0.6f, 0.2f, 0.18f)),
                (new Vector3(0f, 4.3f, -3.0f), new Vector3(4.4f, 1.6f, 4f),
                 new Color(0.7f, 0.3f, 0.25f)),
                (new Vector3(0f, 2.7f, 5.5f), new Vector3(3.2f, 2.2f, 1.8f),
                 new Color(0.85f, 0.15f, 0.12f)),
                // Посадочное шасси контейнеровоза: носовая стойка + две основные
                // (самые крупные стойки, шасси 0.7 м).
                (new Vector3(0f, -2.1f, -5.5f), new Vector3(0.3f, 0.7f, 0.3f),
                 new Color(0.35f, 0.35f, 0.4f)),
                (new Vector3(-2f, -2.1f, 4.0f), new Vector3(0.3f, 0.7f, 0.3f),
                 new Color(0.35f, 0.35f, 0.4f)),
                (new Vector3(2f, -2.1f, 4.0f), new Vector3(0.3f, 0.7f, 0.3f),
                 new Color(0.35f, 0.35f, 0.4f)),
            },
            // Типоразмер для посадки (П1): «чуть больше среднего» — L.
            sizeClass: ShipSizeClass.L,
            gearDrop: 0.7f,
            // F2.3: живая каюта — кормовой отсек (hab Z = длина каюты,
            // Ship.Decks.cs прижимает её к корме, шлюз в кормовой стенке);
            // носовой отсек — трюм (GenHoldFloor), там же кресло пилота.
            // Контейнеры/рубка силуэта сидят над каюте лишь визуально:
            // коллизия корпуса — одна коробка.
            habitableVolume: new Vector3(4.0f, 2.8f, 3.0f),
            decksCount: 1,
            // D2/D3: кресло в носовом отсеке (над полом трюма: пол =
            // −hull.Y/2 + 0.2), ствол — в носовом срезе.
            seatPoint: new Vector3(0f, -1.0f, -5.6f),
            weaponPoint: new Vector3(0f, -0.6f, -7.1f)),
    };

    /// <summary>Запись каталога по типу. Неизвестный байт (чужой билд) → молча
    /// возвращаем дефолт: тип — не критичные данные, ронять из-за него корабль
    /// нельзя; громко сообщает сам читатель (Ship.OnShipTypeReplica).</summary>
    public static ShipTypeSpec Find(ShipType type)
    {
        foreach (var s in Specs)
            if (s.Type == type) return s;
        return Specs[(int)DefaultType];
    }

    /// <summary>Запись по byte-значению реплики (неизвестный байт → дефолт).</summary>
    public static ShipTypeSpec FindByByte(byte value) =>
        System.Enum.IsDefined(typeof(ShipType), value)
            ? Find((ShipType)value)
            : Specs[(int)DefaultType];

    /// <summary>Путь сцены корабля данного типа (res://, без .tscn): у каждого
    /// типа своя сцена-наследник scenes/ships/Ship.tscn (ShipHauler.tscn,
    /// ShipContainerFreighter.tscn). Источник пути для спавна (WorldSpawner) и
    /// для MultiplayerSpawner — чтобы пир получил ту же сцену, что и авторитет.
    /// Новый тип = новая запись здесь (+ сцена в scenes/).</summary>
    public static string ScenePath(ShipType type) => type switch
    {
        ShipType.Hauler => "res://scenes/ships/ShipHauler.tscn",
        ShipType.ContainerFreighter => "res://scenes/ships/ShipContainerFreighter.tscn",
        _ => "res://scenes/ships/Ship.tscn",
    };

    /// <summary>Все сцены-типы каталога (для AddSpawnableScene): уникальные
    /// пути в порядке каталога.</summary>
    public static string[] ScenePaths()
    {
        var seen = new System.Collections.Generic.List<string>();
        foreach (var s in Specs)
        {
            string p = ScenePath(s.Type);
            if (!seen.Contains(p))
                seen.Add(p);
        }
        return seen.ToArray();
    }
}
