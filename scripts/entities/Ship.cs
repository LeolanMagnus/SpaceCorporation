using System.Collections.Generic;
using Godot;

namespace SpaceCorporation;

/// <summary>
/// Корабль (сцена scenes/ships/Ship.tscn). Сети — шаг 2 переделки стадии 1 (§3.1, §2.5).
///
/// Разделение «истина / картинка» (шаг 2.3, решение В14 = B):
///   - тело `Ship` симулирует ТОТ пир, который является мультиплеер-авторитетом
///     узла. С шага 2.3 авторитетом корабля ВСЕГДА остаётся сервер (id = 1):
///     только так сервер интегрирует физику сам, а не принимает чужую позицию
///     как факт (§3.5 п.8, В14=B);
///   - пилот — отдельная роль: `PilotPeerId` (его назначает сервер через
///     `NetworkManager.SetPilot`). Пилот НЕ интегрирует тело: он собирает кадры
///     ввода и шлёт их серверу (`RpcSubmitInput`), а сам летает на предсказании
///     своей картинки (шаг 2.4);
///   - все остальные пиры держат тело замороженным (`FreezeMode.Static`) и лишь
///     интерполируют картинку `ShipHull` по реплике `NetState`;
///   - `ApplyImpulse` и прочие силовые вызовы — только авторитету (§2.5 п.6);
///     в offline сервер = локальный пир, и цепочка сворачивается в один вызов.
///
/// AttachPoints — узлы, к которым может быть пристёгнут игрок (см. Player.AttachTo).
/// Они лежат под `ShipHull`: игрок в кабине обязан совпадать с картинкой, а не с
/// физическим корпусом (решение §3.3), поэтому физически игрок — часть иерархии
/// картинки, а не тела.
/// </summary>
public partial class Ship : RigidBody3D
{
    /// <summary>Буфер сетевого состояния (истина для репликации). Обязателен:
    /// без него корабль некому реплицировать (§3.2). Публичен: реестр
    /// NetworkManager читает из него ShipNetId.</summary>
    public NetState? Net { get; private set; }

    /// <summary>Истинный авторитет узла на этом пиру (кэш ApplyAuthority). Публичен:
    /// читается звуком (`ShipAudio`) — сервер с внешним пилотом берёт кадр
    /// из очереди пилота, а не со своих (несуществующих) клавиш.</summary>
    public bool HasAuthority { get; private set; }

    /// <summary>Последний известный пилот корабля (id пира; 1 = сервер/автопилот).
    /// Обновляется на всех пирах через `ApplyPilot`; нужен, чтобы при отстёжке
    /// пилота сервер вернул корабль в автопилот, а серверный гейт `RpcSubmitInput`
    /// отклонял кадры не от своего пилота (§3.5 п.8, шаг 2.3).</summary>
    public int PilotPeerId { get; private set; } = 1;

    /// <summary>Буфер HP («правда сервера»), если он есть на корабле (этап 4, шаг 4.5).
    /// Аксессор — тот же `ShipHealthState`-узел, что читают учёт урона и debug-info.</summary>
    public ShipHealthState? Health => GetNodeOrNull<ShipHealthState>("ShipHealthState");

    // --- интерполяция картинки (шаг 8, §2.5/§3.3) ---------------------------
    //
    // Не-авторитет не симулирует корабль (тело заморожено), поэтому его задача —
    // нарисовать плавную КАРТИНКУ по приходящим снимкам NetState. Делается это на
    // ShipHull (обычный Node3D), а не на трансформе тела: прямая запись в
    // RigidBody3D.Transform сломала бы интегрирование и столкновения (§1.6).
    //
    // Метод — интерполяция с задержкой (snapshot interpolation): рисуем картинку
    // на `InterpDelay` секунд в прошлом, между двумя ближайшими снимками. Задержка
    // нужна, чтобы между приходом пакетов (30 Гц) всегда было чем интерполировать.
    // «Откат ввода» (client-side prediction) здесь не применяется: не-авторитет не
    // подаёт на корабль локального ввода (пилотирует только авторитет, §2.3),
    // поэтому откатывать нечего — достаточно интерполяции.

    /// <summary>
    /// Радиус «прицела» мыши, метры (шаг 2.2.2). Мышь пилота — ПРЯМОЙ доворот
    /// носа, поэтому она обязана работать, даже когда курсор (виртуальный, при
    /// `Captured` он сидит в центре окна) не попал в корпус: иначе при быстром
    /// взмахе мышь «отлипает» и нос перестаёт слушаться.
    ///
    /// Порог нужен ровно для одного случая: пилот навёл курсор на UI-панель или на
    /// чужой объект и крутит не корабль. Измеряется НЕ в пикселях, а в метрах от
    /// центра корабля до луча, восстановленного из позиции курсора: пиксельный
    /// размер корпуса зависит от дистанции камеры, метры — нет. Тест п.6 проверяет
    /// именно этот порог.
    /// </summary>
    private const float AimRadiusM = 6f;

    /// <summary>
    /// Параметры полёта МОДЕЛИ (stage2-plan §1.1). Это не настройки движка: при
    /// `CustomIntegrator = true` движок не применяет ни демпфирование, ни
    /// гравитацию (пробы `tests/probes/probe_custom_integrator.*`), поэтому
    /// демпфирование считает `FlightModel`, а его значения берутся из свойств
    /// тела — так `LinearDamp`/`AngularDamp` остаются и настройками модели, и
    /// тем, что проверяет автотест стадии 1.
    /// </summary>
    public FlightParams Flight;

    /// <summary>
    /// Комплектация корабля модулями (Этап 6): единственный источник скоростных
    /// характеристик. `Flight` собирается из неё в `_Ready` и при каждой замене
    /// модуля (`EquipModule`). Меняется до `_Ready` (тесты выключают ассист) и
    /// в рантайме — пересчёт мгновенный.
    /// </summary>
    public ShipLoadout Loadout = new();

    /// <summary>
    /// Поддержка пилотирования (Этап 6, «жидкий космос»): при отпущенных клавишах
    /// тяги скорость гасится тем же ускорением, что набирается. true по умолчанию
    /// (требование задачи); false = классическая инерция Newton's Cradle.
    /// Экспортируется, чтобы тесты и отладка переключали его прямо в сцене.
    /// </summary>
    [Export] public bool PilotAssist
    {
        get => Loadout.PilotAssist;
        set => Loadout.PilotAssist = value;
    }

    /// <summary>
    /// Базовые параметры корпуса до модулей (Mass/демпфирование из свойств тела),
    /// снимок из `_Ready`: `EquipModule` пересобирает `Flight` = Loadout.Build(base).
    /// </summary>
    private FlightParams _baseFlight;

