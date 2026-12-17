using Godot;

namespace SpaceCorporation;

/// <summary>
/// Автозагрузка звука: фоновый космический эмбиент + пул 3D-проигрывателей для
/// одноразовых эффектов (выстрел, попадание). Звук — только «картинка»: игровая
/// логика его не читает, поэтому сеть и автотесты к нему не чувствительны
/// (docs/audio-plan.md). В headless аудио-драйвер может отсутствовать — вызовы
/// `Play()` на отсутствующем устройстве не роняют код (Godot сам их глотает),
/// а `GetStream` возвращает null, если файл не импортирован: каждый вызов
/// защищён проверкой.
///
/// Шины (default_bus_layout.tres): Master ← {SFX, Engines, Ambient}.
/// </summary>
public partial class AudioManager : Node
{
    public static AudioManager Instance { get; private set; }

    // ── Общие потоки (загружаются один раз, реюзает и ShipAudio) ──────────
    public AudioStream Ambient { get; private set; }
    public AudioStream Shot { get; private set; }
    public AudioStream ImpactHull { get; private set; }
    public AudioStream ImpactShield { get; private set; }
    public AudioStream EngineLoop { get; private set; }
    public AudioStream RcsLoop { get; private set; }

    private const string Dir = "res://assets/audio/";
    private const float OffDb = -80.0f;   // «тишина» для фейд-ина эмбиента

    // ── Фоновый эмбиент (один неновозиционный поток на всё приложение) ─────
    private AudioStreamPlayer _ambientPlayer;

    /// <summary>Громкость именно плеера эмбиента (шина Ambient — отдельная ручка
    /// в настройках). Сохраняется в user://settings.cfg секция audio, ключ
    /// «ambient-player» — см. SettingsMenu.ApplySavedVolumes.</summary>
    public float AmbientPlayerVolumeDb { get; set; } = -2.0f;

    /// <summary>Применить текущую AmbientPlayerVolumeDb к плееру (после записи
    /// из меню на лету).</summary>
    public void SaveAmbientSettings()
    {
        if (_ambientPlayer != null)
            _ambientPlayer.VolumeDb = AmbientPlayerVolumeDb;
    }

    // ── Пул 3D-проигрывателей одноразовых SFX ──────────────────────────────
    private const int PoolSize = 8;
    /// <summary>3D-корень пула SFX. AudioStreamPlayer3D обязан стоять в
    /// иерархии Node3D, иначе его Transform3D ни к чему не привязан и позиция
    /// источника (GlobalPosition в PlaySfx) не работает: весь пул звучал бы из
    /// одной точки вне микса и не аттенюировался от камеры. Автозагрузка —
    /// обычный Node, поэтому для плееров нужен отдельный Node3D-родитель.</summary>
    private Node3D _sfxRoot = null!;
    private readonly AudioStreamPlayer3D[] _pool = new AudioStreamPlayer3D[PoolSize];
    private int _poolCursor;

    public override void _EnterTree()
    {
        // Единственный экземпляр (autoload) — перестраховка от двойного входа.
        if (Instance != null && Instance != this)
            return;
        Instance = this;
    }

    public override void _Ready()
    {
        // Имена файлов соответствуют смыслу (переименованы по требованию):
        // ambient_space.wav — низкий гул 55/82.5/110 Гц, фоновый эмбиент
        // приложения; engine_loop.wav — гул 48 Гц + шум 200–900 Гц, петля
        // тяги корабельного двигателя (ShipAudio.MainEngineLoop,
        // сцена ShipAudio.tscn ссылается на него напрямую).
        Ambient = LoadStream("ambient_space.wav", loop: true);
        Shot = LoadStream("shot.wav");
        ImpactHull = LoadStream("impact_hull.wav");
        ImpactShield = LoadStream("impact_shield.wav");
        EngineLoop = LoadStream("engine_loop.wav", loop: true);
        RcsLoop = LoadStream("rcs_loop.wav", loop: true);

        _ambientPlayer = new AudioStreamPlayer { Bus = "Ambient", VolumeDb = AmbientPlayerVolumeDb };
        AddChild(_ambientPlayer);
        if (Ambient != null)
        {
            _ambientPlayer.Stream = Ambient;
            // ВАЖНО (баг «щелчок при старте эмбиента»): Play() в _Ready рвётся
            // до готовности микшера — первый буфер уходит в Device со старым
            // состоянием и даёт щелчок. Стартуем с −80 дБ и плавно открываем.
            StartAmbientSmooth();
        }

        // ВАЖНО (баг «не слышно выстрелов»): пул создавался детьми самой
        // автозагрузки — ОБЫЧНОГО Node. AudioStreamPlayer3D вне иерархии Node3D
        // не привязывает Transform3D ни к одному родительскому трансформу:
        // GlobalPosition (куда PlaySfx пишет точку события) не действует, и
        // весь пул звучал из одной точки вне микса — SFX выстрелов тонул в
        // эмбиенте и не локализовывался. Правильный родитель 3D-плеера —
        // Node3D: заводим SfxRoot (Node3D в корне сцены), плееры — его дети,
        // тогда GlobalPosition = мировая точка события и 3D-аттенюация от
        // активной камеры работает как задумано.
        _sfxRoot = new Node3D { Name = "SfxRoot" };
        AddChild(_sfxRoot);
        for (int i = 0; i < PoolSize; i++)
        {
            _pool[i] = new AudioStreamPlayer3D
            {
                Bus = "SFX",
                // Затухание по расстоянию: слышно в разумном радиусе боя,
                // дальние перестрелки не забивают микс.
                MaxDistance = 220.0f,
                AttenuationModel = AudioStreamPlayer3D.AttenuationModelEnum.InverseDistance,
                MaxDb = -4.0f,
            };
            _sfxRoot.AddChild(_pool[i]);
        }

        RegisterDebugButtons();
    }

