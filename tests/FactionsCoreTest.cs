using Godot;
using System.Collections.Generic;

namespace SpaceCorporation;

/// <summary>
/// Юнит-тесты ЧИСТОГО ядра отношений (FACTIONS-plan, Этап A п.5).
/// Запуск: ./run-tests.sh res://tests/FactionsCoreTest.tscn
/// Покрывает: каталог, клиппинг ±200, статусы (флаги vs opinion), war/alliance/nap,
/// эпизоды атаки (стек/продление), истечение, raid-эскалацию, quest-дельты.
/// Время — инъекция (FactionTimers.NowFunc), детерминированно.
/// </summary>
public partial class FactionsCoreTest : Node
{
    private int _failures;
    private int _checks;

    // Подставные часы (сек).
    private double _now;
    private FactionTimers _timers = null!;

    public override void _Ready()
    {
        _now = 1_000_000;
        _timers = new FactionTimers { NowFunc = () => _now };

        TestCatalog();
        TestClipAndEmpty();
        TestStatusFlagsVsOpinion();
        TestWarRequiresNoAlliance();
        TestNapRules();
        TestRaidEscalation();
        TestAttackEpisodeWindow();
        TestExpiry();
        TestQuestDeltas();
        TestSnapshotRoundTrip();

        GD.Print($"FactionsCoreTest: {_checks - _failures}/{_checks} проверок пройдено" +
                 (_failures > 0 ? $" — {_failures} ПРОВАЛОВ" : " — OK"));
        GetTree().Quit(_failures > 0 ? 1 : 0);
    }

    // ───────────────────────── assertion helpers ─────────────────────────

    private void Check(bool cond, string what)
    {
        _checks++;
        if (cond) return;
        _failures++;
        GD.PrintErr($"  FAIL: {what}");
    }

    private void CheckEq<T>(T expected, T actual, string what)
        => Check(EqualityComparer<T>.Default.Equals(expected, actual),
                 $"{what} (ожидалось {expected}, получено {actual})");

    // ───────────────────────── 1. каталог ─────────────────────────

    private void TestCatalog()
    {
        // Значения ТЗ (FACTIONS-plan §3.3).
        CheckEq(100f, FactionModifierCatalog.Alliance.Value, "Союз = +100");
        CheckEq(40f, FactionModifierCatalog.Nap.Value, "NAP = +40");
        CheckEq(10f, FactionModifierCatalog.Concession.Value, "Уступка = +10");
        CheckEq(-10f, FactionModifierCatalog.Demand.Value, "Требование = −10");
        CheckEq(-1f, FactionModifierCatalog.RaidShip.Value, "Атака = −1");
        CheckEq(-40f, FactionModifierCatalog.AllyOfEnemy.Value, "Союз с врагом = −40");
        CheckEq(-100f, FactionModifierCatalog.War.Value, "Война = −100");
        CheckEq(8, FactionModifierCatalog.All.Count, "8 модификаторов в каталоге");

        // Find по Id; индекс обратим.
        CheckEq(FactionModifierCatalog.War, FactionModifierCatalog.Find("war"), "Find(\"war\")");
        for (int i = 0; i < FactionModifierCatalog.All.Count; i++)
            CheckEq(FactionModifierCatalog.All[i], FactionModifierCatalog.FindByIndex(i),
                    $"FindByIndex({i})");
        CheckEq(-1, FactionModifierCatalog.IndexOf(new ModifierDef
        { Id = "fake", DisplayName = "?", Value = 0 }), "IndexOf чужого = −1");

        // Длительности.
        CheckEq(ModifierDurationKind.Permanent, FactionModifierCatalog.War.Kind, "Война Permanent");
        CheckEq(ModifierDurationKind.Timed, FactionModifierCatalog.Nap.Kind, "NAP Timed");
        CheckEq(ModifierDurationKind.Incremental, FactionModifierCatalog.RaidShip.Kind, "Рейд Incremental");
        CheckEq(3600d, FactionModifierCatalog.Nap.DurationSec, "NAP 1 час");
        CheckEq(600d, FactionModifierCatalog.RaidShip.DurationSec, "Рейд 10 мин");
        Check(FactionModifierCatalog.Nap.Renewable, "NAP продлеваемый");
        Check(!FactionModifierCatalog.War.Renewable, "Война не продлевается");
        Check(FactionModifierCatalog.RaidShip.Stacking, "Рейд стекается");
    }

