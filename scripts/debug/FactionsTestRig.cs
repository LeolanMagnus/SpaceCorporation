using Godot;

namespace SpaceCorporation;

/// <summary>
/// Проверочная фракционная сущность (FACTIONS-plan §8.2): спавнит NPC-фракции
/// и полигон для тестов — по 3 корабля на род (Кристалл/Жидкость/Газ), станцию
/// Жидкости и «жертвы»-мишени с родом Жидкости (Q4: «Атаковали корабль»).
///
/// Идемпотентна: спавнит один раз (флаг). Все позиции — именованные маркеры
/// <c>SpawnPoints/Npc*</c> в Main.tscn (никаких координат в коде — §3.6).
///
/// Вызывается из <c>WorldSpawner.SpawnWorldFrom</c> (после мира) у
/// авторитета (сервер/offline). Клиент видит спавн-снимки.
/// </summary>
public partial class FactionsTestRig : Node3D
{
    private bool _spawned;

    /// <summary>WorldSpawner живёт в корне игровой сцены (Main/GameRoot);
    /// имя узла не фиксировано — ищем по типу от корня сцены (rig добавлен в
    /// Main до AddChild, но CurrentScene ещё не Main в тест-сценах — сканируем
    /// Root, где Main уже есть).</summary>
    private WorldSpawner? FindWorldSpawner()
    {
        var root = GetTree().Root;
        foreach (Node child in root.GetChildren())
        {
            if (child is WorldSpawner direct)
                return direct;
            var found = FindSpawnerIn(child);
            if (found != null)
                return found;
        }
        return null;
    }

    /// <summary>SpawnPoints — потомок корневого Main (в Main.tscn это
    /// SpawnPoints рядом с GameRoot). Ищем от Root, не от CurrentScene.</summary>
    private Node? FindSpawnPoints()
    {
        foreach (Node child in GetTree().Root.GetChildren())
        {
            var sp = FindSpawnPointsIn(child);
            if (sp != null)
                return sp;
        }
        return null;
    }

    private static Node? FindSpawnPointsIn(Node n)
    {
        if (n.Name == "SpawnPoints" && n is Node3D)
            return n;
        foreach (Node c in n.GetChildren())
        {
            var found = FindSpawnPointsIn(c);
            if (found != null)
                return found;
        }
        return null;
    }

    private static WorldSpawner? FindSpawnerIn(Node n)
    {
        foreach (Node c in n.GetChildren())
        {
            if (c is WorldSpawner ws)
                return ws;
            var found = FindSpawnerIn(c);
            if (found != null)
                return found;
        }
        return null;
    }

    /// <summary>Спавунуть фракционные тестовые сущности (авторитет).</summary>
    public void SpawnFactionRig()
    {
        if (_spawned)
            return;
        var nm = NetworkManager.Instance;
        if (nm != null && nm.Role == NetworkManager.NetRole.Client)
            return; // клиент — только приём снимков

        var ws = FindWorldSpawner();
        // Маркер-источник: ищем SpawnPoints ВДОВУЖИ (rig сам внутри Main, а в
        // тест-сценах Main инстансится глубже — жёсткий путь ломается).
        var markers = FindSpawnPoints();
        if (ws == null || markers == null)
        {
            GD.PushError($"FactionsTestRig: нет WorldSpawner={(ws != null)} или SpawnPoints={(markers != null)}");
            return;
        }

        // ── 3×3 корабля: по 3 корабля на род у маркеров центров ──
        SpawnFleet(ws, markers, "NpcCrystalCenter", FactionId.Crystal, ShipType.Courier, "NpcCrystal");
        SpawnFleet(ws, markers, "NpcLiquidCenter", FactionId.Liquid, ShipType.Hauler, "NpcLiquid");
        SpawnFleet(ws, markers, "NpcGasCenter", FactionId.Gas, ShipType.ContainerFreighter, "NpcGas");

        // ── станция Жидкости (второй станции в мире; Q6 — «командир» станции) ──
        SpawnStationAt(ws, markers, "NpcStation", FactionId.Liquid, "NpcFactionStation");

        // ── полигон «Атаковали корабль»: 3 мишени с родом Жидкости (Q4) ──
        SpawnRange(ws, markers, "NpcTestArena", FactionId.Liquid);

        _spawned = true;
    }

    /// <summary>Тройка кораблей вокруг маркера (радиус 30 м, 120°).</summary>
    private void SpawnFleet(WorldSpawner ws, Node markers, string markerName,
                            FactionId faction, ShipType type, string namePrefix)
    {
        var center = markers.GetNodeOrNull<Node3D>(markerName);
        if (center == null)
        {
            GD.PushWarning($"FactionsTestRig: нет маркера {markerName}");
            return;
        }
        float[] radii = { 30f, 30f, 30f }; // все на окружности R = 30 м, 120°
        float[] angles = { 0f, 2.094f, 4.189f }; // 0°, 120°, 240°
        for (int i = 0; i < radii.Length; i++)
        {
            float r = radii[i];
            float a = angles[i];
            var pos = center.GlobalPosition + new Vector3(
                r * System.MathF.Cos(a), 0f, r * System.MathF.Sin(a));
            var ship = ws.SpawnShipFromScene(pos, $"{namePrefix}{i + 1}", type, faction);
            if (ship != null)
            {
                ship.Name = $"{namePrefix}{i + 1}";
                GD.Print($"[rig] {ship.Name} faction={faction} type={type} pos={pos}");
            }
            else
                GD.PushError($"[rig] НЕ заспавнился {namePrefix}{i + 1} ({faction}/{type})");
        }
    }

    private void SpawnStationAt(WorldSpawner ws, Node markers, string markerName,
                                FactionId faction, string name)
    {
        var marker = markers.GetNodeOrNull<Node3D>(markerName);
        if (marker == null)
        {
            GD.PushWarning($"FactionsTestRig: нет маркера {markerName}");
            return;
        }
        var station = ws.SpawnStation(marker.GlobalPosition, faction);
        if (station != null)
        {
            station.Name = name;
            GD.Print($"[rig] {name} faction={faction}");
        }
        else
            GD.PushError($"[rig] НЕ заспавнилась станция {name}");
    }

    /// <summary>Полигон «Атаковали корабль»: 3 мишени с родом Жидкости (Q4).</summary>
    private void SpawnRange(WorldSpawner ws, Node markers, string markerName, FactionId faction)
    {
        var center = markers.GetNodeOrNull<Node3D>(markerName);
        if (center == null)
        {
            GD.PushWarning($"FactionsTestRig: нет маркера {markerName}");
            return;
        }
        var basePos = center.GlobalPosition;
        for (int i = 0; i < 3; i++)
        {
            var pos = basePos + new Vector3(12f * i, 0, 0);
            var t = ws.SpawnTarget(pos, faction);
            if (t != null)
            {
                t.Name = $"{markerName}_{i + 1}";
                GD.Print($"[rig] {t.Name} faction={faction}");
            }
            else
                GD.PushError($"[rig] НЕ заспавнилась мишень {markerName}_{i + 1}");
        }
    }
}