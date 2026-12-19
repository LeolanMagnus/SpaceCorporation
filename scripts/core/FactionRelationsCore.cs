using System;
using System.Collections.Generic;

namespace SpaceCorporation;

/// <summary>Статус отношений пары фракций для HUD (Этап C п.1, Q2 — гибрид).</summary>
public enum RelationStatus : byte
{
    /// <summary>Рода нет / не общаются.</summary>
    None = 0,
    /// <summary>Война (флаг AtWar) или opinion &lt; −порога.</summary>
    Hostile = 1,
    /// <summary>Союз (флаг InAlliance) или opinion &gt; +порога.</summary>
    Friendly = 2,
    /// <summary>Между порогами, без флагов.</summary>
    Neutral = 3,
}

/// <summary>Одна активная единица модификатора (FACTIONS-plan.md §3.2).</summary>
public sealed class ModifierInstance
{
    public required ModifierDef Def { get; init; }
    /// <summary>Стеки для Incremental-модификаторов (1 у обычных).</summary>
    public int Stack = 1;
    /// <summary>Абсолютный тик истечения (сек; 0 = Permanent — не истекает).</summary>
    public double ExpiresAtSec;
    /// <summary>Вклад в opinion = Value × Stack.</summary>
    public float Value => Def.Value * Stack;
}

/// <summary>Состояние ОДНОЙ неупорядоченной пары фракций (хранится симметрично:
/// один экземпляр на пару, оба направления смотрят в него).</summary>
public sealed class RelationPair
{
    public FactionId A;
    public FactionId B;
    /// <summary>Активные модификаторы (порядок вставки; сумма — Opinion).</summary>
    public readonly List<ModifierInstance> Modifiers = new();

    public bool AtWar;
    public bool InAlliance;
    public bool NonAggressionPact;
    /// <summary>Задел Trust (Q3: обнуляется при разрыве союза; растёт — с заданиями,
    /// вне прототипа).</summary>
    public float Trust = 50f;

    /// <summary>Сумма модификаторов без клиппинга (для отладки/тестов).</summary>
    public float OpinionRaw
    {
        get
        {
            float sum = 0f;
            foreach (var m in Modifiers)
                sum += m.Value;
            return sum;
        }
    }

    /// <summary>Opinion pair = сумма модификаторов с клиппингом [−200, +200] (ТЗ).</summary>
    public float Opinion => Clip(OpinionRaw);

    /// <summary>Задел заданий (Этап D): сумма quest-дельт пары. В Opinion пары
    /// НЕ входит; autoload-слой FactionRelations.GetOpinion для UI учитывает
    /// её (GetOpinion = Clip(OpinionRaw + QuestDelta)).</summary>
    public float QuestDelta;

    /// <summary>Скрытый residual opinion пары (НЕ quest-дельта): клиентская
    /// реконсиляция — серверная opinion минус сумма модификаторов, пришедших
    /// в дельте-RPC. GetOpinion учитывает его; в снимок НЕ входит (снимок
    /// пересобирает пару полностью). На авторитете всегда 0.</summary>
    public float OpinionOverride;

    /// <summary>Клиппинг — единая точка (ТЗ: ±200).</summary>
    public static float Clip(float v) => v > 200f ? 200f : v < -200f ? -200f : v;

    /// <summary>Статус пары: флаги приоритетнее opinion (Q2 — гибрид).</summary>
    public RelationStatus Status => FactionRelationsCore.StatusOf(this);
}

/// <summary>
/// ЧИСТОЕ ядро отношений (правило проекта §0: без Godot-узлов, детерминированно,
/// тестируемо без движка-сети). Здесь — только арифметика модификаторов, флаги
/// и статусы. Autoload <c>FactionRelations</c> хранит пары, стартовые отношения
/// из каталога, транспорт и хуки боя.
/// </summary>
public static class FactionRelationsCore
{
    /// <summary>Порог статуса для подсветки (Q2): opinion &gt; +Tol → friendly,
    /// &lt; −Tol → hostile. Флаги войны/союза перекрывают opinion.</summary>
    public const float RelationTolerance = 50f;

    /// <summary>Ключ пары (без порядка): меньший род первым — одна запись на пару.</summary>
    public static (FactionId, FactionId) PairKey(FactionId a, FactionId b)
        => a <= b ? (a, b) : (b, a);

    /// <summary>Статус пары по флагам и opinion (Q2).</summary>
    public static RelationStatus StatusOf(RelationPair pair)
    {
        if (pair == null || pair.A == FactionId.None || pair.B == FactionId.None)
            return RelationStatus.None;
        if (pair.AtWar)
            return RelationStatus.Hostile;
        if (pair.InAlliance)
            return RelationStatus.Friendly;
        if (pair.Opinion > RelationTolerance)
            return RelationStatus.Friendly;
        if (pair.Opinion < -RelationTolerance)
            return RelationStatus.Hostile;
        return RelationStatus.Neutral;
    }
}