    // ─────────────────── Тип корабля (курьер / грузовик / контейнеровоз) ──────
    // Характеристики полётной модели каждого типа лежат в общем каталоге
    // ShipStatCatalog (scripts/core/ShipTypes.cs) — их наполняют дизайнеры, код
    // корабля их не знает. При спавне Ship берёт запись по типу из реплики
    // NetState.ShipTypeValue (по умолчанию Courier) и строит из неё массу тела,
    // _baseFlight и вид корпуса. Смена типа во время полёта — только через
    // RequestShipType (дебаг-панель локального пилота → RPC → сервер).

    /// <summary>Тип корабля (истина этой копии: у сервера — что он записал,
    /// у пиров — что приехала реплика).</summary>
    public ShipType ShipType => _shipType;
    private ShipType _shipType = ShipStatCatalog.DefaultType;
    /// <summary>Активная запись каталога для текущего типа.</summary>
    private ShipTypeSpec _shipTypeSpec = ShipStatCatalog.Find(ShipStatCatalog.DefaultType);
    /// <summary>Последний увиденный байт реплики типа (255 = ещё не видел).
    /// OnChange-дельта меняет свойство без callback — сравниваем байт, как в
    /// PollAssistReplica.</summary>
    private byte _lastShipTypeReplica = 255;

    /// <summary>Применить запись каталога к ТЕЛУ, корпусу и базе полёта этой
    /// копии. Идемпотентна; вызывается при спавне и при каждой смене типа.</summary>
    private void ApplyShipTypeSpec(ShipTypeSpec spec, bool fromExportCeiling)
    {
        _shipType = spec.Type;
        _shipTypeSpec = spec;

        // Масса тела (RigidBody3D): импульсы, отскоки, тараны (этапы 4/5).
        Mass = spec.Mass;
        // Момент инерции — по форме коробки каталога (Godot ждёт главные оси
        // вектором); иначе у «среднего» корпуса инерция осталась бы курьерская.
        float hx = spec.HullSize.X, hy = spec.HullSize.Y, hz = spec.HullSize.Z;
        float ixx = spec.Mass * (hy * hy + hz * hz) / 12f;
        float iyy = spec.Mass * (hx * hx + hz * hz) / 12f;
        float izz = spec.Mass * (hx * hx + hy * hy) / 12f;
        Inertia = new Vector3(ixx, iyy, izz);

        // Примитивный корпус-заглушка (ShipHull/Hull) удалён: габариты задаются
        // только у коллизии, картинка — модель типа (пока есть лишь Courier)
        // плюс навесы силуэта (HullAccessories).
        var collision = GetNodeOrNull<CollisionShape3D>("CollisionShape3D");
        if (collision != null)
            collision.Shape = new BoxShape3D { Size = spec.HullSize };
        // [fix-shapes] коллизия корпуса: один query-бокс HullSize (сцена,
        // disabled) — по нему стыковка (IntersectShape в Ship.Docking.cs берёт
        // Shape узла) и Stage1Test сверяют габарит. Физических плит оболочки
        // в сцене больше нет: вложенные CollisionShape3D под CollisionShape3D
        // Godot 4 физическими формами не делает (NESTPROBE в HabDeckTest —
        // «оболочка» в сцене была мертва и только мешала загрузке). Живые
        // плиты слоя Ship сломали бы захват швартовки (CapRideTest: корпус
        // физически проходим для захвата рычагами), поэтому их метрика —
        // открытый пункт отчёта; герметичность каюты держит палуба слоя Deck
        // (Decks/*) + шлюз.

        // Визуал корпуса по типу: у каждого типа своя сцена (scenes/ships/Ship.tscn —
        // курьер, ShipHauler.tscn, ShipContainerFreighter.tscn). Коллизия/физика
        // — по-прежнему один бокс HullSize (перестраивается выше); силуэт
        // не-курьеров — каталожные навесы HullAccessories (пересобираются ниже).
        // Ствол — срез носа: при смене корпуса смещаем крепление турели (Weapon)
        // на новый нос. Этап «наводки»: Muzzle больше не голый узел — турель
        // вынесена в отдельную сцену WeaponTurret.tscn (инстанс "Weapon").
        // D3 (modeling_questions): точка орудия берётся из каталога (`WeaponPoint`
        // = метка модели), лишь если она не задана — считаем срез носа.
        // Орудие стоит у nosesреза сценой (инстанс Weapon под ShipHull);
        // при смене типа переставляем на новый нос каталожной точкой.
        // Орудие стоит у nosesреза СЦЕНОЙ корабля (инстанс Weapon под ShipHull
        // у каждого типа на своём носу — переставлять по каталогу нельзя:
        // WeaponPoint описывает СТАРЫЙ генерируемый силуэт). Каталог — только
        // фолбэк для сцен без турели (legacy Muzzle).
        if (GetNodeOrNull<Node3D>("ShipHull/Weapon") == null)
        {
            var weaponPos = spec.WeaponPoint != Vector3.Zero
                ? spec.WeaponPoint : new Vector3(0f, 0f, -spec.HullSize.Z * 0.5f);
            var muzzle = GetNodeOrNull<Node3D>("Muzzle");
            if (muzzle != null)
                muzzle.Position = weaponPos;
        }
        // Кресло: трансформ задаёт сцена корабля (инстанс Seat.tscn-узел
        // AttachPoints/Seat в каждой сцене-типе). Position НЕ перетираем:
        // каталог описывает место ТОЧКИ ПРИСТЫКОВКИ, а не трансформ узла.
        // Фолбэк для урезанных сцен без Seat — пустой Seat там же (сцены
        // типов Seat.tscn-инстанс не несут: узел висит в группе attach_point
        // с _Ready, Player AttachToDefaultPoint находит его по группе).
        if (GetNodeOrNull<Node3D>("ShipHull/AttachPoints/Seat") == null)
        {
            var seat = new Node3D
            {
                Name = "Seat",
                Position = new Vector3(0f, spec.HullSize.Y * 0.5f, 0.2f),
            };
            GetNodeOrNull<Node3D>("ShipHull/AttachPoints")?.AddChild(seat);
        }

        // Навесные примитивы силуэта (чистая картинка, без коллизий): каталог
        // задаёт их набор на тип (груз/кабина/шасси). В-scene-сцены-наследники
        // (ShipHauler/ShipContainerFreighter) уже несут свой корпус, но тот же
        // инстанс при смене типа обязан пересобрать навесы каталога — их
        // проверяет Stage1Test (ShipHull/HullAccessories).
        RebuildHullAccessories(spec);

        // Потолок угловой скорости корпуса (экспорт до _Ready — см. MakeBaseFlight).
        if (!fromExportCeiling)
            MaxAngularSpeed = spec.Base.MaxAngularSpeed;

        LinearDamp = spec.Base.LinearDamping;
        AngularDamp = spec.Base.AngularDamping;

        // Этап 6, шаг 4: орудие типа — дальность/интервал/урон хитскана живут
        // в спецификации оружия (`WeaponTypes.cs`), зеркалятся в рабочие поля.
        // Этап «наводка»: если в реплике уже стоит выбранный орудие-байт
        // (спавн-снимок после смены оснащения), тип корабля его не перетирает.
        byte weaponByte = Net != null && Net.WeaponTypeValue != (byte)spec.Type
            ? Net.WeaponTypeValue : (byte)spec.Weapon;
        ApplyWeaponSpec(WeaponCatalog.FindByByte(weaponByte));
    }

