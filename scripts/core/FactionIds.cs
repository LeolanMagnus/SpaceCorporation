using Godot;

namespace SpaceCorporation;

/// <summary>
/// «Род» NPC-фракции (FACTIONS-plan §3, Q1): Кристалл/Жидкость/Газ. Это НОВЫЙ
/// enum — отдельное реплицируемое поле `FactionIdValue` (byte) у кораблей/
/// станций/мишеней. Существующий ролевой <see cref="Faction"/> (Player/Ally/
/// Hostile — закреплён навсегда) НЕ трогаем: игрок всегда Player, а «род»
/// меняется перебором (дебаг-кнопка «Cycle Faction»).
///
/// Значения закреплены НАВСЕГДА (байт в сети): новые роды — только в конец.
/// </summary>
public enum FactionId : byte
{
    /// <summary>Без рода: не участвует в дипломатии (декорации, TestStand).</summary>
    None = 0,
    /// <summary>Кристаллическая корпорация.</summary>
    Crystal = 1,
    /// <summary>Жидкие пароходники.</summary>
    Liquid = 2,
    /// <summary>Газовые конгломераты.</summary>
    Gas = 3,
}

/// <summary>
/// Косметика рода: цвет (модель NPC, блип радара) и имя. Не баланс — баланс
/// отношений живёт в <see cref="FactionModifierCatalog"/>.
/// </summary>
public static class FactionIdColor
{
    public static Color ColorOf(FactionId id) => id switch
    {
        FactionId.Crystal => new Color(0.85f, 0.25f, 0.45f), // кристалл — малиновый
        FactionId.Liquid => new Color(0.25f, 0.55f, 0.95f),  // жидкость — синий
        FactionId.Gas => new Color(0.35f, 0.85f, 0.45f),     // газ — зелёный
        _ => new Color(0.60f, 0.62f, 0.65f),                 // нет рода — серый
    };

    public static string NameOf(FactionId id) => id switch
    {
        FactionId.Crystal => "Кристалл",
        FactionId.Liquid => "Жидкость",
        FactionId.Gas => "Газ",
        _ => "—",
    };

    /// <summary>Все «родные» фракции (без None), фиксированный порядок
    /// (матрицы UI, перебор кнопок, спавн NPC-групп).</summary>
    public static readonly FactionId[] All = { FactionId.Crystal, FactionId.Liquid, FactionId.Gas };
}