    // ─────────────────────── 2. клиппинг ±200 ───────────────────────

    private void TestClipAndEmpty()
    {
        CheckEq(200f, RelationPair.Clip(500f), "Clip сверху");
        CheckEq(-200f, RelationPair.Clip(-500f), "Clip снизу");
        CheckEq(42f, RelationPair.Clip(42f), "Clip без изменений");

        var pair = new RelationPair { A = FactionId.Crystal, B = FactionId.Liquid };
        CheckEq(0f, pair.Opinion, "Пустая пара: opinion 0");
        CheckEq(0f, pair.OpinionRaw, "Пустая пара: raw 0");
        CheckEq(RelationStatus.Neutral, FactionRelationsCore.StatusOf(pair), "Пустая пара: Neutral");

        // None-род не участвует.
        var none = new RelationPair { A = FactionId.None, B = FactionId.Crystal };
        CheckEq(RelationStatus.None, FactionRelationsCore.StatusOf(none), "None → статус None");
    }

    // ─────────────── 3. статусы: флаги vs opinion (Q2 гибрид) ───────────────

    private void TestStatusFlagsVsOpinion()
    {
        var pair = new RelationPair { A = FactionId.Crystal, B = FactionId.Gas };

        // Порог ±50 (RelationTolerance).
        FactionModifierOps.ApplyModifier(pair, new ModifierDef
            { Id = "t", DisplayName = "t", Value = 60f, Kind = ModifierDurationKind.Permanent }, _timers);
        CheckEq(RelationStatus.Friendly, FactionRelationsCore.StatusOf(pair), "opinion +60 → Friendly");

        pair.Modifiers.Clear();
        FactionModifierOps.ApplyModifier(pair, new ModifierDef
            { Id = "t", DisplayName = "t", Value = -60f, Kind = ModifierDurationKind.Permanent }, _timers);
        CheckEq(RelationStatus.Hostile, FactionRelationsCore.StatusOf(pair), "opinion −60 → Hostile");

        // На границе — ещё Neutral.
        pair.Modifiers.Clear();
        FactionModifierOps.ApplyModifier(pair, new ModifierDef
            { Id = "t", DisplayName = "t", Value = 50f, Kind = ModifierDurationKind.Permanent }, _timers);
        CheckEq(RelationStatus.Neutral, FactionRelationsCore.StatusOf(pair), "opinion +50 = порог → Neutral");

        // Флаги перекрывают opinion: AtWar при opinion +200.
        pair.Modifiers.Clear();
        pair.AtWar = true;
        FactionModifierOps.ApplyModifier(pair, FactionModifierCatalog.Alliance, _timers); // +100
        pair.AtWar = true; // SyncFlags не вызывали — ставим вручную для проверки приоритета
        CheckEq(RelationStatus.Hostile, FactionRelationsCore.StatusOf(pair), "AtWar приоритетнее opinion");

        // Союз перекрывает NEGATIVE opinion.
        pair.Modifiers.Clear();
        FactionModifierOps.ApplyModifier(pair, FactionModifierCatalog.Alliance, _timers); // +100, SyncFlags
        FactionModifierOps.ApplyModifier(pair, new ModifierDef
            { Id = "t", DisplayName = "t", Value = -300f, Kind = ModifierDurationKind.Permanent }, _timers);
        CheckEq(RelationStatus.Friendly, FactionRelationsCore.StatusOf(pair), "InAlliance приоритетнее opinion");
    }

    // ─────────────── 4. война: невозможна при союзе (Q3) ───────────────

