using Godot;
using SpaceCorporation;

/// <summary>
///一次性诊断: слышимость RCS-петли (баг «нет звука РСУ»).
/// Спавнит курьера, гонит кадры ввода (тяга A / момент Q / мышь) и печатает
/// состояние плееров ShipAudio и шины «Rcs». Запуск:
///   godot --headless res://tests/probes/ProbeRcsAudio.tscn
/// </summary>
public partial class ProbeRcsAudio : Node
{
    private Ship _ship;
    private Node _audio;
    private int _t;

    public override void _Ready()
    {
        // AddChild из _Ready запрещён («Parent node is busy setting up children») —
        // грузим сцену отложенно.
        CallDeferred(nameof(LoadMain));
    }

    private void LoadMain()
    {
        var main = GD.Load<PackedScene>("res://scenes/main/Main.tscn").Instantiate<Node>();
        GetTree().Root.AddChild(main);
        CallDeferred(nameof(StartProbe));
    }

    private void StartProbe()
    {
        _ship = GetTree().Root.FindChild("Ship", true, false) as Ship;
        if (_ship == null)
        {
            foreach (var n in GetTree().Root.GetChildren())
                GD.PrintErr("root child: ", n.Name);
            GD.PushError("ProbeRcsAudio: корабль не найден");
            return;
        }
        _audio = _ship.GetNodeOrNull("ShipAudio") ?? FindAudio(_ship);
        GD.Print($"ProbeRcsAudio: ship={_ship.Name} type={_ship.ShipType} " +
                 $"audio={_audio?.GetName()} busCount={AudioServer.BusCount}");
        for (int i = 0; i < AudioServer.BusCount; i++)
            GD.Print($"  bus {i}: {AudioServer.GetBusName(i)} effects={AudioServer.GetBusEffectCount(i)}");
    }

    private static Node FindAudio(Node n)
    {
        foreach (var c in n.GetChildren())
        {
            if (c.GetType().Name == "ShipAudio") return c;
            var r = FindAudio(c);
            if (r != null) return r;
        }
        return null;
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_ship == null || _audio == null) return;
        _t++;
        if (_t < 30) return; // даём сцене устояться

        // Кадры ввода: 1-я эпоха — ThrustL (A), 2-я — TorqueRollLeft (Q),
        // 3-я — только мышь (look), 4-я — тишина.
        uint mask = 0;
        float look = 0f;
        int phase = ((_t - 30) / 60) % 4;
        if (phase == 0) mask = InputMask.ThrustL;
        else if (phase == 1) mask = InputMask.TorqueRollLeft;
        else if (phase == 2) look = 0.01f;
        if (mask != 0)
            _ship.TestSetInputForTest(InputFrame.FromMask((uint)_t, mask, 0f, 0f));
        else if (look > 0f)
            _ship.TestAddLookDelta(new Vector2(look * 4000f, 0f));
        // Тестовый шов переводит корабль в manual-steps — физшаг (а с ним и
        // CacheFrameMask → LastStepFrame) больше не происходит сами.
        _ship.TestStepForTest();

        if (_t % 15 == 0)
        {
            var frame = _ship.TestCollectInputFrame();
            bool localPilot = _ship.IsLocalPilot;
            GD.Print($"t={_t} phase={phase} mask={mask:X} look={look:F3} " +
                     $"frame.Mask={frame.Mask:X} lookFrame=({frame.LookYaw:F4},{frame.LookPitch:F4}) " +
                     $"LastStep.Mask={_ship.LastStepFrame.Mask:X} " +
                     $"LastStep.Look=({_ship.LastStepFrame.LookYaw:F4},{_ship.LastStepFrame.LookPitch:F4}) " +
                     $"IsLocalPilot={localPilot} HasAuth={_ship.HasAuthority}");
            DumpPlayer(_audio, "_mainLoop");
            DumpPlayer(_audio, "_rcsLoop");
            int rcs = AudioServer.GetBusIndex("Rcs");
            if (rcs >= 0 && AudioServer.GetBusEffect(rcs, 0) is AudioEffectPanner p)
                GD.Print($"  Rcs bus pan={p.Pan:F2}");
        }
        if (_t > 300)
        {
            GD.Print("ProbeRcsAudio: done");
            GetTree().Quit();
        }
    }

    private static void DumpPlayer(Node audio, string fieldName)
    {
        var f = audio.GetType().GetField(fieldName,
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        if (f?.GetValue(audio) is AudioStreamPlayer3D p)
            GD.Print($"  {fieldName}: playing={p.Playing} bus={AudioServer.GetBusName(AudioServer.GetBusIndex(p.Bus))} " +
                     $"vol={p.VolumeDb:F1} stream={(p.Stream != null ? "ok" : "NULL")} " +
                     $"attenuation={(p.Get("attenuation") as Variant?)?.AsSingle().ToString() ?? "?"} " +
                     $"panStrength={p.PanningStrength} pos={p.GlobalPosition}");
        else
            GD.Print($"  {fieldName}: <нет поля/плеера>");
    }
}