using Godot;

namespace SpaceCorporation.Tests;

/// <summary>Минимальная проба «Godot вообще стартует»: печатает и выходит.</summary>
public partial class PingTest : Node
{
    public override void _Ready()
    {
        GD.Print("[PING] ready");
        GetTree().Quit();
    }
}
