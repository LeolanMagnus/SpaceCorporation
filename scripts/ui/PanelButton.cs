using Godot;
using System;

namespace SpaceCorporation;

/// <summary>Кнопка интерактивной панели (<see cref="InteractPanel"/>):
/// физический хит (Area3D, слой `ControlPanel`), диегетический облик —
/// металлический корпус с утопленным светящимся экраном и подписью
/// Label3D; при нажатии — провал корпуса и щелчок. Смысл кнопки неизвестен
/// самой панели — поведение задаёт владелец через сигнал
/// <see cref="Activated"/> и обработку <see cref="InteractPanel.ButtonPressed"/>.</summary>
public partial class PanelButton : Area3D
{
    /// <summary>Габарит «нарисованной» кнопки на сенсорной панели (ширина,
    /// высота, глубина). Визуал — подпись текста; физический хит — эта же
    /// форма. Подложка (<see cref="InteractPanel"/>) считается по ней.</summary>
    public static readonly Vector3 FaceSize = new(0.12f, 0.19f, 0.06f);

    // Диапазон кегля подписи для авто-подгонки под ширину кнопки.
    private const int MaxLabelFont = 11;
    private const int MinLabelFont = 4;

    /// <summary>«Кнопку нажали» (F под прицелом). Аргумент — имя узла кнопки.</summary>
    public event Action<PanelButton>? Activated;

    /// <summary>Текст на кнопке (подпись Label3D; обновляется владельцем).</summary>
    [Export] public string Text { get; set; } = "";

    /// <summary>Доступность: выключенная кнопка тускнеет; нажатие показывает
    /// отказ (решение ТЗ: кнопка кликабельна и объясняет причину).</summary>
    [Export] public bool Available { get; set; } = true;

    /// <summary>Показан ли сейчас отказ (тестовый шов).</summary>
    public bool Refusing => _refuseLabel?.Visible ?? false;

    private Label3D _label = null!;
    private Label3D _refuseLabel = null!;
    private StandardMaterial3D _screenMat = null!;
    private float _refuseUntil;
    private bool _hovered;

    // Цвета сенсорного экрана (emission): наведение ярче, отказ — красный.
    private static readonly Color ScreenBase = new(0.02f, 0.10f, 0.14f);
    private static readonly Color ScreenHover = new(0.06f, 0.22f, 0.30f);
    private static readonly Color ScreenRefuse = new(0.25f, 0.03f, 0.02f);

    public override void _Ready()
    {
        CollisionLayer = CollisionLayers.ControlPanel;
        CollisionMask = 0u; // не сталкивается — только облучается (как ControlPanel)
        BuildVisual();
        BuildCollision();
    }

    /// <summary>Коллизия строится кодом (образец ControlPanel: Area3D без
    /// сценной формы луч `IntersectRay` не видит — «Monitorable» помогает
    /// только если у области ЕСТЬ shape). Габарит — как визуальный экран.</summary>
    private void BuildCollision()
    {
        if (GetNodeOrNull<CollisionShape3D>("Shape") != null)
            return; // идемпотентно
        var shape = new CollisionShape3D
        {
            Shape = new BoxShape3D { Size = FaceSize },
        };
        AddChild(shape);
    }

    /// <summary>Diegetic-облик: сенсорная «нарисованная» кнопка на единой
    /// подложке панели — светящаяся эмиссионная пластина с подписью
    /// Label3D. ВЕСЬ визуал (`Screen`, `Label`, `RefuseLabel`, их стили и
    /// материалы) живёт в сцене <c>scenes/interactables/PanelButton.tscn</c> — дизайнер
    /// правит сцену; код только переиспользует узлы и меняет состояние
    /// (текст/подсветка/отказ). Если сцена отсутствует (старый путь/тесты) —
    /// визуал строится кодом (идемпотентно, как прежде).</summary>
    private void BuildVisual()
    {
        _screenMat = GetNodeOrNull<MeshInstance3D>("Screen")?.MaterialOverride as StandardMaterial3D;
        _label = GetNodeOrNull<Label3D>("Label");
        _refuseLabel = GetNodeOrNull<Label3D>("RefuseLabel");
        if (_screenMat == null || _label == null || _refuseLabel == null)
            BuildVisualCode();
        // Текст из сцены (Export Text / Label.Text) — подгоняем кегль под
        // ширину кнопки: длинные подписи не вылезают за экран.
        if (_label != null && string.IsNullOrEmpty(_label.Text) && !string.IsNullOrEmpty(Text))
            _label.Text = Text;
        if (_label != null)
            FitLabelFont(_label, _label.Text);
        ApplyState();
    }

