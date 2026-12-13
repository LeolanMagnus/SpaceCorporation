using Godot;

namespace SpaceCorporation;

/// <summary>
/// HUD-слой в стиле X4 (hud-plan.md). Живёт на CanvasLayer layer=5 — ниже
/// DebugLayer (layer=10), чтобы F3-панель никогда не перекрывалась HUD.
/// Всё дерево UI описано в scenes/HudLayer.tscn — код только связывает и
/// обновляет (правило проекта, как у DebugLayer).
///
/// Слоты (по композиционной сетке X4):
///   Center/Crosshair      — прицельная марка (рисуется кодом, Crosshair.cs);
///   BottomLeft/StatusPanel— статус-бар своего корабля (Этап H2);
///   BottomRight/RadarPanel— мини-карта: ПОКА заглушка, радар — по radar-plan;
///   TopLeft/WorldTag      — режим мира / сеть (Этап H6);
///   TopRight/ObjectivePanel — цель и задача (Этап H6).
///
/// Хоткей H (`hud_toggle`) — полностью спрятать/показать HUD.
/// Все панели прижаты к углам якорями и ограничены по ширине с autowrap —
/// элементы влезают в экран любого размера, текст переносится.
/// </summary>
public partial class HudLayer : CanvasLayer
{
    private Control _hudRoot = null!;

    // Слоты-заглушки H1 — публичные, чтобы Этапы H2/H3/H6 заполняли их, не трогая сцену.
    private Label _lblWorldTag = null!;
    private Label _lblObjective = null!;

    // Радар (radar-plan, R2): источник контактов и панель-виджет.
    private RadarSource _radarSource = null!;
    private RadarPanel _radarView = null!;

    // Статус-бар (H2): узлы из сцены.
    private Label _lblShipClass = null!;
    private ProgressBar _barHp = null!;
    private Label _lblHp = null!;
    private ProgressBar _barShield = null!;
    private Label _lblShield = null!;
    private Label _lblSpeed = null!;
    private Label _lblModes = null!;

    // Правка 7-й части: индикатор режима магнитных ботинок — яркая строка под
    // режимными аббревиатурами, горит только пока локальный игрок в `Boots`
    // (в скафандровом джетпаке и кресле её нет).
    private Label _lblBootsInd = null!;
    private Label _lblDockedInd = null!;

    // frame-plan шаг 7: локальная скорость в кадре родителя (LOC) + метка
    // захвата. Рисуются только при активной фазе захвата.
    private Label _lblLocSpeed = null!;
    private Label _lblCaptured = null!;
    private float _hudLocDt;                 // delta текущего кадра _Process
    private const float HudLocTau = 0.3f;    // сглаживание v_rel для HUD (R7)
    private float _hudLocSm;
    private bool _hudLocInit;

    // Целеуказание (H3): сервис и маркер из сцены.
    private TargetingService _targeting = null!;
    private TargetOverlay _targetMarker = null!;

    // Круговое меню контекстных действий (Tab): кольцо из 8 секторов вокруг
    // центра экрана; вызов/закрытие — в _UnhandledInput.
    private RadialMenu _radialMenu = null!;
    // Меню радиосвязи (П2): панель в нише статус-панели после успешного радиовызова.
    private CommlinkMenu _commlinkMenu = null!;
    // Стрелка к посадочной платформе (П5): направление после «посадка разрешена».
    private DockArrow _dockArrow = null!;
    // Голографическая схема выравнивания (П6): центр экрана в зоне площадки.
    private AlignOverlay _alignOverlay = null!;

    // Марка пилотирования 2.0 (AimReticle): слой прицела (курсор-перекрестие,
    // пунктир, галочки) горит только когда локальный пир реально ведёт корабль
    // в режиме пилота (не в режиме взаимодействия).
    private AimReticle _reticle = null!;

    // UX-правка (гейт посадки): подсказка над перекрестием EVA-игрока —
    // «F сесть за штурвал», когда луч прицела смотрит на панель управления, и
    // «F отстегнуться», когда игрок сидит в кресле, занятом через панель.
    // Текст строится из hover-хита игрока (тот же хит, что читает F: «что
    // подсказано — то и действует»), позиция — точка прицела (курсор/центр).
    private Label _lblSeatHint = null!;
    private string _seatHintText = "";

    // Комм-лог (H6): 6 слотов Label, кольца событий HudEventBus + возраст строк.
    private readonly Label[] _commLabels = new Label[6];
    private readonly double[] _commAge = new double[6];
    private int _commCount;          //.сколько слотов занято (0..6), 0 — самый свежий

    /// <summary>Видим ли HUD (хоткей H).</summary>
    public bool HudVisible { get; private set; } = true;

