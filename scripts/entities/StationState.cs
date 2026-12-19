using Godot;

namespace SpaceCorporation;

/// <summary>
/// Узел-хранилище сетевого состояния станции (Этап 4, шаг 4.2). По образцу
/// <see cref="TargetState"/>: висит дочерним узлом у корня станции
/// (`Station.tscn`), настраивается `MultiplayerSynchronizer` с `RootPath = ".."`,
/// а `StationReplication.tres` адресует свойства от RootPath (`StationState:NetPosition`).
///
/// Станция — СТАТИКА: у неё нет симулируемого состояния, поэтому в конфиге у всех
/// свойств replication_mode = 0 (Never) и spawn = true: пир получает позицию,
/// поворот и адрес ОДИН РАЗ вместе с узлом (спавн-снимок, шаг 4.3). Дельт нет —
/// станция никуда не двигается в этой стадии (Этап 5 добавит HP/таран).
///
/// Адрес — ОБЩИЙ счётчик NetworkManager.NextNetId() (§3.4 п.2: одна нумерация на
/// все спавнящиеся объекты, id Ship/Target/Station не сталкиваются).
///
/// Свойства ОБЯЗАНЫ быть `[Export] public ... { get; set; }` — иначе реплика и
/// спавн-снимок молча не приходят (§3.11 п.2).
/// </summary>
public partial class StationState : Node
{
    /// <summary>Адрес станции из общего счётчика. Реплицируется спавн-снимком:
    /// без него клиент не сопоставит узел с реестром станций (реестр нужен
    /// Этапу 5 для RPC-действий со станцией и проверки OwnerNetId у DockingPoint).</summary>
    [Export] public int StationNetId { get; set; }

    /// <summary>Максимум здоровья. Станцию можно таранить только в Этапе 5, но
    /// поле закладывается сейчас (спавн-снимок, Never), чтобы конфиг станции не
    /// менялся потом.</summary>
    [Export] public int MaxHp { get; set; } = 5000;

    /// <summary>Поза станции в мире. Спавн-снимок (spawn=true, Never): станция
    /// статична, дельты не нужны.</summary>
    [Export] public Vector3 NetPosition { get; set; }
    [Export] public Quaternion NetRotation { get; set; } = Quaternion.Identity;

    // ─────────── Фикс урона по станции (выстрелы по станции) ───────────
    // Станция теперь цель хитскана: Hp/щит пишет ТОЛЬКО авторитет (сервер/offline)
    // из ProcessPendingFires — как у ShipHealthState; пиры получают значения
    // репликой OnChange (StationReplication.tres).

    private int _hp = 5000;
    /// <summary>Текущее здоровье станции. Пишет только авторитет (серверный
    /// хитскан); пиры получают репликой.</summary>
    [Export] public int Hp
    {
        get => _hp;
        set
        {
            var nm = NetworkManager.Instance;
            if (nm != null && !nm.IsAuthoritySide)
                GD.PrintErr($"StationState#{StationNetId}: запись Hp = {value} на " +
                            "клиенте — урон станции считает только сервер.");
            _hp = value;
        }
    }

    private int _shield = 1500;
    /// <summary>Щит станции: сначала гасит урон, потом очередь на Hp.</summary>
    [Export] public int Shield
    {
        get => _shield;
        set
        {
            var nm = NetworkManager.Instance;
            if (nm != null && !nm.IsAuthoritySide)
                GD.PrintErr($"StationState#{StationNetId}: запись Shield = {value} на " +
                            "клиенте — щит станции считает только сервер.");
            _shield = value;
        }
    }

    /// <summary>Максимум щита станции (репликуется спавн-снимком).</summary>
    [Export] public int MaxShield { get; set; } = 1500;

    // ─────────────────── FACTIONS-plan Этап A: род станции ───────────────────
    // «Род» станции (byte enum <c>FactionId</c>): станция принадлежит фракции
    // (у станции есть «командир» — пассивный эквивалент NPC-пилота, Q6 плана:
    // станция реагирует на атаку так же, как корабль). Пишет ТОЛЬКО авторитет
    // при спавне; транспорт — спавн-снимок + ON_CHANGE (редкое поле).

    /// <summary>Род станции (<c>(FactionId)FactionIdValue</c>), 0 = нет рода.</summary>
    [Export] public byte FactionIdValue { get; set; } = (byte)FactionId.None;

    // ─────────────────── Этап 5 (шаг 5.2): стыковка ───────────────────
    // Единый писатель этих трёх полей — СЕРВЕР-авторитет (он же писатель полей
    // Hp у корабля, Этап 4 шаг 4.5): станция — приёмник. Типизированный доступ
    // — через обёртки Station.DockingState (Godot не реплицирует enum-свойства,
    // в буфере лежит byte, порядок значений зафиксирован в DockState).

    /// <summary>«Огни горят»: сервер разрешил стыковку этого корабля к станции.
    /// Спавн-снимок + OnChange-дельта (StationReplication.tres).</summary>
    [Export] public bool DockApproved { get; set; }

    /// <summary>Адрес корабля, которому разрешена/идёт стыковка (0 — нет).</summary>
    [Export] public int DockShipNetId { get; set; }

    /// <summary>Фаза сделки как <c>byte</c> (значения <see cref="DockState"/>).</summary>
    [Export] public byte DockStateValue { get; set; }

    /// <summary>Адрес выдаёт сервер ДО AddChild (по образцу
    /// <see cref="TargetState._EnterTree"/>); на клиенте узел создаёт спавнер, и
    /// StationNetId придёт с репликой. Клиенту адрес не выдаём (Role==Client).</summary>
    public override void _EnterTree()
    {
        NetworkManager.Instance?.AssignStationNetIdIfUnset(this);
    }

    public override void _Ready()
    {
        NetworkManager.Instance?.RegisterStation(this);
    }

    public override void _ExitTree()
    {
        NetworkManager.Instance?.UnregisterStation(this);
    }
}
