using Godot;

namespace SpaceCorporation.Tests;

// ────────────────────────────────────────────────────────────────────────────
// Блок D (undock-plan, docs/undock-plan.md §4): отстыковка Docked → None.
// U1: штатная отстыковка — фазы в None, замок снят, станция освобождена,
//     реестр пуст, позиция вне collision-цилиндра, скорость тихая;
// U2: прислал не пилот — отказ;
// U3: не Docked — отзывать нечего (промежуточные фазы — путь AbortDock);
// U4: после отстыковки контакт-гейт 5.10 не даёт урона «изнутри» станции;
// U5: повторная отстыковка идемпотентна (нет второго выталкивания);
// U6: «сиротский Docked» (реестра нет, состояние осталось) — отстыкуется.
// Стенд Docked поднят вручную (как п.31), без пружины: проверяется сам
// сброс-контракт, а не доводка (пружина покрыта п.25/п.26).
// ────────────────────────────────────────────────────────────────────────────
public partial class Stage5Test
{
    // Где корабль стоял «на причале» в этом блоке (для замера выталкивания).
    private Vector3 _dockPos;

    /// <summary>Поднять стенд Docked вручную: реестр + обе стороны фазы +
    /// корпус у палубы. Возвращает false, если арены нет.</summary>
    private bool BuildDockedStand()
    {
        var nm = NetworkManager.Instance!;
        if (_shipA == null || _station == null) return false;
        int shipId = _shipA.Net!.ShipNetId, stId = _station.State!.StationNetId;
        nm.AbortDock(shipId, "test-pre-undock"); // чистый старт блока
        _station.SetDockStateServerOnly(DockState.None, 0);

        nm.BeginDock(shipId, 1, stId, out _);
        nm.SetDockPhase(shipId, DockState.Docked);
        _station.SetDockStateServerOnly(DockState.Docked, shipId);
        _station.State!.DockApproved = false;
        _shipA.Net.DockStationNetId = stId;
        _shipA.Freeze = true; // как на авторитете через ApplyAuthority (U-стенд — сервер)
        _dockPos = _station.LandingPad != null
            ? _station.LandingPad.DeckSurfaceGlobal
            : _station.DockPointGlobal;
        // Корпус «на палубе»: центр = середина палубы + ПОЛУвысота — ровно
        // DockContactPose, к которой ведёт пружина в Docked. Полная высота
        // (HullHeightForTest) ставила корабль на пол-высоты выше реального
        // контакта, и «выталкивание» U1 меряло падение, а не подъём.
        _shipA.GlobalPosition = _dockPos + new Vector3(0, _shipA.HullHeightForTest() * 0.5f, 0);
        _shipA.TestSetVelocity(Vector3.Zero);
        return true;
    }

    // ─────────────────────── U1, U4: штатная отстыковка ───────────────────────

    private void CheckUndockHappyPath()
    {
        var nm = NetworkManager.Instance!;
        if (!BuildDockedStand()) return;
        int shipId = _shipA.Net!.ShipNetId, stId = _station.State!.StationNetId;
        _shipA.TestSetPilotForTest(1);

        int dmgBefore = _shipA.Health!.DamageTakenCount;
        Vector3 before = _shipA.GlobalPosition;

        bool done = _shipA.TestUndockForTest(1); // боевой гейт (sender = пилот=хост)

        Check(done, "U1: TestUndockForTest(пилот) вернул true (фаза снята)");
        Check((DockState)_shipA.Net.DockStateValue == DockState.None &&
              _shipA.Net.DockStationNetId == 0,
              "U1: у корабля DockState -> None, DockStationNetId -> 0");
        Check(!_station.State!.DockApproved &&
              (DockState)_station.State!.DockStateValue == DockState.None &&
              _station.State!.DockShipNetId == 0,
              "U1: станция освобождена: dock None, docker 0, Approved false");
        Check(nm.ActiveDockCount == 0,
              $"U1: реестр сделок пуст после отстыковки (активных {nm.ActiveDockCount})");
        Check(!_shipA.Freeze,
              "U1: ApplyAuthority внутри UndockNow снял dock-замок (Freeze false)");

        // Анти-таран (§2.3): вытолкнут вверх, скорость тихая.
        float lift = _shipA.GlobalPosition.Y - before.Y;
        Check(lift > 0.5f * Docking.UndockPushOffM,
              $"U1: корпус вытолкнут вдоль нормали палубы (подъём {lift:F2} м >= {Docking.UndockPushOffM / 2:F2})");
        float v = _shipA.TestGetVelocity().Length();
        Check(v <= Docking.UndockPushSpeed + 0.01f && v > 0f,
              $"U1: скорость = выталкивание ({v:F2} м/с <= {Docking.UndockPushSpeed})");

        // U4: контакт-гейт больше НЕ прикрывает цель (фаза None) — если бы
        // корпус остался в цилиндре, урон бы потёк. После выталкивания — не течёт.
        for (int i = 0; i < 30; i++)
            _shipA.TestStepForTest(FlightModel.FixedDt);
        Check(_shipA.Health!.DamageTakenCount == dmgBefore,
              "U4: после отстыковки контактов с бывшей станцией нет (урон не капает)");

        _shipA.Freeze = false;
    }

