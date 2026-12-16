#if DEBUG
using Godot;

namespace SpaceCorporation.Tests;

/// <summary>Временная проба (F2.6/D1): где реально стоит игрок внутри корпуса
/// курьера и что встречает луч вниз. Цель — решить, мешает ли глухая плита
/// DeckHull (габарит корпуса 2.2x1.6x4.6, слой Deck) стоять на палубе, и на
/// какой высоте ложится капсула (r 0.35, h 1.7) после переноса пола на
/// y = -0.60 по метрике модели.</summary>
public partial class DeckProbe : Node3D
{
    private Ship _ship = null!;
    private Player _player = null!;
    private int _frames;

    public override void _Process(double delta)
    {
        // страховка от зависания: 10 секунд игрового времени — и выход
        if (Time.GetTicksMsec() > 10000)
        {
            GD.Print($"[PROBE] TIMEOUT at pos={_player?.GlobalPosition}");
            GetTree().Quit();
        }
    }

    public override void _Ready()
    {
        _ship = ((PackedScene)GD.Load("res://scenes/ships/Ship.tscn")).Instantiate<Ship>();
        _ship.Name = "ProbeShip";
        _ship.Freeze = true;
        _ship.FreezeMode = RigidBody3D.FreezeModeEnum.Static;
        AddChild(_ship);

        _player = ((PackedScene)GD.Load("res://scenes/player/Player.tscn")).Instantiate<Player>();
        _player.Name = "ProbePlayer";
        _player.AutoAttachOnSpawn = false;
        AddChild(_player);
        _player.AddToGroup("player");
        _player.GlobalPosition = new Vector3(0f, 0.55f, 0.55f);
        _player.Velocity = Vector3.Zero;
        _player.EvaTestSetMode(EvaMode.Jetpack);
        _player.EvaTestSetBoots(false);
        GD.Print($"[PROBE] start pos={_player.GlobalPosition}");
        DumpDecks();
    }

    public override void _PhysicsProcess(double delta)
    {
        if (++_frames == 150)
        {
            GD.Print($"[PROBE] rest pos={_player.GlobalPosition} "
                     + $"body={_player.EvaTestBootsBody()?.GetName()}");
            Ray("down-from-feet", _player.GlobalPosition + Vector3.Up * 0.5f,
                _player.GlobalPosition + Vector3.Down * 3f);
            Ray("up-from-feet", _player.GlobalPosition,
                _player.GlobalPosition + Vector3.Up * 3f);
            Ray("down-cargo", new Vector3(0f, 0.5f, -1.0f),
                new Vector3(0f, -3f, -1.0f));
            GD.Print("PROBE DONE");
            GetTree().Quit();
        }
    }

    private void Ray(string label, Vector3 from, Vector3 to)
    {
        var q = new PhysicsRayQueryParameters3D
        {
            From = from,
            To = to,
            CollideWithAreas = false,
            HitFromInside = false,
            Exclude = new Godot.Collections.Array<Rid> { _player.GetRid() },
        };
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(q);
        if (hit.Count == 0)
        {
            GD.Print($"[PROBE] {label}: no hit");
            return;
        }
        var col = hit["collider"].As<CollisionObject3D>();
        string path = col.GetPath();
        GD.Print($"[PROBE] {label}: {path} at {hit["position"]} layer={col.CollisionLayer}");
    }

    private void DumpDecks()
    {
        // Сцены кораблей больше не содержат узел `Decks` (генератор палуб
        // Ship.Decks.cs удалён): DeckHull/CabinWalls лежат прямо в ShipHull.
        var hull = _ship.GetNodeOrNull<Node3D>("ShipHull");
        if (hull == null) return;
        foreach (Node c in hull.GetChildren())
            if (c is Node3D n3d)
                GD.Print($"[PROBE] deck child {n3d.Name} pos={n3d.Position}");
        foreach (Node c in hull.FindChildren("*", "CollisionShape3D", true))
        {
            var sh = (CollisionShape3D)c;
            GD.Print($"[PROBE] shape {sh.GetPath()} global={sh.GlobalPosition} "
                     + $"size={(sh.Shape is BoxShape3D b ? b.Size.ToString() : "-")}");
        }
    }
}
#endif
