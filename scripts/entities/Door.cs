using Godot;

namespace SpaceCorporation;

/// <summary>Полотно двери шлюза: `StaticBody3D` на слое `Deck` (256) — закрытая
/// дверь перекрывает проём коллизией, открытая коллизию теряет. Сдвиг дочернего
/// Mesh «Mesh» вбок при открытии — визуальный намёк, что проём свободен (в живом
/// коде — анимация). Коллизия гасится вместе с открытием: иначе «открытая» дверь
/// остаётся невидимой стеной (стенд AirlockTest: капсула упиралась в створ
/// открытой наружной двери ровно на границе slab 2.65).</summary>
public partial class Door : StaticBody3D
{
    [Export] public Vector3 SlideDir { get; set; } = Vector3.Right;
    /// <summary>Ход полотна в метрах (0 = сдвига нет, только коллизия).</summary>
    [Export] public float SlideDistance { get; set; } = 0.75f;
    /// <summary>Длительность сдвига полотна в секундах (0 = мгновенно).</summary>
    [Export] public float SlideDuration { get; set; } = 0.35f;

    private Tween? _tween;
    private bool _open;

    public void SetSlideOpen(bool open)
    {
        _open = open;
        _tween?.Kill();

        var mesh = GetNodeOrNull<MeshInstance3D>("Mesh");
        var shape = GetNodeOrNull<CollisionShape3D>("Shape");
        Vector3 target = open ? SlideDir.Normalized() * SlideDistance : Vector3.Zero;

        if (SlideDuration <= 0f || mesh == null)
        {
            if (mesh != null) mesh.Position = target;
            if (shape != null) shape.Disabled = open;
            return;
        }

        // Коллизия гасится в начале раскрытия и включается в конце закрытия:
        // «открытая» дверь не остаётся невидимой стеной (AirlockTest).
        if (shape != null)
            shape.Disabled = open;

        // Сдвиг полотна: от текущего положения к целевому за SlideDuration.
        _tween = CreateTween();
        _tween.TweenProperty(mesh, "position", target, SlideDuration)
            .SetTrans(Tween.TransitionType.Sine)
            .SetEase(Tween.EaseType.InOut);
    }
}
