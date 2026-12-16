using System;
using Godot;

namespace SpaceCorporation;

/// <summary>
/// F2.4 (план «обитаемые палубы», фаза 2): HUD-контекст местоположения.
/// Строка источника «DeckCtx» в DebugInfoBus (тот же образец, что «Suit»,
/// п.11/п.32): CABIN — внутри габарита палубы своего/пристыкованного
/// корабля, HULL — снаружи на обшивке в ботинках, STATION — на палубе
/// станции, плюс пометка «внутри захваченного корабля», если палубу
/// засосало в пузырь другого корабля (Net.CaptureParentNetId владельца).
///
/// Чисто косметический слой: никаких игровых решений от него не зависит.
/// Источник — публичный метод DeckContextText() (как SuitInfoText):
/// стендовый тест сверяет его строки напрямую (план F2.4: «DebugInfoBus-тест
/// образца п.11»).
///
/// Геометрия габаритов: вся логика — в `DeckCabin` (scripts/entities/
/// DeckCabin.cs): у код-каюты каталожных типов габарит кладёт генератор
/// (meta `GenCabinCenter`/`GenCabinHalf`), у курьера он ВЫВОДИТСЯ из тонких
/// палубных тел слоя Deck в сцене — метрика `scenes/ships/Ship.tscn` остаётся
/// единственным местом, где её правят.
/// </summary>
public partial class Player
{
    public const string DeckContextSourceKey = "DeckCtx";

    private Func<string>? _deckCtxSource;

    private string DeckContextTextSafe() =>
        GodotObject.IsInstanceValid(this) ? DeckContextText() : string.Empty;

    /// <summary>Строка HUD-контекста. Формат стабильный, тест сверяет
    /// подстроки: `loc=` + одна из CABIN/HULL/STATION/NONE (в кресле —
    /// CABIN), суффикс ` captured` у CABIN, если носитель захвачен.</summary>
    public string DeckContextText()
    {
        // Снаружи и не в ботинках — контекста нет (свободный EVA в космосе).
        if (_mode != EvaMode.Boots && _bootsBody == null)
            return "deck: loc=NONE";

        // Опора ботинок / носитель в кресле.
        Node3D? support = _mode == EvaMode.Seat
            ? (AttachedTo != null && GodotObject.IsInstanceValid(AttachedTo)
                ? FindShipAncestor(AttachedTo) : null)
            : _bootsBody;
        if (support == null || !GodotObject.IsInstanceValid(support))
            return "deck: loc=NONE";

        // Станция: палуба станции — её тела на слое Station (BootsMask),
        // вверх по дереву ищем StaticBody3D со станционным слоем.
        if (support is StaticBody3D sb
            && (sb.CollisionLayer & CollisionLayers.Station) != 0u)
            return "deck: loc=STATION";

        Ship? ship = BootsCarrierShip();
        if (ship == null)
            ship = FindShipAncestor(support);
        if (ship == null)
            return "deck: loc=NONE";

        Vector3 local = ship.ToLocal(GlobalPosition);
        bool cabin = DeckCabin.IsInside(ship, local);
        if (!cabin)
            return _mode == EvaMode.Boots ? "deck: loc=HULL" : "deck: loc=NONE";

        // CABIN: захваченный носитель — пометка. effective-родитель как в
        // Ship.CaptureParentEffective: у авторитета истинное поле, у клиента
        // реплика Net.CaptureParentNetId (тот же источник, что HUD шага 8).
        int parentId = ship.CaptureParentNetId != 0
            ? ship.CaptureParentNetId : (ship.Net?.CaptureParentNetId ?? 0);
        string cap = parentId != 0 ? " captured" : "";
        return $"deck: loc=CABIN{cap}";
    }
}
