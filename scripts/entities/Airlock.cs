using Godot;

namespace SpaceCorporation;

/// <summary>
/// Шлюз: переход между кораблём (кабина) и космосом через коробку с двумя
/// раздвижными дверьми.
///
/// Визуальная структура:
///   Airlock (Node3D)
///   ├── DoorExternal  — наружная дверь (открывается наружу, слой `Deck`)
///   ├── DoorInternal  — внутренняя дверь (открывается внутрь)
///   ├── ExternalPanel — InteractPanel НА наружной двери: Button1 «Открыть
///   │                   наружный люк» (вход в шлюз из космоса)
///   ├── InternalPanel — InteractPanel на внутренней двери со стороны кабины:
///   │                   Button1 «Открыть внутренний люк» (выход в шлюз)
///   └── InsidePanel   — InteractPanel внутри коробки: Button1 «Внутренняя»,
///                       Button2 «Наружная» (цикл шлюзования)
///
/// Контракт панелей (решение ТЗ: взаимодействие только через кнопки):
///   `InteractPanel` — посредник; владелец (`Airlock`) подписывается на
///   `ButtonPressed` и мапит имя кнопки в `HatchAction`. Отказ — красный
///   «ОТКАЗАНО» + причина на самой кнопке (не HUD-подсказка).
///
/// Состояние дверей (HatchState) валидируется сервером через `AirlockCycle`
/// на серверной копии позы игрока (F2.1); результат — атомарный broadcast
/// пары дверей всем пирам.
/// </summary>
public partial class Airlock : Node3D
{
    /// <summary>Группа шлюзов сцены (их ищет hover/взаимодействие).</summary>
    public const string GroupName = "airlock";

    /// <summary>Полотно наружной двери (в космос, +Z).</summary>
    [Export] public NodePath ExternalDoorPath { get; set; } = "DoorExternal";
    /// <summary>Полотно внутренней двери (в кабину, −Z).</summary>
    [Export] public NodePath InternalDoorPath { get; set; } = "DoorInternal";
    /// <summary>Панель-кнопка на наружной двери (вход из космоса).</summary>
    [Export] public NodePath ExtPanelPath { get; set; } = new NodePath("ExternalPanel");
    /// <summary>Панель-кнопка на внутренней двери (со стороны кабины).</summary>
    [Export] public NodePath IntPanelPath { get; set; } = new NodePath("InternalPanel");
    /// <summary>Панель с двумя кнопками внутри коробки шлюза.</summary>
    [Export] public NodePath InsidePanelPath { get; set; } = new NodePath("InsidePanel");

    public StaticBody3D ExternalDoor { get; private set; }
    public StaticBody3D InternalDoor { get; private set; }

    public bool ExternalOpen { get; private set; }
    public bool InternalOpen { get; private set; }

    /// <summary>Направление сдвига полотна при открытии (в локальных осях двери,
    /// нормировано). Только визуал: дыра в стене становится видна.</summary>
    [Export] public Vector3 SlideDir { get; set; } = Vector3.Right;

    /// <summary>Внутри ли точка мировой позиции коробки шлюза (габарит
    /// Airlock.tscn: x/z ±0.6 по локальным осям, y 0..2.2).</summary>
    public bool IsInsideWorld(Vector3 worldPos)
    {
        Vector3 local = ToLocal(worldPos);
        return Mathf.Abs(local.X) <= 0.6f && Mathf.Abs(local.Z) <= 0.6f
               && local.Y >= -0.2f && local.Y <= 2.2f;
    }

    public override void _Ready()
    {
        AddToGroup(GroupName);
        ExternalDoor = GetNodeOrNull<StaticBody3D>(ExternalDoorPath);
        InternalDoor = GetNodeOrNull<StaticBody3D>(InternalDoorPath);
        // Стартовое состояние: обе двери закрыты — шлюз герметичен.
        ExternalOpen = false;
        InternalOpen = false;
        SetDoor(ExternalDoor, false);
        SetDoor(InternalDoor, false);
        SetupButtons();
    }

    /// <summary>Гашение отказа по таймауту (кнопка сама не тик — у Area3D
    /// нет ProcessMode, вызываем из владельца).</summary>
    public override void _PhysicsProcess(double delta)
    {
        _extButton?.TickButton();
        _intButton?.TickButton();
        _insideInButton?.TickButton();
        _insideExtButton?.TickButton();
    }

