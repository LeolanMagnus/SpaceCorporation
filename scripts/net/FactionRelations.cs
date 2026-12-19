using System;
using System.Collections.Generic;
using Godot;

namespace SpaceCorporation;

/// <summary>
/// Autoload (res://scripts/net/FactionRelations.cs), FACTIONS-plan Этап A.
/// Хранит отношения NPC-фракций: пары <see cref="RelationPair"/> (чистое ядро —
/// <see cref="FactionRelationsCore"/>), стартовые отношения из каталога
/// модификаторов, транспорт opinion (дельта-RPC <see cref="RpcFactionOpinionSync"/>,
/// канал 1) и хуки боя («Атаковали корабль», Q4/Q6).
///
/// Правила проекта:
///   - пишет ТОЛЬКО авторитет (NetworkManager.IsAuthoritySide): клиент шлёт
///     запрос (Request*) и получает результат дельтой/снимком;
///   - чистая арифметика — в ядре, здесь состояние + транспорт + хуки;
///   - механика регистрирует строку в DebugInfoBus (RegisterInfoSource
///     «Factions» — матрица opinion/флагов; требование автотестов §3.11).
///
/// Род игрока (Q1): ролевой <see cref="Faction"/> (Player) не меняется; «род»
/// игрока — <see cref="PlayerFactionId"/> (меняется дебаг-кнопкой «Cycle Faction»
/// и реплицируется снимком отношений).
/// </summary>
public partial class FactionRelations : Node
{
    public static FactionRelations? Instance { get; private set; }

    /// <summary>Часы модификаторов (инъекция времени — юнит-тесты).</summary>
    public FactionTimers Timers { get; } = new();

    // ─────────────────────────── состояние ───────────────────────────
    private readonly Dictionary<(FactionId, FactionId), RelationPair> _pairs = new();

    /// <summary>Дельты «за задания» (Этап D, задел; вне модификаторов).</summary>
    public QuestDeltas QuestDeltas { get; } = new();

    /// <summary>Последний эпизод «Атаковали корабль» по паре (сек, FactionTimers):
    /// Q4 — серия попаданий в окне <see cref="FactionModifierCatalog.RaidEpisodeWindowSec"/>
    /// даёт ОДИН эпизод (−1), вне окна — новый эпизод. Ключ — отсортированная пара.</summary>
    private readonly Dictionary<(FactionId, FactionId), double> _lastAttackEpisode = new();

    /// <summary>Род локального игрока (Q1). Пишет авторитет; клиент — из снимка.</summary>
    public FactionId PlayerFactionId { get; private set; } = FactionId.Crystal;

    /// <summary>Событие «отношения изменились» (UI/панель перерисовываются).</summary>
    public event Action? RelationsChanged;

    // ───────────────────────────── узел ─────────────────────────────

    public override void _EnterTree() => Instance = this;

    public override void _ExitTree()
    {
        if (ReferenceEquals(Instance, this))
            Instance = null;
        RemoveDebugEntries();
    }

    public override void _Ready()
    {
        InitStartingRelations();
        RegisterDebugEntries();
    }

    public override void _Process(double delta)
    {
        // Истечение Timed/Incremental — раз в секунду достаточно (сроки минутные).
        _expireElapsed += delta;
        if (_expireElapsed < 1.0)
            return;
        _expireElapsed = 0f;
        if (IsAuthoritySide && ExpireAll() > 0)
            NotifyChanged();
    }

    private double _expireElapsed = 1.0;

    private bool IsAuthoritySide
    {
        get
        {
            var nm = NetworkManager.Instance;
            return nm == null || nm.IsAuthoritySide; // headless-тест ядра до сети
        }
    }

    // ───────────────────────── стартовые отношения ─────────────────────────
    // ТЗ §3: Жидкость–Газ = Союз; Газ–Кристалл = Война; Жидкость–Кристалл = NAP.

    private void InitStartingRelations()
    {
        ApplyModifier(FactionId.Liquid, FactionId.Gas, FactionModifierCatalog.Alliance);
        ApplyModifier(FactionId.Crystal, FactionId.Gas, FactionModifierCatalog.War);
        ApplyModifier(FactionId.Liquid, FactionId.Crystal, FactionModifierCatalog.Nap);
    }

