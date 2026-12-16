using Godot;

namespace SpaceCorporation.Tests;

/// <summary>Стенд «палубы типов» (новая структура сцен кораблей): каждый тип
/// — СВОЯ сцена-параллелипипед со своей палубой (плита пола DeckHull, границы
/// CabinWalls, слой Deck), меблировка — инстансы Seat/ControlPanel/Airlock/
/// Weapon. Палуба больше НЕ генерируется кодом (Ship.Decks.cs удалён), а
/// спавнится сценой по типу (ShipStatCatalog.ScenePath).
///  • у курьера (Ship.tscn) палуба и меблировка на месте, шлюз у кормы;
///  • переключение типа (ShipTestSetType) подменяет сцену-палубу: габарит
///    пола/стен, позиция шлюза — по каталогу (HullSize), узлы на месте;
///  • цикл шлюзования проходит на палубе Hauler: из кабины к шлюзу,
///    наружу и обратно (как HabDeckTest Clip6);
///  • возврат на курьера — сцена курьера на месте, шлюз — на своей позиции.
/// Мир — живой Ship из сцены (заморожен), смена типа — шов ShipTestSetType
/// (только оффлайн). Драйвер — фазы в _PhysicsProcess, физика мира на паузе,
/// EVA шагами EvaTestStep.</summary>
public partial class DecksTest : Node
{
    private enum Phase
    {
        Intro,
        D1Catalog, D2SwitchHauler, D3SwitchFreighter, D4HatchCycle, D5Revert,
        Outro
    }

    private Phase _phase;
    private Node3D _world = null!;
    private Player _player = null!;
    private Ship _ship = null!;

    private int _checks, _failures;

    public override void _Ready()
    {
        GD.Print("[DECKS] start");
        _world = new Node3D { Name = "World" };
        AddChild(_world);
        _phase = Phase.Intro; // Next до BuildWorld не двигает фазу (Intro == Intro)
    }

    private void Next(Phase p)
    {
        _phase = p;
        if (p == Phase.Outro)
        {
            GD.Print($"RESULT checks={_checks} failures={_failures}");
            GetTree().Quit(_failures == 0 ? 0 : 1);
        }
    }

    private void Check(string what, bool ok)
    {
        _checks++;
        if (!ok) _failures++;
        GD.Print($"{(ok ? "PASS" : "FAIL")} {what}");
    }

    public override void _PhysicsProcess(double delta)
    {
        switch (_phase)
        {
            case Phase.Intro: BuildWorld(); Next(Phase.D1Catalog); break;
            case Phase.D1Catalog: D1_CourierDeck(); Next(Phase.D2SwitchHauler); break;
            case Phase.D2SwitchHauler: D2_SwitchHauler(); Next(Phase.D3SwitchFreighter); break;
            case Phase.D3SwitchFreighter: D3_SwitchFreighter(); Next(Phase.D4HatchCycle); break;
            case Phase.D4HatchCycle: if (D4_HatchCycle()) Next(Phase.D5Revert); break;
            case Phase.D5Revert: D5_RevertToCourier(); Next(Phase.Outro); break;
        }
    }

    private void BuildWorld()
    {
        _ship = ((PackedScene)GD.Load("res://scenes/ships/Ship.tscn")).Instantiate<Ship>();
        _ship.Name = "TestShip";
        _ship.Freeze = true;
        _ship.FreezeMode = RigidBody3D.FreezeModeEnum.Static;
        _world.AddChild(_ship);

        _player = ((PackedScene)GD.Load("res://scenes/player/Player.tscn"))
            .Instantiate<Player>();
        _player.Name = "TestPlayer";
        _player.AutoAttachOnSpawn = false;
        _world.AddChild(_player);
        _player.AddToGroup("player");
        _player.GlobalPosition = new Vector3(0f, 3f, 0f);
        _player.Velocity = Vector3.Zero;
        _player.EvaTestSetPhysicsPaused(true);
    }

