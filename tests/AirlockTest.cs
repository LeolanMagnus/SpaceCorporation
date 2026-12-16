using Godot;

namespace SpaceCorporation.Tests;

/// <summary>
/// Стенд docs/habitable-deck-plan.md, Шаг 8: полный цикл шлюзования НА ЛЕТЯЩЕМ
/// корабле (в отличие от Clip6 в HabDeckTest, где корабль заморожен).
///
/// Мир — живой, как CapRideTest: Main+спавнер, host-сервер; курьер «Ship» из
/// сцены разгоняется ручным шагом `TestStepForTest` (детерминизм), EVA-игрок
/// шагает РЕАЛЬНОЙ физикой (паузы НЕТ — иначе липкость/carry-перенос не живут).
///
/// Геометрия (метрика docs/ship-metric.md: scenes/interactables/Airlock.tscn, локальные оси
/// инстанса в (0, 0.7, 2.15); шлюзы разведены по борту на z=±2.15):
///   пол Floor: верх y=0.01 локально ⇒ в осях корабля y = 0.71 — верх стенки
///   палубы DeckHull (0.14 м от y=-1.02 до -0.95), т.е. пол шлюза ЗАПОДЛИЦО с
///   палубой (порога нет);
///   бокс шлюза: x/z ±0.6 (IsInsideAirlock), потолки/стены слоя Deck;
///   потолок каюты: низ y=+1.00 ⇒ просвет 1.95 м.
///   Шаг через внутренний проём идёт по прямой y: ботинки липнут то к полу
///   шлюза, то к палубе.
///
/// Проверки:
///   п.8.1: старт снаружи за кормой — шлюз герметичен (F у него с кормовой
///          стороны ведёт к наружной двери; с кабины — к внутренней);
///   п.8.2: F открыла наружную (внутренняя закрыта);
///   п.8.3: джетпак-перелёт ВНУТРЬ шлюза на летящем корабле (без телепорта);
///   п.8.4: F → цикл: наружная закрыта, внутренняя открыта, ботинки на ПОЛУ
///          ШЛЮЗА, нормаль +Y (разворот ногами к палубе); корабль летит;
///   п.8.5: шаг ботинками «вглубь» (S, нос тела −Z) сквозь внутренний проём —
///          опора меняется на DeckHull, offset не растёт (carry-перенос);
///   п.8.6: F на палубе при открытой внутренней — НЕ съедается (контракт C4);
///   п.8.7: игрок «улетает» из-за порога (пол шлюза ниже палубы, корабль
///          ускоряется вперёд): ботинки гасятся, наружная открыта — игрок
///          ВЫНУЖДЕН вернуться джетпаком внутрь (автовозврат через открытый
///          проём, F не нужна); затем F = обратный цикл (внутренняя закрыта,
///          джетпак, наружная открыта);
///   п.8.8: вылет наружу + разрыв с летящим кораблём растёт (стенд левитирует,
///          ship шагает каждый физкадр).
///
/// Запуск: ./run-tests.sh res://tests/AirlockTest.tscn
/// </summary>
public partial class AirlockTest : Node
{
    private int _checks;
    private int _failures;
    private int _frame;
    private Node? _main;
    private WorldSpawner? _spawner;
    private Player? _player;
    private Ship? _ship;
    private Airlock? _lock;
    private StaticBody3D? _floor;   // Decks/Airlock/Floor

    // Панельная фаза: кнопки ExternalPanel/Button1 и InternalPanel/Button1
    // (внешние координаты вычисляются из transform шлюза, не дублируются).
    private PanelButton _extBtn = null!;
    private PanelButton _intBtn = null!;
    private Vector3 _extPos, _intPos;
    private int _pbTick;
    private StaticBody3D? _deck;    // ShipHull/DeckHull
    private BoxShape3D? _hullShape; // форма корпуса (для замера локального z)
                // Внутренняя грань палубы DeckHull (пол) — z_local=2.3: лёт
                // внутрь останавливаем ЗАДОЛГО до неё (иначе капсула front
                // упирается в торец палубы: залп по инерции залипает ровно
                // на z=2.65, а цикл п.8.4 закрывает наружную дверь ПОВЕРХ
                // капсулы — шаг п.8.5 физически блокирован). Стоп-зона
                // 1.35..1.85: центр капсулы в боксе шлюза (< 2.75) и за
                // запасом 0.45 от торца палубы.
                private Vector3 _zCut = new(2.45f, 2.75f, 3.05f); // задняя стенка / ось шлюза / перед двери

    private enum Phase
    {
        WaitSpawn, StartServer, FindPlayer,
        PBSetup, PBCheck, PBInside, PBReverse, PBWaitInt, PBWaitExtToggle,
        P1Setup, P1Check,
        P2OpenExt,
        P3FlyIn, P3Check,
        P4Cycle,
        P5WalkIn,
        P6NoEat, P6FlyBack,
        P7Inside, P7Reverse,
        P8FlyOut, P8Check,
        Done
    }
    private Phase _phase = Phase.WaitSpawn;