    private static AudioStream LoadStream(string file, bool loop = false)
    {
        // ResourceLoader.Exists — чтобы в headless/без импорта не спамить ошибкой.
        if (!ResourceLoader.Exists(Dir + file))
        {
            GD.PushWarning($"AudioManager: нет аудиоресурса {Dir + file}.");
            return null;
        }
        var s = GD.Load<AudioStream>(Dir + file);
        // Петли (эмбиент/двигатели) зацикливаем на всю длину прямо в ресурсе:
        // дорожки генерируются бесшовными, поэтому forward-loop по всему буферу
        // звучит непрерывно.
        //
        // Делаем это через строковые Set/Get (имена свойств WAV в движке:
        // loop_mode/loop_begin/loop_end/channels/data), а НЕ через тип
        // AudioStreamWAV: в этой Godot.NET-сборке C#-класс AudioStreamWAV
        // не сгенерирован (только TypeRef в metadata), поэтому обратиться к
        // нему как к типу нельзя. Set/Go идут через Variant-систему и работают
        // на базовом Resource. loop_mode: 0=None, 1=Forward (зациклить вперёд).
        if (loop && (long)s.Get("loop_mode").AsInt64() != 1)
        {
            int channels = Mathf.Max(1, (int)s.Get("channels").AsInt64());
            // Генератор tools/gen_audio.py пишет только 16-битный PCM → 2 байта/сэмпл.
            int frames = s.Get("data").AsByteArray().Length / (2 * channels);
            s.Set("loop_mode", 1);
            s.Set("loop_begin", 0);
            s.Set("loop_end", frames);
        }
        return s;
    }

    // ───────────────────────────── API ─────────────────────────────

    /// <summary>Одноразовый 3D-эффект в мировой точке. Игнорируется, если поток
    /// null (нет ресурса) — безопасно в headless.</summary>
    public void PlaySfx(AudioStream stream, Vector3 at, float volumeDb = 0.0f, float pitchJitter = 0.06f)
    {
        if (stream == null)
            return;
        var p = NextFreePlayer();
        p.Stream = stream;
        p.GlobalPosition = at;
        p.VolumeDb = volumeDb;
        if (pitchJitter > 0f)
            p.PitchScale = 1.0f + (float)GD.RandRange(-pitchJitter, pitchJitter);
        p.Play();
    }

    /// <summary>Круговой поиск свободного проигрывателя (или самый старый).</summary>
    private AudioStreamPlayer3D NextFreePlayer()
    {
        for (int i = 0; i < PoolSize; i++)
        {
            int idx = (_poolCursor + i) % PoolSize;
            if (!_pool[idx].Playing)
            {
                _poolCursor = (idx + 1) % PoolSize;
                return _pool[idx];
            }
        }
        var fallback = _pool[_poolCursor];
        _poolCursor = (_poolCursor + 1) % PoolSize;
        fallback.Stop();
        return fallback;
    }

    // ───────────────────────── Эмбиент: вкл/выкл ─────────────────────────

    public bool AmbientPlaying => _ambientPlayer != null && _ambientPlayer.Playing;

    // ─────────────────────────────────────────────────────────────────────
    // Отложенный старт эмбиента с фейд-ином (баг «щелчок при старте»):
    // Play() в _Ready рвётся до готовности микшера → стартуем на 2-м кадре
    // с громкостью −80 дБ и плавно открываем до целевой за ~0.5 с.
    private void StartAmbientSmooth()
    {
        if (_ambientPlayer == null || Ambient == null)
            return;
        _ambientPlayer.Play();
        _ambientPending = true;
        _ambientPlayer.VolumeDb = OffDb;
    }

    private bool _ambientPending;

    public override void _Process(double delta)
    {
        if (!_ambientPending || _ambientPlayer == null)
            return;
        // Плавное открытие: −80 → целевая (AmbientPlayerVolumeDb) за ~0.5 с.
        const float rampPerSec = 160.0f; // 80 дБ / 0.5 с
        float target = AmbientPlayerVolumeDb;
        _ambientPlayer.VolumeDb = Mathf.MoveToward(_ambientPlayer.VolumeDb,
            target, rampPerSec * (float)delta);
        if (_ambientPlayer.VolumeDb >= target)
            _ambientPending = false;
    }

    // ─────────────────────────────────────────────────────────────────────

    public void ToggleAmbient()
    {
        if (_ambientPlayer == null || Ambient == null)
            return;
        if (_ambientPlayer.Playing)
            _ambientPlayer.Stop();
        else
            _ambientPlayer.Play();
    }

    // ───────────────────────── Дебаг-кнопки (проверка на слух) ────────────

    private void RegisterDebugButtons()
    {
        DebugInfoBus.RegisterDebugButton("Toggle Ambient", ToggleAmbient);
        DebugInfoBus.RegisterDebugButton("Test Shot", () =>
            PlaySfx(Shot, ActiveListenerPos(), 0.0f));
        DebugInfoBus.RegisterDebugButton("Test Impact", () =>
            PlaySfx(ImpactHull, ActiveListenerPos(), 0.0f));
    }

    /// <summary>Позиция активного слушателя (активной 3D-камеры) — чтобы дебаг
    /// «Test Shot/Impact» был слышен, даже если рядом нет корабля.</summary>
    private Vector3 ActiveListenerPos()
    {
        var vp = GetViewport();
        var cam = vp?.GetCamera3D();
        // AudioManager — обычный Node (нет своей 3D-позиции), поэтому фолбэк —
        // старт: звук сыграет прямо у слушателя (макс. громкость на MaxDb).
        return cam != null ? cam.GlobalPosition : Vector3.Zero;
    }
}
