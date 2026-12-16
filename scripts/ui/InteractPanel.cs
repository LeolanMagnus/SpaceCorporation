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

        // Кнопки расставляем по центру панели сами, если владелец не задал
        // им позиции в сцене (ArrangeButtons внутри).
        ArrangeButtons();
    }

    /// <summary>Позиционирование кнопок: горизонтальный ряд по ЦЕНТРУ
    /// сценной панели (X=0), шаг FaceSize.X + 0.02. Если владелец уже
    /// расставил кнопки сам (позиции разные) — не трогаем: сцена важнее.</summary>
    private void ArrangeButtons()
    {
        bool placedByScene = false;
        for (int i = 1; i < Buttons.Count; i++)
            if (!Buttons[i].Position.IsEqualApprox(Buttons[i - 1].Position))
                placedByScene = true;
        if (placedByScene)
            return;

        const float gap = 0.02f;
        float step = PanelButton.FaceSize.X; // габарит — у класса (экспорт)
        float total = Buttons.Count * step + (Buttons.Count - 1) * gap;
        for (int i = 0; i < Buttons.Count; i++)
            Buttons[i].Position = new Vector3(-total / 2f + step / 2f + i * (step + gap), 0f, 0f);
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