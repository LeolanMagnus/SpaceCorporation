using System;

namespace SpaceCorporation;

/// <summary>
/// Часы модификаторов отношений (FACTIONS-plan Этап A): единое «сейчас» для
/// всех пар, injec­тируемое — юнит-тесты гоняют истечение Timed-модификаторов
/// на подставных часах, не завязываясь на WallClock.
/// </summary>
public sealed class FactionTimers
{
    /// <summary>Источник «сейчас» в секундах. По умолчанию — WallClock.</summary>
    public Func<double> NowFunc { get; set; } =
        () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>Текущее «сейчас», сек.</summary>
    public double Now => NowFunc();
}