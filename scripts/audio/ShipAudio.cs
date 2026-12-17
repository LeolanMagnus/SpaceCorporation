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
    // RCS был на −8 дБ и терялся рядом с эмбиентом/гулом двигателя (баг-репорт
    // «не слышно РСУ»): шипение 0.5–8 кГц, а мотор 48 Гц — маскировки нет,
    // просто поднимали уровень.
    private const float RcsOnDb = 2.0f;
    private const float OffDb = -80.0f;                // «выключено» (полная тишина)
    private const float RampDbPerSec = 30.0f;          // скорость плавного ramps
    private const float PanRampPerSec = 6.0f;          // скорость плавного поворота pan

    private Ship _ship;
    private NetState _net;
    private ShipHealthState _health;

    private AudioStreamPlayer3D _mainLoop;
    private AudioStreamPlayer3D _rcsLoop;
    // Панорама RCS: цель −1..1 (в локальных осях корабля), тянем плавно.
    private float _rcsPanTarget;
    private float _rcsPan;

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

        // Плееры объявлены В СЦЕНЕ (scenes/audio/ShipAudio.tscn) — поток, шина и
        // 3D-настройки видны и правятся в редакторе; код только подхватывает их
        // по именам узлов. Если сцена не подхвачена (узлы удалены/переименованы)
        // — старый путь: строим плееры кодом из ресурсов autoload.
        _mainLoop = GetNodeOrNull<AudioStreamPlayer3D>("MainEngineLoop")
                    ?? MakeLoopPlayer(am.EngineLoop);
        _rcsLoop = GetNodeOrNull<AudioStreamPlayer3D>("RcsLoop")
                   ?? MakeLoopPlayer(am.RcsLoop, bus: "Rcs");
        // Панорама RCS делается эффЕКТОМ на шине «Rcs» (PanningStrength плеера
        // выключен), а не позиционированием 3D: игрок хочет слышать сопла,
        // работающие ПРОТИВ разгона, СЗАДИ — а 3D-позиции сопел в сцене нет.
        _rcsLoop.PanningStrength = 0.0f;
        if (_mainLoop.GetParent() != this) AddChild(_mainLoop);
        if (_rcsLoop.GetParent() != this) AddChild(_rcsLoop);
        EnsureRcsBus();

        // Диагностика «тишина вместо РСУ» (баг-репорт): печатается ОДИН раз —
        // видно, что узел жив, потоки загружены и шина «Rcs» на месте.
        GD.Print($"ShipAudio: готов (шина Rcs idx={AudioServer.GetBusIndex("Rcs")}, " +
                 $"MainLoop=({_mainLoop.Name}, stream={_mainLoop.Stream != null}), " +
                 $"RcsLoop=({_rcsLoop.Name}, stream={_rcsLoop.Stream != null}))");

        // Стартуем счётчик урона с текущего значения: существующие попадания
        // на момент появления узла звука не должны «выстрелить» звуком.
        _lastDamageCount = _health?.DamageTakenCount ?? 0;
    }

    private static AudioStreamPlayer3D MakeLoopPlayer(AudioStream stream, string bus = "Engines")
    {
        // Поток null (нет ресурса/импорта) — проигрыватель остаётся, но молчит;
        // `Play()` на null-потоке Godot не вызывает.
        var p = new AudioStreamPlayer3D
        {
            Stream = stream,
            Bus = bus,
            VolumeDb = OffDb,
            MaxDistance = 260.0f,
            AttenuationModel = AudioStreamPlayer3D.AttenuationModelEnum.InverseDistance,
            MaxDb = -2.0f,
        };
        // 3D-аттенюация выключена: слушатель в КАБИНОТЕ (дистанция до источника
        // ~1 м) получал по InverseDistance −12.5 дБ ещё до наших VolumeDb —
        // петля мотора/RCS была почти не слышна (баг-репорт «тишина»). В
        // C#-биндинге 4.7 свойства `attenuation` у AudioStreamPlayer3D нет —
        // ставим через Variant-сет.
        p.Set("attenuation", 0.0);
        return p;
    }

    /// <summary>Шина «Rcs» создаётся кодом (план §2 — узел звука вне .tscn):
    /// на неё вешается единственный AudioEffectPanner, которым `UpdateEngines`
    /// крутит панораму RCS. Идемпотентно: повторный вызов ничего не добавляет.
    /// AddBus принимает ТОЛЬКО индекс, имя задаётся отдельно (SetBusName) —
    /// иначе имя не ставится и поиск по «Rcs» в GetBusIndex вернёт -1.</summary>
    private void EnsureRcsBus()
    {
        if (AudioServer.GetBusIndex("Rcs") < 0)
        {
            int idx = AudioServer.BusCount;
            AudioServer.AddBus();
            AudioServer.SetBusName(idx, "Rcs");
        }
        int bus = AudioServer.GetBusIndex("Rcs");
        if (bus >= 0 && AudioServer.GetBusEffectCount(bus) == 0)
            AudioServer.AddBusEffect(bus, new AudioEffectPanner());
    }

    public override void _Process(double delta)
    {
        // Временная диагностика «тишина»: раз в ~2 с печатаем, что _Process ЖИВОЙ
        // и что видит UpdateEngines (маска из LastStepFrame, цель, громкость).
        // Убрать, когда баг будет подтверждён/закрыт.
        _diagFrames++;
        if (_diagFrames % 60 == 1 && _ship != null && _ship.IsLocalPilot)
        {
            var f = AudioInputFrame();
            GD.Print($"ShipAudio diag: frame={_diagFrames} ship={_ship.Name} " +
                     $"mask={f.Mask:X} look=({f.LookYaw:F3},{f.LookPitch:F3}) " +
                     $"mainLoopDb={_mainLoop.VolumeDb:F1} rcsLoopDb={_rcsLoop.VolumeDb:F1} " +
                     $"mainPlaying={_mainLoop.Playing} rcsPlaying={_rcsLoop.Playing}");
        }
        UpdateEngines((float)delta);
        UpdateImpact();
    }

    private int _diagFrames;

    // ── Двигатели: основной (линейная тяга) + RCS (момент) ─────────────────

    /// <summary>Кадр ввода для звука. Свой корабль (локальный пилот) — кадр,
    /// ИНТЕГРИРОВАННЫЙ на последнем физшаге: для клиента это кадр, ушедший
    /// серверу; для оффлайн-хоста — его собственный свежий кадр клавиатуры.
    /// Сервер с внешним пилотом — последний принятый кадр пилота. Чужой корабль
    /// (не пилот, без авторитета) — реплика AppliedMask авторитета.
    ///
    /// РАНЬШЕ здесь читался `Ship.ServerInputFrame` у ВСЕХ: он заполняется
    /// только сервером с внешним пилотом, поэтому у локального пилота маска
    /// всегда была 0 и RCS молчал полностью (баг «не слышно РСУ/WASD»).
    /// Mouse-канал (LookYaw/LookPitch) входит в тот же кадр — мышь слышна
    /// вместе с клавишами момента.</summary>
    private InputFrame AudioInputFrame()
    {
        Ship? ship = _ship ?? GetParent() as Ship;
        if (ship == null)
            return default;
        if (ship.IsLocalPilot)
            return ship.LocalInput;      // кадр, поданный на ПОСЛЕДНЕМ шаге (всегда живой)
        if (ship.HasAuthority && ship.Net != null && ship.Net.ShipNetId != 0)
            return ship.ServerInputFrame; // кадр из очереди пилота (сервер)
        return InputFrame.FromMask(0, _net?.AppliedMask ?? 0u); // наблюдатель
    }

    private void UpdateEngines(float dt)
    {
        InputFrame frame = AudioInputFrame();
        uint mask = frame.Mask;
        bool mainOn = (mask & InputMask.LinearBits) != 0u;
        // Для НЕ-локального пилота (наблюдатель, хост-сервер с чужим пилотом)
        // мышиного канала в кадре нет — он не реплицируется (InputFrame.Size =
        // 16 байт: tick+mask+look). Пришпиливаем его к угловому вводу:
        // корпус реально крутится → слышны маневровые.
        bool shipTurns = _ship != null && !_ship.IsLocalPilot
                         && _ship.AngularVelocity.LengthSquared() > 1e-4f;
        // RCS слышен при ЛЮБОМ вводе пилота: стрейф/тяга (WASD/QE), повороты
        // (Z/X/C/V), мышь (look) — требование «не только при поворотах».
        bool rcsOn = (mask & (InputMask.LinearBits | InputMask.AngularBits)) != 0u
                     || frame.LookYaw != 0f || frame.LookPitch != 0f
                     || shipTurns;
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

        // RCS слышен только у курьера (малый корабль) — требование дизайна.
        rcsOn &= _ship != null && _ship.ShipType == ShipType.Courier;
        // По требованию: БЕЗ нарастания/затухания — мгновенно на максимуме
        // амплитуды (RcsOnDb) и мгновенная тишина (Stop), без ramp'ов.
        SetLoopInstant(_rcsLoop, rcsOn ? RcsOnDb : OffDb);
        // Панорама: приоритет у мыши (look-канал), иначе — стрейф (A/D).
        float panX = LookPanX(frame);
        if (panX == 0f)
            panX = AngularPanX(mask);
        SetRcsPanTarget(panX);
        RampRcsPan(dt);
    }

    /// <summary>Панорама по локальному look-каналу мыши: горизонтальная
    // компонента направления доворота (увод курсора вправо → pan вправо).
    /// Нормализация убирает частоту кадров из величины.</summary>
    private static float LookPanX(InputFrame frame)
    {
        if (frame.LookYaw == 0f && frame.LookPitch == 0f)
            return 0f;
        return Mathf.Clamp(new Vector2(frame.LookYaw, frame.LookPitch).Normalized().X, -1f, 1f);
    }

    /// <summary>Панорама по клавишам тяги: тяга ВЛЕВО (A) → сопло тяги справа,
    /// pan > 0; D → слева.</summary>
    private static float AngularPanX(uint mask)
    {
        if ((mask & InputMask.ThrustL) != 0u) return 1f;
        if ((mask & InputMask.ThrustR) != 0u) return -1f;
        return 0f;
    }

    // ── RCS: панорама «шипение идёт со стороны работающего сопла» ──────────
    // Сопло тяги стоит ПРОТИВ ускорения: жмёшь A (тяга влево) — сопло справа,
    // значит шипение слышно СПРАВА (pan > 0); D — слева. Мышь: горизонтальная
    // компонента направления доворота (увод курсора вправо → pan вправо).
    // Панорама задаётся эффЕКТОМ на шине «Rcs» (AudioEffectPanner), Directional
    // отключён: Player3D с PanningStrength=0 — см. _Ready.
    /// <summary>Цель панорамы RCS (−1..1 × panAmount). Панорама — про
    // горизонталь (A/D и мышь влево/вправо); Q/E и Space/Ctrl не дают
    // боковой составляющей, pan stays 0 — это норм.</summary>
    private void SetRcsPanTarget(float x)
    {
        const float panAmount = 0.85f;
        _rcsPanTarget = Mathf.Clamp(x, -1f, 1f) * panAmount;
    }

    private void RampRcsPan(float dt)
    {
        float maxStep = PanRampPerSec * dt;
        _rcsPan += Mathf.Clamp(_rcsPanTarget - _rcsPan, -maxStep, maxStep);
        int idx = AudioServer.GetBusIndex("Rcs");
        if (idx >= 0 && AudioServer.GetBusEffect(idx, 0) is AudioEffectPanner panner)
            panner.Pan = _rcsPan;
    }

    /// <summary>Плавный ramps громкости без щелчков: держим петлю Play-ующейся,
    /// а громкость тянем к цели; реально глушим (`Stop`) только когда ушли в тишину.</summary>
    /// <summary>Громкость БЕЗ плавности: мгновенно на цель или Stop. Нужно для
    // RCS (требование: «сразу на максимальной амплитуде, без нарастания»).</summary>
    private static void SetLoopInstant(AudioStreamPlayer3D p, float targetDb)
    {
        if (targetDb >= 0.0f - 0.5f)
        {
            p.VolumeDb = targetDb;
            if (!p.Playing)
                p.Play();
        }
        else if (p.Playing)
            p.Stop();
    }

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