    // ─────────────────────────── пары ───────────────────────────

    /// <summary>Найти или создать пару (ключ — отсортированный по роду).</summary>
    public RelationPair GetOrCreatePair(FactionId a, FactionId b)
    {
        var key = FactionRelationsCore.PairKey(a, b);
        if (_pairs.TryGetValue(key, out var pair))
            return pair;
        pair = new RelationPair { A = key.Item1, B = key.Item2 };
        _pairs[key] = pair;
        return pair;
    }

    /// <summary>Найти пару (null, если пары нет).</summary>
    public RelationPair? FindPair(FactionId a, FactionId b)
        => _pairs.TryGetValue(FactionRelationsCore.PairKey(a, b), out var p) ? p : null;

    /// <summary>Все известные пары (UI-матрица).</summary>
    public IReadOnlyCollection<RelationPair> Pairs => _pairs.Values;

    /// <summary>Множество родов, у которых уже есть пара (UI/спавн).</summary>
    public HashSet<FactionId> KnownFactions()
    {
        var set = new HashSet<FactionId>();
        foreach (var p in _pairs.Values)
        {
            if (p.A != FactionId.None) set.Add(p.A);
            if (p.B != FactionId.None) set.Add(p.B);
        }
        return set;
    }

    // ──────────────────────── чтение отношений ────────────────────────

    /// <summary>Opinion пары с учётом quest-дельт, клиентского override и
    /// клиппинга (ТЗ ±200).</summary>
    public float GetOpinion(FactionId a, FactionId b)
    {
        var pair = FindPair(a, b);
        if (pair == null)
            return RelationPair.Clip(QuestDeltas.Get(a, b));
        return RelationPair.Clip(pair.OpinionRaw + QuestDeltas.Get(a, b) + pair.OpinionOverride);
    }

    /// <summary>Opinion пары «в одну сторону» — для UI-матрицы.</summary>
    public float GetOpinionForPlayer(FactionId playerId, FactionId targetId)
        => GetOpinion(playerId, targetId);

    /// <summary>Статус пары (флаги приоритетнее opinion, единый порог Q2).</summary>
    public RelationStatus StatusOf(FactionId a, FactionId b)
    {
        var pair = FindPair(a, b);
        if (pair == null)
            return RelationStatus.Neutral;
        return FactionRelationsCore.StatusOf(pair);
    }

    /// <summary>Статус пары (перегрузка для ядра/тестов).</summary>
    public RelationStatus StatusOf(RelationPair pair) => FactionRelationsCore.StatusOf(pair);

    // ─────────────── статус к игроку (Этап C, HUD/радар) ───────────────

    /// <summary>Статус рода <paramref name="targetId"/> ОТНОСИТЕЛЬНО игрока
    /// (Q2 — единый порог RelationTolerance): None при том же роде или
    /// неизвестной паре, иначе статус пары (флаги приоритетнее opinion).</summary>
    public RelationStatus RelationTo(FactionId targetId)
    {
        var me = PlayerFactionId;
        if (targetId == FactionId.None || me == FactionId.None || targetId == me)
            return RelationStatus.None;
        var pair = FindPair(me, targetId);
        return pair == null ? RelationStatus.Neutral : FactionRelationsCore.StatusOf(pair);
    }

    /// <summary>Род цели по реестру NetworkManager (ship/target/station по
    /// <paramref name="netId"/>; 0 = нет рода — дикий/безродный объект).
    /// Для HUD: статусная раскраска блипов и маркеров.</summary>
    public FactionId FactionIdOfNetId(int netId)
    {
        var nm = NetworkManager.Instance;
        if (nm == null || netId == 0)
            return FactionId.None;
        if (nm.FindShip(netId) is Ship ship && GodotObject.IsInstanceValid(ship))
            return (FactionId)(ship.Net?.FactionIdValue ?? (byte)FactionId.None);
        if (nm.FindStation(netId) is StationState st && GodotObject.IsInstanceValid(st))
            return (FactionId)st.FactionIdValue;
        if (nm.FindTarget(netId) is TargetState t && GodotObject.IsInstanceValid(t))
            return (FactionId)t.FactionIdValue;
        return FactionId.None;
    }