    public void SetExternalOpen(bool open)
    {
        ExternalOpen = open;
        SetDoor(ExternalDoor, open);
    }

    public void SetInternalOpen(bool open)
    {
        InternalOpen = open;
        SetDoor(InternalDoor, open);
    }

    /// <summary>Полностью герметичен ли шлюз (обе двери закрыты) — условие,
    /// при котором разрешены открытие любой двери.</summary>
    public bool IsSealed => !ExternalOpen && !InternalOpen;

    // ==================================================================
    // Кнопки панелей (взаимодействие только через кнопки)
    // ==================================================================
    private PanelButton _extButton;       // «Открыть наружный люк»
    private PanelButton _intButton;       // «Открыть внутренний люк»
    private PanelButton _insideInButton;  // «Внутренняя» (внутри коробки)
    private PanelButton _insideExtButton; // «Наружная» (внутри коробки)
    private InteractPanel _extPanel;
    private InteractPanel _intPanel;
    private InteractPanel _insidePanel;

    private void SetupButtons()
    {
        _extPanel = GetNodeOrNull<InteractPanel>(ExtPanelPath);
        _intPanel = GetNodeOrNull<InteractPanel>(IntPanelPath);
        _insidePanel = GetNodeOrNull<InteractPanel>(InsidePanelPath);
        if (_extPanel == null || _intPanel == null || _insidePanel == null)
        {
            GD.PrintErr($"airlock@{GetPath()}: панели не найдены (ExternalPanel/" +
                        "InternalPanel/InsidePanel) — взаимодействие отключено");
            return;
        }

        _extButton = _extPanel.ButtonByName("Button1");
        _intButton = _intPanel.ButtonByName("Button1");
        _insideInButton = _insidePanel.ButtonByName("Button1");
        _insideExtButton = _insidePanel.ButtonByName("Button2");

        // Маппинг кнопок в действия (сервер валидирует через AirlockCycle):
        //   ExtPanel «Открыть наружный люк» / InsidePanel «Наружная» → OpenExternal;
        //   IntPanel «Открыть внутренний люк» / InsidePanel «Внутренняя» → OpenInternal.
        // Смысл («какую дверь реально открыть») решает OnPanelButton по позиции
        // игрока и состоянию: из кабины int-кнопка при закрытой ext открывает
        // ВНУТРЕННЮЮ дверь (выход в шлюз — единственный путь), а ext-кнопка
        // при закрытой int — тоже внутреннюю (другой путь в тот же шлюз).
        _extPanel.ButtonPressed += _ => OnPanelButton(HatchAction.OpenExternal);
        _intPanel.ButtonPressed += _ => OnPanelButton(HatchAction.OpenInternal);
        _insidePanel.ButtonPressed += name =>
            OnPanelButton(name == "Button1"
                ? HatchAction.OpenInternal
                : HatchAction.OpenExternal);

        RefreshButtons();
    }

    /// <summary>Нажатие кнопки: отправить действие (клиент — серверу,
    /// офлайн/сервер — локально) с привязкой кнопки для показа отказа.</summary>
    private void OnPanelButton(HatchAction action)
    {
        // Кнопка-источник отказа: запоминается до отправки (AcceptHatch
        // показывает «ОТКАЗАНО» на ней, если правило запретило переход).
        _pendingRefuseButton = ButtonForAction(action);

        // Toggle: если ЦЕЛЕВАЯ дверь уже открыта — закрыть её той же кнопкой.
        // Закрытие безопасно (вторая дверь остаётся как есть, инвариант
        // «обе открыты» не создаётся), поэтому правило AirlockCycle не
        // расширяем — закрываем локально с рассылкой.
        if (TryToggleClose(action))
            return;

        RequestHatch(action);
    }

    /// <summary>Целевая дверь кнопки: ext/«Наружная» — наружная,
    /// int/«Внутренняя» — внутренняя.</summary>
    private bool TargetsExternal(HatchAction action) => action == HatchAction.OpenExternal;

