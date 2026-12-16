using Godot;

namespace SpaceCorporation.Tests;

/// <summary>Инструментальный стенд (не часть CI-прогона): печать реальной
/// геометрии корабельной сцены — коллизии, палуба (DeckHull), границы (CabinWalls)
/// и видимые MeshInstance3D — в осях корабля. Нужен для сверки сцены с кодом,
/// без него правки геометрии делались вслепую.</summary>
public partial class HaulerProbeTest : Node
{
    private int _f;

    public override void _PhysicsProcess(double delta)
    {
        if (++_f < 3) return;
        // PROBE_SCENE unset/пусто ⇒ дефолтная hauler-сцена (раньше пустая
        // строка уходила в GD.Load и вешала цикл ошибкой каждый кадр).
        var probeScene = OS.GetEnvironment("PROBE_SCENE");
        if (string.IsNullOrEmpty(probeScene)) probeScene = "res://scenes/ships/ShipHauler.tscn";
        var ship = ((PackedScene)GD.Load(probeScene)).Instantiate<Ship>();
        ship.Name = "ProbeShip";
        ship.Freeze = true;
        AddChild(ship);
        // Прямой шов теста: тип из PROBE_TYPE (пусто/unset ⇒ Hauler; в
        // рантайме NetState.ShipTypeValue наследник сцены НЕ несёт — его
        // ставит спавнер мира, п.1 контракта).
        var probeTypeStr = OS.GetEnvironment("PROBE_TYPE");
        if (string.IsNullOrEmpty(probeTypeStr)) probeTypeStr = "Hauler";
        ship.ShipTestSetType(System.Enum.Parse<ShipType>(probeTypeStr));
        var probeBox = ship.GetNode<CollisionShape3D>("CollisionShape3D").Shape as BoxShape3D;
        GD.Print($"[HAULER] set-type={ship.ShipType} spec-hull={(probeBox != null ? probeBox.Size.ToString() : "?")}");
        GD.Print($"[HAULER] hull collision={((BoxShape3D)ship.GetNode<CollisionShape3D>("CollisionShape3D").Shape).Size}");
        GD.Print($"[HAULER] children of ShipHull: " + string.Join(",",
            System.Linq.Enumerable.Select(ship.GetNode<Node3D>("ShipHull").GetChildren(), c => c.Name)));
        Dump(ship, ship.GetNode<Node3D>("ShipHull"), "hull", 0f);
        // Узла `Decks` в сценах кораблей больше нет (Ship.Decks.cs удалён):
        // DeckHull/CabinWalls лежат прямо в ShipHull, их печатает dump выше.
        QueueFree();
        GetTree().Quit(0);
    }

    /// <summary>GlobalPosition всех видимых Node3D/MeshInstance3D/StaticBody3D
    /// под root — в осях корабля (root сам в осях корабля, трансформы local).</summary>
    private static void Dump(Node root, Node n, string path, float depth)
    {
        string self = path;
        if (n is MeshInstance3D mi && mi.Visible && mi.Mesh is BoxMesh bm)
            GD.Print($"[HAULER] {self} MESH size={bm.Size} pos={mi.Position}");
        else if (n is CollisionShape3D cs && cs.Shape is BoxShape3D box)
            GD.Print($"[HAULER] {self} COLL size={box.Size} pos={cs.Position}");
        if (n is Node3D n3 && depth < 6)
            foreach (Node c in n.GetChildren())
                Dump(root, c, self + "/" + c.Name, depth + 1);
    }
}