    // ─────────────────────── запись отношений (авторитет) ───────────────────────

    /// <summary>Применить модификатор паре (авторитет; дублирует ядро + Notify).</summary>
    public bool ApplyModifier(FactionId a, FactionId b, ModifierDef def)
    {
        if (!IsAuthoritySide)
            return false; // write-API только у авторитета (инвариант §5); клиент ждёт дельту/снимок
        bool changed = FactionModifierOps.ApplyModifier(GetOrCreatePair(a, b), def, Timers);
        if (changed)
            NotifyChanged();
        return changed;
    }

    /// <summary>Объявить войну (авторитет; Q3 — отказ при действующем союзе).</summary>
    public bool DeclareWar(FactionId a, FactionId b)
    {
        if (!IsAuthoritySide)
            return false;
        bool ok = FactionModifierOps.DeclareWar(GetOrCreatePair(a, b), Timers);
        if (ok)
            NotifyChanged();
        return ok;
    }

    /// <summary>Разорвать союз (авторитет).</summary>
    public void BreakAlliance(FactionId a, FactionId b)
    {
        if (!IsAuthoritySide)
            return;
        FactionModifierOps.BreakAlliance(GetOrCreatePair(a, b));
        NotifyChanged();
    }

    /// <summary>Заключить NAP (авторитет).</summary>
    public bool SetNap(FactionId a, FactionId b)
    {
        if (!IsAuthoritySide)
            return false;
        bool ok = FactionModifierOps.SetNap(GetOrCreatePair(a, b), Timers);
        if (ok)
            NotifyChanged();
        return ok;
    }

    /// <summary>Продлить NAP (Renew) — авторитет.</summary>
    public bool RenewNap(FactionId a, FactionId b)
    {
        if (!IsAuthoritySide)
            return false;
        bool ok = FactionModifierOps.RenewModifier(GetOrCreatePair(a, b), "nap", Timers);
        if (ok)
            NotifyChanged();
        return ok;
    }

    /// <summary>Снять все истёкшие модификаторы всех пар (авторитет).</summary>
    public int ExpireAll()
    {
        int removed = 0;
        foreach (var p in _pairs.Values)
        {
            int before = p.Modifiers.Count;
            FactionModifierOps.RemoveExpired(p, Timers);
            if (p.Modifiers.Count != before)
                removed++;
        }
        return removed;
    }

    /// <summary>Установить род игрока (авторитет; Q1 — перебор debug-кнопкой).</summary>
    public void SetPlayerFactionAuthority(FactionId id)
    {
        if (PlayerFactionId == id)
            return;
        PlayerFactionId = id;
        NotifyChanged();
    }

    // ───────────────────────────── хуки боя ─────────────────────────────

    /// <summary>
    /// Хитскан по кораблю/станции чужого рода (Ship.Combat → сюда, авторитет):
    /// эпизод «Атаковали корабль» (−1 за эпизод, окно 20 с, продлевает срок).
    /// </summary>
    public void RegisterAttack(FactionId attackerId, FactionId victimId)
    {
        if (attackerId == FactionId.None || victimId == FactionId.None || attackerId == victimId)
            return;
        if (!IsAuthoritySide)
            return;
        var key = FactionRelationsCore.PairKey(attackerId, victimId);
        double now = Timers.Now;
        // Окно эпизода (Q4): серия попаданий в окне RaidEpisodeWindowSec —
        // ОДИН эпизод (−1); повтор в окне ничего не добавляет.
        if (_lastAttackEpisode.TryGetValue(key, out double last) &&
            now - last < FactionModifierCatalog.RaidEpisodeWindowSec)
            return;
        _lastAttackEpisode[key] = now;
        var pair = GetOrCreatePair(attackerId, victimId);
        FactionModifierOps.ApplyAttackEpisode(pair, Timers);
        NotifyChanged();
    }