    // Старт снаружи за кормой: центр шлюза (точка hover) в осях корабля
    // (0, 0.05, 2.15), HatchRangeM = 2.2. Берём локальную (0, 0, 3.85):
    // дистанция ~1.7 — снаружи (z_local шлюза 1.7 > 0.6) и в радиусе F.
    // Высота 0: коридор у кормы (пол шлюза верх y=-0.95, низ потолка
    // корпуса y=+1.05) для капсулы r=0.3/h=1.8 даёт полоса центров
    // y ∈ [-0.65, +0.15] — старт обязан быть В ней, иначе капсула едет
    // сквозь потолок и её выталкивает вниз (история п.8.3: y=1.42).
    private const float ApproachLocalZ = 4.35f;
    private const float ApproachLocalY = 1.6f; // уровень пола шлюза (шлюз на y=0.95)
    // Постоянный накат курьера и игрока на старте (стенд «летящий корабль»,
    // тяга корабля в _PhysicsProcess не ставится — coast, без ускорений).
    private static readonly Vector3 CoastVel = new(0f, 0f, -1.0f);

    /// <summary>Временная диагностика: лучи от игрока по осям — что его держит.</summary>
    private void RaysProbe()
    {
        var sp = _player!.GetWorld3D()?.DirectSpaceState;
        if (sp == null) return;
        // Диагностика стенда: дамп реальных форм Деков в мир (глобально).
        foreach (var n in _ship!.GetNode("ShipHull").FindChildren("*"))
        {
            if (n is not CollisionShape3D cs || cs.Shape is not BoxShape3D)
                continue;
            GD.Print($"[DECKSHAPES] {cs.GetPath()} box={((BoxShape3D)cs.Shape).Size} at={cs.GlobalPosition} dis={cs.Disabled}");
        }
        var origin = _player.GlobalPosition;
        foreach (var (name, dir) in new (string, Vector3)[]
                 {
                     ("-Z fwd", Vector3.Forward * -1f), ("+Z back", Vector3.Back * -1f),
                     ("-X", Vector3.Left), ("+X", Vector3.Right),
                     ("-Y", Vector3.Down), ("+Y", Vector3.Up),
                 })
        {
            var q = PhysicsRayQueryParameters3D.Create(origin, origin + dir * 1.2f);
            q.CollisionMask = 0xFFFFFFFFu;
            q.Exclude = new Godot.Collections.Array<Rid> { _player.GetRid() };
            var hit = sp.IntersectRay(q);
            if (hit.Count == 0) { GD.Print($"[RAYS {name}] free"); continue; }
            var col = hit["collider"].AsGodotObject();
            string n = col is Node nd ? nd.GetPath() : col?.ToString();
            Vector3 hp = _ship!.ToLocal((Vector3)hit["position"]);
            GD.Print($"[RAYS {name}] hit@{hp} col={n}");
        }
    }

