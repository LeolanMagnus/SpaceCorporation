using Godot;

namespace SpaceCorporation.Tests;

/// <summary>Зонд парсера .tscn: грузит сцену и печатает всё её дерево
/// (имя/тип/трансформа/NetId), чтобы видеть, что именно проглатывает
/// парсер сцен. Сцена — аргументом командной строки после `--`, по
/// умолчанию рабочий `scenes/ships/Ship.tscn`.</summary>
public partial class SceneProbeTest : Node
{
    public override void _Ready()
    {
        string path = "res://scenes/ships/Ship.tscn";
        string[] args = OS.GetCmdlineUserArgs();
        if (args.Length > 0)
            path = args[0];
        GD.Print($"[SPROBE] load {path}");
        var inst = GD.Load<PackedScene>(path).Instantiate();
        Dump(inst);
        GetTree().Quit(0);
    }

    private void Dump(Node n)
    {
        foreach (Node c in n.GetChildren())
        {
            string extra = c is Node3D c3 ? $" xform={c3.Transform}" : "";
            if (c.HasMeta("NetId"))
                extra += $" NetId={c.GetMeta("NetId")}";
            GD.Print($"[SPROBE] {c.GetPath()} type={c.GetType().Name}{extra}");
            Dump(c);
        }
    }
}
