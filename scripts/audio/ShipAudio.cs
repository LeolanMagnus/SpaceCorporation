using Godot;

namespace SpaceCorporation;

/// <summary>
/// Звук одного корабля: две петли двигателя (основной + манёвровые/RCS) и отыгрыш
/// попаданий по этому корпусу. Узел-потомок `Ship`, создаётся из `Ship._Ready()`
/// кодом (не через .tscn), поэтому есть у каждого спавнящегося корабля.
///
/// Звук — «картинка»: читает уже реплицируемые состояния, ничего не пишет в сеть
/// и не влияет на игровую логику/детерминизм (docs/audio-plan.md). Работает
/// одинаково в offline/авторитете/наблюдателе:
///   • тяга/RCS — по `NetState.AppliedMask` (пишет авторитет каждый шаг и
///     реплицирует: `Ship.Sync.cs`), громкость основного — по скорости корпуса;
///   • попадание — по приросту `ShipHealthState.DamageTakenCount` (реплицируется):
///     `Shield > 0` → «щит», иначе «корпус».
/// Слушатель в Godot 4 — активная `Camera3D`, отдельный AudioListener3D не нужен.
/// </summary>
public partial class ShipAudio : Node3D
{
    // Громкости (дБ). Петли держим тихими, чтобы не забивать SFX-микс.
    private const float MainEngineOnDb = -3.0f;
    private const float MainEngineMaxBoostDb = 4.0f;   // прирост по скорости
    private const float RcsOnDb = -12.0f;
    private const float OffDb = -80.0f;                // «выключено» (полная тишина)
    private const float RampDbPerSec = 30.0f;          // скорость плавного ramps

    private Ship _ship;
    private NetState _net;
    private ShipHealthState _health;

    private AudioStreamPlayer3D _mainLoop;
    private AudioStreamPlayer3D _rcsLoop;

    // Состояние для детекта попадания (счётчик урона родителя).
    private int _lastDamageCount = int.MinValue;

    public override void _Ready()
    {
        _ship = GetParent<Ship>();
        if (_ship == null)
        {
            GD.PushWarning("ShipAudio: родитель не Ship — узел звука отключён.");
            SetProcess(false);
            return;
        }
        _net = _ship.GetNodeOrNull<NetState>("NetState");
        _health = _ship.GetNodeOrNull<ShipHealthState>("ShipHealthState");

        var am = AudioManager.Instance;
        if (am == null)
        {
            // AudioManager — autoload: он обязан быть раньше кораблей. Если вдруг
            // нет (headless-сценарий без автозагрузки) — тихо выходим, не роняем.
            SetProcess(false);
            return;
        }

        _mainLoop = MakeLoopPlayer(am.EngineLoop);
        _rcsLoop = MakeLoopPlayer(am.RcsLoop);
        AddChild(_mainLoop);
        AddChild(_rcsLoop);

        // Стартуем счётчик урона с текущего значения: существующие попадания
        // на момент появления узла звука не должны «выстрелить» звуком.
        _lastDamageCount = _health?.DamageTakenCount ?? 0;
    }

    private static AudioStreamPlayer3D MakeLoopPlayer(AudioStream stream)
    {
        // Поток null (нет ресурса/импорта) — проигрыватель остаётся, но молчит;
        // `Play()` на null-потоке Godot не вызывает.
        return new AudioStreamPlayer3D
        {
            Stream = stream,
            Bus = "Engines",
            VolumeDb = OffDb,
            MaxDistance = 260.0f,
            AttenuationModel = AudioStreamPlayer3D.AttenuationModelEnum.InverseDistance,
            MaxDb = -2.0f,
        };
    }

    public override void _Process(double delta)
    {
        UpdateEngines((float)delta);
        UpdateImpact();
    }

    // ── Двигатели: основной (линейная тяга) + RCS (момент) ─────────────────
    private void UpdateEngines(float dt)
    {
        uint mask = _net?.AppliedMask ?? 0u;
        bool mainOn = (mask & InputMask.LinearBits) != 0u;
        bool rcsOn = (mask & InputMask.AngularBits) != 0u;
        bool boost = (mask & InputMask.Boost) != 0u;

        // Основной: громче на форсаже и на большей скорости корпуса (узнаваемый
        // «разгон»). Скорость читаем у тела — она есть у каждого пира (реплика).
        float mainTarget = OffDb;
        if (mainOn)
        {
            float speed = _ship.LinearVelocity.Length();
            float speedBoost = Mathf.Min(MainEngineMaxBoostDb, speed * 0.05f);
            mainTarget = MainEngineOnDb + speedBoost + (boost ? 3.0f : 0.0f);
        }
        RampLoop(_mainLoop, mainTarget, dt);

        RampLoop(_rcsLoop, rcsOn ? RcsOnDb : OffDb, dt);
    }

    /// <summary>Плавный ramps громкости без щелчков: держим петлю Play-ующейся,
    /// а громкость тянем к цели; реально глушим (`Stop`) только когда ушли в тишину.</summary>
    private static void RampLoop(AudioStreamPlayer3D p, float targetDb, float dt)
    {
        if (p == null || p.Stream == null)
            return;

        bool silentTarget = targetDb <= OffDb + 0.01f;

        if (silentTarget)
        {
            if (!p.Playing)
                return;
            p.VolumeDb = MoveToward(p.VolumeDb, OffDb, RampDbPerSec * dt);
            if (p.VolumeDb <= OffDb + 0.01f)
                p.Stop();
            return;
        }

        if (!p.Playing)
        {
            p.VolumeDb = OffDb;
            p.Play();
        }
        p.VolumeDb = MoveToward(p.VolumeDb, targetDb, RampDbPerSec * dt);
    }

    /// <summary>Локальный аналог `Mathf.MoveToward` — чтобы не зависеть от
    /// наличия метода конкретной версии Godot C#-привязки.</summary>
    private static float MoveToward(float from, float to, float maxDelta)
        => Mathf.Abs(to - from) <= maxDelta ? to : from + Mathf.Sign(to - from) * maxDelta;

    // ── Попадание: прирост счётчика урона родителя → удар по корпусу/щиту ───
    private void UpdateImpact()
    {
        if (_health == null)
            return;
        int now = _health.DamageTakenCount;
        if (now <= _lastDamageCount)
        {
            _lastDamageCount = now; // счётчик мог «перескочить» — синхронизируемся
            return;
        }
        _lastDamageCount = now;

        var am = AudioManager.Instance;
        if (am == null)
            return;
        // Звук в точке корпуса (3D): пир слышит попадания по наблюдаемому кораблю,
        // игрок — по своему. Щит звенит, корпус — глухой удар.
        var stream = _health.Shield > 0 ? am.ImpactShield : am.ImpactHull;
        am.PlaySfx(stream, GlobalPosition, volumeDb: -1.0f);
    }
}