    public override void _Ready()
    {
        _hudRoot = GetNode<Control>("HudRoot");

        _lblWorldTag = GetNode<Label>("HudRoot/TopLeft/WorldTag/LblWorldTag");
        _lblObjective = GetNode<Label>("HudRoot/TopRight/ObjectivePanel/LblObjective");

        _lblShipClass = GetNode<Label>("HudRoot/BottomLeft/StatusPanel/StatusBox/ShipClass/LblShipClass");
        _barHp = GetNode<ProgressBar>("HudRoot/BottomLeft/StatusPanel/StatusBox/Bars/HpBox/HpBar");
        _lblHp = GetNode<Label>("HudRoot/BottomLeft/StatusPanel/StatusBox/Bars/HpBox/LblHp");
        _barShield = GetNode<ProgressBar>("HudRoot/BottomLeft/StatusPanel/StatusBox/Bars/ShieldBox/ShieldBar");
        _lblShield = GetNode<Label>("HudRoot/BottomLeft/StatusPanel/StatusBox/Bars/ShieldBox/LblShield");
        _lblSpeed = GetNode<Label>("HudRoot/BottomLeft/StatusPanel/StatusBox/SpeedBox/LblSpeed");
        _lblModes = GetNode<Label>("HudRoot/BottomLeft/StatusPanel/StatusBox/ModeBox/LblModes");

        // Индикатор магнитных ботинок (правка 7-й части): строка в ModeBox под
        // аббревиатурами режимов. Янтарно-жёлтый + жирный — «присоска к палубе»
        // должна считаться мгновенно, т.к. от неё зависит поведение мыши/прыжка.
        _lblBootsInd = new Label
        {
            Visible = false,
            Text = "⚓ МАГНИТНЫЕ БОТИНКИ",
        };
        _lblBootsInd.AddThemeColorOverride("font_color", new Color(1f, 0.75f, 0.15f));
        var bootsBold = new SystemFont
        {
            FontNames = new[] { "Segoe UI", "Arial", "sans-serif" },
            FontWeight = 700,
        };
        _lblBootsInd.AddThemeFontOverride("font", bootsBold);
        GetNode<Control>("HudRoot/BottomLeft/StatusPanel/StatusBox/ModeBox").AddChild(_lblBootsInd);

        // Механика посадки, шаг П4 бага-фикса: статус ИГРОКА «DOCKED» (пристыкован)
        // отдельной строкой под индикатором ботинок. Раньше «DOCKED» появлялся
        // только у пилота в кресле (строка режимов); игрок, вышедший из шлюза на
        // палубу станции, не понимал, получил ли он статус «пристыкован».
        _lblDockedInd = new Label
        {
            Visible = false,
            Text = "⚓ DOCKED — ВЫ ПРИСТЫКОВАНЫ",
        };
        _lblDockedInd.AddThemeColorOverride("font_color", new Color(0.35f, 0.9f, 0.5f));
        _lblDockedInd.AddThemeFontOverride("font", bootsBold);
        GetNode<Control>("HudRoot/BottomLeft/StatusPanel/StatusBox/ModeBox").AddChild(_lblDockedInd);

        // frame-plan шаг 7: LOC-строка и метка захвата — создаём кодом и
        // кладём в SpeedBox под обычную скорость; стиль — синий жирный (§8.7).
        _lblLocSpeed = new Label { Visible = false };
        _lblLocSpeed.AddThemeColorOverride("font_color", new Color(0.35f, 0.7f, 1f));
        // Жирный: у FontVariation веса нет (Godot 4), вес умеет только SystemFont.
        var bold = new SystemFont
        {
            FontNames = new[] { "Segoe UI", "Arial", "sans-serif" },
            FontWeight = 700,
        };
        _lblLocSpeed.AddThemeFontOverride("font", bold);
        _lblCaptured = new Label { Visible = false };
        _lblCaptured.AddThemeColorOverride("font_color", new Color(0.35f, 0.7f, 1f));
        _lblCaptured.AddThemeFontOverride("font", bold);
        var speedBox = GetNode<Control>("HudRoot/BottomLeft/StatusPanel/StatusBox/SpeedBox");
        speedBox.AddChild(_lblLocSpeed);
        speedBox.AddChild(_lblCaptured);

        _targeting = GetNode<TargetingService>("TargetingService");
        _targetMarker = GetNode<TargetOverlay>("HudRoot/TargetOverlay");
        // Баг «выделение в локе в режиме пилотирования»: клик-выделение целей
        // живёт только в режиме взаимодействия — ворота по локальному кораблю.
        _targetMarker.LocalShipGate = GetMyShip;
        _reticle = GetNode<AimReticle>("HudRoot/AimReticle");

        // Круговое меню: доступность «Связи с целью» читается из TargetingService.
        _radialMenu = GetNode<RadialMenu>("HudRoot/RadialMenu");
        _radialMenu.Targeting = _targeting;

        // Меню радиосвязи (П2, docs/landing-mechanic-plan.md): строится кодом в
        // нише статус-панели BottomLeft; открывается по успешному ответу на
        // радиовызов из кругового меню («Связь с целью»).
        _commlinkMenu = new CommlinkMenu { Name = "CommlinkMenu" };
        GetNode<Control>("HudRoot/BottomLeft").AddChild(_commlinkMenu);
        _commlinkMenu.OnDockRequested = RequestDockFromCommlink;
        _commlinkMenu.OnDockCancelRequested = CancelDockFromCommlink;
        _commlinkMenu.OnUndockRequested = UndockFromCommlink;
        _commlinkMenu.OnCloseRequested = CloseCommlinkMenu;
        _radialMenu.OnCommlinkCalled = OnCommlinkCalled;

        // Подсказка посадки над перекрестием (создаётся кодом — она не несут
        // ни текстуру, ни макет, только текст у прицела): не перехватывает мышь,
        // рисуется поверх всех панелей (добавлена последней в HudRoot).
        _lblSeatHint = new Label
        {
            Name = "SeatHintLabel",
            MouseFilter = Control.MouseFilterEnum.Ignore,
            HorizontalAlignment = HorizontalAlignment.Center,
            GrowHorizontal = Control.GrowDirection.Both,
            GrowVertical = Control.GrowDirection.Both,
            Visible = false,
        };
        _lblSeatHint.AddThemeColorOverride("font_color", HudTheme.TextAccent);
        _lblSeatHint.AddThemeColorOverride("font_outline_color", HudTheme.TextDim);
        _lblSeatHint.AddThemeConstantOverride("outline_size", 4);
        _hudRoot.AddChild(_lblSeatHint);

        // Стрелка направления на посадочную платформу (П5): видна, пока у
        // локального корабля одобрена посадка (Approved) и цель жива.
        _dockArrow = new DockArrow { Name = "DockArrow", Visible = false };
        _hudRoot.AddChild(_dockArrow);

        // Голографическая схема выравнивания (П6 + П12): появляется в фазе
        // Approved, когда свой корабль входит в зону посадочной площадки цели.
        // П12: отдельная сцена scenes/AlignOverlay.tscn — каждая ось (Offset,
        // Roll, AimDot) своим узлом со своим спрайтом дизайнера.
        _alignOverlay = GD.Load<PackedScene>("res://scenes/AlignOverlay.tscn")
            .Instantiate<AlignOverlay>();
        _alignOverlay.Name = "AlignOverlay";
        _alignOverlay.Visible = false;
        _hudRoot.AddChild(_alignOverlay);

        // Комм-лог (H6): слоты + подписка на шину событий.
        for (int i = 0; i < _commLabels.Length; i++)
            _commLabels[i] = GetNode<Label>($"HudRoot/TopRight/CommlinkPanel/CommlinkBox/LblComm{i}");
        if (HudEventBus.Instance != null)
        {
            HudEventBus.Instance.OnEvent += CommPush;
            // Поздний подписчик не теряет последние строки: снимаем кольцо шины.
            foreach (var s in HudEventBus.Instance.Snapshot())
                CommPush(s);
        }

        ApplyTheme();
        SetPlaceholderTexts();
    }