    /// <summary>Закрытие уже открытой целевой двери той же кнопкой.
    /// Возвращает true, если закрыли (игрок не отправит запрос на открытие).
    /// Правила:
    ///  - закрыть наружную: игрок не внутри шлюза ИЛИ внутренняя открыта
    ///    (иначе он заперся бы в шлюзе без выхода никуда);
    ///  - закрыть внутреннюю: игрок не внутри ИЛИ наружная открыта.</summary>
    private bool TryToggleClose(HatchAction action)
    {
        bool ext = TargetsExternal(action);
        if (ext ? !ExternalOpen : !InternalOpen)
            return false; // целевая дверь закрыта — открытие, не закрытие

        var nm = NetworkManager.Instance;
        if (nm is not { IsAuthoritySide: true })
            return false; // закрытие рождает авторитет (клиент шлёт открытие)
        Player? pl = FindSender(nm.SelfId);
        bool inside = pl != null && IsInsideWorld(pl.GlobalPosition);

        if (ext && inside && !InternalOpen)
        {
            _pendingRefuseButton?.Refuse("игрок внутри шлюза — наружную закрыть нельзя");
            return true;
        }
        if (!ext && inside && !ExternalOpen)
        {
            _pendingRefuseButton?.Refuse("игрок внутри шлюза — внутреннюю закрыть нельзя");
            return true;
        }
        ApplyDoors(ext ? false : ExternalOpen, ext ? InternalOpen : false);
        Rpc(nameof(RpcApplyDoorState), ext ? false : ExternalOpen, ext ? InternalOpen : false);
        return true;
    }

    /// <summary>Кнопка-источник отказа: игрок ВНУТРИ коробки — панель
    /// InsidePanel (Button1 «Внутренняя» / Button2 «Наружная»), снаружи —
    /// его собственная панель (ext-кнопка видна только снаружи, int — только
    /// изнутри; но нажатие приходит от локального игрока — берём ext/int).</summary>
    private PanelButton ButtonForAction(HatchAction action)
    {
        if (HatchCarrierInside())
            return action == HatchAction.OpenExternal ? _insideExtButton : _insideInButton;
        return action == HatchAction.OpenExternal ? _extButton : _intButton;
    }

    /// <summary>Живой игрок сейчас внутри коробки шлюза? (панели ext/int —
    /// снаружи: IntPanel сзади у двери, ExtPanel спереди)</summary>
    private bool HatchCarrierInside()
    {
        foreach (Node n in GetTree().GetNodesInGroup("player"))
        {
            if (n is not Player p || !GodotObject.IsInstanceValid(p))
                continue;
            if (p.Mode == EvaMode.Seat)
                continue;
            if (IsInsideWorld(p.GlobalPosition))
                return true;
        }
        return false;
    }

    /// <summary>Кнопка, которой показан последний отказ (для теста/отладки).</summary>
    public PanelButton LastRefuseButton => _pendingRefuseButton;

    private PanelButton _pendingRefuseButton;

    /// <summary>Пересчёт кнопок под состояние шлюза. Решение ТЗ: кнопки
    /// ВСЕГДА кликабельны — недоступное действие показывает отказ красным
    /// «ОТКАЗАНО» + причина, а не молча игнорирует.</summary>
    private void RefreshButtons()
    {
        if (_extButton != null) _extButton.SetText("Открыть наружный люк");
        if (_intButton != null) _intButton.SetText("Открыть внутренний люк");
        if (_insideInButton != null) _insideInButton.SetText("Внутренняя");
        if (_insideExtButton != null) _insideExtButton.SetText("Наружная");
    }

    private static void SetDoor(StaticBody3D door, bool open)
    {
        if (door == null) return;
        if (door is Door d) d.SetSlideOpen(open);
        else
        {
            var shape = door.GetNodeOrNull<CollisionShape3D>("Shape");
            if (shape != null) shape.Disabled = open;
        }
    }

    // ==================================================================
    // Сеть (F2.1: сервер — источник истины о дверях)
    // ==================================================================
    /// <summary>Клиент: отправить серверу намерение. Офлайн/сервер —
    /// исполнить то же правило локально.</summary>
    public void RequestHatch(HatchAction action)
    {
        var nm = NetworkManager.Instance;
        if (nm is not { IsClient: true })
        {
            AcceptHatch(nm?.SelfId ?? 1, action);
            return;
        }
        RpcId(1, nameof(RpcHatchRequest), (int)action);
    }