    /// <summary>Пересобрать навесные примитивы силуэта корпуса (чистая картинка,
    /// без коллизий). Обёртка `HullAccessories` под `ShipHull` создаётся по мере
    /// надобности; содержимое выбрасывается целиком — набор зависит от типа.</summary>
    private void RebuildHullAccessories(ShipTypeSpec spec)
    {
        var hull = GetNodeOrNull<Node3D>("ShipHull");
        if (hull == null)
            return;
        var wrap = hull.GetNodeOrNull<Node3D>("HullAccessories");
        if (wrap == null)
        {
            wrap = new Node3D { Name = "HullAccessories" };
            hull.AddChild(wrap);
        }
        // Освобождаем сразу (Free, не QueueFree): QueueFree оставляет старые дети
        // в дереве до конца кадра, и новые `Accessory{i}` при коллизии имён
        // Godot переименовывает в `Accessory0@2` — путь перестаёт быть
        // предсказуемым. Узлы — чистая картинка, обработчиков у них нет.
        foreach (Node c in wrap.GetChildren())
            c.Free();
        for (int i = 0; i < spec.Accessories.Length; i++)
        {
            var (offset, size, color) = spec.Accessories[i];
            var mi = new MeshInstance3D
            {
                Name = $"Accessory{i}",
                Mesh = new BoxMesh { Size = size },
                MaterialOverride = new StandardMaterial3D { AlbedoColor = color },
                Position = offset,
            };
            wrap.AddChild(mi);
        }
    }

    /// <summary>Установить тип этой копии локально (спавн/применение реплики):
    /// записать тип + спецификацию, применить к телу/корпусу, пересобрать базу.</summary>
    /// <summary>Тестовый шов (образец EvaTest*): сменить тип корабля без
    /// гейта пилота — стенды F2.3 проверяют перестройку палуб. Только
    /// оффлайн (нет реального пира): реплика не нужна.</summary>
    public void ShipTestSetType(ShipType type)
    {
        if (NetworkManager.Instance is { HasRealPeer: true })
        {
            GD.PrintErr("ship: ShipTestSetType только для оффлайн-стендов");
            return;
        }
        var spec = ShipStatCatalog.Find(type);
        ApplyShipTypeSpec(spec, fromExportCeiling: false);
        _baseFlight = spec.Base;
        RebuildFlight();
    }

    private void SetShipTypeLocal(ShipTypeSpec spec, bool fromExportCeiling = false)
    {
        ApplyShipTypeSpec(spec, fromExportCeiling);
        // Кэш габарита кабины (DeckCabin) считается по палубным телам СЦЕНЫ —
        // при смене типа (стенд ShipTestSetType перенагружает сцену-наследник)
        // тела другие, кэш сбрасываем, иначе AABB старого типа ответит.
        DeckCabin.Invalidate(this);
        _baseFlight = spec.Base;
        if (fromExportCeiling)
            _baseFlight.MaxAngularSpeed = MaxAngularSpeed; // экспорт до _Ready (тест п.12)
        else
            _baseFlight.MaxAngularSpeed = spec.Base.MaxAngularSpeed;
        RebuildFlight();
    }

    /// <summary>
    /// Максимальная угловая скорость корабля, рад/с (модуль `AngularVelocity` —
    /// т.е. ограничена и каждая ось, и любая комбинация: тангаж, рыскание, крен).
    /// Это характеристика конкретного корабля: у freighter она меньше, у
    /// истребителя больше, и настраивается прямо в сцене (Ship.tscn) или кодом
    /// перед `_Ready`. Гейтит всё, что крутит корпус:
    ///  • момент с клавиш (Q/E, Z/X/C/V) — через `AngularVelocity` в `FlightModel.Step`;
    ///  • мышь (прямой доворот носа) — через `FlightModel.ClampLookRadians`
    ///    в `StepPrediction`;
    ///  • угловую доводку при стыковке и любую внешнюю запись скорости.
    /// 0 или меньше = «авто из каталога» (характеристика выбранного типа
    /// корабля, см. `ShipStatCatalog`) — так стоит по умолчанию, чтобы редактор
    /// сцены/код не перебивал баланс каталога магическим числом. Ненулевое
    /// значение, выставленное ДО `AddChild`, — явная настройка: она значима
    /// только для дефолтного типа сцены (Courier) и переопределяет каталог
    /// (шов теста п.12: настройка корабля обязана доживать до `Flight`).
    /// </summary>
    [Export] public float MaxAngularSpeed = 0f;

    /// <summary>Плечо мыши: радианы поворота носа на 1 пиксель движения мыши.</summary>
    [Export] public float MouseSensitivity = 0.0025f;

    // ── Шаг 3.3: визуал луча прицела (только картинка, без попадания) ──────────
    //
    // Луч рисуется ЛОКАЛЬНО локальному пилоту сразу при нажатии ЛКМ — картинка не
    // знает, было ли попадание (хитскан считает сервер, шаг 3.5). Поэтому узел
    // луча живёт фиксированную длину времени и удаляется сам, независимо от сети.
    /// <summary>Сколько секунд живёт визуальный луч (потом узел удаляется).</summary>
    [Export] public float AimingBeamLifetime = 0.2f;
    /// <summary>Длина отрисовки луча до точки прицела (м), если камера/мишень не дали
    /// closer точку. Реальный хитскан сервера использует свою дальность (LaserRange).</summary>
    [Export] public float AimingBeamLength = 200f;
    /// <summary>Толщина луча (м).</summary>
    [Export] public float AimingBeamRadius = 0.06f;

    /// <summary>
    /// Режим управления локальным пилотом (фича «режим пилотирования / режим
    /// взаимодействия»). Правая кнопка мыши (действие `toggle_interaction`)
    /// переключает:
    ///   `Pilot`        — мышь захвачена (`MouseModeEnum.Captured`), дельта мыши
    ///                    крутит нос (тангаж/рыскание), клавиши тангажа/рыскания
    ///                    работают;
    ///   `Interaction`  — курсор виден (`MouseModeEnum.Visible`), мышь НИЧЕГО не
    ///                    доворачивает, клавиши тангажа/рыскания вырезаны из
    ///                    кадра ввода, и игрок может кликать элементы интерфейса
    ///                    (в `Captured` курсор «пришит» к центру окна и UI
    ///                    недостижим).
    /// Тяга (WASD/boost) в обоих режимах живёт: взаимодействие — это не «стоп-кран»,
    /// а освобождение мыши.
    ///
    /// Флаг живёт у корабля, а не у слоя UI: весь путь мыши (сборщик, гейт
    /// прицела, кадр ввода) уже сосредоточен в `Ship`, и переключателю достаточно
    /// одного места, чтобы влиять и на курсор, и на кадр ввода.
    /// </summary>
    public enum ControlMode { Pilot, Interaction }