    /// <summary>Один источник стиля для всех панелей — HudTheme (правило §4).</summary>
    private void ApplyTheme()
    {
        SetPanelStyle("HudRoot/TopLeft/WorldTag");
        SetPanelStyle("HudRoot/TopRight/ObjectivePanel");
        SetPanelStyle("HudRoot/BottomLeft/StatusPanel");

        var radarPanel = GetNode<PanelContainer>("HudRoot/BottomRight/RadarPanel");
        radarPanel.AddThemeStyleboxOverride("panel", HudTheme.PanelStyle());

        // Радар (radar-plan R2): источник контактов кормит панель-виджет;
        // клики панели выбирают цель через TargetingService.
        _radarSource = GetNode<RadarSource>("RadarSource");
        _radarView = GetNode<RadarPanel>("HudRoot/BottomRight/RadarPanel/RadarBox/RadarView");
        _radarView.Source = _radarSource;
        _radarView.Targeting = _targeting;
        _radarSource.TargetingServiceRef = _targeting;
        // Ворота режима для клик-выбора по блипам (см. LocalShipGate у панели).
        _radarView.LocalShipGate = GetMyShip;
    }

    private void SetPanelStyle(string path)
    {
        var p = GetNode<PanelContainer>(path);
        p.AddThemeStyleboxOverride("panel", HudTheme.PanelStyle());
    }