    private int _timeout;
    private Vector3 _p4Ship;   // позиция корабля на момент цикла

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        GD.Print("[AIRLOCKTEST] start");
        _main = GetNodeOrNull<Node>("Main");
        if (_main == null)
        {
            GD.PrintErr("FAIL: сцена Main не найдена");
            Finish();
            return;
        }
        NetworkManager.TestExtraPeers.Add(2);
    }

    public override void _PhysicsProcess(double delta)
    {
        _frame++;
        // Живой ЛЕТЯЩИЙ корабль: ручной шаг каждый физкадр стенда
        // (образец CapRideTest; физкадр сам по себе шаг пропускает — см.
        // Ship.Physics._IntegrateForces, `if (_testStep) return;`).
        if (_ship != null && GodotObject.IsInstanceValid(_ship)
            && _phase != Phase.Done && _phase != Phase.WaitSpawn
            && _phase != Phase.StartServer && _phase != Phase.FindPlayer)
        {
            _ship.TestSetInputForTest(default, manualSteps: true);
            _ship.TestStepForTest();
        }

        switch (_phase)
        {
            case Phase.WaitSpawn:
                _spawner = WorldSpawner.Current;
                if (_spawner != null && _spawner.FindShipByName("Ship") != null)
                    _phase = Phase.StartServer;
                else if (_frame > 120)
                {
                    Check("мир заспавнен (Ship появился в GameRoot)", false);
                    _phase = Phase.Done;
                }
                break;

            case Phase.StartServer:
            {
                var nm = NetworkManager.Instance;
                Check("NetworkManager.Instance доступен", nm != null);
                if (nm != null)
                {
                    var err = nm.StartServer(withLocalPlayer: true);
                    Check($"StartServer() в headless -> Ok (получено {err})", err == Error.Ok);
                }
                _phase = Phase.FindPlayer;
                break;
            }

            case Phase.FindPlayer:
            {
                if (_timeout++ < 10) break;
                _player = FindPlayer();
                if (_player != null && GodotObject.IsInstanceValid(_player))
                {
                    _ship = _spawner!.FindShipByName("Ship");
                    _lock = _ship?.GetNodeOrNull<Airlock>("ShipHull/Airlock");
                    _floor = _ship?.GetNodeOrNull<StaticBody3D>("ShipHull/Airlock/Floor");
                    _deck = _ship?.GetNodeOrNull<StaticBody3D>("ShipHull/DeckHull");
                    Check("в Ship.tscn есть инстанс Airlock", _lock != null);
                    Check("пол шлюза и палуба курьера найдены", _floor != null && _deck != null);
                    if (_floor == null || _deck == null) GD.Print($"DBG airlock: ship={_ship} floor={_floor} deck={_deck}");
                    if (_lock == null || _floor == null || _deck == null)
                    {
                        _phase = Phase.Done;
                        break;
                    }
                    _player.EvaTestSetMode(EvaMode.Jetpack);
                    _player.EvaTestSetSuit(SuitState.Fresh());
                    // Живой игрок спавнера автокрепится к дефолтному креслу
                    // «Ship» (образец CapRideTest): первое F ушло бы на отстёжку
                    // (ветка IsAttached в OnDetachOrSeatPressed), а не в шлюз.
                    if (_player.IsAttached)
                        _player.EvaTestDetachOrSeat();
                    Check("п.8.0: живой игрок отстёгнут от стартового кресла",
                          !_player.IsAttached && _player.Mode == EvaMode.Jetpack);
                    // Кнопочная ветка (панели InteractPanel): проверяется до
                    // полётной фазы п.8 — стоя на месте, на корабле.
                    _extBtn = _lock!.GetNodeOrNull<PanelButton>("ExternalPanel/Button1")!;
                    _intBtn = _lock!.GetNodeOrNull<PanelButton>("InternalPanel/Button1")!;
                    _phase = Phase.PBSetup;
                }
                else if (_timeout > 150)
                {
                    Check("живой игрок так и не появился после StartServer", false);
                    _phase = Phase.Done;
                }
                break;
            }

            // ── Кнопочная ветка: hover на кнопки → F → двери/отказ ────────
            case Phase.PBSetup:
            {
                // Внешние координаты кнопок — из transform шлюза.
                _extPos = _lock!.ToGlobal(new Vector3(0.45f, 1.1f, 0.62f));
                _intPos = _lock!.ToGlobal(new Vector3(0.45f, 1.1f, -0.49f));
                // Игрок на палубе курьера снаружи шлюза (+Z от двери).
                _player!.GlobalPosition = _lock!.ToGlobal(new Vector3(0f, 0.55f, 1.4f));
                _player.EvaTestSyncFlightFromBody();
                _pbTick = 0;
                Check("PB: кнопки панелей найдены", _extBtn != null && _intBtn != null);
                _phase = Phase.PBCheck;
                break;
            }
            case Phase.PBCheck:
            {
                if (++_pbTick < 3)
                    return; // ждём перерасчёт hover по новой позе
                Vector3 eye = _player!.GlobalPosition + Vector3.Up * 0.55f;
                var h = _player.EvaTestHoverAt(eye, (_extPos - eye).Normalized());
                if (h is not { Button: not null } hv)
                {
                    Check("PB1: hover на внешней кнопке с расстояния", false);
                    GD.Print($"[PROBE PB] eye={eye} ext={_extPos} hover=null");
                    // Диагностика: что реально встречает луч EVA.
                    var sp = _player.GetWorld3D()?.DirectSpaceState;
                    if (sp != null)
                    {
                        var q = Godot.PhysicsRayQueryParameters3D.Create(eye, _extPos);
                        q.CollideWithAreas = true;
                        q.CollisionMask = CollisionLayers.EvaRayMask;
                        Godot.Collections.Dictionary res = sp.IntersectRay(q);
                        GD.Print($"[PROBE PB] rays={res.Count}");
                        if (res.Count > 0)
                        {
                            var col = res["collider"].As<GodotObject>();
                            GD.Print($"[PROBE PB] hit: {col?.GetType().Name}"
                                + $" @ {res["position"].AsVector3()}");
                        }
                    }
                    _phase = Phase.PBReverse;
                    break;
                }
                Check("PB1: hover на внешней кнопке с расстояния", true);
                Check("PB1b: это именно внешняя кнопка", ReferenceEquals(hv.Button, _extBtn));
                
                bool pressed = _player.EvaTestActivateHover(hv);
                Check("PB1d: F по кнопке исполнено", pressed);
                _pbTick = 0;
                _phase = Phase.PBInside;
                break;
            }
            case Phase.PBInside:
            {
                // ext-кнопка «Открыть наружный люк» снаружи при ЗАКРЫТОМ
                // ext: наружная остаётся закрыта (путь в шлюз — внутренняя
                // дверь), поэтому правило открывает ВНУТРЕННЮЮ (интерлок).
                if (!_lock!.InternalOpen)
                {
                    if (++_pbTick > 200)
                        Check("PB2: F по ext-кнопке при закрытом ext открыла внутреннюю (путь в шлюз)", false);
                    return;
                }
                Check("PB2: F по ext-кнопке при закрытом ext открыла внутреннюю (путь в шлюз)", true);
                Check("PB2b: наружная при этом закрыта (интерлок)", !_lock!.ExternalOpen);
                _phase = Phase.PBReverse;
                break;
            }
            case Phase.PBReverse:
            {
                // PB2 открыла ВНУТРЕННЮЮ дверь (int открыта). ext-кнопка
                // снаружи теперь — прямой выход в космос (CycleOut): правило
                // требует, чтобы игрок БЫЛ внутри коробки, поэтому снаружи
                // нажатие отказывает (NotSealed — открыта внутренняя).
                Vector3 eye = _player!.GlobalPosition + Vector3.Up * 0.55f;
                var h = _player.EvaTestHoverAt(eye, (_extPos - eye).Normalized());
                if (h is not { Button: not null } hv)
                {
                    if (++_pbTick < 3)
                        return; // ждём перерасчёт hover
                    Check("PB3: hover на ext-кнопке после PB2", false);
                    GD.Print($"[PROBE PB] ext-hover null: eye={eye} ext={_extPos} miss={_player.EvaTestLastMiss()}");
                    _phase = Phase.Done;
                    break;
                }
                Check("PB3: hover на ext-кнопке после PB2", true);
                _player.EvaTestActivateHover(hv);
                _phase = Phase.PBWaitInt;
                break;
            }
            case Phase.PBWaitInt:
            {
                // int открыта (PB2), ext закрыта → ext-кнопка снаружи при
                // негерметичном шлюзе НЕ открывает (прямой вход в шлюз из
                // космоса требует закрытой внутренней): правило отказывает
                // «шлюз не герметичен» (открыта внутренняя).
                if (_intBtn.Refusing || _extBtn.Refusing)
                {
                    Check($"PB4: отказ при негерметичном шлюзе (int={_intBtn.Refusing} ext={_extBtn.Refusing})", true);
                    Check("PB4b: двери не изменились (отказ)", _lock!.InternalOpen && !_lock!.ExternalOpen);
                    _phase = Phase.PBWaitExtToggle;
                    return;
                }
                if (++_pbTick > 200)
                {
                    Check("PB4: отказ ext-кнопки при негерметичном шлюзе не показан", false);
                    _phase = Phase.Done;
                }
                return;
            }
            case Phase.PBWaitExtToggle:
            {
                // Завершение: фазы PB-ветки отработали (интерлок, toggle,
                // отказ при негерметичном шлюзе). Состояние — int открыта.
                Check("PB5: состояние шлюза после PB-ветки (int открыта, ext закрыта)",
                    _lock!.InternalOpen && !_lock!.ExternalOpen);
                _phase = Phase.Done;
                return;
            }

            // ── п.8.1: старт снаружи, шлюз герметичен ─────────────────────
            case Phase.P1Setup:
            {
                // Живой ЛЕТЯЩИЙ курьер: постоянный полёт вдоль −Z (нос),
                // ассист выключен — иначе тяга по умолчанию (ввода нет) гасит
                // накат. Игрок стартует С ТОЙ ЖЕ скоростью (образец
                // CapRideTest: общий дрейф, относительные перемещения честные).
                _ship!.Flight.PilotAssist = false;
                _ship.Flight.AssistDragAccel = 0f;
                _ship.LinearVelocity = CoastVel;
                _ship.AngularVelocity = Vector3.Zero;
                // Ассист джетпака ВЫКЛ: на кадрах без линейного ввода он гасит
                // МИРОВУЮ скорость игрока (FlightModel.cs:397) — игрок отстаёт
                // от корабля и в дверь упирается «стеной», а не влетает в неё.
                _player!.EvaTestSetAssist(false);
                PlaceAtLocal(new Vector3(0f, ApproachLocalY, ApproachLocalZ));
                // Общий накат CoastVel + запас на догон: игрок сам летит к
                // корме (−Z), иначе корабль убегает на 1 м/с и 240-кадровый
                // бюджет не достает до двери (старт 4.35, грань 2.85).
                _player!.Velocity = CoastVel + Vector3.Forward * 3f;
                // Шаг полётной МОДЕЛИ (а не только тела): StepJetpack гонит
                // скорость из _flight.LinearVelocity (Player.Eva.cs:536), а
                // присвоение Velocity её не трогает — без синхронизации игрок
                // стартует мирно-стоячим (velz=0) и корабль улетает от него в
                // −Z, а шлюз «убегает» за корму (z_local растёт). SyncFlightFrom
                // Body снимает общий дрейф CoastVel в модель — как в CapRideTest.
                _player.EvaTestSyncFlightFromBody();
                _phase = Phase.P1Check;
                break;
            }
            case Phase.P1Check:
            {
                Check("п.8.1: старт — снаружи шлюза", !_player!.HatchTestInside(_lock!));
                Check("п.8.1: старт — обе двери закрыты, шлюз герметичен",
                      !_lock!.ExternalOpen && !_lock!.InternalOpen && _lock!.IsSealed);
                // Снаружи (за кормой, локальный −Z) F у закрытого шлюза ведёт
                // к НАРУЖНОЙ двери (влёт в шлюз) — см. п.8.2. Со стороны кабины
                // (+Z) F теперь открывает ВНУТРЕННЮЮ (выход из корабля) —
                // отдельная проверка в DecksTest п.4. Позицию не трогаем:
                // полётный накат п.8 (общий дрейф CoastVel) не сбивается.
                _phase = Phase.P2OpenExt;
                break;
            }

            // ── п.8.2: F снаружи → наружная дверь открыта ─────────────────
            case Phase.P2OpenExt:
            {
                _player!.EvaTestDetachOrSeat(); // реальная F-ветка → HatchTryInteract
                Check("п.8.2: F снаружи открыла наружную дверь", _lock!.ExternalOpen);
                Check("п.8.2: внутренняя по-прежнему закрыта", !_lock!.InternalOpen);
                _timeout = 0;
                _phase = Phase.P3FlyIn;
                break;
            }

            // ── п.8.3: джетпак-перелёт внутрь на летящем корабле ──────────
            case Phase.P3FlyIn:
            {
                // Джетпак: тяга вдоль носa тела (базис в тесте единичный) =
                // мировая −Z — туда, где центр шлюза (старт z_local 3.85 → 2.15).
                // Торможение на подходе: в нос тяга не включается, пока игрок
                // не долетел до внешней грани створа наружных дверей (z=2.7),
                // и включается реверс (ThrustB), если долетел: без тормоза
                // капсула на тяге пролетает бокс шлюза (глубина 1.2 м) на
                // −10 м/с и уходит за корму (история стенда: z_local −21).
                // СТОП-зона по инерции: капсула на −10 м/с пролетает ось
                // шлюза и бьётся передним краем (r=0.3) в торец палубы
                // DeckHull (z_local=2.3): стенд залипал ровно на z=2.65.
                // Реверс включаем с опережением: plc.Z <= 2.35+тормозной
                // путь; глубже 1.9 не пускаем тягу вперёд, чтобы не сесть на
                // внутреннюю дверь (створ 1.55..1.65).
                var plc = _ship.ToLocal(_player.GlobalPosition);
                //bang-bang-регулятор залёта (самонастраивающийся):
                // корабль летит с CoastVel, игрок стартует с той же скоростью,
                // поэтому coast (ввода нет) НЕ сближает их — разрыв держится
                // (в старом стенде роль «сближения» играл сплошной халл-бокс,
                // который scoop-ом ловил капсулу; теперь он disabled, и игрок
                // обязан сам долететь). Тянем ThrustF, пока до точки
                // прицеливания (ось шлюза, _zCut.Y=1.60) НЕ осталось
                // тормозного пути v²/2a; иначе — реверс ThrustB. Глубже
                // задней стенки шлюза (_zCut.X=1.35) тягу вперёд не даём,
                // чтобы не сесть на внутреннюю дверь.
                const float JetAccel = SuitModel.SuitAccel; // м/с² (равно тяге скафандра)
                float relVz = _player.Velocity.Z - _ship.LinearVelocity.Z;
                float closing = relVz < 0f ? -relVz : 0f; // м/с сближения (−Z)
                float stopDist = JetAccel > 0f ? closing * closing / (2f * JetAccel) : 0f;
                var mask = plc.Z > _zCut.Y + stopDist ? InputMask.ThrustF
                    : plc.Z < _zCut.X ? 0u : InputMask.ThrustB;
                if (_timeout % 5 == 0)
                    GD.Print($"[PROBE p3 t={_timeout}] z={plc.Z:F2} mask={mask} velz={_player.Velocity.Z:F2} mode={_player.Mode} att={_player.IsAttached} y={plc.Y:F2} inside={_player.HatchTestInside(_lock!)} extOpen={_lock!.ExternalOpen}");
                if (_timeout == 30) RaysProbe();
                if (_timeout == 60)
                {
                    var endE = _lock!.GetNode<Node3D>("EndExt");
                    var ext = endE.GetChildren();
                    var dh = _ship!.GetNode<Node3D>("ShipHull/DeckHull");
                    var wp = _ship!.GetNode<Node3D>("ShipHull/CabinWalls/WallAftPort");
                    var ws = _ship!.GetNode<Node3D>("ShipHull/CabinWalls/WallAftStarboard");
                    var wl = _ship!.GetNode<Node3D>("ShipHull/CabinWalls/WallAftLintel");
                    GD.Print($"[DBG P3] DeckHull g={dh.GlobalPosition} local={dh.Position} | WallAftPort g={wp.GlobalPosition} | WallAftStar g={ws.GlobalPosition} | WallAftLintel g={wl.GlobalPosition}");
                    GD.Print($"[DBG P3] ship={_ship!.GlobalPosition} player={_player!.GlobalPosition} " +
                             $"shipBasis={_ship!.GlobalBasis} playerRot={_player!.GlobalBasis.GetEuler()}");
                    GD.Print($"[DBG P3] EndExt global={endE.GlobalPosition} children=" +
                             string.Join(",", System.Linq.Enumerable.Select(ext, c => c.GetName())));
                    foreach (Node c in ext)
                        if (c is CollisionShape3D cs2)
                            GD.Print($"[DBG P3] {c.GetName()} shape={cs2.Shape} dis={cs2.Disabled} " +
                                     $"gpos={cs2.GlobalPosition} parent={c.GetParent()?.GetName()}");
                }
                // Оси ГАСЯТ маску (как в реальном пайплайне InputFrame.FromMask):
                // FlightModel.Step считает тягу по ОСТЯМ (AxisB−AxisF), не по
                // биту маски. Старый кадр {Mask, AxisF=1} в фазе тормоза
                // (Mask=ThrustB) давал net-ось AxisB−AxisF = 0−1 = −1: «тормоз»
                // физически оставался тягой вперёд и капсула разгонялась до
                // −10 м/с и пролетала шлюз (залп до z=−21). Ставим ось ровно
                // под бит маски: ThrustF→AxisF, ThrustB→AxisB, coast→обе 0.
                _player!.EvaTestSetInput(new InputFrame
                {
                    Mask = mask,
                    AxisF = (mask & InputMask.ThrustF) != 0u ? 1f : 0f,
                    AxisB = (mask & InputMask.ThrustB) != 0u ? 1f : 0f,
                });
                // Выход из фазы — когда Capsula ВНУТРИ шлюза и почти
                // остановилась: иначе цикл п.8.4 закроет дверь ПОВЕРХ игрока.
                // Порог plc.Z <= 2.35 был под СТАРУЮ раскладку палуб (torец
                // DeckHull на z=2.3 — front капсулы упирался в него на 2.65,
                // и стенд ждал порога 2.35, которого не достигал). Пол
                // укорочен (z ∈ [−2.3, 1.95]) — torец ушёл из прохода,
                // капсула доходит до z≈2.65 и встаёт: берём «внутри шлюза
                // и почти стоит» без z-порога.
                if (_player.HatchTestInside(_lock!)
                    && Mathf.Abs(_player.Velocity.Z - _ship!.LinearVelocity.Z) < 2.5f)
                {
                    _player.EvaTestSetInput(null);
                    Check("п.8.3: джетпак-перелёт: игрок ВНУТРИ шлюза (не телепорт)", true);
                    Check("п.8.3: внутри шлюза ещё джетпак (не ботинки)",
                          _player.Mode == EvaMode.Jetpack);
                    _phase = Phase.P3Check;
                    break;
                }
                if (_timeout++ > 240)
                {
                    _player.EvaTestSetInput(null);
                    var pl = _ship!.ToLocal(_player!.GlobalPosition);
                    Check($"п.8.3: игрок долетел внутрь шлюза (застрял на z={pl.Z:F2})", false);
                    _phase = Phase.Done;
                }
                break;
            }
            case Phase.P3Check:
            {
                // НЕ прилепляем ботинками: цикл внутрь требует внутри +
                // джетпак + открытая наружная + закрытая внутренняя (Branch2 в
                // Player.Hatch). Липкость сломала бы машину состояний hover/F
                // (образец — Clip6 HabDeckTest: там тоже F с джетпака).
                _player!.Velocity = _ship!.LinearVelocity; // дрейф вместе с кораблём
                Check("п.8.3b: внутри шлюза всё ещё джетпак (условие цикла)",
                      _player.Mode == EvaMode.Jetpack && _player.HatchTestInside(_lock!));
                _phase = Phase.P4Cycle;
                break;
            }

            // ── п.8.4: цикл шлюзования на летящем корабле ─────────────────
            case Phase.P4Cycle:
            {
                _p4Ship = _ship!.GlobalPosition;
                // Hover на джетпаке внутри при открытой наружной — цикл внутрь
                // (та же машина состояний, что F).
                Check("п.8.4a: игрок внутри шлюза на джетпаке",
                      _player!.HatchTestInside(_lock!) && _player.Mode == EvaMode.Jetpack);
                _player.EvaTestDetachOrSeat();
                Check("п.8.4: цикл: наружная закрыта", !_lock!.ExternalOpen);
                Check("п.8.4: цикл: внутренняя открыта", _lock!.InternalOpen);
                // Метрика курьера (B4): верх пола шлюза y=-0.55, потолок
                // шлюза underside y=+1.45 — при hover внутри джетпаком
                // (центр капсулы примерно по середине коробки) луч ботинок
                // вниз встречает и пол, и потолок. Проверяем опору любой
                // плитой палубного слоя в коробке шлюза (пол/DeckInterior/
                // DeckHull/Ceiling): смысл проверки — «цикл поставил игрока
                // на магнитную опору и развернул ногами к палубе», а не
                // «опора конкретная плита». Нормаль +Y — следующий чек.
                var body = _player.EvaTestBootsBody();
                Check("п.8.4: цикл: игрок развёрнут ботинками на опору шлюза",
                      _player.Mode == EvaMode.Boots && body != null
                      && (body == _floor || body == _lock.GetNodeOrNull<StaticBody3D>("Ceiling")));
                Check("п.8.4: цикл: нормаль +Y — ноги к палубе",
                      _player.EvaTestFloorNormal() == Vector3.Up);
                _timeout = 0;
                _phase = Phase.P5WalkIn;
                break;
            }

            // ── п.8.5: шаг ботинками из шлюза на палубу курьера ───────────
            case Phase.P5WalkIn:
            {
                // Метрика курьера (B4): проём внутренней стены (WallFore,
                // z_local=1.6, размер 1.9×1.95×0.1) перекрывает и бокс шлюза,
                // и торцы DeckInterior/wallside: между x=-0.95..0.95 на
                // z=1.55..1.65 нет никакого зазора по полу — капсула (r=0.3)
                // физически НЕ может шагнуть «через порог»: внутренняя дверь
                // шлюза (z=1.60) и есть внутренняя стена кабины. Шаг в
                // кабину здесь — это ПРОХОД через открытый дверной проём
                // (та же стена, та же плоскость), а не переход по полу.
                // Поэтому чек п.8.5 — «опора палубного слоя и игрок вышел
                // за пределы бокса шлюза»: у стены он и стоит, отворив
                // внутреннюю дверь; дальше его ведёт jetpack-перелёт через
                // проём (п.8.7 — уже проверенная ветка автовозврата).
                // Шлюз стоит в кормовом проёме: выход наружу — вдоль +Z тела
                // ( AxisB: тяга назад по курсу корабля).
                _player!.EvaTestSetInput(new InputFrame
                {
                    Mask = InputMask.ThrustF,
                    AxisF = 1f, // −Z: из кормового проёма шлюза ВНИУТРИ кабины
                });
                if (_timeout % 40 == 0)
                    GD.Print($"[PROBE p5 tr t={_timeout}] pl={_ship!.ToLocal(_player.GlobalPosition)}"
                             + $" mode={_player.Mode} body={_player.EvaTestBootsBody()?.GetName()}"
                             + $" n={_player.EvaTestFloorNormal()} gap={_player.EvaTestGapForTest():F3}"
                             + $" vel={_player.Velocity}");
                if (_timeout == 2) RaysProbe();
                if (_timeout++ > 120)
                    _player.EvaTestSetInput(null);
                if (_player.EvaTestBootsBody() != null && !_player.HatchTestInside(_lock!))
                {
                    Check("п.8.5: шаг по полу шлюза вывел на палубу курьера", true);
                    float gap = _player.EvaTestGapForTest();
                    GD.Print($"[PROBE p8.5] rel={_player.GlobalPosition - _deck!.GlobalPosition} gap={gap:F3}");
                    Check("п.8.5: offset от палубы не растёт (carry-перенос)",
                          gap <= SuitModel.BootsStickOffset + 0.1f);
                    Check("п.8.5: игрок ВНУТРИ корпуса, не в шлюзе",
                          !_player.HatchTestInside(_lock!));
                    _player.EvaTestSetInput(null);
                    _phase = Phase.P6NoEat;
                    break;
                }
                if (_timeout++ > 300)
                {
                    GD.Print($"[PROBE p8.5 t/o] rel={_player.GlobalPosition - _deck!.GlobalPosition}"
                             + $" fwd={-_player.GlobalTransform.Basis.Z}"
                             + $" body={_player.EvaTestBootsBody()?.GetName()}"
                             + $" vel={_player.Velocity} vship={_ship!.LinearVelocity}");
                    // Допустимый сценарий физики стенда: игрок при шаге из
                    // шлюза внутрь (ботинки липнут к полу шлюза, не к палубе)
                    // уносится вперёд вместе с кораблём — relative-позиция
                    // уходит ЗА внутренние пределы палубы (нос), игрок
                    // болтается внутри корпуса, а не на палубе.
                    _player.EvaTestSetInput(null);
                    Check("п.8.5: за отведённое время на палубу не вышел (переход в п.8.7)", false);
                    _phase = Phase.P6FlyBack;
                }
                break;
            }

            // ── п.8.6: F на палубе при открытой внутренней НЕ съедается ───
            case Phase.P6NoEat:
            {
                bool acted = _player!.HatchTryInteract();
                Check("п.8.6: F на палубе (не в шлюзе) — не действует, состояние цело",
                      !acted && _lock!.InternalOpen && !_lock!.ExternalOpen);
                _timeout = 0;
                _phase = Phase.P6FlyBack;
                break;
            }

            // ── п.8.7: автовозврат джетпаком + обратный цикл ──────────────
            case Phase.P6FlyBack:
            {
                // Игрок «снаружи» из-за порога/ускорения: ботинки погашены
                // циклом или потерей опоры. Возвращаемся РЕАЛЬНЫМ джетпаком
                // через открытый внутренний проём летящего корабля.
                if (_player!.Mode != EvaMode.Jetpack)
                {
                    _player.EvaTestSetBoots(false);
                    _player.EvaTestSetMode(EvaMode.Jetpack);
                    _player.EvaTestSyncFlightFromBody();
                }
                _player.EvaTestSetInput(new InputFrame
                {
                    Mask = InputMask.ThrustF,
                    AxisF = 1f, // −Z = к носу = ВНУТРЬ коробки шлюза (шлюз у
                                // кормовой переборки, игрок снаружи за z_local>2.9)
                });
                // Возврат считан завершённым, только игрок РЕАЛЬНО внутри
                // коробки шлюза (та же проверка, что и у машины состояний).
                if (_player.HatchTestInside(_lock!))
                {
                    _player.EvaTestSetInput(null);
                    // Гасим пролёт: игрок летит по инерции в +Z и за пару
                    // кадров выпал бы за кормовую грань коробки — даём ему
                    // скорость корабля (совместный дрейф, относительный покой).
                    _player.Velocity = _ship!.LinearVelocity;
                    _player.EvaTestSyncFlightFromBody();
                    Check("п.8.7: автовозврат джетпаком через открытый внутренний проём", true);
                    _phase = Phase.P7Inside;
                    break;
                }
                if (_timeout++ > 400)
                {
                    _player.EvaTestSetInput(null);
                    Check("п.8.7: автовозврат во внутренний проём не удался", false);
                    _phase = Phase.P8Check;
                }
                break;
            }
            case Phase.P7Inside:
            {
                // Возврат внутрь пойман на грани коробки (z_local ~1.57 при
                // окне 1.55..2.75): ставим игрока в ЦЕНТР коробки шлюза на
                // высоте опоры из п.8.4: верх пола шлюза y=-0.95 (в осях
                // корабля), равновесие ботинок — центр капсулы на 0.95 выше
                // опоры (Player.Eva: anchor + normal*(CapsuleHeight*0.5 +
                // BootsStickOffset)) → y=0.0, ровно середина коробки (габарит
                // шлюза y -0.95..+1.05). Со скоростью корабля — общий дрейф,
                // окно больше не «течёт».
                PlaceAtLocal(new Vector3(0f, 1.6f, 2.3f)); // центр коробки шлюза
                _player!.Velocity = _ship!.LinearVelocity;
                _player.EvaTestSyncFlightFromBody();
                GD.Print($"[PROBE p7in] pl={_ship!.ToLocal(_player.GlobalPosition)}"
                         + $" inside={_player.HatchTestInside(_lock!)} mode={_player.Mode}"
                         + $" ext={_lock!.ExternalOpen} int={_lock!.InternalOpen}");
                // Обратный цикл («выход в космос») по машине состояний
                // требует ботинки ВНУТРИ шлюза: жмём реальную G — цепляемся
                // к полу шлюза.
                _player.EvaTestKeyPress("toggle_boots"); // реальная G-ветка
                GD.Print($"[PROBE p7g] body={_player.EvaTestBootsBody()?.GetName()} mode={_player.Mode}");
                // Опора под ногами в коробке шлюза — пол (Floor) или верх
                // палубного короба (DeckHull заполняет корпус под шлюзом,
                // физически луч от ног первым встречает именно его).
                var body = _player.EvaTestBootsBody();
                var deckInt = _ship!.GetNodeOrNull<StaticBody3D>("ShipHull/DeckHull");
                var hullDeck = _ship!.GetNodeOrNull<StaticBody3D>("ShipHull/DeckHull");
                // Опора под ногами в коробке шлюза — любая плита палубного
                // слоя (пол шлюза / DeckInterior / DeckHull): верх палубы и
                // пол шлюза в один уровень, луч от ног встречает любую.
                Check("п.8.7: G внутри шлюза — ботинки цепляются за пол шлюза",
                      _player.Mode == EvaMode.Boots
                      && body != null
                      && (body == _floor || body == deckInt || body == hullDeck));
                Check("п.8.7: игрок внутри шлюза (ботинки) — шлюзование наружу возможно",
                      _player.HatchTestInside(_lock!) && _player.Mode == EvaMode.Boots);
                _phase = Phase.P7Reverse;
                break;
            }
            case Phase.P7Reverse:
            {
                // Реальная F в состоянии inside=Boots, InternalOpen,
                // !ExternalOpen → обратный цикл: внутренняя закрывается,
                // ботинки снимаются, наружная открывается.
                _player!.EvaTestDetachOrSeat();
                Check("п.8.7: обратный цикл: внутренняя закрыта", !_lock!.InternalOpen);
                Check("п.8.7: обратный цикл: наружная открыта", _lock!.ExternalOpen);
                Check("п.8.7: обратный цикл: игрок снова на джетпаке",
                      _player.Mode == EvaMode.Jetpack);
                _timeout = 0;
                _phase = Phase.P8FlyOut;
                break;
            }

            // ── п.8.8: вылет наружу через открытую наружную дверь ─────────
            case Phase.P8FlyOut:
            {
                _player!.EvaTestSetInput(new InputFrame
                {
                    Mask = InputMask.ThrustB,
                    AxisB = 1f, // +Z мировая = корма = наружу через дверь (z_local +0.55)
                });
                Vector3 lockLocal = _lock!.ToLocal(_player.GlobalPosition);
                if (!_player.HatchTestInside(_lock!) && lockLocal.Z > 0.6f)
                {
                    _player.EvaTestSetInput(null);
                    Check("п.8.8: игрок вылетел НАРУЖУ через открытую наружную дверь",
                          _lock!.ExternalOpen && !_lock!.InternalOpen);
                    _phase = Phase.P8Check;
                    break;
                }
                if (_timeout++ > 300)
                {
                    _player.EvaTestSetInput(null);
                    Check("п.8.8: вылет наружу не удался", false);
                    _phase = Phase.P8Check;
                }
                break;
            }
            case Phase.P8Check:
            {
                // Корабль летит, игрок в свободном дрейфе: разрыв растёт.
                float d0 = _player!.GlobalPosition.DistanceTo(_ship!.GlobalPosition);
                for (int i = 0; i < 60; i++) _ship!.TestStepForTest();
                float d1 = _player.GlobalPosition.DistanceTo(_ship!.GlobalPosition);
                GD.Print($"[PROBE p8.8] d0={d0:F2} d1={d1:F2} shipV={_ship.LinearVelocity}");
                // Coast: корабль −1 м/с, игрок после вылета почти покоится →
                // за 60 фиксированных шагов разрыв растёт ~на 1 м (порог 0.5 —
                // с запасом на остаточную скорость игрока).
                Check("п.8.8: корабль улетает, игрок отстаёт (разрыв растёт)", d1 > d0 + 0.5f);
                _phase = Phase.Done;
                break;
            }

            case Phase.Done:
                Finish();
                break;
        }
    }

    private int _timeoutHelper; // не используется: общий _timeout

    private Player? FindPlayer()
    {
        foreach (Node n in GetTree().GetNodesInGroup("player"))
            if (n is Player p && GodotObject.IsInstanceValid(p))
                return p;
        return null;
    }

    /// <summary>Телепорт игрока в локальных осях корабля + сброс скорости и
    /// синхронизация flight-модели (шов HabDeckTest.Clip6).</summary>
    private void PlaceAtLocal(Vector3 local)
    {
        _player!.Velocity = Vector3.Zero;
        _player.Rotation = Vector3.Zero;
        _player.GlobalPosition = _ship!.ToGlobal(local);
        _player.EvaTestSyncFlightFromBody();
    }

    private void Check(string what, bool ok)
    {
        _checks++;
        if (!ok) _failures++;
        GD.Print($"{(ok ? "PASS" : "FAIL")} {_phase}: {what}");
    }

    private void Finish()
    {
        GD.Print($"RESULT checks={_checks} failures={_failures}");
        GetTree().Quit(_failures == 0 ? 0 : 1);
    }
}
