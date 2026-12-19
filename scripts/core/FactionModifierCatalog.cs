using System;
using System.Collections.Generic;

namespace SpaceCorporation;

/// <summary>Тип длительности модификатора (FACTIONS-plan.md §3.3).</summary>
public enum ModifierDurationKind : byte
{
    /// <summary>Навсегда (until explicitly removed): war, alliance, ally_of_enemy.</summary>
    Permanent = 0,
    /// <summary>Срок истечения (10 мин по умолчанию; NAP — 1 час с продлением).</summary>
    Timed = 1,
    /// <summary>Накопительный: «Атаковали корабль» — каждое событие эпизода
    /// добавляет единицу стека (знач. = Value × Stack), продлевает срок.</summary>
    Incremental = 2,
}

/// <summary>
/// Статическое определение модификатора отношения — каталог по образцу
/// <c>ShipStatCatalog</c>/`WeaponTypes` (правило проекта: баланс в одной точке,
/// константы не дублируются). Значения — из ТЗ (§2 плана): Союз +100,
/// Договор о ненападении +40, Уступка +10, Требование −10, Атака корабля −1,
/// Союз с противником −40, Война −100.
/// </summary>
public sealed class ModifierDef
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    /// <summary>Вклад в opinion за одну единицу (для Incremental — за эпизод).</summary>
    public required float Value { get; init; }
    public ModifierDurationKind Kind { get; init; } = ModifierDurationKind.Permanent;
    /// <summary>Срок Timed-модификатора, сек (0 = до явного снятия).</summary>
    public double DurationSec { get; init; }
    /// <summary>Можно ли продлевать (Renew) Timed-модификатор: NAP — да.</summary>
    public bool Renewable { get; init; }
    /// <summary>Инкрементальный модификатор стекается (лимит стека не вводим — Q4).</summary>
    public bool Stacking { get; init; }

    /// <summary>Срок действия: для Permanent/Incremental — DurationSec
    /// (0 = бесконечно), для Timed — DurationSec.</summary>
    public double EffectiveDurationSec => DurationSec;
}

/// <summary>
/// Каталог модификаторов (Этап A п.1). Доступ по <see cref="Find"/> — по
/// строковому Id (реестры модификаторов сериализуются строками), по
/// <see cref="FindByIndex"/> — по индексу массива (сетевой снимок компактен:
/// байт-индекс вместо строки).
/// </summary>
public static class FactionModifierCatalog
{
    // ── константы баланса (единая точка правки, FACTIONS-plan.md §12-принцип) ──
    public const float AllianceValue = 100f;
    public const float NapValue = 40f;
    public const float ConcessionValue = 10f;
    public const float DemandValue = -10f;
    public const float RaidShipValue = -1f;
    public const float AllyOfEnemyValue = -40f;
    public const float WarValue = -100f;

    /// <summary>Окно эпизода «Атаковали корабль», сек (Q4: 20 секунд — серия
    /// попаданий в окне = один эпизод = −1).</summary>
    public const double RaidEpisodeWindowSec = 20;
    /// <summary>Срок «Атаковали корабль», сек (Q4: 10 минут, обновляется эпизодом).</summary>
    public const double RaidWindowSec = 600;
    /// <summary>Штраф за уничтожение корабля (Q4).</summary>
    public const float DestroyedShipValue = -10f;

    public static readonly ModifierDef Alliance = new()
    {
        Id = "alliance", DisplayName = "Союз", Value = AllianceValue,
        Kind = ModifierDurationKind.Permanent,
    };

    public static readonly ModifierDef Nap = new()
    {
        Id = "nap", DisplayName = "Договор о ненападении", Value = NapValue,
        Kind = ModifierDurationKind.Timed, DurationSec = 3600, Renewable = true,
    };

    public static readonly ModifierDef Concession = new()
    {
        Id = "concession", DisplayName = "Уступка", Value = ConcessionValue,
        Kind = ModifierDurationKind.Timed, DurationSec = RaidWindowSec,
    };

    public static readonly ModifierDef Demand = new()
    {
        Id = "demand", DisplayName = "Требование", Value = DemandValue,
        Kind = ModifierDurationKind.Timed, DurationSec = RaidWindowSec,
    };

    public static readonly ModifierDef RaidShip = new()
    {
        Id = "raid_ship", DisplayName = "Атаковали корабль", Value = RaidShipValue,
        Kind = ModifierDurationKind.Incremental, DurationSec = RaidWindowSec, Stacking = true,
    };

    public static readonly ModifierDef DestroyedShip = new()
    {
        Id = "destroyed_ship", DisplayName = "Уничтожен корабль", Value = DestroyedShipValue,
        Kind = ModifierDurationKind.Incremental, DurationSec = RaidWindowSec, Stacking = true,
    };

    public static readonly ModifierDef AllyOfEnemy = new()
    {
        Id = "ally_of_enemy", DisplayName = "Союз с противником", Value = AllyOfEnemyValue,
        Kind = ModifierDurationKind.Permanent,
    };

    public static readonly ModifierDef War = new()
    {
        Id = "war", DisplayName = "Война", Value = WarValue,
        Kind = ModifierDurationKind.Permanent,
    };

    private static readonly ModifierDef[] _all =
    {
        Alliance, Nap, Concession, Demand, RaidShip, DestroyedShip, AllyOfEnemy, War,
    };

    public static IReadOnlyList<ModifierDef> All => _all;

    public static ModifierDef Find(string id)
    {
        foreach (var d in _all)
            if (d.Id == id)
                return d;
        throw new KeyNotFoundException($"FactionModifierCatalog: нет модификатора «{id}»");
    }

    public static ModifierDef FindByIndex(int index)
        => index >= 0 && index < _all.Length ? _all[index] : throw new ArgumentOutOfRangeException(nameof(index));

    public static int IndexOf(ModifierDef def)
    {
        for (int i = 0; i < _all.Length; i++)
            if (ReferenceEquals(_all[i], def))
                return i;
        return -1;
    }
}