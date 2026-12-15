using Godot;
using System;
using System.Collections.Generic;

namespace SpaceCorporation;

/// <summary>
/// Интерактивная панель — посредник между владельцем (шлюз, станция, терминал)
/// и игроком. Владелец навешивает логику сам: панель знает только про кнопки
/// (<c>PanelButton</c>, узлы «Button1..N»), их подписи и сигнал нажатия —
/// смысл кнопок ей неизвестен (контракт: владелец обрабатывает `ButtonPressed`).
///
/// Сценарий: игрок наводит прицел на кнопку (луч EVA, слой `ControlPanel`),
/// HUD-текста больше нет — всё состояние и действия читаются с кнопок; F
/// нажатую кнопку исполняет (через `Player`), отказ владелец показывает
/// красным на самой кнопке (`PanelButton.Refuse`).
///
/// Задел под типы объектов: владелец — любой узел с обработчиком нажатий
/// (у шлюза он один на все три панели: Button1/Button2 мапятся в двери).
/// </summary>
public partial class InteractPanel : Node3D
{
    /// <summary>Сигнал «нажата кнопка»: аргумент — имя узла кнопки («Button1»…).
    /// Подписывается владелец панели (например, `Airlock`).</summary>
    public event Action<string>? ButtonPressed;

    /// <summary>Путь к владельцу (для подписи/адреса в логах); не обязателен.</summary>
    [Export] public NodePath OwnerPath { get; set; } = new NodePath();

    /// <summary>Все кнопки панели (Button1..N в порядке обхода дерева).</summary>
    public IReadOnlyList<PanelButton> Buttons { get; private set; } =
        Array.Empty<PanelButton>();

    // Габариты сенсорной подложки: кнопки «рисуются» на ней с полями.
    private const float Pad = 0.03f;         // поле от края кнопки до рамки
    private const float Depth = 0.02f;       // толщина подложки (за кнопками)

    public override void _Ready()
    {
        var buttons = new List<PanelButton>();
        foreach (Node c in GetChildren())
            if (c is PanelButton b) buttons.Add(b);
        Buttons = buttons;

        foreach (PanelButton b in buttons)
        {
            string name = b.Name.ToString();
            b.Activated += _ => ButtonPressed?.Invoke(name);
        }

        BuildBackdrop();
    }

    /// <summary>Сенсорная подложка: тёмный светящийся экран, на котором
    /// «нарисованы» кнопки (решение ТЗ — кнопки не висят в воздухе, а
    /// рисуются на единой панели). Размер — по габаритам кнопок + поля;
    /// строится кодом в `_Ready` (образец ControlPanel.BuildVisual), коллизии
    /// не добавляет — луч по-прежнему ловят только кнопки-`PanelButton`.</summary>
    private void BuildBackdrop()
    {
        if (GetNodeOrNull<MeshInstance3D>("Backdrop") != null)
            return; // идемпотентно
        if (Buttons.Count == 0)
            return;

        // Охват всех кнопок в плоскости панели (кнопки лежат в XY, «лицом» +Z).
        Vector3 min = new(float.MaxValue, float.MaxValue, 0f);
        Vector3 max = new(float.MinValue, float.MinValue, 0f);
        foreach (PanelButton b in Buttons)
        {
            var pos = b.Position;
            min = new Vector3(Mathf.Min(min.X, pos.X - PanelButton.FaceSize.X / 2),
                              Mathf.Min(min.Y, pos.Y - PanelButton.FaceSize.Y / 2), 0f);
            max = new Vector3(Mathf.Max(max.X, pos.X + PanelButton.FaceSize.X / 2),
                              Mathf.Max(max.Y, pos.Y + PanelButton.FaceSize.Y / 2), 0f);
        }

        var size = new Vector3(max.X - min.X + Pad * 2, max.Y - min.Y + Pad * 2, Depth);
        var center = new Vector3((min.X + max.X) / 2, (min.Y + max.Y) / 2,
            -PanelButton.FaceSize.Z / 2 - Depth / 2); // за кнопками

        var mat = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.03f, 0.05f, 0.08f), // почти чёрный экран
            EmissionEnabled = true,
            Emission = new Color(0.02f, 0.05f, 0.09f),    // холодное свечение
            Roughness = 0.6f,
        };
        var mesh = new MeshInstance3D
        {
            Name = "Backdrop",
            Mesh = new BoxMesh { Size = size },
            MaterialOverride = mat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        AddChild(mesh);

        BuildFrame(size, center);
    }

    /// <summary>Diegetic-рама: металлический ободок вокруг сенсорной
    /// подложки (приподнятый «бортик» корпуса, как у физических панелей).
    /// Коллизии нет — только визуал, хит-зоны у <see cref="PanelButton"/>.</summary>
    private void BuildFrame(Vector3 padSize, Vector3 padCenter)
    {
        if (GetNodeOrNull<MeshInstance3D>("Frame") != null)
            return; // идемпотентно

        const float depth = 0.035f; // толщина ободка (торчит перед экраном)
        var rimMat = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.16f, 0.17f, 0.19f), // тёмный металл
            Metallic = 0.9f,
            Roughness = 0.45f,
        };

        var frame = new Node3D { Name = "Frame" };
        // Четыре планки ободка: сверху/снизу/слева/справа (BoxMesh на каждый).
        float w = padSize.X, h = padSize.Y;
        AddRim(frame, "RimTop", new Vector3(w + 0.03f, 0.015f, depth), new Vector3(0f, h / 2 + 0.0075f, 0f), rimMat);
        AddRim(frame, "RimBottom", new Vector3(w + 0.03f, 0.015f, depth), new Vector3(0f, -h / 2 - 0.0075f, 0f), rimMat);
        AddRim(frame, "RimLeft", new Vector3(0.015f, h + 0.03f, depth), new Vector3(-w / 2 - 0.0075f, 0f, 0f), rimMat);
        AddRim(frame, "RimRight", new Vector3(0.015f, h + 0.03f, depth), new Vector3(w / 2 + 0.0075f, 0f, 0f), rimMat);
        // Позиция: центр подложки (локальные оси панели).
        frame.Position = padCenter;
        AddChild(frame);
    }

    private static void AddRim(Node3D parent, string name, Vector3 size, Vector3 pos, Material material)
    {
        var m = new MeshInstance3D
        {
            Name = name,
            Mesh = new BoxMesh { Size = size },
            MaterialOverride = material,
            Position = pos,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        parent.AddChild(m);
    }

    /// <summary>Подпись кнопки по индексу (0 = Button1).</summary>
    public void SetButtonText(int index, string text)
    {
        if (index >= 0 && index < Buttons.Count) Buttons[index].SetText(text);
    }

    /// <summary>Доступность кнопки по индексу (0 = Button1).</summary>
    public void SetButtonAvailable(int index, bool available)
    {
        if (index >= 0 && index < Buttons.Count) Buttons[index].SetAvailable(available);
    }

    /// <summary>Найти кнопку по имени узла («Button1»…).</summary>
    public PanelButton? ButtonByName(string name)
    {
        foreach (PanelButton b in Buttons)
            if (b.Name.ToString() == name) return b;
        return null;
    }

    /// <summary>Вызывается игроком (F по кнопке): событие владельцу-обработчику.
    /// Отдельный метод вместо прямого raise — точка для логов/метрик.</summary>
    public void RaiseButtonPressed(string buttonName)
        => ButtonPressed?.Invoke(buttonName);
}