#if DEBUG
using Godot;

namespace SpaceCorporation.Tests;

/// <summary>Временная проба (E5): координаты меток-пустот courier.glb в системе
/// корабля — проверяем, что instance-базис ShipHull/CourierModel в Ship.tscn
/// даёт метки в той же метрике, что вписана в ShipTypes (Seat/Airlock).</summary>
public partial class ModelProbe : Node3D
{
    public override void _Ready()
    {
        var glb = GD.Load<PackedScene>("res://assets/models/courier.glb");

        // 1) как GLB выглядит БЕЗ базиса (чистый импорт)
        var bare = glb.Instantiate();
        AddChild(bare);
        GD.Print($"[PROBE] bare root={bare.Name} children={bare.GetChildCount()}");
        DumpTree(bare, 0);
        GD.Print($"[PROBE] bare AABB={AabbOf(bare)}");

        // 2) как метки выглядят С базисом из Ship.tscn (зеркальная подмена Y/Z)
        var holder = new Node3D { Name = "Held" };
        holder.Transform = new Transform3D(new Vector3(1, 0, 0), new Vector3(0, 0, 1),
                                           new Vector3(0, 1, 0), Vector3.Zero);
        AddChild(holder);
        var inst = glb.Instantiate();
        holder.AddChild(inst);
        GD.Print($"[PROBE] with-basis AABB={AabbOf(holder)}");
        foreach (var n in inst.FindChildren("*", "", true))
            if (n.Name == "Seat" || n.Name == "AirlockL" || n.Name == "AirlockR"
                || n.Name == "SC_Courier")
                GD.Print($"[PROBE] basis-loc {n.Name} = {holder.ToLocal(((Node3D)n).GlobalPosition)}");

        GD.Print("PROBE DONE");
        GetTree().Quit();
    }

    private static Aabb AabbOf(Node n)
    {
        var res = new Aabb();
        bool any = false;
        foreach (Node d in n.FindChildren("*", "VisualInstance3D", true))
        {
            var vi = (VisualInstance3D)d;
            Aabb a = vi.GetAabb();
            a = new Aabb(vi.GlobalTransform * a.Position, a.Size);
            if (!any) { res = a; any = true; } else { res = res.Merge(a); }
        }
        return any ? res : new Aabb();
    }

    private static void DumpTree(Node n, int depth)
    {
        string pad = new string(' ', depth * 2);
        string p = n is Node3D m3 ? m3.Position.ToString() : "-";
        GD.Print($"{pad}{n.Name} [{n.GetType().Name}] pos={p}");
        foreach (Node c in n.GetChildren()) DumpTree(c, depth + 1);
    }
}
#endif