    // ─────────────── U2, U3, U5, U6: гейты и «сиротский Docked» ───────────────

    private void CheckUndockGates()
    {
        var nm = NetworkManager.Instance!;
        if (!BuildDockedStand()) return;
        int shipId = _shipA.Net!.ShipNetId;
        _shipA.TestSetPilotForTest(1);

        // U2: чужой пир (999 ≠ PilotPeerId=1) — отказ, всё на месте.
        bool bad = _shipA.TestUndockForTest(999);
        Check(!bad && (DockState)_shipA.Net.DockStateValue == DockState.Docked,
              "U2: отстыковку прислал не пилот — отказ (В17), фаза цела");

        // U3: не Docked — отзывать нечего. Ставим Capturing: путь отмены
        // промежуточных фаз — AbortDock, Undock-гейт обязан отказать.
        nm.SetDockPhase(shipId, DockState.Capturing);
        bool mid = _shipA.TestUndockForTest(1);
        Check(!mid && (DockState)_shipA.Net.DockStateValue == DockState.Capturing,
              "U3: не-Docked (Capturing) — Undock отказал (отмена = AbortDock, не он)");

        // U6: «сиротский Docked» — запись из реестра уже снята (имитация
        // OnPeerLeft), состояние осталось. Новый пилот (peer 2) проходит гейт.
        nm.AbortDock(shipId, "test-u6-noop"); // реестра уже нет (фаза Capturing снимается)
        _shipA.Net.DockStateValue = (byte)DockState.Docked;
        _shipA.Net.DockStationNetId = _station.State!.StationNetId;
        _shipA.Freeze = true;
        _station.SetDockStateServerOnly(DockState.Docked, shipId);
        Check(!nm.HasDockRequest(shipId), "U6: стенд сироты: записи в реестре нет");
        _shipA.TestSetPilotForTest(2); // новый пилот сел в кресло
        bool orphan = _shipA.TestUndockForTest(2);
        Check(orphan && (DockState)_shipA.Net.DockStateValue == DockState.None
                    && !_shipA.Freeze,
              "U6: «сиротский Docked» отстыкован новым пилотом (фаза None, замок снят)");
        Check((DockState)_station.State!.DockStateValue == DockState.None &&
              _station.State!.DockShipNetId == 0,
              "U6: сирота освободил станцию (dock None, docker 0)");

        // U5: повторная отстыковка — no-op, второго выталкивания нет.
        // Скорость выталкивания от U6 обнуляем: TestStepForTest(0) всё равно
        // делает фиксированный шаг и сдвинул бы тело на v*fixed_dt.
        _shipA.TestSetVelocity(Vector3.Zero);
        _shipA.TestStepForTest(0f);
        Vector3 posAfter = _shipA.GlobalPosition;
        bool again = _shipA.TestUndockForTest(2);
        Check(!again && _shipA.GlobalPosition == posAfter,
              "U5: повторный Undock — no-op (фаза уже None, позиция не тронута)");

        // Возврат сцены в базу.
        _shipA.TestSetPilotForTest(1);
        _shipA.TestSetVelocity(Vector3.Zero);
        _shipA.Freeze = false;
        _station.SetDockStateServerOnly(DockState.None, 0);
    }

