using System;
using System.Collections.Generic;
using Godot;

namespace SpaceCorporation;

/// <summary>
/// Прямой вклад в opinion вне модификаторов (FACTIONS-plan Этап D, задел под
/// задания/послов). Отличается от модификаторов тем, что не имеет Id/срока и
/// хранится отдельной суммой: <c>Opinion = модификаторы + questDelta</c> (клиппинг
/// общий). Пустая реализация интерфейса — <see cref="NullQuestProvider"/>.
/// </summary>
public interface IFactionQuestProvider
{
    /// <summary>Дelta от «задания» (послы, поручения) — складывается с модификаторами.</summary>
    void ApplyQuestDelta(FactionId from, FactionId to, float delta);
}

/// <summary>Заглушка: задания ещё не реализованы (этап вне прототипа).</summary>
public sealed class NullQuestProvider : IFactionQuestProvider
{
    public void ApplyQuestDelta(FactionId from, FactionId to, float delta) { }
}

/// <summary>
/// Пары «фракция → сумма квестовых дельт» (см. <see cref="IFactionQuestProvider"/>).
/// Живёт внутри autoload <see cref="FactionRelations"/>; чистые данные — тестируется
/// без узлов.
/// </summary>
public sealed class QuestDeltas
{
    private readonly Dictionary<(FactionId, FactionId), float> _deltas = new();

    public void Add(FactionId a, FactionId b, float delta)
    {
        var key = FactionRelationsCore.PairKey(a, b);
        _deltas[key] = (_deltas.TryGetValue(key, out var cur) ? cur : 0f) + delta;
    }

    public float Get(FactionId a, FactionId b)
        => _deltas.TryGetValue(FactionRelationsCore.PairKey(a, b), out var v) ? v : 0f;

    /// <summary>Дельты пары «в одну сторону» — для снимка/панели.</summary>
    public float For(FactionId a, FactionId b) => Get(a, b);

    public void Clear() => _deltas.Clear();
}