    /// <summary>Серверный приём намерения (гейт F2.1: только авторитет).</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
         TransferMode = MultiplayerPeer.TransferModeEnum.Reliable, TransferChannel = 1)]
    public void RpcHatchRequest(int action)
        => AcceptHatch(Multiplayer.GetRemoteSenderId(), (HatchAction)action);

    /// <summary>Серверная приёмка: правило `AirlockCycle` на серверном
    /// состоянии + близость игрока-отправителя по серверной копии его позы.
    /// При запрете — отказ на кнопке-источнике («ОТКАЗАНО» + причина).</summary>
    private void AcceptHatch(int senderPeer, HatchAction action)
    {
        var nm = NetworkManager.Instance;
        if (nm is not { IsAuthoritySide: true })
            return; // не авторитет — состояние дверей здесь не рождается

        Player pl = FindSender(senderPeer);
        if (pl == null
            || (!IsInsideWorld(pl.GlobalPosition)
                && pl.GlobalPosition.DistanceTo(GlobalPosition + Vector3.Up * 1f)
                    > Player.HatchRangeM * 1.5f))
        {
            GD.PrintErr($"airlock@{GetPath()}: намерение {action} без близости — отказ");
            _pendingRefuseButton?.Refuse("вы не у шлюза");
            return;
        }

        bool senderBoots = pl.GetMultiplayerAuthority() == nm.SelfId
            ? pl.Mode == EvaMode.Boots
            : pl.EvaRemoteMode() == EvaMode.Boots;
        var s = new HatchState
        {
            ExternalOpen = ExternalOpen,
            InternalOpen = InternalOpen,
            Inside = IsInsideWorld(pl.GlobalPosition),
            OnBoots = senderBoots,
        };
        // Смысл нажатия по позиции отправителя: снаружи панели «открыть шлюз»
        // — правило открывает ВНУТРЕННЮЮ дверь (единственный путь из корабля:
        // наружная остаётся закрыта, интерлок сохраняется); внутри коробки
        // ext-кнопка — прямой выход в космос (CycleOut), int-кнопка — выход
        // в кабину (CycleIn).
        var eff = action;
        if (action == HatchAction.OpenExternal)
            eff = s.Inside ? HatchAction.CycleOut : HatchAction.OpenInternal;
        else if (action == HatchAction.OpenInternal)
            eff = s.Inside ? HatchAction.CycleIn : HatchAction.OpenInternal;
        var d = AirlockCycle.Evaluate(s, eff);
        if (!d.Allowed)
        {
            _pendingRefuseButton?.Refuse(RejectReason(d.Reason));
            return;
        }

        ApplyDoors(d.ExternalOpen, d.InternalOpen);
        if (nm.IsClient)
            Rpc(nameof(RpcApplyDoorState), d.ExternalOpen, d.InternalOpen);
    }

    /// <summary>Поиск игрока-отправителя по его multiplayer-authority.</summary>
    private Player FindSender(int peer)
    {
        foreach (Node n in GetTree().GetNodesInGroup("player"))
            if (n is Player p && GodotObject.IsInstanceValid(p)
                && p.GetMultiplayerAuthority() == peer)
                return p;
        return null;
    }

    /// <summary>Рассылка итоговой пары дверей всем пирам (и себе).</summary>
    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false,
         TransferMode = MultiplayerPeer.TransferModeEnum.Reliable, TransferChannel = 1)]
    private void RpcApplyDoorState(bool externalOpen, bool internalOpen)
    {
        if (NetworkManager.Instance is { IsAuthoritySide: true })
            return;
        ApplyDoors(externalOpen, internalOpen);
    }

    /// <summary>Атомарное применение пары дверей (инвариант «обе открыты»
    /// недостижим: пара приходит из правила целиком).</summary>
    private void ApplyDoors(bool externalOpen, bool internalOpen)
    {
        ExternalOpen = externalOpen;
        InternalOpen = internalOpen;
        SetDoor(ExternalDoor, externalOpen);
        SetDoor(InternalDoor, internalOpen);
        RefreshButtons();
    }

    /// <summary>Совместимость: старый точечный API (тесты, стенды) — прямой
    /// сдвиг дверей без правила (используется в оффлайн-сетапах).</summary>
    public void ApplyDoorState(bool externalOpen, bool internalOpen)
        => ApplyDoors(externalOpen, internalOpen);

    /// <summary>Текст отказа для кнопок (человекочитаемо, поreject-причине).</summary>
    private static string RejectReason(HatchReject r) => r switch
    {
        HatchReject.None => "",
        HatchReject.NotSealed => "шлюз не герметичен",
        HatchReject.OutsideNotAtDoor => "вы не у двери",
        _ => "действие недоступно",
    };
}