    private void TestWarRequiresNoAlliance()
    {
        var pair = new RelationPair { A = FactionId.Crystal, B = FactionId.Gas };

        Check(FactionModifierOps.DeclareWar(pair, _timers), "Война без союза — ок");
        Check(pair.AtWar, "Флаг AtWar установлен");
        CheckEq(-100f, pair.Opinion, "Война: opinion −100");

        // Повторная война — идемпотентна (второй Apply не дублирует).
        Check(FactionModifierOps.DeclareWar(pair, _timers), "Повторная война — ok (уже активна)");
        CheckEq(1, pair.Modifiers.Count, "Война не дублируется");
        CheckEq(-100f, pair.OpinionRaw, "Война raw остаётся −100");

        // Союз при войне — технически возможен (SyncFlags снимет AtWar? нет:
        // SyncFlags ставит флаг «есть модификатор» — war остаётся, alliance добавляется).
        FactionModifierOps.ApplyModifier(pair, FactionModifierCatalog.Alliance, _timers);
        Check(pair.InAlliance && pair.AtWar, "Союз+война: оба флага (комбо редкое, но допустимо)");

        // Разрыв союза не снимает войну.
        FactionModifierOps.BreakAlliance(pair);
        Check(!pair.InAlliance, "BreakAlliance снял союз");
        Check(pair.AtWar, "Война после разрыва союза осталась");
        CheckEq(0f, pair.Trust, "Trust обнулён при разрыве союза");

        // Новая война при действующем союзе — отказ.
        var p2 = new RelationPair { A = FactionId.Liquid, B = FactionId.Gas };
        FactionModifierOps.ApplyModifier(p2, FactionModifierCatalog.Alliance, _timers);
        Check(!FactionModifierOps.DeclareWar(p2, _timers), "Война при союзе — отказ (Q3)");
        Check(!p2.AtWar, "AtWar не выставлен после отказа");
    }

    // ─────────────── 5. NAP: блокируется войной, продлевается ───────────────

    private void TestNapRules()
    {
        var pair = new RelationPair { A = FactionId.Liquid, B = FactionId.Crystal };
        Check(FactionModifierOps.SetNap(pair, _timers), "NAP заключён");
        Check(pair.NonAggressionPact, "Флаг NAP");
        CheckEq(40f, pair.Opinion, "NAP +40");
        CheckEq(_now + 3600, pair.Modifiers[0].ExpiresAtSec, "NAP истёк через час");

        // Повторный NAP — продление (Renew), не дубль.
        _now += 600;
        Check(FactionModifierOps.SetNap(pair, _timers), "NAP продление — ok");
        CheckEq(1, pair.Modifiers.Count, "NAP не задублирован");
        CheckEq(_now + 3600, pair.Modifiers[0].ExpiresAtSec, "NAP продлён от now");

        // Война блокирует NAP.
        Check(FactionModifierOps.DeclareWar(pair, _timers), "Война объявлена");
        var p2 = new RelationPair { A = FactionId.Crystal, B = FactionId.Gas };
        p2.AtWar = true;
        Check(!FactionModifierOps.SetNap(p2, _timers), "NAP воюющим — отказ");
    }

    // ─────────────── 6. эпизоды атаки: стек и продление (Q4) ───────────────

    private void TestRaidEscalation()
    {
        var pair = new RelationPair { A = FactionId.Crystal, B = FactionId.Gas };

        Check(FactionModifierOps.ApplyAttackEpisode(pair, _timers), "Эпизод 1 применён");
        CheckEq(1, pair.Modifiers[0].Stack, "Стек 1");
        CheckEq(-1f, pair.Opinion, "Opinion −1");
        double firstExpire = pair.Modifiers[0].ExpiresAtSec;
        CheckEq(_now + 600, firstExpire, "Срок 10 мин от первого эпизода");

        // Второй эпизод в окне — стек + продление.
        _now += 5;
        Check(FactionModifierOps.ApplyAttackEpisode(pair, _timers), "Эпизод 2 применён");
        CheckEq(2, pair.Modifiers[0].Stack, "Стек 2");
        CheckEq(-2f, pair.Opinion, "Opinion −2");
        CheckEq(_now + 600, pair.Modifiers[0].ExpiresAtSec, "Срок продлён эпизодом");
        Check(pair.Modifiers[0].ExpiresAtSec > firstExpire, "Продление сдвинуло истечение");

        // Уничтожение корабля — отдельный инкрементальный модификатор.
        Check(FactionModifierOps.ApplyShipDestroyed(pair, _timers), "Уничтожение применено");
        CheckEq(2, pair.Modifiers.Count, "Два инкрементальных модификатора");
        float destroyed = 0f;
        foreach (var m in pair.Modifiers)
            if (m.Def.Id == "destroyed_ship") destroyed = m.Value;
        CheckEq(-10f, destroyed, "Уничтожение −10");
        CheckEq(-12f, pair.OpinionRaw, "Суммарно −12 (−1×2 + −10)");

        // Не-инкрементальный Apply идемпотентен (war дважды — один модификатор).
        FactionModifierOps.ApplyModifier(pair, FactionModifierCatalog.War, _timers);
        FactionModifierOps.ApplyModifier(pair, FactionModifierCatalog.War, _timers);
        int wars = 0;
        foreach (var m in pair.Modifiers)
            if (m.Def.Id == "war") wars++;
        CheckEq(1, wars, "War не дублируется");
    }