    /// <summary>Тексты-заглушки H1: показывают сетку HUD до прихода данных.</summary>
    private void SetPlaceholderTexts()
    {
        _lblWorldTag.Text = "OFFLINE";
        _lblObjective.Text = "No target";
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_commlinkMenu.IsCommlinkOpen && @event is InputEventKey esc
            && esc.Pressed && esc.Keycode == Key.Escape)
        {
            CloseCommlinkMenu();
            return;
        }
        // П2: выбор строки радиоменю клавишами 1..5 (верхний/нижний ряд).
        if (_commlinkMenu.IsCommlinkOpen && @event is InputEventKey dk && dk.Pressed
            && !dk.Echo && dk.PhysicalKeycode >= Key.Key1
            && dk.PhysicalKeycode <= Key.Key5)
        {
            _commlinkMenu.ChooseByKey((int)(dk.PhysicalKeycode - Key.Key1));
            GetViewport().SetInputAsHandled();
            return;
        }
        if (_radialMenu.IsOpen && @event is InputEventKey esc2
            && esc2.Pressed && esc2.Keycode == Key.Escape)
        {
            _radialMenu.Close();
            GetViewport().SetInputAsHandled();
            return;
        }
        if (@event.IsActionPressed("radial_menu"))
        {
            // Tab — круговое меню: кольцо открыто, пока клавиша зажата;
            // отпустили — закрылось. (Открытие/закрытие и выбор работают
            // в любом режиме.)
            if (_radialMenu.IsOpen
                && @event is InputEventKey rk && rk.Pressed && rk.Keycode == Key.Enter)
                _radialMenu.ActivateHovered();
            else if (!_radialMenu.IsOpen)
                _radialMenu.Open();
            GetViewport().SetInputAsHandled();
        }
        else if (@event.IsActionReleased("radial_menu"))
        {
            // Отпустили Tab — кольцо закрывается, и в этот момент ВЫБИРАЕТСЯ
            // сектор, который был подсвечен (не кликом).
            _radialMenu.Close(commit: true);
            GetViewport().SetInputAsHandled();
        }
        else if (@event.IsActionPressed("hud_toggle"))
        {
            ToggleHud();
            GetViewport().SetInputAsHandled();
        }
        else if (@event.IsActionPressed("target_cycle"))
        {
            // Y (бывш. Tab, теперь занят круговым меню) — цикл целей (H3).
            // Сервис живёт рядом на HudLayer.
            // Баг «лок-он в режиме пилотирования»: смена цели — только в
            // режиме взаимодействия (в полёте Tab лок-он не ставит).
            Ship? mineC = GetMyShip();
            if (mineC != null && !mineC.IsInteractionMode) return;
            _targeting.CycleNext();
            _targetMarker.QueueRedraw();
            GetViewport().SetInputAsHandled();
        }
        else if (@event.IsActionPressed("hud_labels"))
        {
            // L — показать/скрыть подписи целей (H3).
            _targetMarker.LabelsOn = !_targetMarker.LabelsOn;
            _targetMarker.QueueRedraw();
            GetViewport().SetInputAsHandled();
        }
        else if (@event is InputEventKey k && k.Pressed && k.Keycode == Key.R
                 && k.ShiftPressed)
        {
            // Shift+R — перебор режимов дальности радара (Near→Mid→Long→Auto).
            // Проверяем ДО hud_radar: одиночная R скрывает панель.
            _radarView.CycleMode();
            GetViewport().SetInputAsHandled();
        }
        else if (@event.IsActionPressed("hud_radar"))
        {
            // R — показать/скрыть радар (radar-plan R2). Прямо всю панель
            // BottomRight: и кольцо, и подпись «RADAR» — как переключение окна.
            var panel = GetNode<Control>("HudRoot/BottomRight/RadarPanel");
            panel.Visible = !panel.Visible;
            GetViewport().SetInputAsHandled();
        }
    }

    /// <summary>H: полностью спрятать/показать HUD (не трогаем DebugLayer).</summary>
    public void ToggleHud()
    {
        HudVisible = !HudVisible;
        _hudRoot.Visible = HudVisible;
    }

    /// <summary>Радиовызов из кругового меню («Связь с целью», П2). Исход связи
    /// сейчас симулируется всегда успешным ответом (заглушка): открывается меню
    /// радиосвязи в нише статус-панели. Ветка отказа заложена: цель не станция с
    /// посадочной площадкой — connection «не установлена» для посадки, меню всё
    /// равно открывается (3 заглушечные опции без «посадки»).
    /// TODO(П2.1): сетка отказов (нет ответа / отказ) — по ТЗ.
    /// </summary>
    private void OnCommlinkCalled(string targetName)
    {
        bool dockOption = CommlinkDockTarget() != null;
        // П3-правки: «Отменить посадку» — когда у нашего корабля живое
        // разрешение (фаза Approved: огни горят, захват ещё не начался).
        bool cancelOption = DockApprovedActive();
        // undock-plan: «Отстыковаться» — когда наш корабль стоит Docked
        // (гейты пилота/фазы — на сервере, здесь лишь видимость строки).
        bool undockOption = MyShipDockedActive();
        _commlinkMenu.Open(targetName, dockOption, cancelOption, undockOption);
        GetNode<Control>("HudRoot/BottomLeft/StatusPanel").Visible = false;
    }

    /// <summary>Есть ли у локального корабля живое разрешение на посадку
    /// (фаза Approved — стрелка/огни горят, отмена ещё возможна).</summary>
    private bool DockApprovedActive()
    {
        var ship = GetMyShip();
        if (ship?.Net == null || !ship.IsLocalPilot)
            return false;
        var phase = (DockState)ship.Net.DockStateValue;
        return phase == DockState.Approved && ship.Net.DockStationNetId != 0;
    }

    /// <summary>Стоит ли локальный корабль Docked (строка «Отстыковаться»,
    /// undock-plan; «сиротский Docked» нового пилота тоже даёт строку).</summary>
    private bool MyShipDockedActive()
    {
        var ship = GetMyShip();
        return ship?.Net != null && ship.IsLocalPilot
               && (DockState)ship.Net.DockStateValue == DockState.Docked;
    }

    /// <summary>Закрыть меню радиосвязи и вернуть статус-панель (общий путь для
    /// Esc/ПКМ/выбора опции).</summary>
    private void CloseCommlinkMenu()
    {
        if (!_commlinkMenu.IsCommlinkOpen)
            return;
        _commlinkMenu.Close();
        GetNode<Control>("HudRoot/BottomLeft/StatusPanel").Visible = true;
    }

    /// <summary>Цель радиосвязи, у которой есть посадочная площадка (станция с
    /// LandingPad), или null (ТЗ П2: опция «Запросить посадку» видна только
    /// если у цели есть площадка; проверка типоразмера — в П3).</summary>
    private Station? CommlinkDockTarget()
    {
        var nm = NetworkManager.Instance;
        if (nm == null || _targeting.TargetNode == null
            || !GodotObject.IsInstanceValid(_targeting.TargetNode))
            return null;
        // Цель — StationState из реестра станций (targeting-plan).
        if (_targeting.TargetNode is StationState st)
        {
            var station = nm.FindStationNode(st.StationNetId);
            return station != null && station.LandingPad != null ? station : null;
        }
        return null;
    }

    /// <summary>Выбор «Запросить посадку» в меню радиосвязи. П2 — переход к
    /// процедуре через RequestDocking (гейты В17/зоны уже в пути кода); П3
    /// добавит проверку типоразмера площадки и сообщения об исходе.</summary>
    private void RequestDockFromCommlink()
    {
        CloseCommlinkMenu();
        var station = CommlinkDockTarget();
        var ship = GetMyShip();
        if (station == null || ship == null || !ship.IsLocalPilot)
        {
            HudEventBus.Report("Посадка: запрос невозможен (нужен свой корабль и цель-станция)");
            return;
        }
        ship.RequestDocking(station.State?.StationNetId ?? 0, fromCommlink: true);
    }

    /// <summary>Выбор «Отменить посадку» в меню радиосвязи (П3-правки):
    /// отзыв живого разрешения — гасит огни и стрелку. Путь через сервер
    /// (или прямой вызов на авторитете), как и запрос.</summary>
    private void CancelDockFromCommlink()
    {
        CloseCommlinkMenu();
        var ship = GetMyShip();
        if (ship == null || !ship.IsLocalPilot)
        {
            HudEventBus.Report("Отмена посадки: нужен свой корабль под управлением");
            return;
        }
        ship.RequestDockCancel(fromCommlink: true);
    }

    /// <summary>Выбор «Отстыковаться» в меню радиосвязи (undock-plan): намерение
    /// пилота расстаться со станцией; путь через сервер (или прямой вызов на
    /// авторитете), гейты пилота/фазы — в AcceptUndockFrom.</summary>
    private void UndockFromCommlink()
    {
        CloseCommlinkMenu();
        var ship = GetMyShip();
        if (ship == null || !ship.IsLocalPilot)
        {
            HudEventBus.Report("Отстыковка: нужен свой корабль под управлением");
            return;
        }
        ship.RequestUndock();
    }

    /// <summary>Стрелка к платформе (П5): показываем, только когда у локального
    /// корабля одобрена посадка (фаза Approved/Capturing) и станция цели жива;
    /// иначе скрываем. Цель — мировая точка DockPointGlobal станции.</summary>
    private void UpdateDockArrow()
    {
        var nm = NetworkManager.Instance;
        var ship = GetMyShip();
        bool show = false;
        if (nm != null && ship?.Net != null && _dockArrow != null)
        {
            var phase = (DockState)ship.Net.DockStateValue;
            if (phase >= DockState.Approved && phase < DockState.Latched
                && ship.Net.DockStationNetId != 0)
            {
                var station = nm.FindStationNode(ship.Net.DockStationNetId);
                if (station != null)
                {
                    _dockArrow.ShowAt(station.DockPointGlobal);
                    show = true;
                }
            }
        }
        if (!show && _dockArrow != null && _dockArrow.IsActive)
            _dockArrow.HideArrow();
    }

    /// <summary>Голографическая схема выравнивания (П6): показываем, когда
    /// локальный пилот ведёт корабль с разрешённой посадкой (фаза Approved или
    /// уже Capturing) и корабль у площадки цели. Диапазон, а не «ровно
    /// Approved»: у площадки авто-захват (TickAlignCapture) снимает Approved
    /// мгновенно, как только выравнивание в допуске — гейт «== Approved»
    /// показывал схему лишь мгновение до захвата (баг «индикаторов нет»);
    /// стрелка (UpdateDockArrow) уже использует тот же диапазон.</summary>
    private void UpdateAlignOverlay()
    {
        var nm = NetworkManager.Instance;
        var ship = GetMyShip();
        bool show = false;
        if (nm != null && ship?.Net != null && _alignOverlay != null
            && ship.IsLocalPilot && ship.IsInLandingZone
            && (DockState)ship.Net.DockStateValue >= DockState.Approved
            && (DockState)ship.Net.DockStateValue < DockState.Latched
            && ship.Net.DockStationNetId != 0)
        {
            var station = nm.FindStationNode(ship.Net.DockStationNetId);
            var pad = station?.LandingPad;
            if (pad != null)
            {
                Vector3 padPos = pad.LandingPointGlobal;
                var e = Docking.ComputeAlignError(ship.GlobalPosition, ship.GlobalBasis.GetRotationQuaternion(),
                                                  padPos, pad.GlobalBasis.Y, -pad.GlobalBasis.Z);
                _alignOverlay.ShowWith(in e);
                show = true;
            }
        }
        if (!show && _alignOverlay != null && _alignOverlay.IsActive)
            _alignOverlay.HideOverlay();
    }

    public override void _Process(double delta)
    {
        if (!HudVisible)
            return;

        _hudLocDt = (float)delta;
        UpdateStatusPanel();
        UpdateWorldTag();
        UpdateObjective();
        UpdateCommlink(delta);
        UpdateDockArrow();
        UpdateAlignOverlay();

        // Марка пилотирования 2.0: слой прицела (курсор-перекрестие, пунктир,
        // галочки) включаем только когда локальный пир реально ведёт свой корабль
        // в режиме пилота. Вне этого — только точка-маркер направления носа.
        var myShip = GetMyShip();
        _reticle.ShowAim =
            myShip != null && myShip.IsLocalPilot && !myShip.IsInteractionMode;

        // Этап «наводки»: прицельная точка ОРУДИЯ на HUD (docs/weapon-aim-plan.md):
        // мировая точка прицела ствола (схлопнута в конус «углов наводки») —
        // проекция активной камеры в экранные пиксели. За сектором наводки марка
        // остаётся на линии «центр → курсор», на краю угла поворота ствола.
        // ТЗ «марка в INTERACT»: марка орудия остаётся на HUD и в режиме
        // взаимодействия — но НЕ следует за мышью: Ship.AimPointWorld там
        // игнорирует курсор (марка на захваченной цели или на носу, ствол
        // по умолчанию). Поэтому гейт — локальный пилот, а не ShowAim.
        _reticle.HasWeaponAim = false;
        if (myShip != null && myShip.IsLocalPilot)
        {
            Camera3D? aimCam = GetViewport().GetCamera3D();
            Vector3? wp = myShip!.WeaponAimPointWorld();
            if (aimCam != null && wp != null)
            {
                // мировая точка → экранные пиксели активной камеры
                _reticle.WeaponAimPx = aimCam.UnprojectPosition(wp.Value);
                // Форма марки зависит от зоны поражения орудия (этап «дальности»):
                // внутри — просто круг, снаружи — круг с косым крестом.
                _reticle.WeaponAimInRange = myShip.WeaponAimMarkerInRange() ?? true;
                _reticle.HasWeaponAim = true;
            }
        }

        // H3: цель могла умереть/исчезнуть — снимаем её (маркер сам пустеет).
        if (_targeting.TargetNode != null && !_targeting.ValidateTarget())
        {
            // H6: смерть цели — событие в комм-лог (до Clear — имя ещё живо).
            HudEventBus.Report($"Target lost: {_targeting.TargetName}");
            _targeting.Clear();
        }
    }

    // ─────────────── Этап H2: статус-бар своего корабля ───────────────

    /// <summary>Корабль локального игрока: ищем по точке крепления Seat, к которой
    /// пристёгнут локальный Player (Player.GetMountedShip() — сущностный аналог
    /// из hud-plan: игрок сидит в кресле, значит его корабль — владелец кресла).</summary>
    private Ship? _myShip;
    private bool _myShipResolved;

    /// <summary>Локальный игрок (узел Player с авторитетом этого процесса).</summary>
    private Player? FindLocalPlayer()
    {
        if (!Multiplayer.HasMultiplayerPeer())
        {
            // Offline: единственный Player в сцене — локальный.
            foreach (var n in GetTree().GetNodesInGroup("player"))
                if (n is Player p && GodotObject.IsInstanceValid(p))
                    return p;
            return null;
        }
        int localId = Multiplayer.GetUniqueId();
        foreach (var n in GetTree().GetNodesInGroup("player"))
            if (n is Player p && GodotObject.IsInstanceValid(p) && p.GetMultiplayerAuthority() == localId)
                return p;
        return null;
    }

    /// <summary>Кэш «своего» корабля: игрок пристёгнут к Seat → владелец точки (Ship)
    /// и есть корабль пилота. Инвалидируется, если игрок отстегнулся или корабль умер.</summary>
    private Ship? GetMyShip()
    {
        var player = FindLocalPlayer();
        if (player?.AttachedTo is AttachPoint seat && seat.Kind == AttachPoint.KindOf.Seat)
        {
            var ship = FindOwnerShip(seat);
            if (ship != null && GodotObject.IsInstanceValid(ship))
            {
                _myShip = ship;
                _myShipResolved = true;
                return ship;
            }
        }
        // Игрок без корабля: если кэш жил, а игрока рядом нет — сбрасываем раз в кадр.
        if (_myShip != null && !GodotObject.IsInstanceValid(_myShip))
            _myShip = null;
        return _myShip;
    }

    /// <summary>Ближайший предок-Ship у точки крепления (как в AttachPoint.ResolveOwnerNetId).</summary>
    private static Ship? FindOwnerShip(Node n)
    {
        for (Node c = n; c != null; c = c.GetParent())
            if (c is Ship s)
                return s;
        return null;
    }

    private void UpdateStatusPanel()
    {
        // Индикатор ботинок (правка 7-й части) — до проверки корабля: в EVA
        // локальный игрок не пристёгнут к креслу, `GetMyShip()` вернёт null и
        // статус-панель уйдёт в ранний выход, а индикатор гореть обязан.
        UpdateBootsIndicator();
        UpdateDockedIndicator();
        UpdateSeatHint();

        var ship = GetMyShip();
        if (ship == null)
        {
            _lblShipClass.Text = "—";
            _lblHp.Text = "-- / --";
            _barHp.Value = 0;
            _lblShield.Text = "0 / 0";
            _barShield.Value = 0;
            _lblSpeed.Text = "0 m/s";
            _lblModes.Text = "";
            _hudLocInit = false;
            _lblLocSpeed.Visible = false;
            _lblCaptured.Visible = false;
            return;
        }

        var health = ship.GetNodeOrNull<ShipHealthState>("ShipHealthState");
        var net = ship.GetNodeOrNull<NetState>("NetState");

        // Класс корабля — из типа (реплицируемое byte-поле, без обращений к чужим нодам).
        var spec = ShipStatCatalog.Find(
            (ShipType)(net?.ShipTypeValue ?? (byte)ShipType.Courier));
        _lblShipClass.Text = spec.DisplayName;

        // HP: полоса + число, цвет по HudTheme.HpColor.
        if (health != null && health.MaxHp > 0)
        {
            float ratio = Mathf.Clamp((float)health.Hp / health.MaxHp, 0f, 1f);
            _barHp.Value = ratio;
            _barHp.Modulate = HudTheme.HpColor(ratio);
            _lblHp.Text = $"{health.Hp} / {health.MaxHp}";
            _lblHp.Modulate = HudTheme.HpColor(ratio);
        }

        // Shield — слот-заглушка H2 (Этап H7 решит наполнение).
        _barShield.Value = 0;
        _lblShield.Text = "0 / 0";

        // Скорость: из реплицированного NetLinearVelocity; максимум — из полётной модели.
        var velocity = net?.NetLinearVelocity ?? Vector3.Zero;
        float speed = velocity.Length();
        float maxSpeed = ship.Flight.MaxLinearSpeed;
        _lblSpeed.Text = maxSpeed > 0f
            ? $"{speed:F0} m/s\nmax {maxSpeed:F0}"
            : $"{speed:F0} m/s";

        // frame-plan шаг 7: вторая строка `LOC 12.4 m/s` синим жирным +
        // `CAPTURED BY #id` — только когда фаза захвата активна (иначе строки
        // нет вовсе, R7: сглаживание τ=0.3 с только для отображения, физику
        // не трогаем; квант скорости 0.1 м/с не даёт мигать).
        float? loc = ship.HudLocalSpeed();
        if (loc != null)
        {
            float dt = Mathf.Min(_hudLocDt, 0.1f);
            if (!_hudLocInit) { _hudLocSm = loc.Value; _hudLocInit = true; }
            else _hudLocSm += (loc.Value - _hudLocSm) * (1f - Mathf.Exp(-dt / HudLocTau));
            _lblLocSpeed.Text = $"LOC {_hudLocSm:F1} m/s";
            _lblCaptured.Text = $"CAPTURED BY #{ship.Net?.CaptureParentNetId ?? 0}";
            _lblLocSpeed.Visible = true;
            _lblCaptured.Visible = true;
        }
        else
        {
            _hudLocInit = false;
            _lblLocSpeed.Visible = false;
            _lblCaptured.Visible = false;
        }

        // Режимные иконки текстом (X4-подобные аббревиатуры): boost / assist / camera.
        // BOOST — удерживается ли клавиша сейчас (локальный ввод); ASSIST —
        // реплицируемый флаг PilotAssist; CAM — локальный вид пилота (V).
        string boost = Input.IsActionPressed("boost") ? "BOOST" : "boost";
        string assist = (net?.PilotAssist ?? 1) == 1 ? "ASSIST" : "assist-off";
        string camera = ship.PilotChaseView ? "CHASE" : "COCKPIT";
        // Механика посадки, П7: статус корабля «DOCKED» (пристыкован) — третья
        // строкаModes; пилот в кресле получает тот же статус (Player.IsDockedToShip).
        bool dockedSt = (DockState)(ship.Net?.DockStateValue ?? 0) == DockState.Docked;
        _lblModes.Text = dockedSt
            ? $"{boost}\n{assist}\n{camera}\nDOCKED"
            : $"{boost}\n{assist}\n{camera}";
    }

    /// <summary>Индикатор «МАГНИТНЫЕ БОТИНКИ» (правка 7-й части): горит, пока
    /// локальный игрок в режиме EVA-ботинок (`EvaMode.Boots`). Вне ботинок
    /// (кресло/джетпак/внутри корабля) — скрыт. Правка ТЗ посадки: в статусе
    /// «пристыкован» ботинки — внутренний механизм ходьбы, отдельного статуса
    /// ботинок в обитаемой зоне нет ⇒ индикатор ботинок при статусе скрыт
    /// (горит только «⚓ DOCKED»).</summary>
    private void UpdateBootsIndicator()
    {
        var p = FindLocalPlayer();
        bool boots = p != null && p.Mode == EvaMode.Boots
                     && !(p.IsDockedStatus || p.IsDockedToShip);
        _lblBootsInd.Visible = boots;
    }

    /// <summary>Механика посадки, шаг П4 бага-фикса: индикатор «DOCKED» для
    /// ЛОКАЛЬНОГО ИГРОКА. Горит в двух случаях: (1) игрок получил статус
    /// «пристыкован» на станции (`Player.IsDockedStatus` — вышел на палубу
    /// пристыкованного корабля/жилую палубу станции); (2) игрок сидит в кресле
    /// корабля в фазе Docked (`IsDockedToShip`). Раньше статус был виден только
    /// как строка режимов у пилота — игрок вне кресла не понимал, пристыкован ли.</summary>
    private void UpdateDockedIndicator()
    {
        var p = FindLocalPlayer();
        bool docked = p != null && (p.IsDockedStatus || p.IsDockedToShip);
        _lblDockedInd.Visible = docked;
    }

    // ───────── Подсказка посадки над перекрестием (гейт панели) ─────────
    // Текст — из hover-хита локального EVA-игрока (`EvaTestPanelHintText`:
    // «F сесть за штурвал …»/«… кресло занято»), либо «F отстегнуться», если
    // игрок сидит в кресле, занятом через панель. Позиция — точка EVA-прицела
    // (курсор или центр вьюпорта) на ~40 px выше неё: над самим перекрестием,
    // как просил запрос.

    private void UpdateSeatHint()
    {
        var p = FindLocalPlayer();
        string text = "";
        // Позиция: по умолчанию центр экрана (перекрестие aim-режима тоже в
        // центре, а для EVA-прицела без OS-курсора центр и есть точка прицела).
        Vector2 aim = _hudRoot.Size * 0.5f;
        if (p != null)
        {
            if (p.IsAttached)
            {
                text = p.JustSeatedPanel != null ? "F отстегнуться" : "";
            }
            else
            {
                text = p.EvaTestPanelHintText();
                if (text == "")
                    text = p.HatchHoverHint(); // шлюз рядом: подсказка двери/цикла
                aim = p.EvaAimPx;
            }
        }

        bool show = HudVisible && text != "";
        if (text != _seatHintText)
        {
            _seatHintText = text;
            _lblSeatHint.Text = text;
            // Ширина под текст: autowrap выключен, grow в обе стороны — label
            // сам считает минимум; центрируем по точке прицела.
            _lblSeatHint.ResetSize();
        }
        _lblSeatHint.Visible = show;
        if (!show)
            return;
        // Над точкой прицела: низ label'а на 16 px выше прицела.
        float labelH = _lblSeatHint.GetMinimumSize().Y;
        _lblSeatHint.Position = new Vector2(
            aim.X - _lblSeatHint.Size.X * 0.5f,
            Mathf.Max(0f, aim.Y - 16f - labelH));
    }

    // ─────────────── Этап H6: тег мира (левый верх) ───────────────
    // Две строки X4: роль мира (OFFLINE / SERVER / SERVER+CLIENT / CLIENT +
    // пиры) и вторая строка — ping до сервера (- при offline).

    private string _worldText = "";

    private void UpdateWorldTag()
    {
        var nm = NetworkManager.Instance;
        string role = nm switch
        {
            null => "OFFLINE",
            _ => nm.Role switch
            {
                NetworkManager.NetRole.Offline => "OFFLINE",
                NetworkManager.NetRole.Dedicated => "SERVER",
                NetworkManager.NetRole.Host => "SERVER+CLIENT",
                NetworkManager.NetRole.Client => "CLIENT",
                _ => "?",
            },
        };
        int peers = nm != null && (nm.IsServer || nm.IsClient) ? Multiplayer.GetPeers().Length : 0;
        string line1 = nm != null && (nm.IsServer || nm.IsClient) ? $"{role} · {peers}p" : role;
        int ping = nm?.PingMs ?? -1;
        string line2 = ping >= 0 ? $"ping {ping} ms" : "world: local";
        string text = $"{line1}\n{line2}";
        if (text != _worldText)
        {
            _worldText = text;
            _lblWorldTag.Text = text;
        }
    }

    // ───────── Правый верх: строка цели/задачи (H6) ─────────
    // «On: {target} — {dist}» от TargetingService (дистанция от камеры до мировой
    // позиции цели); при отсутствии цели — «No target». Своей игровой задачи в
    // игре ещё нет — роль objective выполняет текущая цель прицела; при
    // появлении задачи (квестовая серия) подмена — одной точкой в этом методе.

    /// <summary>Формат строки цели (пробы сверяются с ним же).</summary>
    public static string FormatObjective(string targetName, float distance) =>
        $"On: {targetName} \u2014 {distance:F0} m";

    private string _objectiveText = "";

    private void UpdateObjective()
    {
        string line;
        if (_targeting.TargetNode != null &&
            TargetingService.WorldPosOf(_targeting.TargetNode, out Vector3 pos))
        {
            var cam = GetViewport()?.GetCamera3D();
            float dist = cam != null ? cam.GlobalPosition.DistanceTo(pos) : 0f;
            line = FormatObjective(_targeting.TargetName, dist);
        }
        else
        {
            line = "No target";
        }
        if (line != _objectiveText)
        {
            _objectiveText = line;
            _lblObjective.Text = line;
        }
    }

    // ─────── Правый верх: комм-лог (H6, шина HudEventBus) ───────
    // 6 слотов, свежее сверху. Строка живёт HoldSeconds полной яркостью, затем
    // гаснет за FadeSeconds, после чего слот освобождается (список уплотняется).

    /// <summary>Новое событие в лог: слот 0, остальные сдвигаются (6-я строка
    /// теряется — кольцевой буфер самой шины длиннее, 16).</summary>
    private void CommPush(string message)
    {
        for (int i = _commLabels.Length - 1; i > 0; i--)
        {
            _commLabels[i].Text = _commLabels[i - 1].Text;
            _commAge[i] = _commAge[i - 1];
        }
        _commLabels[0].Text = message;
        _commAge[0] = 0.0;
        if (_commCount < _commLabels.Length)
            _commCount++;
    }

    private void UpdateCommlink(double delta)
    {
        double total = HudEventBus.HoldSeconds + HudEventBus.FadeSeconds;
        for (int i = 0; i < _commLabels.Length; i++)
        {
            var lbl = _commLabels[i];
            if (i >= _commCount)
            {
                if (lbl.Visible)
                    lbl.Visible = false;
                continue;
            }
            _commAge[i] += delta;
            double age = _commAge[i];
            if (age > total)
            {
                // Строка померкла — уплотняем список (свежие остаются плотной стопкой).
                lbl.Visible = false;
                for (int k = i; k < _commCount - 1; k++)
                {
                    _commLabels[k].Text = _commLabels[k + 1].Text;
                    _commAge[k] = _commAge[k + 1];
                }
                _commCount--;
                i--; //.пересмотреть этот же индекс: сюда встал следующий слот
                continue;
            }
            float alpha = age <= HudEventBus.HoldSeconds
                ? 1f
                : 1f - (float)((age - HudEventBus.HoldSeconds) / HudEventBus.FadeSeconds);
            lbl.Visible = true;
            lbl.Modulate = new Color(1f, 1f, 1f, Mathf.Clamp(alpha, 0f, 1f));
        }
    }
}