    /// <summary>Уничтожение корабля (−10 за эпизод; авторитет).</summary>
    public void RegisterShipDestroyed(FactionId attackerId, FactionId victimId)
    {
        if (attackerId == FactionId.None || victimId == FactionId.None || attackerId == victimId)
            return;
        if (!IsAuthoritySide)
            return;
        var pair = GetOrCreatePair(attackerId, victimId);
        FactionModifierOps.ApplyShipDestroyed(pair, Timers);
        NotifyChanged();
    }

    private void NotifyChanged()
    {
        RelationsChanged?.Invoke();
        if (IsAuthoritySide)
            BroadcastDeltaToClients();
    }

    // ─────────────────────────── транспорт ───────────────────────────

    /// <summary>
    /// Дельта opinion «пара → клиент»: сервер при любом изменении шлёт всем
    /// (CallLocal=false); клиент — игнорирует (гейт). Флаги: бит 0 = AtWar,
    /// 1 = InAlliance, 2 = Nap. modifiers — ПОЛНЫЙ список модификаторов пары
    /// плотным буфером (см. <see cref="ModifierDeltaEntrySize"/>); residual
    /// (серверная opinion − sum модов − quest-дельт) клиент хранит в
    /// <see cref="RelationPair.OpinionOverride"/>.
    /// </summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
         TransferMode = MultiplayerPeer.TransferModeEnum.Reliable, TransferChannel = 1)]
    public void RpcFactionOpinionSync(int aId, int bId, float opinion,
                                      int flags, byte[] modifiers)
    {
        GD.Print($"[net] Factions: дельта от сервера ({(FactionId)aId}-{(FactionId)bId} op={opinion:F0} flags={flags})");
        var nm = NetworkManager.Instance;
        if (nm == null || nm.IsAuthoritySide)
            return; // авторитет не применяет свои же дельты

        var pair = FindPair((FactionId)aId, (FactionId)bId);
        if (pair == null)
            return;
        pair.AtWar = (flags & 1) != 0;
        pair.InAlliance = (flags & 2) != 0;
        pair.NonAggressionPact = (flags & 4) != 0;
        pair.Modifiers.Clear();
        int count = modifiers.Length / ModifierDeltaEntrySize;
        for (int i = 0; i < count; i++)
        {
            int off = i * ModifierDeltaEntrySize;
            ModifierDef? def;
            try { def = FactionModifierCatalog.FindByIndex(Be16(modifiers, off)); }
            catch (ArgumentOutOfRangeException) { continue; }
            pair.Modifiers.Add(new ModifierInstance
            {
                Def = def,
                Stack = Be16(modifiers, off + 2),
                ExpiresAtSec = BitConverter.ToDouble(modifiers, off + 4),
            });
        }
        // Opinion пары на клиенте: OpinionRaw — write-only (только ядро);
        // residual (расхождение серверной opinion с суммой модов) храним в
        // OpinionOverride — НЕ в QuestDelta (там семантика заданий, Этап D).
        pair.OpinionOverride = opinion - QuestDeltas.Get(pair.A, pair.B)
                               - SumModifierValues(pair);
        RelationsChanged?.Invoke();
    }

    /// <summary>Размер записи одного модификатора в дельте:
    /// [0..1] индекс каталога (ushort LE), [2..3] стек (ushort LE),
    /// [4..11] ExpiresAtSec (double, little-endian).</summary>
    public const int ModifierDeltaEntrySize = 2 + 2 + 8;

    private static int Be16(byte[] buf, int offset) => buf[offset] | (buf[offset + 1] << 8);

    private static void WriteLe16(byte[] buf, int offset, int value)
    {
        buf[offset] = (byte)(value & 0xFF);
        buf[offset + 1] = (byte)((value >> 8) & 0xFF);
    }

    /// <summary>Сумма Value всех модификаторов пары (Stack не множим:
    /// ApplyModifier при стеке не меняет Value — Value уже финален).</summary>
    private static float SumModifierValues(RelationPair pair)
    {
        float sum = 0f;
        foreach (var m in pair.Modifiers)
            sum += m.Value;
        return sum;
    }

    /// <summary>Рассылка дельт всем клиентам после изменения (авторитет):
    /// каждая пара со своим ПОЛНЫМ списком модификаторов (пары ≤ 3×2 —
    /// транспорт копеечный, потерь модов у клиента больше нет).</summary>
    private void BroadcastDeltaToClients()
    {
        var nm = NetworkManager.Instance;
        if (nm == null || !nm.IsServer)
            return;
        foreach (var p in _pairs.Values)
        {
            int flags = (p.AtWar ? 1 : 0) | (p.InAlliance ? 2 : 0) | (p.NonAggressionPact ? 4 : 0);
            var buf = new byte[p.Modifiers.Count * ModifierDeltaEntrySize];
            for (int i = 0; i < p.Modifiers.Count; i++)
            {
                int off = i * ModifierDeltaEntrySize;
                WriteLe16(buf, off, FactionModifierCatalog.IndexOf(p.Modifiers[i].Def));
                WriteLe16(buf, off + 2, p.Modifiers[i].Stack);
                Array.Copy(BitConverter.GetBytes(p.Modifiers[i].ExpiresAtSec), 0, buf, off + 4, 8);
            }
                // Opinion с учётом residual клиента-авторитета не влияет (override=0 у
            // авторитета), но GetOpinion — единая точка формулы, берём её.
            float opinion = GetOpinion(p.A, p.B);
            RpcId(0, nameof(RpcFactionOpinionSync), (int)p.A, (int)p.B, opinion, flags, buf);
        }
    }

    /// <summary>Клиент просит полный снимок (подключение/рассинхрон).</summary>
    public void RequestFullSnapshot()
    {
        var nm = NetworkManager.Instance;
        if (nm == null || nm.Multiplayer.MultiplayerPeer == null)
            return;
        // Серверный peer id всегда 1.
        RpcId(1, nameof(RpcFactionSnapshotRequest), 0);
    }

    /// <summary>Сервер → клиент: снимок ВСЕХ отношений + род игрока.</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
         TransferMode = MultiplayerPeer.TransferModeEnum.Reliable, TransferChannel = 1)]
    public void RpcFactionSnapshot(int playerFactionId, byte[] data)
    {
        var nm = NetworkManager.Instance;
        if (nm == null || nm.IsServer)
            return; // сервер — источник истины, снимок не применяет

        var snap = FactionRelationsSnapshot.Decode(data);
        if (snap == null)
            return;
        PlayerFactionId = (FactionId)playerFactionId;
        ApplySnapshot(snap);
        GD.Print($"[net] Factions: клиент принял снимок (3 пар, род={(FactionId)playerFactionId})");
        DebugInfoBus.Report($"Factions: принят снимок ({snap.Pairs.Count} пар)");
    }

    /// <summary>Клиент → сервер: запрос снимка (сервер отвечает RpcFactionSnapshot).</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
         TransferMode = MultiplayerPeer.TransferModeEnum.Reliable, TransferChannel = 1)]
    public void RpcFactionSnapshotRequest(int _unused)
    {
        var nm = NetworkManager.Instance;
        if (nm == null || !nm.IsServer)
            return;
        int sender = nm.Multiplayer.GetRemoteSenderId();
        if (sender == 1)
            return;
        RpcId(sender, nameof(RpcFactionSnapshot), (int)PlayerFactionId, BuildSnapshot().Encode());
    }

    // ───────────────────────── запросы клиента → сервер ─────────────────────────
    // Прототип: доверенная LAN-сеть (план §3.4) — гейт «не сервер», остальное
    // на сервере не проверяется жёстко.

    /// <summary>Запросить смену рода игрока (клиент → сервер).</summary>
    public void RequestSetPlayerFaction(FactionId id)
    {
        if (IsAuthoritySide)
        {
            SetPlayerFactionAuthority(id);
            return;
        }
        var nm = NetworkManager.Instance;
        if (nm == null)
            return;
        nm.RpcId(1, nameof(RpcSetPlayerFactionRequest), (int)id);
    }

    /// <summary>Запрос объявить войну (клиент → сервер).</summary>
    public void RequestDeclareWar(FactionId a, FactionId b)
    {
        if (IsAuthoritySide)
        {
            DeclareWar(a, b);
            return;
        }
        var nm = NetworkManager.Instance;
        if (nm == null)
            return;
        nm.RpcId(1, nameof(RpcDeclareWarRequest), (int)a, (int)b);
    }

    /// <summary>Запрос разорвать союз (клиент → сервер).</summary>
    public void RequestBreakAlliance(FactionId a, FactionId b)
    {
        if (IsAuthoritySide)
        {
            BreakAlliance(a, b);
            return;
        }
        var nm = NetworkManager.Instance;
        if (nm == null)
            return;
        nm.RpcId(1, nameof(RpcBreakAllianceRequest), (int)a, (int)b);
    }

    /// <summary>Запрос NAP (клиент → сервер).</summary>
    public void RequestNap(FactionId a, FactionId b)
    {
        if (IsAuthoritySide)
        {
            SetNap(a, b);
            return;
        }
        var nm = NetworkManager.Instance;
        if (nm == null)
            return;
        nm.RpcId(1, nameof(RpcNapRequest), (int)a, (int)b);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
         TransferMode = MultiplayerPeer.TransferModeEnum.Reliable, TransferChannel = 1)]
    public void RpcSetPlayerFactionRequest(int factionId)
    {
        var nm = NetworkManager.Instance;
        if (nm == null || !nm.IsServer)
            return;
        if (nm.Multiplayer.GetRemoteSenderId() == 1)
            return; // сервер не подделывает «клиентский» запрос
        SetPlayerFactionAuthority((FactionId)factionId);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
         TransferMode = MultiplayerPeer.TransferModeEnum.Reliable, TransferChannel = 1)]
    public void RpcDeclareWarRequest(int a, int b)
    {
        var nm = NetworkManager.Instance;
        if (nm == null || !nm.IsServer)
            return;
        DeclareWar((FactionId)a, (FactionId)b);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
         TransferMode = MultiplayerPeer.TransferModeEnum.Reliable, TransferChannel = 1)]
    public void RpcBreakAllianceRequest(int a, int b)
    {
        var nm = NetworkManager.Instance;
        if (nm == null || !nm.IsServer)
            return;
        BreakAlliance((FactionId)a, (FactionId)b);
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
         TransferMode = MultiplayerPeer.TransferModeEnum.Reliable, TransferChannel = 1)]
    public void RpcNapRequest(int a, int b)
    {
        var nm = NetworkManager.Instance;
        if (nm == null || !nm.IsServer)
            return;
        SetNap((FactionId)a, (FactionId)b);
    }

    // ───────────────────────────── снимок ─────────────────────────────

    /// <summary>Собрать снимок всех пар (транспорт/панель).</summary>
    public FactionRelationsSnapshot BuildSnapshot()
    {
        var snap = new FactionRelationsSnapshot { PlayerFactionId = PlayerFactionId };
        foreach (var p in _pairs.Values)
        {
            var sp = new FactionPairSnapshot
            {
                A = p.A,
                B = p.B,
                AtWar = p.AtWar,
                InAlliance = p.InAlliance,
                Nap = p.NonAggressionPact,
                Trust = p.Trust,
                QuestDelta = QuestDeltas.Get(p.A, p.B),
            };
            foreach (var m in p.Modifiers)
                sp.Modifiers.Add(new FactionModifierEntry
                {
                    ModifierIndex = FactionModifierCatalog.IndexOf(m.Def),
                    Stack = m.Stack,
                    ExpiresAtSec = m.ExpiresAtSec,
                });
            snap.Pairs.Add(sp);
        }
        return snap;
    }

    /// <summary>Применить снимок (клиент: реконсиляция после запроса).</summary>
    public void ApplySnapshot(FactionRelationsSnapshot snap)
    {
        _pairs.Clear();
        PlayerFactionId = snap.PlayerFactionId;
        foreach (var sp in snap.Pairs)
        {
            var pair = GetOrCreatePair(sp.A, sp.B);
            pair.AtWar = sp.AtWar;
            pair.InAlliance = sp.InAlliance;
            pair.NonAggressionPact = sp.Nap;
            pair.Trust = sp.Trust;
            pair.Modifiers.Clear();
            foreach (var m in sp.Modifiers)
            {
                ModifierDef? def = null;
                try { def = FactionModifierCatalog.FindByIndex(m.ModifierIndex); }
                catch (ArgumentOutOfRangeException) { continue; }
                pair.Modifiers.Add(new ModifierInstance
                {
                    Def = def,
                    Stack = m.Stack < 1 ? 1 : m.Stack,
                    ExpiresAtSec = m.ExpiresAtSec,
                });
            }
        }
        RelationsChanged?.Invoke();
    }

    // ───────────────────────────── дебаг ─────────────────────────────

    private DebugButtonHandle? _cycleHandle;
    private DebugButtonHandle? _warHandle;
    private DebugButtonHandle? _peaceHandle;

    private void RegisterDebugEntries()
    {
        DebugInfoBus.RegisterInfoSource("Factions", BuildInfoText);
        _cycleHandle = DebugInfoBus.RegisterDebugButton("Cycle Faction", CyclePlayerFaction);
        _warHandle = DebugInfoBus.RegisterDebugButton("Declare War", DeclareWarNext);
        _peaceHandle = DebugInfoBus.RegisterDebugButton("Break Alliance", BreakAllianceNext);
    }

    private void RemoveDebugEntries()
    {
        if (_cycleHandle != null) DebugInfoBus.RemoveDebugButton(_cycleHandle);
        if (_warHandle != null) DebugInfoBus.RemoveDebugButton(_warHandle);
        if (_peaceHandle != null) DebugInfoBus.RemoveDebugButton(_peaceHandle);
    }

    private void CyclePlayerFaction()
    {
        var all = FactionIdColor.All;
        int next = (Array.IndexOf(all, PlayerFactionId) + 1) % all.Length;
        RequestSetPlayerFaction(all[next]);
        DebugInfoBus.Report($"Faction: {FactionIdColor.NameOf(PlayerFactionId)}");
    }

    /// <summary>Пара «игрок ↔ самая враждебная фракция» (для кнопок).</summary>
    private (FactionId a, FactionId b)? MostHostilePair()
    {
        (FactionId, FactionId)? best = null;
        float bestOp = float.MaxValue;
        foreach (var id in FactionIdColor.All)
        {
            if (id == PlayerFactionId)
                continue;
            float op = GetOpinion(PlayerFactionId, id);
            if (op < bestOp)
            {
                bestOp = op;
                best = (PlayerFactionId, id);
            }
        }
        return best;
    }

    private void DeclareWarNext()
    {
        if (MostHostilePair() is { } pair)
        {
            bool ok = DeclareWar(pair.a, pair.b);
            DebugInfoBus.Report(ok
                ? $"Война: {FactionIdColor.NameOf(pair.a)} ↔ {FactionIdColor.NameOf(pair.b)}"
                : "Война невозможна: сначала «Break Alliance» (Q3)");
        }
    }

    private void BreakAllianceNext()
    {
        if (MostHostilePair() is { } pair)
        {
            BreakAlliance(pair.a, pair.b);
            DebugInfoBus.Report($"Союз разорван: {FactionIdColor.NameOf(pair.a)} ↔ {FactionIdColor.NameOf(pair.b)}");
        }
    }

    private string BuildInfoText()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Моя фракция: {FactionIdColor.NameOf(PlayerFactionId)}");
        foreach (var p in Pairs)
        {
            if (p.A == FactionId.None || p.B == FactionId.None)
                continue;
            sb.AppendLine($"{FactionIdColor.NameOf(p.A)} ↔ {FactionIdColor.NameOf(p.B)}: " +
                          $"opinion {GetOpinion(p.A, p.B):+0;-0;0}, статус {StatusOf(p)}");
            if (p.AtWar) sb.Append(" [ВОЙНА]");
            if (p.InAlliance) sb.Append(" [СОЮЗ]");
            if (p.NonAggressionPact) sb.Append(" [NAP]");
            sb.AppendLine();
            float q = QuestDeltas.Get(p.A, p.B);
            if (Math.Abs(q) > 0.0001f)
                sb.AppendLine($"  quest-дельта {q:+0;-0;0}");
            foreach (var m in p.Modifiers)
                sb.AppendLine($"  • {m.Def.DisplayName} {m.Value:+0;-0;0}" +
                              (m.Stack > 1 ? $" (×{m.Stack})" : ""));
        }
        return sb.ToString();
    }
}