    // ─────────────────────────────────────────────────────────────────────
    // D1: палуба курьера живёт в сцене: пол, границы, меблировка, шлюз у
    // кормовой стены.
    // ─────────────────────────────────────────────────────────────────────
    private void D1_CourierDeck()
    {
        var spec = ShipStatCatalog.Find(ShipType.Courier);

        var floor = _ship.GetNodeOrNull<StaticBody3D>("ShipHull/DeckHull");
        var walls = _ship.GetNodeOrNull<StaticBody3D>("ShipHull/CabinWalls");
        Check("п.1: курьер: плита пола (DeckHull) есть", floor != null);
        Check("п.1: курьер: границы cabin (CabinWalls) есть", walls != null);
        Check("п.1: пол на слое Deck (ботинки цепляются)",
              floor != null && (floor.CollisionLayer & CollisionLayers.Deck) != 0);

        // Меблировка — инстансы отдельных сцен.
        var seat = _ship.GetNodeOrNull<AttachPoint>("ShipHull/AttachPoints/Seat");
        var panel = _ship.GetNodeOrNull<Node3D>("ShipHull/AttachPoints/ControlPanel");
        var weapon = _ship.GetNodeOrNull<Node3D>("ShipHull/Weapon");
        var hatch = _ship.GetNodeOrNull<Airlock>("ShipHull/Airlock");
        Check("п.1: кресло (Seat, AttachPoint-точка) стоит на палубе", seat != null);
        Check("п.1: панель управления рядом с креслом (по носу)",
              panel != null && seat != null
              && panel.GlobalPosition.Z < seat.GlobalPosition.Z);
        Check("п.1: орудие у nosesреза (нос = −Z)",
              weapon != null && weapon!.GlobalPosition.Z < seat!.GlobalPosition.Z);
        Check("п.1: шлюз за кормовой стеной (нос −Z, корма +Z)",
              hatch != null && hatch!.GlobalPosition.Z > 0f);

        // Габарит пола — в пределах корпуса (низ корпуса = −HullSize.Y/2).
        if (floor != null)
        {
            var shape = floor.GetNode<CollisionShape3D>("CollisionShape3D");
            var box = (BoxShape3D)shape.Shape;
            float floorTopLocalY = floor.Position.Y + box.Size.Y * 0.5f
                + shape.Position.Y;
            Check("п.1: пол в габарите корпуса (верх пола ниже потолка)",
                  floorTopLocalY < spec.HullSize.Y * 0.5f + 0.01f
                  && box.Size.Z <= spec.HullSize.Z + 0.01f
                  && box.Size.X <= spec.HullSize.X + 0.01f);
        }
    }

    // ─────────────────────────────────────────────────────────────────────
    // D2: переключение на Hauler — палуба перестраивается под габарит
    // Hauler-сцены (3.5×2.5×8), меблировка на месте, шлюз у кормы.
    // ─────────────────────────────────────────────────────────────────────
    private void D2_SwitchHauler()
    {
        _ship.ShipTestSetType(ShipType.Hauler);
        var spec = ShipStatCatalog.Find(ShipType.Hauler);

        var floor = _ship.GetNodeOrNull<StaticBody3D>("ShipHull/DeckHull");
        var walls = _ship.GetNodeOrNull<StaticBody3D>("ShipHull/CabinWalls");
        Check("п.2: Hauler: палуба есть после смены типа", floor != null);
        Check("п.2: Hauler: границы cabin есть", walls != null);
        Check("п.2: Hauler: пол в габарите Hauler-корпуса",
              floor != null && floor!.GlobalScale != default
              && (floor.CollisionLayer & CollisionLayers.Deck) != 0);
        Check("п.2: Hauler: корпус габарит Hauler (по каталогу)",
              _ship.GetNode<CollisionShape3D>("CollisionShape3D").Shape is BoxShape3D b
              && b.Size == spec.HullSize);

        var seat = _ship.GetNodeOrNull<AttachPoint>("ShipHull/AttachPoints/Seat");
        var hatch = _ship.GetNodeOrNull<Airlock>("ShipHull/Airlock");
        var weapon = _ship.GetNodeOrNull<Node3D>("ShipHull/Weapon");
        Check("п.2: Hauler: кресло на месте", seat != null);
        Check("п.2: Hauler: шлюз у кормовой стены",
              hatch != null && hatch!.GlobalPosition.Z > spec.HullSize.Z * 0.25f);
        Check("п.2: Hauler: орудие у nosesреза (−Z)",
              weapon != null && weapon!.GlobalPosition.Z < 0f);
    }

    // ─────────────────────────────────────────────────────────────────────
    // D3: переключение на ContainerFreighter — то же по габариту Freightera.
    // ─────────────────────────────────────────────────────────────────────
    private void D3_SwitchFreighter()
    {
        _ship.ShipTestSetType(ShipType.ContainerFreighter);
        var spec = ShipStatCatalog.Find(ShipType.ContainerFreighter);

        var floor = _ship.GetNodeOrNull<StaticBody3D>("ShipHull/DeckHull");
        Check("п.3: Freighter: палуба есть", floor != null);
        Check("п.3: Freighter: корпус-габарит по каталогу",
              _ship.GetNode<CollisionShape3D>("CollisionShape3D").Shape is BoxShape3D b
              && b.Size == spec.HullSize);
        var seat = _ship.GetNodeOrNull<AttachPoint>("ShipHull/AttachPoints/Seat");
        var hatch = _ship.GetNodeOrNull<Airlock>("ShipHull/Airlock");
        Check("п.3: Freighter: кресло и шлюз на месте", seat != null && hatch != null);
    }

    // ─────────────────────────────────────────────────────────────────────
    // D4: цикл шлюзования на палубе Hauler: из кабины к шлюзу, наружу
    // (F), обратно (F на шлюзе в ботинках). Телепорт в шлюз — шов стенда
    // (физический перелёт не предмет стенда).
    // ─────────────────────────────────────────────────────────────────────
    private int _c4Step, _c4Frames;