    /// <summary>Текущий режим локального пилота (для панели отладки и тестов).</summary>
    public ControlMode Mode { get; private set; } = ControlMode.Pilot;

    /// <summary>Играет ли локальный пир в режиме взаимодействия (курсор свободен).</summary>
    public bool IsInteractionMode => Mode == ControlMode.Interaction;

    /// <summary>Текущий тик корабля (для автотестов и шага 2.4).</summary>
    public uint Tick => _tick;

    // ── Этап 6: переключение пилот-ассиста (клавиша T) ──────────────────────
    // Флаг живёт на СЕРВЕРЕ (NetState.PilotAssist, OnChange-реплика): сервер —
    // единственный писатель (RpcTogglePilotAssist с гейтом «только пилот»),
    // остальные пиры читают реплику. Пилот-клиент для отзывчивости инвертирует
    // флаг ЛОКАЛЬНО в момент нажатия T и ждёт подтверждения:
    //  • значение в реплике == ожидаемому — предсказание уже строится с новым
    //    флагом, расхождения нет, откатов нет (п.13 «жестких откатов нет»);
    //  • сервер сказал ДРУГОЕ (отказ/гонка) — редкий жёсткий откат: локальный
    //    флаг меняется на серверный и вся неподтверждённая история переигрывается
    //    с новым флагом (`ReplayInputsAfter(AppliedTick)` — тот же механизм,
    //    что и у реконсиляции позиции).
    // Кадровая часть: T не уходит в маска-битах (переключение — событие, а не
    // состояние), поэтому после T сервер, применяя кадры из очереди, до применения
    // кадра с тиком ≥ T сам переключает флаг (RPC приходит раньше кадров) и
    // переигрывает историю с тика T. Клиент же обязан моделировать с новым
    // флагом кадры (T, T+AssumeWindow]: на них действует `_assistExpected`
    // (ожидаемое состояние). Разница клиент/сервер по тикам ≤ RTT·60 м/с — на
    // практике 1-2 кадра, ошибка на порядок ниже порога жёсткого откатa.

    /// <summary>Запросить тип корабля (дебаг-панель локального пилота).
    /// Offline/host — применяем сразу; пилот-клиент — предсказание + RPC.</summary>
    public void RequestShipType(ShipType type)
    {
        if (!IsLocalPilot)
        {
            GD.PrintErr($"ship: RequestShipType({type}) — локальный игрок не пилот " +
                        $"этого корабля (pilot = {PilotPeerId}) — отказ");
            return;
        }
        if (Net == null)
        {
            // Offline-корпус без NetState: применяем локально (нет реплики).
            ApplyShipTypeSpec(ShipStatCatalog.Find(type), fromExportCeiling: false);
            _baseFlight = _shipTypeSpec.Base;
            RebuildFlight();
            return;
        }
        if (HasAuthority)
        {
            ApplyServerShipType((byte)type);
            return;
        }
        // Пилот-клиент: БЕЗ предсказания (в отличие от PilotAssist). Смена типа —
        // дебаг-событие: предсказывать тут нечего, а откатывать предсказание при
        // отказе сервера было бы дороже, чем один RTT ожидания реплики — тип
        // приедет OnChange-дельтой и применится у всех пиров за один шаг опроса.
        RpcSetShipTypeRpc((byte)type);
    }

