using Godot;
using SpaceCorporation;

/// <summary>
/// Живая проверка «был ли слышен ввод WASD» для звука РСУ (баг-репорт).
/// Запускается в ОБЫЧНОМ (не headless) режиме, поэтому аудио-движок реален.
///
/// Сценарий: ждём Main → Player пристёгивается к креслу корабля → печатаем
/// состояния (IsLocalPilot, маска, IsActionPressed, громкость петель) → жмём
/// `thrust_l`/`thrust_r` программно (Input.ParseInputEvent) и следим,
/// отреагировал ли ShipAudio (LastStepFrame.Mask, volume_db петель).
///
/// Брейкпоинты (отладка в редакторе):
///   • ShipAudio.cs UpdateEngines — точка решения rcsOn/mainOn;
///   • ShipAudio.cs RampLoop — где громкость ползёт к цели;
///   • Ship.cs CacheFrameMask — где кадр попадает в LastStepFrame.
///
/// Управление: Esc — снять FocusMode (иначе программные события не дойдут).
/// </summary>
public partial class ProbeRcsWasd : Node
{
    private Ship? _ship;
    private Player? _player;
    private Node3D? _audio;
    private int _frame;
    private bool _attached;
    private string? _held;

    public override void _Ready()
    {
        GD.Print("ProbeRcsWasd: жду Main… (отладка: брейкпоинты — ShipAudio.UpdateEngines/RampLoop, Ship.CacheFrameMask)");
        // При запускеProbe-сценой main scene не грузится — грузим сами, как это
        // делает ProbeRcsAudio (отложенно: add_child из _Ready запрещён).
        CallDeferred(nameof(LoadMain));
    }

    private void LoadMain()
    {
        if (GetTree().Root.GetNodeOrNull<Node>("Main") != null) return;
        var main = GD.Load<PackedScene>("res://scenes/main/Main.tscn").Instantiate<Node>();
        GetTree().Root.AddChild(main);
    }

    public override void _Process(double delta)
    {
        if (_ship == null)
        {
            var main = GetTree().Root.GetNodeOrNull<Node>("Main");
            if (main == null) return;
            _ship = main.FindChild("Ship", true, false) as Ship;
            _player = main.FindChild("Player", true, false) as Player;
            _audio = _ship?.FindChild("ShipAudio", true, false) as Node3D;
            GD.Print($"ProbeRcsWasd: ship={_ship?.Name} player={_player?.Name} audio={_audio?.GetName()}");
            return;
        }

        if (!_attached && _player != null)
        {
            _attached = _player.AttachToDefaultPoint();
            GD.Print($"ProbeRcsWasd: AttachToDefaultPoint = {_attached}");
            if (_attached)
            {
                // Симулируем «взгляд вперёд»: игрок смотрит на корабль, чтобы
                // позиционный look-канал не крутил нос и не глушил ввод.
                _player.LookAt(_ship.GlobalPosition, Vector3.Up);
                GD.Print($"ProbeRcsWasd: ship.IsLocalPilot={_ship.IsLocalPilot} " +
                         $"ship.ShipType={_ship.ShipType}");
            }
        }

        // Каждые 120 кадров ждём УДЕРЖАННУЮ тягу 30 кадров (как реальный игрок),
        // потом отпускаем; смотрим реакцию LastStep.Mask и громкости петель.
        // ВАЖНО: у каждой фазы своя проверка — раньше одна ветка флага глотала
        // и press, и release (залипание), и Wasd не доходил до маски.
        _frame++;
        if (_frame >= 60 && _frame < 360)
        {
            if (_held == null)
            {
                _held = (_frame / 60) % 2 == 1 ? "thrust_l" : "thrust_r";
                Input.ParseInputEvent(new InputEventAction { Action = _held, Pressed = true });
                GD.Print($"ProbeRcsWasd: -> {_held} pressed (IsActionPressed={Input.IsActionPressed(_held)})");
            }
            else if (_frame % 30 == 0)
            {
                GD.Print($"ProbeRcsWasd: {_held} held {Input.IsActionPressed(_held)}, " +
                         $"LastStep.Mask={_ship?.LastStepFrame.Mask:X}");
                Input.ParseInputEvent(new InputEventAction { Action = _held, Pressed = false });
                GD.Print($"ProbeRcsWasd: <- {_held} released (IsActionPressed={Input.IsActionPressed(_held)})");
                _held = null;
            }
        }
        if (_frame % 30 == 0 && _ship != null && _audio != null)
        {
            GD.Print($"ProbeRcsWasd t={_frame}: LastStep.Mask={_ship.LastStepFrame.Mask:X} " +
                     $"AppliedMask={_ship.Net?.AppliedMask ?? 0:X} " +
                     $"vel={_ship.LinearVelocity.Length():F1} " +
                     $"mainDb={DbOf(_audio, "MainEngineLoop"):F1} rcsDb={DbOf(_audio, "RcsLoop"):F1}");
        }
        if (_frame > 600)
        {
            GD.Print("ProbeRcsWasd: окно проверки закрыто (600 кадров).");
        }
    }

    private static float DbOf(Node3D audio, string playerName)
    {
        var p = audio.GetNodeOrNull<AudioStreamPlayer3D>(playerName);
        return p != null ? p.VolumeDb : float.NaN;
    }
}