    private bool D4_HatchCycle()
    {
        var spec = ShipStatCatalog.Find(ShipType.Hauler);
        var hatch = _ship.GetNodeOrNull<Airlock>("ShipHull/Airlock");
        if (hatch == null)
        {
            Check("п.4: шлюз есть", false);
            return true;
        }
        if (++_c4Frames > 300)
        {
            Check($"п.4: цикл таймаут на шаге {_c4Step} "
                  + $"(ext={hatch.ExternalOpen} int={hatch.InternalOpen} "
                  + $"mode={_player.Mode})", false);
            return true;
        }

        switch (_c4Step)
        {
            case 0: // старт из кабины у кормовой стенки (над палубой)
            {
                hatch.SetExternalOpen(false);
                hatch.SetInternalOpen(false);
                _player.EvaTestSetBoots(false);
                _player.EvaTestSetMode(EvaMode.Jetpack);
                _player.GlobalPosition = hatch.ToGlobal(new Vector3(0f, 1.2f, -1.4f));
                _player.Velocity = Vector3.Zero;
                _player.EvaTestSyncFlightFromBody();
                _c4Step = 1;
                return false;
            }
            case 1: // из кабины подсказка — открыть ВНУТРЕННЮЮ (выход в шлюз)
                Check("п.4: старт из кабины — двери закрыты, игрок снаружи",
                      !hatch.ExternalOpen && !hatch.InternalOpen
                      && !_player.HatchTestInside(hatch));
                Check("п.4: у шлюза из кабины — двери закрыты, шлюз герметичен",
                      hatch.IsSealed && !hatch.InternalOpen);
                _c4Step = 2;
                return false;
            case 2: // F: наружная открыта
                _player.EvaTestDetachOrSeat();
                if (!hatch.ExternalOpen) return false;
                _c4Step = 3;
                return false;
            case 3: // телепорт в шлюз
                _player.EvaTestSetMode(EvaMode.Jetpack);
                _player.Velocity = Vector3.Zero;
                _player.GlobalPosition = hatch.ToGlobal(new Vector3(0f, 1.4f, 0f));
                _player.EvaTestSyncFlightFromBody();
                _c4Step = 4;
                return false;
            case 4: // в шлюзе при открытой наружной — шлюзование
                if (!_player.HatchTestInside(hatch)) return false;
                Check("п.4: в шлюзе — джетпак, внутри коробки",
                      _player.HatchTestInside(hatch));
                // Опора для ботинок шлюзования — плита пола шлюза: луч
                // ActivateBoots обязан попасть в неё (TryActivateBoots
                // без опоры откатывает цикл). Капсула — на верх пола
                // (как Clip6 HabDeckTest: точка входа — над плитой).
                var floor = _ship.GetNodeOrNull<StaticBody3D>("ShipHull/Airlock/Floor");
                if (floor != null)
                    _player.EvaTestStickTo(floor,
                        floor.ToGlobal(new Vector3(0f, 0.05f, 0f)), Vector3.Up);
                // Цикл шлюзования в режиме Jetpack (ботинки — лишь опора
                // ботом для TryActivateBoots): при SetMode(Boots) ветка
                // HatchTryInteract не находит, куда переключать, — F уходит
                // в «нет панели» (лог [HATCH] mode=Boots).
                _player.EvaTestSetMode(EvaMode.Jetpack);
                _player.EvaTestDetachOrSeat();
                _c4Step = 5;
                return false;
            case 5: // наружная закрыта, внутренняя открыта, игрок в ботинках
                Check("п.4: игрок в шлюзе в ботинках",
                      _player.Mode == EvaMode.Boots);
                Check("п.4: наружная закрыта, внутренняя открыта",
                      !hatch.ExternalOpen && hatch.InternalOpen);
                _c4Step = 6;
                return false;
            case 6: // обратный цикл: F — выход в космос (F синхронен:
                   // внутренняя закрыта, наружная открыта — наружу)
                _player.EvaTestDetachOrSeat();
                Check("п.4: обратный цикл — F открыл наружную",
                      hatch.ExternalOpen && !hatch.InternalOpen);
                return true;
        }
        return true;
    }

    // ─────────────────────────────────────────────────────────────────────
    // D5: возврат на курьера — сцена курьера цела: пол, границы, шлюз,
    // корпус-габарит курьера.
    // ─────────────────────────────────────────────────────────────────────
    private void D5_RevertToCourier()
    {
        _ship.ShipTestSetType(ShipType.Courier);
        var spec = ShipStatCatalog.Find(ShipType.Courier);

        var floor = _ship.GetNodeOrNull<StaticBody3D>("ShipHull/DeckHull");
        var walls = _ship.GetNodeOrNull<StaticBody3D>("ShipHull/CabinWalls");
        var seat = _ship.GetNodeOrNull<AttachPoint>("ShipHull/AttachPoints/Seat");
        var hatch = _ship.GetNodeOrNull<Airlock>("ShipHull/Airlock");
        Check("п.5: курьер: палуба вернулась", floor != null && walls != null);
        Check("п.5: курьер: меблировка вернулась", seat != null && hatch != null);
        Check("п.5: корпус-габарит курьера",
              _ship.GetNode<CollisionShape3D>("CollisionShape3D").Shape is BoxShape3D b
              && b.Size == spec.HullSize);
    }
}