/// <summary>Ядро — арифметика модификаторов (всё статично; пары живут в
/// autoload <c>FactionRelations</c>).</summary>
public static class FactionModifierOps
{
    /// <summary>Применить модификатор к паре. Non-incremental идемпотентен
    /// (второй Apply того же Permanent/Timed-модификатора — false, дублей нет).
    /// Incremental со stack-модификатором продлевает срок и добавляет стек.
    /// Флаги синхронизируются с модификаторами (SyncFlags).</summary>
    public static bool ApplyModifier(RelationPair pair, ModifierDef def, FactionTimers timers)
    {
        foreach (var m in pair.Modifiers)
        {
            if (m.Def.Id != def.Id)
                continue;
            if (def.Kind == ModifierDurationKind.Incremental && def.Stacking)
            {
                m.Stack += 1;
                ExtendIfTimed(m, timers);
                return true;
            }
            return false; // уже активен
        }

        pair.Modifiers.Add(new ModifierInstance
        {
            Def = def,
            Stack = 1,
            ExpiresAtSec = def.Kind == ModifierDurationKind.Permanent || def.DurationSec <= 0
                ? 0
                : timers.Now + def.DurationSec,
        });
        SyncFlags(pair);
        return true;
    }

    private static void ExtendIfTimed(ModifierInstance m, FactionTimers timers)
    {
        if (m.Def.DurationSec > 0)
            m.ExpiresAtSec = timers.Now + m.Def.DurationSec;
    }

    /// <summary>Снять модификатор по Id (war/alliance/nap сбрасывают свои флаги).
    /// true — если что-то снято.</summary>
    public static bool RemoveModifier(RelationPair pair, string id)
    {
        int removed = pair.Modifiers.RemoveAll(m => m.Def.Id == id);
        if (removed == 0)
            return false;
        SyncFlags(pair);
        return true;
    }

    /// <summary>Продлить Timed-модификатор (NAP): новый срок = now + Duration,
    /// старый не суммируется (Q). Только для Renewable.</summary>
    public static bool RenewModifier(RelationPair pair, string id, FactionTimers timers)
    {
        foreach (var m in pair.Modifiers)
        {
            if (m.Def.Id != id)
                continue;
            if (!m.Def.Renewable)
                return false;
            m.ExpiresAtSec = timers.Now + m.Def.DurationSec;
            return true;
        }
        return false;
    }

    /// <summary>Снять истёкшие модификаторы; NAP-истечение гасит флаг.
    /// Возвращает число снятых (для отладки/тестов).</summary>
    public static int RemoveExpired(RelationPair pair, FactionTimers timers)
    {
        int removed = pair.Modifiers.RemoveAll(m =>
            m.ExpiresAtSec > 0 && timers.Now >= m.ExpiresAtSec);
        if (removed > 0)
            SyncFlags(pair);
        return removed;
    }

    /// <summary>Разорвать союз (Q3): снять alliance, обнулить trust пары.</summary>
    public static void BreakAlliance(RelationPair pair)
    {
        RemoveModifier(pair, "alliance");
        pair.InAlliance = false;
        pair.Trust = 0f;
    }

    /// <summary>Объявить войну (Q3): невозможна при действующем союзе —
    /// сначала BreakAlliance. War = permanent −100 + флаг AtWar.</summary>
    public static bool DeclareWar(RelationPair pair, FactionTimers timers)
    {
        if (pair.InAlliance)
            return false;
        bool added = ApplyModifier(pair, FactionModifierCatalog.War, timers);
        pair.AtWar = pair.Modifiers.Exists(m => m.Def.Id == "war");
        return added || pair.AtWar;
    }

    /// <summary>Заключить NAP: воюющим недоступен (блокировка ТЗ);
    /// действующий — продлевается (Renew), не дублируется.</summary>
    public static bool SetNap(RelationPair pair, FactionTimers timers)
    {
        if (pair.AtWar)
            return false;
        if (RenewModifier(pair, "nap", timers))
            return true;
        bool added = ApplyModifier(pair, FactionModifierCatalog.Nap, timers);
        SyncFlags(pair);
        return added;
    }

    /// <summary>Инкремент эпизода атаки (Q4): «Атаковали корабль» −1 за эпизод,
    /// стек копится без лимита, срок продлевается.</summary>
    public static bool ApplyAttackEpisode(RelationPair pair, FactionTimers timers)
        => ApplyModifier(pair, FactionModifierCatalog.RaidShip, timers);

    /// <summary>Уничтожение корабля (Q4): −10 отдельным инкрементальным
    /// модификатором.</summary>
    public static bool ApplyShipDestroyed(RelationPair pair, FactionTimers timers)
        => ApplyModifier(pair, FactionModifierCatalog.DestroyedShip, timers);

    /// <summary>Синхронизация флагов с модификаторами (после любых правок):
    /// флаг = «есть активный одноимённый модификатор».</summary>
    public static void SyncFlags(RelationPair pair)
    {
        pair.InAlliance = Has(pair, "alliance");
        pair.AtWar = Has(pair, "war");
        pair.NonAggressionPact = Has(pair, "nap");
    }

    private static bool Has(RelationPair pair, string id)
    {
        foreach (var m in pair.Modifiers)
            if (m.Def.Id == id)
                return true;
        return false;
    }
}