    // ─────────────── U7 (F2.2): undock с игроком на чужом шлюзе ───────────────

    private Player? _u7Player;
    private int _u7WaitFrames;

    private void CheckUndockDetachesPlayerOnHatch()
    {
        var nm = NetworkManager.Instance!;
        if (!BuildDockedStand()) return;
        int shipId = _shipA.Net!.ShipNetId;
        _shipA.TestSetPilotForTest(1);

        foreach (Node n in GetTree().GetNodesInGroup("player"))
            if (n is Player p && GodotObject.IsInstanceValid(p)) { _u7Player = p; break; }
        if (_u7Player == null)
        {
            // Stage5Test крутится в dedicated (offline-игрок снят на StartServer).
            // Guard F2.2 — серверная логика, игрок с авторитетом 1 для неё достаточен:
            // серверный спавн тем же путём, что HandleRequestSpawn.
            nm.SpawnPlayerForPeer(1, nm.PlayerKey); // спавн через MultiplayerSpawner — асинхронный
        }
    }

    private bool CheckUndockGuardAwaitPlayer()
    {
        int shipId = _shipA.Net!.ShipNetId;
        if (_u7Player == null || !GodotObject.IsInstanceValid(_u7Player))
        {
            foreach (Node n in GetTree().GetNodesInGroup("player"))
                if (n is Player p && GodotObject.IsInstanceValid(p)) { _u7Player = p; break; }
        }
        if (_u7Player == null && ++_u7WaitFrames < 120) return false;
        Check(_u7Player != null, "U7: игрок в сцене найден");
        if (_u7Player == null) { _shipA.Freeze = false; return true; }
        Player pl = _u7Player;

        AttachPoint? hatch = null;
        foreach (Node n in GetTree().GetNodesInGroup(AttachPoint.GroupName))
            if (n is AttachPoint ap && ap.OwnerNetId == shipId
                && ap.Kind == AttachPoint.KindOf.Hatch)
            { hatch = ap; break; }
        if (hatch == null)
            GD.Print($"U7-DBG: Hatch-точка корабля #{shipId} в реестре точек не найдена");
        Check(hatch != null && hatch.OwnerNetId == shipId && hatch.Kind == AttachPoint.KindOf.Hatch,
              "U7: у Ship есть HatchPoint шлюза с корректным OwnerNetId");
        if (hatch == null) { _shipA.Freeze = false; return true; }

        // Полным серверным путём (AttachServerSide, как RequestAttach от владельца):
        // игрок стоит на шлюзе пристыкованного корабля.
        pl.AttachServerSide(shipId, hatch.NetId);
        if (!pl.IsAttached || pl.AttachedTo != hatch)
        {
            Check(false, "U7: игрок пристёгнут к HatchPoint чужого (пристыкованного) корабля");
            _shipA.Freeze = false;
            return true;
        }
        Check(true, "U7: игрок пристёгнут к HatchPoint чужого (пристыкованного) корабля");
        Node parentBefore = pl.GetParent();

        bool done = _shipA.TestUndockForTest(1);
        Check(done, "U7: отстыковка выполнена (пилот=хост)");
        Check(!pl.IsAttached && pl.AttachedTo == null,
              "U7: guard F2.2 отстегнул игрока с точки уходящего hull");
        Check(pl.GetParent() != parentBefore,
              "U7: игрок больше НЕ потомок hull-дерева улетевшего корабля");

        // Ни у кого в дереве улетевшего hull игрока-потомка нет (снимок дерева).
        bool orphanInHull = false;
        void Walk(Node n)
        {
            foreach (Node c in n.GetChildren())
            {
                if (c is Player) orphanInHull = true;
                Walk(c);
            }
        }
        Walk(_shipA);
        Check(!orphanInHull, "U7: в дереве отстыкованного корабля игрока-потомка нет");

        // Возврат сцены в базу.
        pl.Detach();
        _shipA.TestSetVelocity(Vector3.Zero);
        _shipA.Freeze = false;
        _station.SetDockStateServerOnly(DockState.None, 0);
        return true;
    }
}