    /// <summary>Серверный приём смены типа от пилота. Гейт и транспорт — как у
    /// RpcTogglePilotAssistRpc: только пилот, надёжный канал 1.</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
         TransferMode = MultiplayerPeer.TransferModeEnum.Reliable, TransferChannel = 1)]
    public void RpcSetShipTypeRpc(byte typeValue)
    {
        int sender = Multiplayer.GetRemoteSenderId();
        if (sender != PilotPeerId)
        {
            GD.PrintErr($"ship: RpcSetShipType от пира {sender}, а пилот = " +
                        $"{PilotPeerId} — отказ (не пилот не меняет тип корабля)");
            return; // отказ: реплика не меняется, клиент откатится по PollShipTypeReplica
        }
        ApplyServerShipType(typeValue);
    }

    /// <summary>Серверная истина: записать тип в реплику и применить к себе
    /// (реплика разойдётся по пирам сама, spawn + OnChange).</summary>
    private void ApplyServerShipType(byte typeValue)
    {
        var spec = ShipStatCatalog.FindByByte(typeValue);
        if (typeValue != (byte)spec.Type)
            GD.PrintErr($"ship: неизвестный байт типа {typeValue} — применяем " +
                        $"{spec.DisplayName} (запись каталога по умолчанию)");
        if (Net == null) return;
        Net.ShipTypeValue = (byte)spec.Type;
        if (HasAuthority && _shipType != spec.Type)
            SetShipTypeLocal(spec); // сервер: масса/корпус/база полёта сразу
    }

    /// <summary>Опросить байт реплики типа и применить смену у не-авторитета.
    /// Паттерн PollAssistReplica: OnChange-дельта приходит молча (свойство
    /// изменилось без события), сверка байта — копейки за физшаг.</summary>
    private void PollShipTypeReplica()
    {
        if (Net == null || Net.ShipTypeValue == _lastShipTypeReplica)
            return;
        _lastShipTypeReplica = Net.ShipTypeValue;
        // Ложной «смены на спавне» тут не бывает: _Ready уже применил тип из
        // спавн-снимка и запомнил байт как виденный, так что в опрос попадает
        // только настоящая смена сервера.
        if (_shipType != (ShipType)Net.ShipTypeValue)
            SetShipTypeLocal(ShipStatCatalog.FindByByte(Net.ShipTypeValue));
    }

    /// <summary>Клавиша T (`toggle_pilot_assist`): переключение пилот-ассиста.
    /// Берёт только локальный пилот этого корабля — `RequestTogglePilotAssist`
    /// сам отклоняет не-пилота, но проверку делаем ДО вызова, чтобы в сцене с
    /// несколькими кораблями каждый не печатал ошибку на каждое нажатие.</summary>
    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (@event is InputEventKey k && k.Pressed && !k.Echo &&
            k.IsActionPressed("toggle_pilot_assist") && IsLocalPilot)
            RequestTogglePilotAssist();
    }

    /// <summary>Кадр ввода, поданный на последнем шаге (для отладки и шага 2.4).</summary>
    public InputFrame LocalInput => _localInput;

    /// <summary>Пилотирует ли этот корабль локальный пир: именно он собирает кадры
    /// ввода и шлёт их серверу. С шага 2.3 это НЕ равно авторитету: авторитет
    /// корабля навсегда у сервера (id = 1), пилот — клиент (§3.5 п.8, В14=B).
    /// В offline SelfId = 1 = PilotPeerId, поэтому поведение стадии 1 сохраняется.
    ///
    /// BUG-008 (рецидив в сети): в хост-режиме «свободный корабль» имеет
    /// `PilotPeerId = FreeShipPilotId = 1` (автопилот сервера), а сам хост — пир 1,
    /// поэтому одна только проверка `PilotPeerId == SelfId` делала хоста пилотом
    /// ВСЕХ незанятых кораблей: `SetProcessInput(true)` + `FrameForStep` читал
    /// глобальную клавиатуру, и второй корабль повторял ввод игрока. Отличить
    /// «хост пристёгнут» от «автопилот» по номеру нельзя (оба = 1), поэтому для
    /// пилота-значения «свободный корабль» право ввода даёт только факт «локальный
    /// игрок сидит в кабине этого корабля». Клиент (SelfId ≥ 2) и offline
    /// (FreeShipPilotId = 0) в эту ветку не попадают — поведение не меняется.</summary>
    public bool IsLocalPilot
    {
        get
        {
            var nm = NetworkManager.Instance;
            if (nm == null || PilotPeerId != nm.SelfId)
                return false;
            // Гейт нужен ТОЛЬКО в Host-режиме: там хост — пир 1, и «автопилот 1»
            // неотличим от «хост-игрок 1» по номеру. На Dedicated клавиатуры нет
            // (пира 1 в игре нет как игрока), и на конвенции «пилот 1 = локальный
            // пилот» держится стендовый автопилот (OBS-002) и тесты (Stage3 п.17) —
            // там оставляем прежнее поведение.
            if (PilotPeerId == nm.FreeShipPilotId && nm.Role == NetworkManager.NetRole.Host)
                return LocalPlayerSeatsInCockpit();
            return true;
        }
    }

    /// <summary>Пристёгнут ли ЛОКАЛЬНЫЙ игрок (авторитет узла = мы) к креслу этого
    /// корабля. Тот же признак, что в `Player.PilotedShip`, только развёрнутый от
    /// корабля. Помогает различить «автопилот 1» и «хост-игрок 1» (BUG-008, сеть).</summary>
    private bool LocalPlayerSeatsInCockpit()
    {
        var nm = NetworkManager.Instance;
        if (GetTree() == null || nm == null || Net == null || Net.ShipNetId == 0)
            return false;
        foreach (var node in GetTree().GetNodesInGroup("player"))
        {
            if (node is Player p && GodotObject.IsInstanceValid(p) &&
                p.GetMultiplayerAuthority() == nm.SelfId &&
                p.IsAttached && p.AttachedTo!.Kind == AttachPoint.KindOf.Seat &&
                p.AttachedTo!.OwnerNetId == Net.ShipNetId)
                return true;
        }
        return false;
    }

    /// <summary>Симулирует ли это тело локальный пир (авторитет узла = мы).
    /// С шага 2.3 для корабля это «мы сервер».</summary>
    public bool IsServerAuthority => HasAuthority;

    // ── Этап 6: комплектация модулями ────────────────────────────────────────

    /// <summary>
    /// Пересобрать `Flight` из `Loadout` поверх базовых параметров корпуса.
    /// Вызывается в `_Ready` и при каждой замене модуля / переключении ассиста.
    /// </summary>
    private void RebuildFlight() => Flight = Loadout.Build(_baseFlight);

    /// <summary>
    /// Поставить модуль (по id из каталога) в слот его вида и пересчитать `Flight`.
    /// false — если id неизвестен (модуль не меняется). Этап 6: улучшение корабля
    /// = замена модуля на уровне выше.
    /// </summary>
    public bool EquipModule(string id)
    {
        if (!Loadout.Equip(id)) return false;
        RebuildFlight();
        return true;
    }

    /// <summary>
    /// Включить/выключить поддержку пилотирования (Этап 6, Т) и пересчитать
    /// `Flight`. Вызывается и из сети (RPC-переключение), и из тестов: тестам
    /// арены (таран, стыковочная пружина) нужен прежний режим чистой инерции.
    /// </summary>
    public void SetPilotAssist(bool on)
    {
        Loadout.PilotAssist = on;
        RebuildFlight();
    }

    /// <summary>Вынуть модуль из слота вида `kind` и пересчитать `Flight`.</summary>
    public void UnequipModule(ModuleKind kind)
    {
        Loadout.EquipKind(kind, null);
        RebuildFlight();
    }

    // ── Этап 6: швы для LiquidSpaceTest (п.13–15) ────────────────────────────

    public override void _Ready()
    {
        // «Посадка» (IsInLandingZone) ведётся LandingPad._Process по геометрии,
        // а не Area3D-детектором: в Main-сцене BodyEntered не приходил ни от
        // какого тела (в изолированном мире тот же код работает) — флаг
        // оставался false и индикаторы HUD не появлялись. Группируем корабль,
        // чтобы площадки нашли его по дереву на своём пиру.
        AddToGroup("ship");
        GravityScale = 0f;
        LinearDamp = 0f;
        AngularDamp = 1.5f;

        // Тело с CustomIntegrator обязано быть активным ВСЕГДА: спящее тело не
        // вызывает _integrate_forces, а значит тяга с клавиш не смогла бы его
        // сдвинуть (пробуждение по импульсу есть, а по нашей тяге — нет).
        CanSleep = false;

        // Тип корабля и его характеристики из общего каталога ShipStatCatalog
        // (требование: набор характеристик полётной модели хранится ОТДЕЛЬНО от
        // кода корабля — его наполняют и балансят дизайнеры). Тип берётся из
        // реплики NetState.ShipTypeValue: у сервера-спавнера это значение до
        // AddChild, у пиров — спавн-снимок репликации (spawn=true). Байт
        // неизвестный/отсутствующий → Courier (значение по умолчанию задачи).
        //
        // Net читаем ДО построения _baseFlight: характеристики типа определяют
        // и массу тела, и базу полётной модели, и вид корпуса.
        Net = GetNodeOrNull<NetState>("NetState");
        _lastShipTypeReplica = Net?.ShipTypeValue ?? 255;
        _lastWeaponReplica = Net?.WeaponTypeValue ?? (byte)WeaponType.LaserTurret;
        // Экспорт MaxAngularSpeed, заданный ДО AddChild (шов теста п.12 стадии 2:
        // настройка корабля в сцене/кодом должна доживать до Flight). Он значим
        // только для типа по умолчанию (Courier — тип сцены); для остальных
        // говорит каталог. Снимаем экспорт ДО применения спека (тот перезапишет).
        bool exportCeiling = Net == null || Net.ShipTypeValue == (byte)ShipType.Courier;
        float exportCeilingValue = MaxAngularSpeed;
        SetShipTypeLocal(ShipStatCatalog.FindByByte(Net?.ShipTypeValue
                                                   ?? (byte)ShipType.Courier),
                         fromExportCeiling: false);
        // Явная настройка в сцене/кодом (ненулевое значение) приоритетнее
        // каталога для дефолтного типа Courier; 0 = «взять из каталога».
        if (exportCeiling && exportCeilingValue > 0f)
        {
            // Ненулевая настройка в сцене/кодом приоритетнее каталога для Courier.
            MaxAngularSpeed = exportCeilingValue;
            _baseFlight.MaxAngularSpeed = exportCeilingValue;
        }
        RebuildFlight();

        CollisionLayer = CollisionLayers.Ship;
        CollisionMask = CollisionLayers.ShipMask;
        // Шаг 3.3 + этап «наводки»: начало луча — срез ствола турели из отдельной
        // сцены WeaponTurret.tscn (Ship.tscn: инстанс "Weapon", дочка Pivot/Muzzle);
        // legacy-голый "Muzzle" остаётся фолбэком для старых сцен/сценариев.
        _weapon = GetNodeOrNull<WeaponTurret>("ShipHull/Weapon");
        _muzzle = (Node3D?)_weapon?.MuzzleNode ?? GetNodeOrNull<Node3D>("Muzzle");
        // Этап 4, шаг 4.7: форма корпуса для IntersectShape-запроса контакта со
        // станцией (Ship.tscn: CollisionShape3D, BoxShape3D 2×1×4).
        _hullShapeNode = GetNodeOrNull<CollisionShape3D>("CollisionShape3D");

        // §3.1 п.8: корабль с нулевым адресом физически живёт в сцене, но все его
        // RPC (RequestAttach, рассылка NetState, кадры ввода) уходят в никуда,
        // и выглядит это как «физика сломалась». Ошибка — громкая.
        if (Net == null || Net.ShipNetId == 0)
        {
            GD.PushError("Ship: у NetState нет ShipNetId — сетевой адрес не назначен " +
                         "(в сети сервер обязан выдать его до AddChild, §4 В4 п.3). " +
                         "RPC корабля будут теряться.");
        }

        ApplyAuthority();

        // Звук корабля (docs/audio-plan.md шаг 5): сам узел создаём КОДОМ —
        // тогда он есть у КАЖДОГО спавнящегося корабля (offline/сервер/клиент)
        // без ручной правки каждой сцены спавна. Но плееры живут НЕ в коде, а в
        // сцене `scenes/audio/ShipAudio.tscn` (поток/шина/3D-настройки видны в
        // редакторе): инстансируем её и вставляем инстанс под себя. Инстанс
        // узла — чистый слушатель: читает AppliedMask/DamageTakenCount родителя,
        // пишет звук, ничего не меняет в игре → автотесты и сеть не чувствительны.
        var audioScene = GD.Load<PackedScene>("res://scenes/audio/ShipAudio.tscn");
        if (audioScene != null)
            AddChild(audioScene.Instantiate<ShipAudio>());
        else
            AddChild(new ShipAudio()); // фолбэк: сцена не загружена

        // Ключ источника — Ship#{ShipNetId} (§3.1 п.6): при нескольких кораблях два
        // узла с именем "Ship" зальют в шину один ключ, и половина мира исчезнет из
        // панели. В offline адрес = 1, поэтому и там строка помечена Ship#1.
        DebugInfoBus.RegisterInfoSource($"Ship#{Net?.ShipNetId ?? 0}", () =>
        {
            // Шаг 4.10 (п.26): в панель дебаг-инфы добавлена строка HP (число) +
            // god mode + счётчик ударов. Health-узел есть у каждого корабля, но
            // защищаемся от null (напр. моментально удалённый ShipHealthState).
            string healthPart = "";
            if (GetNodeOrNull<ShipHealthState>("ShipHealthState") is { } h)
                healthPart = $"HP: {h.Hp}/{h.MaxHp}, god={(h.GodMode ? "on" : "off")}, " +
                             $"dmg#={h.DamageTakenCount}, lastDmg={h.LastDamage:F1}, ";
            return
                $"ship#{Net?.ShipNetId ?? 0}: |v| = {LinearVelocity.Length():F2} m/s, " +
                $"|w| = {AngularVelocity.Length():F2} rad/s, " +
                $"mass = {Mass:F1}, " +
                // Без auth/frozen/|err| реконсиляцию и смену пилота отлаживать нечем (§3.1 п.6).
                $"auth = {GetMultiplayerAuthority()}, pilot = {PilotPeerId}, " +
                $"mode = {(IsInteractionMode ? "INTERACT" : "PILOT")}, " +
                // Этап 6: режим «жидкого космоса» этого корабля (клавиша T):
                // без строки нечем проверить, что реплика флага доехала до пира.
                $"assist = {(PilotAssistLocal ? "ON" : "OFF")}, " +
                $"frozen = {Freeze}, " +
                // Шаг 5.13 (п.35): dock-фаза и адрес станции в сделке — без них
                // сделку в панели отладить нечем. Ключи добавлены, прежние
                // (mode/auth/frozen/HP) не переписаны — assert'ы 3/4 стадий целы.
                $"dock = {((DockState)(Net?.DockStateValue ?? 0))}, " +
                $"dockStn = {(Net != null && Net.DockStationNetId != 0 ? Net.DockStationNetId.ToString() : "—")}, " +
                // Модуль «посадочная площадка»: флаг «посадка» — корабль в зоне
                // детектора над площадкой (LandingPad/LandingZone).
                $"landing = {(IsInLandingZone ? "ON" : "OFF")}, " +
                // frame-plan шаг 10: активная фаза захвата — `cap: #child→#parent
                // v_rel=(…)` (кадр родителя и локальная скорость в нём). Без
                // захвата ключа cap в строке нет (не зашумлять панель).
                (Net != null && Net.CaptureParentNetId != 0
                    ? $"cap: #{Net.ShipNetId}→#{Net.CaptureParentNetId} v_rel=({LocalVelocity.X:F1},{LocalVelocity.Y:F1},{LocalVelocity.Z:F1}) m/s, "
                    : "") +
                $"netid = {Net?.ShipNetId ?? 0}, " +
                // Показатели stage2-plan §2.5: Server Tick (тикет серверной физики из
                // реплики NetState), Prediction Error (расхождение предсказания пилота
                // с эталоном), Interp Buffer (число снимков в буфере интерполяции) и
                // состояние интерполяции. Пинг (RTT) печатает строка «Net» NetworkManager.
                $"srvTick = {(Net == null ? "—" : Net.SimTick.ToString())}, " +
                $"predErr = {PredictionError:F3}, " +
                $"interpBuf = {_interpBuf.Count}, interpOn = {_interpolationEnabled}, " +
                healthPart +
                $"|err| = {(Net == null ? 0f : Net.NetPosition.DistanceTo(GlobalPosition)):F3}";
        });

        // Реестр кораблей по адресу: RPC про корабль идут по ShipNetId, не по пути (§4 В4 п.3).
        if (Net != null && Net.ShipNetId != 0)
        {
            NetworkManager.Instance?.RegisterShip(this);

            // §4 В4 п.2: сервер мог назначить пилота раньше, чем спавнер создал у
            // этого пира узел корабля, — забираем отложенное назначение сейчас.
            if (NetworkManager.Instance is { } nm &&
                nm.TryGetPilot(Net.ShipNetId, out int pending) &&
                pending != PilotPeerId)
                ApplyPilot(pending);
        }

        // Кнопки этого корабля под текущую роль (авторитет / не-авторитет).
        // Регистрация и снятие — ТОЛЬКО по ручкам этого корабля: см. _nudgeHandle.
        BuildDebugButtons();
    }

    public override void _ExitTree()
    {
        // Снимаем источник отладки по ключу Ship#{ShipNetId}: лямбда захватывает
        // этот узел, и после освобождения корабля (DespawnShip, §3.9 п.16) шина
        // звала бы мёртвую лямбду каждый кадр → ObjectDisposedException (§3.11 п.9).
        DebugInfoBus.RemoveInfoSource($"Ship#{Net?.ShipNetId ?? 0}");
        // added 2026-08: узел уходит — глушить chase-камеру и отпускать мышь
        // нужно и при удалении корабля пилотом: иначе current-камера игрока,
        // погашенная при V, так и осталась бы погашенной без владельца.
        ReleaseChaseCamera();
        ReleasePilotInput();
        // Кнопки — только свои, по ручкам (BUG-008-рецидив): снятие по метке задевает
        // кнопки других кораблей (у них та же метка законно). Ручки покрывают и
        // «страховку» из баг-листа: отложенная заявка в _pendingButtons убирается
        // ручкой же, узел-сирота с колбэком на мёртвый корабль не остаётся.
        RemoveDebugButtons();

        // §3.9 п.16: игрок, пристёгнутый к точкам этого корабля, — узел внутри
        // ShipHull/AttachPoints, и при удалении корабля был бы удалён вместе с ним.
        // Сначала отпускаем таких игроков в мировой корень (точка крепления к этому
        // моменту уже исчезнет из реестра: AttachPoint._ExitTree идёт раньше, чем
        // освобождается корабль), потом снимаем регистрацию.
        if (Net != null && Net.ShipNetId != 0)
        {
            foreach (var node in GetTree().GetNodesInGroup("player"))
            {
                if (node is Player p && GodotObject.IsInstanceValid(p) &&
                    p.IsAttached && p.AttachedTo!.OwnerNetId == Net.ShipNetId)
                {
                    GD.Print($"ship#{Net.ShipNetId}: удаляется, пристёгнутый игрок " +
                             "отстёгнут до удаления узла (§3.9 п.16)");
                    p.Detach();
                }
            }
            NetworkManager.Instance?.UnregisterShip(this);
        }
    }

    /// <summary>Смена пилота, инициированная сервером (`NetworkManager.SetPilot`,
    /// §4 В3 п.3 + В14=B): назначаются ПИЛОТЫ, а не авторитет — авторитет корабля
    /// у сервера не меняется НИКОГДА. Поэтому здесь НЕ вызывается
    /// SetMultiplayerAuthority: он рассылался бы по пирам и пересаживал бы
    /// физическую симуляцию на клиента, а сервер принял бы его позицию за факт.
    /// Меняются только роль пилота, ввод, камера и кнопка импульса.</summary>
    public void ApplyPilot(int peerId)
    {
        PilotPeerId = peerId;

        // Смена пилота: очередь ввода обнуляется, нижняя граница тика поднимается —
        // опоздавшие кадры прежнего пилота (unreliable-канал) не должны управлять
        // кораблём после отстёжки (§3.5 п.8; аналог удалённого гейта по SimTick).
        ResetInputQueue();

        ApplyAuthority();

        // §3.1 п.4: при смене пилота кнопки перерегистрируем вместе с ролью —
        // иначе у бывшего пилота остаётся кнопка, шлющая импульс в никуда.
        //
        // Во время `_Ready()` этот метод вызывается ДО BuildDebugButtons (реестр
        // пилотов читаем сразу после RegisterShip, а роль корабля в момент чтения
        // ещё не подтверждена) — тогда пересборку делает идущий следом
        // BuildDebugButtons, а здесь трогать кнопки нельзя: иначе каждая смена
        // пилота при спавне добавляла бы второй набор кнопок этого корабля.
        //
        // Пересобираем ТОЛЬКО если набор кнопок реально не соответствует роли
        // (_debugButtonsAuthority): сами кнопки гейтуются авторитетом, а при В14=B
        // пилот авторитет не получает (§3.5 п.8), так что обычная пристёжка/отстёжка
        // набор не меняет. Пересборка «на всякий случай» переставляла кнопку в
        // конец панели и ломала автотест инерции (Stage1Test п.25).
        // Кнопки пилота (ассист, выбор типа корабля) существуют только для
        // ЛОКАЛЬНОГО пилота — значит смена пилота сама по себе меняет набор,
        // даже когда авторитет не менялся (В14=B). Держим роль под руками:
        // сравнение с прежним пиром дешевле, чем пересборка на всякий случай.
        if (_debugButtonsBuilt && (_debugButtonsAuthority != HasAuthority
                                   || _debugButtonsPilot != PilotPeerId))
            BuildDebugButtons();

        GD.Print($"ship#{Net?.ShipNetId ?? 0}: pilot -> {peerId}, " +
                 $"local pilot = {IsLocalPilot}, auth = {GetMultiplayerAuthority()}, " +
                 $"frozen = {Freeze}");
    }

    /// <summary>
    /// Пересобрать поведение узла под текущий авторитет (§3.1 п.2). Вызывается из
    /// `_Ready()` и (шаг 3b) из обработчика смены авторитета — роль нельзя читать
    /// один раз, при В3=B авторитет меняется в рантайме.
    /// </summary>
    protected internal void ApplyAuthority()
    {
        // `IsMultiplayerAuthority()` при снятом peer (после Disconnect:
        // MultiplayerPeer = null) печатает ERROR «No multiplayer peer». Авторитет
        // узла при этом сохраняется — сравниваем номер напрямую.
        HasAuthority = Multiplayer.MultiplayerPeer is null or OfflineMultiplayerPeer
            ? GetMultiplayerAuthority() == (NetworkManager.Instance?.LocalAuthorityId ?? 1)
            : IsMultiplayerAuthority();

        // Шаг 2.3 (В14=B): авторитет корабля навсегда у сервера (id = 1), поэтому
        // `Freeze = !HasAuthority` = «заморожен у всех, кроме сервера» — ровно
        // правило Freeze из §3.5 п.8. Пилот-клиент заморожен ОБЯЗАТЕЛЬНО: он
        // интегрирует только своё предсказание (шаг 2.4), а не истину (§3.5 п.5
        // плана: забытая заморозка пилота = два интегратора на одном теле).
        //
        // Шаг 5.10 (п.29): dock-замок. Единственная точка записи Freeze — здесь,
        // поэтому «сервер ставит Freeze = true на Docked» живёт тоже здесь:
        // иначе ApplyPilot (→ ApplyAuthority) во время сделки молча сотрёт замок.
        // Проба tests/probes/probe_freeze_integrator.tscn доказала: у Frozen-тела
        // Godot НЕ вызывает `_IntegrateForces` (0 вызовов за 30 кадров), поэтому
        // замок — только на `Docked`, НЕ на `Latched`: в Capturing/Latched тело
        // обязана интегрировать серверная пружина (шаг 5.8), а плановое
        // «DockIsLatched()» из stage5-plan:116 убило бы доводку на 3 метрах.
        bool dockLocked = Net != null && (DockState)Net.DockStateValue == DockState.Docked;
        Freeze = !HasAuthority || dockLocked;
        FreezeMode = FreezeModeEnum.Static;

        // Страховка: если кто-то вернёт старую схему (авторитет = пилот-клиент),
        // сервер перестанет быть интегратором, и это молча сломает авторитетную
        // симуляцию. Такое изменение должно быть видно сразу.
        if (NetworkManager.Instance is { HasRealPeer: true } nm && nm.IsServer &&
            GetMultiplayerAuthority() != nm.LocalAuthorityId)
            GD.PrintErr($"ship#{Net?.ShipNetId ?? 0}: авторитет корабля = " +
                        $"{GetMultiplayerAuthority()}, а должен быть сервер " +
                        $"({nm.LocalAuthorityId}) — сервер потерял истину (§3.5 п.8)");

        // Сервер снимает состояние тела в `NetState` на физическом шаге (истина).
        // Пилоту физический процесс тоже нужен: на каждом своём шаге он отправляет
        // кадр ввода и ведёт локальный тик (§1.4/§1.6).
        SetPhysicsProcess(HasAuthority || IsLocalPilot);
        // Не-авторитет: процесс нужен для интерполяции ShipHull (шаг 8 плана);
        // в offline интерполяция не требуется, но и не мешает.
        SetProcess(!HasAuthority);

        // Шаг 2.2 (В14): движение считает FlightModel, а не движок. Флаг
        // `CustomIntegrator` включает вызов `_IntegrateForces`; включаем его
        // ТОЛЬКО авторитету, потому что у замороженного тела (`Freeze = true`
        // у не-авторитета) движок интегратор не зовёт вовсе, а два интегратора
        // на одном теле дали бы двойной шаг.
        CustomIntegrator = HasAuthority;

        // Мышь пилота приходит в `_Input`; ввод нужен ТОЛЬКО локальному пилоту
        // (шаг 2.3): сервер-авторитет читает кадры из очереди, остальные пиры —
        // тем более нет. Выключение ввода не-пилоту снимает риск, что чужой пир
        // накопит `_lookDelta` и отправит его в никуда.
        SetProcessInput(IsLocalPilot);
        if (!IsLocalPilot)
        {
            // Роли локального пилота нет: ни ввода, ни камеры; режим вида сбрасываем.
            ReleaseChaseCamera();
            ReleasePilotInput();
            _pilotChaseView = false;
        }
        else
        {
            // Пилот уже здесь (например, роль сменилась Offline → Host, а корабль
            // был создан до смены): сборщик мыши нужен и в этом случае.
            EnsurePilotInput();
            // Камера: по умолчанию — вид «из глаз» пристёгнутого пилота (его
            // Camera3D), chase-камера включается только по V (added 2026-08).
            ApplyPilotCamera();
        }
    }

    // ------------------------------------------------------------------
    // Интегрирование: модель вместо движка (шаг 2.2, В14)
    // ------------------------------------------------------------------

    /// <summary>Маска последнего кадра ввода, потреблённого на боевом шаге
    /// (пишет CacheFrameMask из FrameForStep — ровно один кадр за шаг). Хранится,
    /// чтобы правило захвата НЕ звало FrameForStep повторно (у сервера он изымает
    /// кадр из очереди). Значение 0 (нет шага) трактуется как «не двигается» =
    /// крейсер по предикату маски (cruise-capture-plan §2).</summary>
    private uint _lastFrameMask;

    /// <summary>Кадр, ИНТЕГРИРОВАННЫЙ на последнем физшаге этого узла: у
    /// локального пилота — его собственный кадр (клавиатура + мышь), у сервера
    /// с внешним пилотом — кадр из очереди пилота, у наблюдателя — кадр с
    /// репликой AppliedMask. Читается звуком (`ShipAudio`): раньше звук брал
    /// только `ServerInputFrame`, который заполняется лишь сервером с внешним
    /// пилотом, — у локального пилота маска всегда была 0 и RCS молчал
    /// (баг «не слышно РСУ и WASD»).</summary>
    public InputFrame LastStepFrame { get; private set; }

    /// <summary>Запомнить маску потреблённого шага и вернуть кадр как есть.</summary>
    private InputFrame CacheFrameMask(InputFrame f)
    {
        _lastFrameMask = f.Mask;
        LastStepFrame = f;
        return f;
    }

    /// <summary>
    /// Переключить режим пилотирования/взаимодействия (правая кнопка мыши).
    /// Публично — чтобы режим мог переключать не только мышь, но и UI-кнопка
    /// или тест. Работает только у локального пилота: у остальных пилотов мышь
    /// и курсор их окна к этому кораблю отношения не имеют.
    /// </summary>
    public void ToggleInteractionMode() => SetInteractionMode(!IsInteractionMode);

    /// <summary>Явно задать режим (шов тестов и UI-кнопок).</summary>
    public void SetInteractionMode(bool on)
    {
        if (!IsLocalPilot)
            return;
        if ((Mode == ControlMode.Interaction) == on)
            return;

        Mode = on ? ControlMode.Interaction : ControlMode.Pilot;

        // Накопленную мышь выбрасываем в обе стороны: в Interaction она не
        // нужна, а при возврате в Pilot старые пиксели (протасканные курсором
        // по UI) довернули бы нос в момент переключения.
        _pilotInput.InteractionMode = on;
        _pilotInput.ClearLookDelta();

        // Курсор в пилотировании 2.0 всегда свободен и виден (он и есть прицел),
        // поэтому переключать MouseMode между Visible/Captured не нужно. При
        // возврате в режим пилотирования возвращаем прицел-курсор в центр —
        // иначе нос рванул бы к точке, где курсор остался после кликов по UI.
        if (_capturedInput && !on)
            WarpPilotCursorToCenter();

        GD.Print($"ship#{Net?.ShipNetId ?? 0}: режим {(on ? "взаимодействия (прицел-курсор свободен)" : "пилотирования (доворот на курсор)")}");
    }

    // ==================================================================
    // Швы автотестов шага 2.2 (п.4-п.6)
    // ==================================================================

}