    /// <summary>Резервный путь без сцены (владелец собирает кнопки кодом):
    /// экран, подпись и отказ строятся так же, как в сцене. Канонический
    /// визуал — <c>scenes/interactables/PanelButton.tscn</c>.</summary>
    private void BuildVisualCode()
    {
        // Экран: эмиссионная пластина «на поверхности» подложки.
        _screenMat = new StandardMaterial3D
        {
            AlbedoColor = ScreenBase,
            EmissionEnabled = true,
            Emission = ScreenBase * 2.2f,
            Roughness = 0.2f,
        };
        var screen = new MeshInstance3D
        {
            Name = "Screen",
            Mesh = new BoxMesh { Size = new Vector3(FaceSize.X * 0.86f, FaceSize.Y * 0.8f, 0.004f) },
            MaterialOverride = _screenMat,
            Position = new Vector3(0f, 0f, FaceSize.Z * 0.1f),
        };
        AddChild(screen);

        // Подписи: 100 px ≈ 1 м в мире Label3D; 14 px — компактная подпись.
        _label = MakeLabel(14f, new Color(0.85f, 0.92f, 1f));
        _label.Position = new Vector3(0f, 0f, FaceSize.Z * 0.14f);
        AddChild(_label);

        // Отказ: красный заголовок «ОТКАЗАНО» + причина меньшим кеглем.
        _refuseLabel = MakeLabel(10f, new Color(1f, 0.25f, 0.2f));
        _refuseLabel.Position = new Vector3(0f, -0.03f, FaceSize.Z * 0.145f);
        _refuseLabel.Visible = false;
        AddChild(_refuseLabel);

        ApplyState();
    }

    private static Label3D MakeLabel(float size, Color color) => new()
    {
        Text = "",
        FontSize = (int)size,
        Modulate = color,
        // NoDepthTest = true заставлял текст рисоваться ПОВЕРХ стен шлюза
        // (просвечивание сквозь геометрию). Без него текст учитывает
        // буфер глубины: панель стоит перед стеной — видно, за стеной — нет.
        OutlineSize = 1,
        OutlineModulate = new Color(0f, 0f, 0f, 0.9f),
        DoubleSided = true, // видно и с обратной стороны
    };

    /// <summary>Подпись кнопки (владелец обновляет при смене состояния).</summary>
    public void SetText(string text)
    {
        Text = text;
        if (_label != null)
        {
            _label.Text = text;
            FitLabelFont(_label, text);
        }
    }

    /// <summary>Авто-подгонка кегля подписи под ширину кнопки. У Label3D
    /// в Godot 4 нет публичного GetTextSize, поэтому ширина строки
    /// оценивается пропорционально числу символов (кириллица/латиница —
    /// ~0.62 высоты глифа): кегль уменьшается (не ниже <see cref="MinLabelFont"/>),
    /// пока оценка не влезет в FaceSize.X с полем. Точное измерение —
    /// когдаLabel3D получит публичный API — не требуется: подписи кнопок
    /// известны и подобраны.</summary>
    private void FitLabelFont(Label3D label, string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            label.FontSize = MaxLabelFont;
            return;
        }
        // Символов в самой длинной строке (учитываем перенос Refuse'а).
        int widest = 0;
        foreach (var line in text.Split('\n'))
            if (line.Length > widest) widest = line.Length;
        int size = MaxLabelFont;
        // Оценка ширины глифа: 0.62 * FontSize (пропорция Label3D-шрифта).
        while (size > MinLabelFont && widest * 0.62f * size / 100f > FaceSize.X * 0.92f)
            size--;
        label.FontSize = Mathf.Max(size, MinLabelFont);
    }

    /// <summary>Доступность кнопки (владелец обновляет при смене состояния).</summary>
    public void SetAvailable(bool available)
    {
        Available = available;
        ApplyState();
    }

    /// <summary>Показать отказ: красный «ОТКАЗАНО» и под ним причина меньшим
    /// кеглем; виден `seconds` секунд.</summary>
    public void Refuse(string reason, float seconds = 2.5f)
    {
        if (_refuseLabel == null) return;
        _refuseLabel.Text = $"ОТКАЗАНО\n{reason}";
        FitLabelFont(_refuseLabel, _refuseLabel.Text);
        _refuseLabel.Visible = true;
        _refuseUntil = (float)Time.GetTicksMsec() / 1000f + seconds;
        ApplyState();
    }

    /// <summary>Нажатие (F под прицелом): доступно — исполнить действие
    /// владельца; недоступно — показать отказ. Возвращает true, если действие
    /// отправлено владельцу.</summary>
    public bool Press()
    {
        if (!Available)
        {
            Refuse("кнопка недоступна");
            return false;
        }
        Activated?.Invoke(this);
        return true;
    }

    public void SetHovered(bool hovered)
    {
        _hovered = hovered;
        ApplyState();
    }

    /// <summary>Ежедневный шаг (вызывает Player на EVA-шаге): гасит отказ
    /// по таймауту.</summary>
    public void TickButton()
    {
        if (_refuseLabel != null && _refuseLabel.Visible
            && (float)Time.GetTicksMsec() / 1000f >= _refuseUntil)
        {
            _refuseLabel.Visible = false;
            ApplyState();
        }
    }

    private void ApplyState()
    {
        if (_label == null) return;
        _label.Text = Text;
        // Наведённая — ярче; отказ красным — см. Refuse.
        _label.Modulate = Available
            ? (_hovered ? new Color(0.6f, 0.95f, 1f) : new Color(0.85f, 0.92f, 1f))
            : new Color(0.45f, 0.48f, 0.52f);
        // Экран: hover ярче, отказ — красный; мёртвая кнопка — тот же экран,
        // но подпись приглушена (см. выше), свечение как у обычной.
        Color screen = _refuseLabel?.Visible == true ? ScreenRefuse
            : _hovered ? ScreenHover
            : ScreenBase;
        if (_screenMat != null)
        {
            _screenMat.AlbedoColor = screen;
            _screenMat.Emission = screen * 2.2f;
        }
    }
}