    // ─────── 6b. окно эпизодаautoload-слоя (Q4: RegisterAttack) ───────

    /// <summary>Серия попаданий в окне RaidEpisodeWindowSec = ОДИН эпизод;
    /// после окна — новый эпизод. Проверяет окно на уровне RegisterAttack
    /// (не ядра): боевой хук шлёт каждое попадание, окно — его ответственность.</summary>
    private void TestAttackEpisodeWindow()
    {
        var rel = new FactionRelations();
        rel.RegisterAttack(FactionId.Crystal, FactionId.Gas);   // эпизод 1
        rel.RegisterAttack(FactionId.Crystal, FactionId.Gas);   // в окне — ignore
        rel.RegisterAttack(FactionId.Crystal, FactionId.Gas);   // в окне — ignore
        var pair = rel.FindPair(FactionId.Crystal, FactionId.Gas);
        Check(pair != null, "Окно: пара создана");
        CheckEq(1, pair!.Modifiers[0].Stack, "Окно: 3 попадания в окне = 1 эпизод");
        CheckEq(-1f, rel.GetOpinion(FactionId.Crystal, FactionId.Gas), "Окно: opinion −1");

        // Смена пары независима (окно — на пару).
        rel.RegisterAttack(FactionId.Crystal, FactionId.Liquid);
        var pair2 = rel.FindPair(FactionId.Crystal, FactionId.Liquid);
        CheckEq(1, pair2!.Modifiers[0].Stack, "Окно: другая пара — свой эпизод");

        // None и self-атака — не участвуют.
        rel.RegisterAttack(FactionId.None, FactionId.Gas);
        rel.RegisterAttack(FactionId.Crystal, FactionId.Crystal);
        Check(rel.FindPair(FactionId.None, FactionId.Gas) == null, "Окно: None не создаёт пару");
        rel.QueueFree();
    }

    // ─────────────── 7. истечение Timed/Incremental ───────────────

    private void TestExpiry()
    {
        var pair = new RelationPair { A = FactionId.Liquid, B = FactionId.Gas };
        FactionModifierOps.ApplyModifier(pair, FactionModifierCatalog.Nap, _timers);
        FactionModifierOps.ApplyModifier(pair, FactionModifierCatalog.RaidShip, _timers);
        CheckEq(2, pair.Modifiers.Count, "До истечения: 2 модификатора");

        // Проходит час: NAP истёк, рейд (10 мин) тоже.
        _now += 3601;
        int removed = FactionModifierOps.RemoveExpired(pair, _timers);
        CheckEq(2, removed, "Снято 2 истёкших");
        CheckEq(0, pair.Modifiers.Count, "Все истекли");
        Check(!pair.NonAggressionPact, "Флаг NAP погашен истечением (SyncFlags)");

        // Permanent переживает истечение.
        var p2 = new RelationPair { A = FactionId.Crystal, B = FactionId.Gas };
        FactionModifierOps.ApplyModifier(p2, FactionModifierCatalog.War, _timers);
        _now += 100_000;
        CheckEq(0, FactionModifierOps.RemoveExpired(p2, _timers), "Permanent не истекает");
        Check(p2.AtWar, "Война держится вечно");

        // Incremental с истёкшим сроком снимается целиком (стек сгорает).
        var p3 = new RelationPair { A = FactionId.Crystal, B = FactionId.Liquid };
        FactionModifierOps.ApplyAttackEpisode(p3, _timers);
        FactionModifierOps.ApplyAttackEpisode(p3, _timers);
        CheckEq(2, p3.Modifiers[0].Stack, "Стек 2 до истечения");
        _now += 601;
        FactionModifierOps.RemoveExpired(p3, _timers);
        CheckEq(0, p3.Modifiers.Count, "Стек сгорает целиком");
    }

