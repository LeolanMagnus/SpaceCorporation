using Godot;

namespace SpaceCorporation.Tests;

/// <summary>Вспомогательный зонд (не стенд приёмки): печатает дерево импорта
/// `assets/models/courier.glb` — имена, тип и локальные позиции узлов, чтобы
/// сверить метки Blender-сборки (Seat/AirlockL/AirlockR) с тем, что видит
/// рантайм.</summary>
public partial class GlbProbeTest : Node
{
    public override void _Ready()
    {
        var sc = GD.Load<PackedScene>("res://assets/models/courier.glb");
        var inst = sc.Instantiate();
        GD.Print($"[PROBE] root={inst.GetName()} type={inst.GetType().Name}");
        Dump(inst, 1);
        GetTree().Quit(0);
    }

    private void Dump(Node n, int depth)
    {
        foreach (Node c in n.GetChildren())
        {
            string pos = c is Node3D c3 ? c3.Position.ToString() : "";
            GD.Print($"[PROBE] {new string(' ', depth * 2)}{c.GetName()}" +
                     $" type={c.GetType().Name} pos={pos}");
            Dump(c, depth + 1);
        }
    }
}