    // ─────────────── 8. quest-дельты ───────────────

    private void TestQuestDeltas()
    {
        var q = new QuestDeltas();
        CheckEq(0f, q.Get(FactionId.Crystal, FactionId.Gas), "Пустые дельты = 0");

        q.Add(FactionId.Crystal, FactionId.Gas, 30f);
        q.Add(FactionId.Gas, FactionId.Crystal, 10f); // тот же ключ (пара неупорядочена)
        CheckEq(40f, q.Get(FactionId.Crystal, FactionId.Gas), "Дельты суммы по неупорядоченной паре");
        CheckEq(40f, q.For(FactionId.Gas, FactionId.Crystal), "For симметрично");

        // Дельты НЕ входят в Opinion пары (RelationPair.OpinionRaw), но
        // autoload-слой GetOpinion учитывает их — здесь проверяем первую половину.
        var pair = new RelationPair { A = FactionId.Crystal, B = FactionId.Gas };
        FactionModifierOps.ApplyModifier(pair, FactionModifierCatalog.Nap, _timers); // +40
        CheckEq(40f, pair.Opinion, "Opinion пары = только модификаторы");
        CheckEq(0f, pair.OpinionRaw - 40f, "QuestDelta не в OpinionRaw");
    }

    // ─────────────── 9. round-trip снимок (репликация T2) ───────────────

    /// <summary>Снимок → клиент: BuildSnapshot на «сервере», ApplySnapshot на
    /// отдельном «клиенте»: пары, opinion, флаги и модификаторы переезжают.
    /// Без этого репликация отношений в сети — слепая зона.</summary>
    private void TestSnapshotRoundTrip()
    {
        var a = new FactionRelations();
        a.GetOrCreatePair(FactionId.Crystal, FactionId.Gas);
        a.GetOrCreatePair(FactionId.Crystal, FactionId.Liquid);
        a.GetOrCreatePair(FactionId.Liquid, FactionId.Gas);
        a.RegisterAttack(FactionId.Crystal, FactionId.Gas); // эпизод −1
        var snap = a.BuildSnapshot();

        var b = new FactionRelations();
        b.ApplySnapshot(snap);

        CheckEq(FactionId.Crystal, b.PlayerFactionId, "Round-trip: род игрока переехал");
        CheckEq(a.Pairs.Count, b.Pairs.Count, "Round-trip: число пар совпадает");
        var pGas = b.FindPair(FactionId.Crystal, FactionId.Gas);
        var pLiq = b.FindPair(FactionId.Crystal, FactionId.Liquid);
        Check(pGas != null, "Round-trip: пара Crystal-Gas на клиенте");
        Check(pLiq != null, "Round-trip: пара Crystal-Liquid на клиенте");
        if (pGas != null && pLiq != null)
        {
            CheckEq(a.GetOpinion(FactionId.Crystal, FactionId.Gas),
                    b.GetOpinion(FactionId.Crystal, FactionId.Gas), "Round-trip: opinion Gas переехал");
            CheckEq(a.GetOpinion(FactionId.Crystal, FactionId.Liquid),
                    b.GetOpinion(FactionId.Crystal, FactionId.Liquid), "Round-trip: opinion Liquid переехал");
            CheckEq(a.StatusOf(pGas), b.StatusOf(pGas), "Round-trip: статус пары совпадает");
        }
        var srcGas = a.FindPair(FactionId.Crystal, FactionId.Gas);
        var dstGas = b.FindPair(FactionId.Crystal, FactionId.Gas);
        if (srcGas != null && dstGas != null)
            CheckEq(srcGas.Modifiers.Count, dstGas.Modifiers.Count, "Round-trip: модификаторы переехали");
        a.QueueFree();
        b.QueueFree();
    }
}