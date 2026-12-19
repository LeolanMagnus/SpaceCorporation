using System.Collections.Generic;
using Godot;

namespace SpaceCorporation;

// partial Ship: вырезано из Ship.cs при partial-декомпозиции.
public partial class Ship : RigidBody3D
{
    private MeshInstance3D? _aimBeam;
    // Ствол из сцены — начало луча; null, если в сцене нет узла Muzzle (тогда
    // луч рисуется от центра корпуса).
    private Node3D? _muzzle;
    // Этап «наводка»: орудие вынесено в отдельную сцену WeaponTurret.tscn
    // (инстанс "Weapon"): меш-турель + доворот ствола + срез Muzzle. null для
    // legacy-сцен без турели (тогда Muzzle — голый узел, луч от центра — нет).
    private WeaponTurret? _weapon;
    /// <summary>Направление прицела этого кадра (из AimPointWorld, уже в конусе
    /// «углов наводки») — им же доворачивается ствол локального пилота.</summary>
    private Vector3 _weaponAimDir = Vector3.Zero;
    /// <summary>ФАКТИЧЕСКАЯ точка прицела этого кадра для марки HUD (баг-фикс):
    /// попадание рейкаста курсора / позиция захваченной цели — а НЕ точка на
    /// фиксированной дистанции от ствола (из-за параллакса «камера ≠ срез ствола»
    /// такая марка не совпадала с рейкастом и висела выше цели). Вне сектора
    /// наводки — точка на границе конуса на глубине цели/курсора.</summary>
    private Vector3? _weaponAimMarker;
    /// <summary>Прицельная марка этого кадра в зоне поражения орудия: True —
    /// в конусе «углов наводки» есть фактическая цель/попадание рейкаста на
    /// дистанции не больше дальности оружия (маркер прицела реален); False —
    /// прицел ушёл за сектор наводки или в пустоту за пределами дальности
    /// (марка — точка «в никуда» на границе конуса/на дальности). Ставится
    /// вместе с <see cref="_weaponAimMarker"/> в AimPointWorld, читает HUD
    /// (<see cref="WeaponAimMarkerInRange"/>) для формы марки.</summary>
    private bool? _weaponAimMarkerInRange;

    // ─── Шаг 3.4: серверная авторизация выстрела (В17) ──────────────────────
    // Гейты В17: (1) стреляющий = пилот корабля (тот же гейт, что у ввода);
    // (2) не чаще FireCooldownSec (иначе спам RPC = флуд); (3) присланный
    // aimPoint согласован с СЕРВЕРНЫМ лучом носа (-Basis.Z) по углу в допуске
    // AimToleranceM. Состояние гейтов существует только на авторитете.
    /// <summary>Минимальный интервал между принятыми выстрелами (сек), гейт
    /// В17 п.2. Сервер отсчитывает от момента последнего ПРИНЯТОго выстрела.</summary>
    [Export] public float FireCooldownSec = 0.2f;
    /// <summary>Угловой допуск (рад) сверки клиентского `aimPoint` с серверным
    /// лучом носа (В17 п.3): точка обязана лежать в конусе AimToleranceM вокруг
    /// серверного `-Basis.Z`. По умолчанию 0.15 рад ≈ 8.6°.</summary>
    [Export] public float AimToleranceM = 0.15f;

    private double _lastFireTimeSec;      // время последнего принятого выстрела
    private bool _hasLastFireTime;        // был ли хотя бы один принятый выстрел
    private uint _lastAcceptedFireTick;   // монотонность тика выстрела (как тик ввода)
    private bool _hasAcceptedFireTick;    // задан ли уже эталонный тик выстрела

    // ─── Шаг 3.5: серверный хитскан (В17 п.3, §3.5 п.3 — НЕ в обработчике RPC) ──
    /// <summary>Дальность хитскан-луча (м). Конец луча = серверный `Muzzle` +
    /// серверный `shipForward (-Basis.Z) * LaserRange`. Риск №3 плана: хитскан
    /// обязан читаться ПОСЛЕ шага физики — поэтому принятый выстрел кладётся в
    /// очередь и исполняется в `_PhysicsProcess` авторитета, а не в `AcceptFireFrom`.</summary>
    [Export] public float LaserRange = 400f;

    /// <summary>Урон лазера по мишени (шаг 3.6): Hp -= FireDamage при каждом
    /// подтверждённом сервером попадании. Единственный источник истины по урону —
    /// сервер; `Hp` уходит пирам ТОЛЬКО репликой (риск №5: второй источник истины
    /// запрещён — в `RpcOnHitConfirmed` `damage` нужен картинке, не счёту HP).</summary>
    [Export] public int FireDamage = 25;

    /// <summary>Множитель времени жизни визуальной линии (этап 6 п.3, 9dec6eb):
    /// 0.5 — вспышка вчетверо... вдвое короче базовой `AimingBeamLifetime`.
    /// Тест п.17Stage3 проверяет удаление луча между 0.1 и 0.2 с именно по нему.</summary>
    public const double AimingBeamLifetimeFactor = 0.5;

    // ─── Этап 6, шаг 4: орудие из каталога (WeaponTypes.cs) ────────────────────
    // Числа боя переехали в спецификацию оружия: дальность = RangeM, урон по
    // корпусу = HullDamage, интервал = FireIntervalSec (обратная частота
    // выстрелов). Экспорты выше остаются рабочими полями — они зеркалятся
    // спецификацией при смене типа корабля (`ApplyWeaponSpec`), поэтому тесты
    // (прямая запись `FireDamage`/`FireCooldownSec`) не ломаются.
    /// <summary>Спецификация орудия корабля (из `ShipTypeSpec.Weapon`).
    /// Щит/энергия читаются из неё напрямую в момент удара/выстрела.</summary>
    public WeaponSpec Weapon = WeaponCatalog.DefaultWeaponSpec;

    /// <summary>Применить орудие: зеркалим дальность/интервал/урон по корпусу
    /// в рабочие поля и запоминаем спецификацию (щит/энергия — из неё).
    /// Этап «наводки»: «углы наводки» оружия (AimLimitRad) становятся и
    /// серверным угловым допуском В17 п.3 (AimToleranceM): конус, за который
    /// ствол не заходит при наводке, — ровно тот, который принимает сервер.
    /// Турель (если стоит в сцене) перекрашивается под орудие — единая точка
    /// оснащения, задел под замену снаряжения корабля.</summary>
    public void ApplyWeaponSpec(WeaponSpec spec)
    {
        Weapon = spec ?? WeaponCatalog.DefaultWeaponSpec;
        FireCooldownSec = Weapon.FireIntervalSec;
        LaserRange = Weapon.RangeM;
        FireDamage = Weapon.HullDamage;
        AimToleranceM = Weapon.AimLimitRad;
        _weapon?.ApplyWeapon(Weapon);
    }

    // ─── Этап «наводка»: смена орудия (задел под замену оснащения корабля) ───

    /// <summary>Текущий тип орудия корабля (для дебаг-переключателя и будущей
    /// смены оснащения: реплика байта — NetState.WeaponTypeValue).</summary>
    public WeaponType CurrentWeaponType => Weapon.Type;

    /// <summary>Последний увиденный байт реплики орудия (255 = ещё не видел) —
    /// опрос по образцу PollShipTypeReplica.</summary>
    private byte _lastWeaponReplica = 255;

    /// <summary>ЕДИНСТВЕННАЯ точка смены орудия корабля: применяет спецификацию
    /// (дальность/интервал/урон/углы наводки/цвета) и перекрашивает меш турели.
    /// Сеть: RequestWeaponType (пилот) → сервер пишет реплику → все пиры видят
    /// по байту; offline/host — сразу. Дебаг-кнопка «Switch Weapon» циклично
    /// зовёт именно RequestWeaponType (прототип замены оснащения корабля).</summary>
    public void EquipWeapon(WeaponType type)
        => ApplyWeaponSpec(WeaponCatalog.Find(type));

    /// <summary>Запросить орудие (дебаг-панель локального пилота; в будущем —
    /// замена оснащения). Запрос — только от локального пилота этого корабля,
    /// по образцу RequestShipType: offline — сразу, хост-авторитет — серверная
    /// истина, пилот-клиент — RPC с гейтом пилота на сервере (без предсказания).</summary>
    public void RequestWeaponType(WeaponType type)
    {
        if (!IsLocalPilot)
        {
            GD.PrintErr($"ship: RequestWeaponType({type}) — локальный игрок не пилот " +
                        $"этого корабля (pilot = {PilotPeerId}) — отказ");
            return;
        }
        if (Net == null)
        {
            EquipWeapon(type); // offline-корпус без NetState: применяем локально
            return;
        }
        if (HasAuthority)
        {
            ApplyServerWeaponType((byte)type);
            return;
        }
        RpcSetWeaponTypeRpc((byte)type);
    }

    /// <summary>Серверный приём смены орудия от пилота. Гейт и транспорт — как у
    /// RpcSetShipTypeRpc: только пилот, надёжный канал 1.</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
         TransferMode = MultiplayerPeer.TransferModeEnum.Reliable, TransferChannel = 1)]
    public void RpcSetWeaponTypeRpc(byte typeValue)
    {
        int sender = Multiplayer.GetRemoteSenderId();
        if (sender != PilotPeerId)
        {
            GD.PrintErr($"ship: RpcSetWeaponType от пира {sender}, а пилот = " +
                        $"{PilotPeerId} — отказ (не пилот не меняет орудие)");
            return;
        }
        ApplyServerWeaponType(typeValue);
    }

    /// <summary>Серверная истина: записать орудие в реплику и применить к себе
    /// (реплика разойдётся по пирам сама, spawn + OnChange).</summary>
    private void ApplyServerWeaponType(byte typeValue)
    {
        var spec = WeaponCatalog.FindByByte(typeValue);
        if (typeValue != (byte)spec.Type)
            GD.PrintErr($"ship: неизвестный байт орудия {typeValue} — применяем " +
                        $"{spec.DisplayName} (запись каталога по умолчанию)");
        if (Net == null) return;
        Net.WeaponTypeValue = (byte)spec.Type;
        if (_lastWeaponReplica != (byte)spec.Type)
        {
            _lastWeaponReplica = (byte)spec.Type;
            if (Weapon.Type != spec.Type)
                EquipWeapon(spec.Type);
        }
    }

    /// <summary>Опросить байт реплики орудия и применить смену у не-авторитета
    /// (и у авторитета, если реплика пришла извне). Паттерн PollShipTypeReplica:
    /// OnChange-дельта меняет свойство без callback — сверяем байт за физшаг.</summary>
    private void PollWeaponReplica()
    {
        if (Net == null || Net.WeaponTypeValue == _lastWeaponReplica)
            return;
        _lastWeaponReplica = Net.WeaponTypeValue;
        var spec = WeaponCatalog.FindByByte(Net.WeaponTypeValue);
        if (Weapon.Type != spec.Type)
            EquipWeapon(spec.Type);
    }

    /// <summary>Следующий тип орудия каталога по кругу (дебаг-переключатель):
    /// список — WeaponCatalog.Types, порядок = порядок записей каталога.</summary>
    public WeaponType NextWeaponType()
    {
        var types = WeaponCatalog.Types;
        for (int i = 0; i < types.Length; i++)
            if (types[i].Type == Weapon.Type)
                return types[(i + 1) % types.Length].Type;
        return types[0].Type;
    }

    /// <summary>Принятые, но ещё не исполненные запросы выстрела: тик + мировая
    /// точка прицела (она уже прошла угловую сверку В17 п.3). Исполняются и
    /// очищаются только авторитетом в `_PhysicsProcess`.</summary>
    private readonly Queue<(uint tick, Vector3 aimPoint)> _pendingFires = new();

    /// <summary>Событие «попадание в мишень подтверждено сервером» (шаг 3.5):
    /// `(targetNetId, tick, hitPoint)`. Шов автотеста п.21-п.23; в шаге 3.6 его
    /// же сервер превратит в `RpcOnHitConfirmed` + урон. Станция (слой Station)
    /// попаданием в мишень НЕ считается — событие не стреляет.</summary>
    public event System.Action<int, uint, Vector3>? HitConfirmed;

    /// <summary>
    /// Шаг 4.8: серверная смерть корабля (Hp<=0 после урона от станции).
    /// По образцу ветки `target.Hp <= 0` у мишени (QueueFree + печать).
    /// Вызывается только с сервера-авторитета (_IntegrateForces/HandleStationContacts
    /// гейтятся авторитетом), поэтому сам метод авторитет не проверяет.
    /// Пилот снимается присваиванием PilotPeerId = 0 (не через SetPilot — корабль
    /// всё равно удаляется, рассылать нового пилота незачем). Пристёгнутый игрок
    /// отпускается в _ExitTree (§3.9 п.16) ДО удаления узла — капсула не виснет.
    /// Удаление корабля реплицируется спавнером (spawner-реплика QueueFree), поэтому
    /// у не-авторитета корабль исчезнет тем же путём, что и у сервера (п.22).
    /// </summary>
    private void ServerDieShip()
    {
        if (IsQueuedForDeletion() || !IsNodeReady())
            return; // уже умирает — не повторять

        PilotPeerId = 0; // п.21: после Hp=0 у сервера пилот снят (0 = не назначался)
        GD.Print($"ship#{Net?.ShipNetId ?? 0}: уничтожен (Hp<=0) — сервер удаляет узел");
        QueueFree();
    }

    /// <summary>
    /// Мышиная дельта от сборщика (шаг 2.2.2). Копим до физического шага:
    /// `InputEventMouseMotion` приходит чаще, чем 60 Гц, и терять её нельзя.
    ///
    /// Гейт — НЕ режим мыши: в headless `Input.MouseMode` не меняется (проба
    /// `tests/probes/ProbeMousePick.tscn`), поэтому гейт по нему нельзя ни
    /// проверить автотестом, ни использовать как единственный признак. Гейт —
    /// «курсор смотрит на корабль» (луч камеры проходит ближе `AimRadiusM` к
    /// центру корпуса): он работает и в `Captured` (виртуальный курсор в центре
    /// окна, камера смотрит на корпус → прицел активен), и в `Visible` (курсор
    /// на UI-панели → прицел отключён), и в headless.
    /// </summary>
    internal void HandleMouseMotion(InputEventMouseMotion m)
    {
        // Блок A (eva-plan): накопление курсора живёт в `PilotInput` — там же,
        // где его читает look-канал и (п.6) прицел-визуал/скафандр. Флаг
        // `Active` collector'а = `IsLocalPilot` (п.16: позиция курсора и бит
        // «курсор есть» пишутся под ОДНИМ гейтом), поэтому чужой пир не копит
        // прицел к чужому кораблю. `LastMousePx` пишется всегда: выстрел
        // (RequestFire) восстанавливает луч по последней позиции, даже если в
        // момент клика мышь не двигалась.
        _pilotInput.Active = IsLocalPilot;
        _pilotInput.InteractionMode = IsInteractionMode;
        _pilotInput.HandleMouse(m, ViewportSize);
    }

    /// <summary>Экранный курсор пилота (пиксели) — точка, из которой восстанавливают
    /// луч прицела (п.6 eva-plan: пиксель-пер-клик скафандра берёт ЛУЧ ИЗ ЭТОЙ ЖЕ
    /// камеры и тех же координат, второй copies быть не должно). Пусто/ноль, если
    /// мышь ни разу не приходила.</summary>
    public Vector2 AimCursorPx => _pilotInput.LastMousePx;

    /// <summary>Смотрит ли курсор на корабль: расстояние от центра корпуса до
    /// луча камеры, восстановленного из экранных координат курсора (метры).
    /// Без камеры гадаем нечем — считаем, что пилот целивается в свой корабль
    /// (в offline камера есть всегда, так что ветка — только страховка).</summary>
    private bool AimOnShip(Vector2 screenPos)
    {
        Camera3D? cam = GetViewport()?.GetCamera3D();
        if (cam == null)
            return true;

        Vector3 o = cam.ProjectRayOrigin(screenPos);
        Vector3 d = cam.ProjectRayNormal(screenPos);
        Vector3 w = GlobalPosition - o;
        float t = w.Dot(d);
        return (o + d * t - GlobalPosition).Length() <= AimRadiusM;
    }

    // ───────────────────────── Шаг 3.3: выстрел (визуал) ──────────────────────
    //
    // Точка входа выстрела. Пока (шаг 3.3) только визуал: луч от ствола до точки
    // прицела, картинка живёт AimingBeamLifetime секунд и удаляется сама. Реального
    // подсчёта попадания здесь НЕТ (хитскан — шаг 3.5, урон/подтверждение — шаг 3.6).
    // Гейты ровно те же, что у доворота носа: локальный пилот + режим пилотирования
    // + «курсор смотрит на корабль». Иначе ЛКМ, например в режиме взаимодействия
    // (клики по UI), породила бы ложные лучи.

    /// <summary>Гейты выстрела, НЕ связанные с прицельным лучом камеры:
    /// «локальный пилот» + «не режим взаимодействия». Разделены с AimOnShip
    /// именно для шва п.17: в headless камера есть (current=true у камеры
    /// игрока/фолбэка), и экранный курсор (0,0) в неё не целится, поэтому
    /// aim-гейт блокировал бы seam. AimOnShip — тот же гейт, что у доворота
    /// носа, его корректность покрыта стадией 2; здесь проверяем сам луч.</summary>
    private bool FireGatesNonAim() => IsLocalPilot && !IsInteractionMode;

    /// <summary>Запрос выстрела локального пилота (ЛКМ через ShipMouseCatcher).
    /// Гейты + визуал луча. Публично — чтобы тест мог позвать тот же путь кода
    /// без эмуляции клика (шов <see cref="TestFireRequest"/>). true — выстрел
    /// отправлен/поставлен в очередь (по нему же автоогонь зажатым ЛКМ).</summary>
    public bool RequestFire()
    {
        if (!FireGatesNonAim())
            return false;
        if (!AimOnShip(_pilotInput.LastMousePx))
            return false;
        // BUG-015: луч рисуется ТОЛЬКО на состоявшемся выстреле. Порядок был
        // обратный (ShowAimingBeam до TryFire): при зажатым ЛКМ (автоогонь)
        // RequestFire вызывается каждый физшаг, и луч перерисовывался даже
        // когда TryFire отказывал по кулдауну/энергии — визуал лился
        // непрерывной линией весь зажим вместо дискретных вспышек по темпу
        // орудия. Плюс трасса рисуется тем же aimPoint, что ушёл в хитскан
        // (турель → точка хитскана).
        if (!TryFire(out Vector3 aim))
            return false;
        ShowAimingBeam(aim);
        return true;
    }

    // Этап 6, шаг 5: зажатое ЛКМ = автоогонь с частотой орудия. Pressed в
    // ShipMouseCatcher поднимает флаг и делает первый выстрел сразу; каждый
    // физшаг (оба ролевых блока в `_PhysicsProcess`) флаговый путь зовёт
    // RequestFire — кулдаун `FireCooldownSec` внутри TryFire держит темп
    // ровно `Weapon.RatePerSec`. Released флаг снимает.
    private bool _fireHeld;
    public void SetFireHeld(bool held) => _fireHeld = held;

    /// <summary>Мировая точка выстрела (для сетевого гейта В17 п.3 и локального
    /// хитскана), этап 6 (шаг 5): совпадает с маркой прицела на HUD. Приоритет:
    ///  1) ЗАХВАЧЕННАЯ цель (Tab, `TargetingService`) — та же математика, что и
    ///     у курсора (этап «наводки», унификация ветвей): внутри конуса «углов
    ///     наводки» — точка = сама цель; вне конуса — направление схлопывается
    ///     на границу (марка и ствол «следят» за целью с края сектора, а не
    ///     убегают на курсор). Раньше был исторический допуск `AimToleranceM *
    ///     0.9` и провал на курсор вне него — теперь единый конус
    ///     `Weapon.AimLimitRad` = серверный `AimToleranceM` (гейт В17 п.3
    ///     принимает границу: сравнение строго «больше допус ка»).</summary>
    ///  2) ТОЧКА ПОПАДАНИЯ РЕЙКАСТА ИГРОКА (камера → курсор, маска `LaserMask`,
    ///     своё тело исключено) — ровно туда, куда игрок навёл перекрестие на
    ///     объект (фикс бага «хитскан не в точку перекрестия»: раньше целью
    ///     была дальняя точка луча камеры на дистанции `LaserRange`, и из-за
    ///     параллакса «ствол ≠ камера» луч от ствола к этой дальней точке
    ///     проходил МИМО объекта, в который реально уперлось перекрестие);
    ///     если рейкаст в пустоту — точка на луче камеры на `LaserRange`;
    ///  3) фолбэк — нос `-Basis.Z` на длину луча (headless/без курсора).
    ///
    /// Этап «наводка» (docs/weapon-aim-plan.md): направление хитскана ограничивается
    /// конусом «углов наводки» орудия (`Weapon.AimLimitRad`) вокруг носа: если курсор
    /// вышел за угол, точка остаётся на ЛОСЬ «ствол → курсор» до границы конуса —
    /// то есть прицельная точка уходит на край возможного поворота ствола, не сходя
    /// с линии «центр экрана → курсор» (в проекции камеры — та же линия). Итоговое
    /// направление кешируется в `_weaponAimDir` — тем же направлением доворачивается
    /// ствол турели (один источник правды: марка HUD, ствол и хитскан совпадают).</summary>
    public Vector3 AimPointWorld()
    {
        Vector3 origin = BeamOriginGlobal();
        Vector3 fwd = -GlobalTransform.Basis.Z;

        if (LockedTargetPos(out Vector3 targetPos))
        {
            Vector3 to = targetPos - origin;
            if (to.LengthSquared() > 1e-6f)
            {
                // Единый конус с ветвью курсора: внутри — цель как есть,
                // снаружи — граница «углов наводки» в плоскости (нос, цель).
                // Сравнение «внутри» — по углу (не float-== нормализованных!).
                float depth = to.Length();
                _weaponAimDir = WeaponAim.ClampToCone(fwd, to, Weapon.AimLimitRad);
                bool inside = fwd.AngleTo(to / depth) <= Weapon.AimLimitRad + 1e-4f;
                // Марка HUD = фактическая точка прицела: позиция цели (внутри
                // сектора) или точка на границе конуса на глубине цели — марка
                // сидит НА цели, а не на фиксированной дистанции от ствола.
                _weaponAimMarker = inside
                    ? targetPos
                    : origin + _weaponAimDir * Mathf.Min(depth, LaserRange);
                // Марка «в зоне поражения»: цель захвачена ИЛИ в секторе наводки,
                // И на дистанции не дальше дальности орудия.
                _weaponAimMarkerInRange = inside && depth <= LaserRange;
                return inside
                    ? targetPos
                    : origin + _weaponAimDir * LaserRange;
            }
        }

        Camera3D? cam = GetViewport()?.GetCamera3D();
        // Режим взаимодействия (ТЗ «марка в INTERACT): курсор — НЕ прицел:
        // рейкаст от мыши пропускается, марка держится на захваченной цели
        // (ветка выше) либо сводится к направлению ствола по умолчанию (низ).
        if (cam != null && !IsInteractionMode && _pilotInput.LastMousePx != Vector2.Zero)
        {
            Vector2 px = _pilotInput.LastMousePx;
            Vector3 o = cam.ProjectRayOrigin(px);
            Vector3 d = cam.ProjectRayNormal(px);
            Vector3 far = o + d * LaserRange;

            // Точка прицела = фактическое попадание рейкаста игрока (камера →
            // курсор) в объект, а не дальняя точка луча: только она совпадает с
            // тем, куда смотрит перекрестие. Направление хитскана «ствол → эта
            // точка» проходит через объект; `to` хитскана дальше точки, поэтому
            // луч гарантированно накрывает цель.
            Vector3 aimTarget = far;
            var space = GetWorld3D()?.DirectSpaceState;
            if (space != null)
            {
                var exclude = new Godot.Collections.Array<Rid> { GetRid() };
                var query = PhysicsRayQueryParameters3D.Create(
                    o, far, CollisionLayers.LaserMask, exclude);
                Godot.Collections.Dictionary hit = space.IntersectRay(query);
                if (hit.Count > 0)
                    aimTarget = hit["position"].AsVector3();
            }

            Vector3 aimDir = aimTarget - origin;
            if (aimDir.LengthSquared() > 1e-6f)
            {
                // «Углы наводки» орудия: направление вне конуса схлопывается на
                // границу конуса в плоскости «нос → курсор» (WeaponAim.ClampToCone).
                _weaponAimDir = WeaponAim.ClampToCone(fwd, aimDir, Weapon.AimLimitRad);
                // Марка HUD = фактическая точка прицела (попадание рейкаста),
                // а не точка на фиксированной дистанции от ствола: иначе из-за
                // параллакса «камера ≠ срез ствола» марка не совпадает с
                // рейкастом и висит выше цели. Вне конуса — точка на границе
                // конуса на глубине точки прицела (та же линия «ствол → цель»).
                float depth = aimTarget.DistanceTo(origin);
                bool inside = fwd.AngleTo(aimDir.Normalized()) <= Weapon.AimLimitRad + 1e-4f;
                _weaponAimMarker = inside
                    ? aimTarget
                    : origin + _weaponAimDir.Normalized() * Mathf.Min(depth, LaserRange);
                // Марка «в зоне поражения»: ствол смотрит на неё в секторе
                // наводки, а рейкаст не длиннее дальности орудия (дальняя точка
                // луча как раз на дальности — считается дострелимой).
                _weaponAimMarkerInRange = inside && depth <= LaserRange + 1f;
                return origin + _weaponAimDir * LaserRange;
            }
        }

        _weaponAimDir = fwd;
        // Марка «ствол по умолчанию» (низ): вдоль носа на дальности орудия —
        // на экране у центра; в секторе и на границе дальности → «в зоне».
        _weaponAimMarker = origin + fwd * LaserRange;
        _weaponAimMarkerInRange = true;
        return origin + fwd * AimingBeamLength;
    }

    /// <summary>Мировая точка прицела орудия для HUD (марка на экране): ФАКТИЧЕСКАЯ
    /// точка прицела этого кадра — попадание рейкаста курсора / позиция цели
    /// (баг-фикс: раньше марка пересчитывалась на фиксированной дистанции от
    /// ствола и из-за параллакса «камера ≠ ствол» не совпадала с рейкастом).
    /// null, если орудие ещё ни разу не целилось.</summary>
    public Vector3? WeaponAimPointWorld()
    {
        if (_weaponAimDir == Vector3.Zero)
            return null;
        // Если рейкаст этого кадра ещё не выполнялся (физшаг раньше HUD), марка
        // — вдоль направления ствола на дистанции прицела (линия та же).
        return _weaponAimMarker ?? (BeamOriginGlobal() + _weaponAimDir * LaserRange);
    }

    /// <summary>Точка прицела этого кадра ПОПАДАЕТ в зону поражения орудия:
    /// ствол довернут на неё внутри «углов наводки» и дистанция не больше
    /// дальности оружия. HUD рисует по этому флагу форму марки: круг — внутри
    /// зоны, круг с косым крестом — снаружи (марка «в никуда»). null — прицел
    /// ещё не считан в этом кадре (HUD держит форму прошлого кадра).</summary>
    public bool? WeaponAimMarkerInRange() => _weaponAimMarkerInRange;

    /// <summary>Доворот ствола турели за прицелом (локальный пилот, этап «наводки»):
    /// пересчитывает точку прицела (AimPointWorld — со схлопыванием по «углам
    /// наводки») и ставит ствол по полученному направлению. Один дешёвый рейкаст
    /// раз в физшаг — тот же порядок, что у прицела-визуала. Без турели/без пилота
    /// — no-op. В режиме взаимодействия НЕ пропускается: там AimPointWorld не
    /// смотрит на мышь (рейкаст от курсора отсечён внутри), марка и ствол
    /// следуют за захваченной целью либо сводятся к носу (ствол по умолчанию).</summary>
    private void AimTurretLocal()
    {
        if (_weapon == null || !IsLocalPilot)
            return;
        AimPointWorld(); // обновляет _weaponAimDir (в конусе орудия)
        if (_weaponAimDir != Vector3.Zero)
            _weapon.AimBarrel(_weaponAimDir);
    }

    /// <summary>Мировая позиция цели, захваченной локальным пиром (Tab):
    /// `TargetingService` живёт на HudLayer (картинка пира), поэтому ищем её
    /// по имени в дереве. У сервера (headless) её нет — метод возвращает false,
    /// и серверный путь опирается на присланный `aimPoint`.</summary>
    private bool LockedTargetPos(out Vector3 pos)
    {
        pos = Vector3.Zero;
        var svc = GetTree()?.Root.FindChild("TargetingService", true, false) as TargetingService;
        if (svc == null || svc.TargetNode == null || !GodotObject.IsInstanceValid(svc.TargetNode))
            return false;
        return TargetingService.WorldPosOf(svc.TargetNode, out pos);
    }

    /// <summary>Запуск выстрела после визуала (исправленный баг: раньше `RequestFire`
    /// рисовал только луч и никогда не звал хитскан — урон не проходил ни в offline,
    /// ни в сети). Развилка по роли процесса (<see cref="NetworkManager.IsAuthoritySide"/>):
    ///  - авторитетная сторона (offline/хост-пилот): тот же кулдаун `FireCooldownSec`,
    ///    что у серверного гейта, и прямой `Enqueue` в очередь хитскана (исполнится в
    ///    `_PhysicsProcess`); в offline `AcceptFireFrom` отсечён гейтом `IsServer`,
    ///    поэтому локальный путь обязателен;
    ///  - клиент-пилот: `SubmitFireToServer` (надёжный RPC, канал 1) — сервер проверит
    ///    намерение (В17) и сам посчитает хитскан/урон (единый источник истины).</summary>
    private bool TryFire()
        => TryFire(out _);

    /// <summary>То же, но при успехе отдаёт aimPoint, с которым реально ушёл
    /// выстрел (он же цель хитскана на авторитете), — чтобы трассер рисовался
    /// ровно туда, куда полетел луч (BUG-015: визуал = турель → точка
    /// хитскана, и только на состоявшемся выстреле).</summary>
    private bool TryFire(out Vector3 aimPoint)
    {
        aimPoint = Vector3.Zero;
        var nm = NetworkManager.Instance;
        if (nm == null || Net == null || Net.ShipNetId == 0)
            return false; // нет адреса — выстрел нечем ни засчитать, ни адресовать

        // Кулдаун на обеих сторонах (как гейт В17 п.2) — клиент так же троттлит RPC.
        double now = Time.GetTicksMsec() / 1000.0;
        if (_hasLastFireTime && now - _lastFireTimeSec < FireCooldownSec)
            return false;

        // Этап 6, шаг 4: энергия орудия (`Weapon.EnergyCost`, каталог оружия).
        // Сторона-клиент НЕ списывает энергию: списывает сервер (единый источник
        // истины) и догоняет клиента репликацией. Нет узла здоровья (TestStand) —
        // гейт пропускается, как и в серверных гейтах В17.
        var health = GetNodeOrNull<ShipHealthState>("ShipHealthState");
        if (health != null && health.Energy < Weapon.EnergyCost)
            return false; // энергии на выстрел не хватает — выстрела нет

        aimPoint = AimPointWorld();
        if (nm.IsAuthoritySide)
        {
            uint tick = (uint)Mathf.Max(0, Net.SimTick);
            _lastAcceptedFireTick = tick;
            _hasAcceptedFireTick = true;
            _lastFireTimeSec = now;
            _hasLastFireTime = true;
            AcceptedFireCount++;
            ShotsFired++;
            _pendingFires.Enqueue((tick, aimPoint));
        }
        else
        {
            // Клиент: сервер засчитает выстрел; локально запоминаем время, чтобы
            // троттлить спам RPC с той же периодичностью, что гейт сервера.
            _lastFireTimeSec = now;
            _hasLastFireTime = true;
            SubmitFireToServer(aimPoint);
        }

        // Звук выстрела (docs/audio-plan.md шаг 3): здесь, а не в серверном
        // приёме — гейты (кулдаун/энергия) уже пройдены. Точка события — СРЕЗ
        // СТВОЛА (BeamOriginGlobal), а НЕ точка прицела: aimPoint на полной
        // дальности LaserRange (~400 м) лежит за MaxDistance=220 у пула SFX,
        // и 3D-аттенюация глушила выстрел почти в ноль (второй слой бага
        // «выстрел не слышен»). Ствол рядом с камерой стреляющего — пик слышен;
        // удалённым пирам слышно тоже (позиция ригидблока реплицируется).
        // Игровая логика звук не читает — сеть не трогается.
        AudioManager.Instance?.PlaySfx(AudioManager.Instance.Shot, BeamOriginGlobal(), -1f);

        return true;
    }

    /// <summary>Тот же путь кода, что у ЛКМ, но БЕЗ aim-гейта (шов п.17): мышь
    /// в headless эмулировать нельзя, а current-камера перехватывает прицел по
    /// пикселю. Seam оставляет гейты «локальный пилот» и «взаимодействие» —
    /// именно их и проверяет п.17 (в Interaction луча нет).</summary>
    public void TestFireRequest()
    {
        if (!FireGatesNonAim())
            return;
        ShowAimingBeam();
    }

    // ─── Шаг 3.4: RPC выстрела + серверная авторизация (В15 п.1, В17) ────────

    /// <summary>Клиент-пилот: послать серверу намерение выстрелить в мировую
    /// точку `aimPoint` (та, куда смотрит прицел). Сервер проверит намерение и
    /// сам решит, был ли выстрел (хитскан — шаг 3.5). Адресуется по ShipNetId.</summary>
    private void SubmitFireToServer(Vector3 aimPoint)
    {
        if (Net == null || Net.ShipNetId == 0)
            return; // нет адреса — выстрел адресовать нечем
        uint tick = (uint)Mathf.Max(0, Net.SimTick);
        RpcId(1, nameof(RpcRequestFire), Net.ShipNetId, tick, aimPoint);
    }

    /// <summary>Шов автеста (по образцу `TestSubmitInput`, §3.9 п.15): «запрос
    /// выстрела пришёл от пира X» без UDP. Тест зовёт тот же серверный гейт
    /// `AcceptFireFrom`, что и боевой RPC — проверяется боевой код, а не копия.
    /// `shipNetId` берётся из адреса этого корабля (RPC адресуются по адресу).</summary>
    public bool TestFire(int senderPeer, uint tick, Vector3 aimPoint)
        => AcceptFireFrom(senderPeer, Net?.ShipNetId ?? 0, tick, aimPoint);

    /// <summary>Серверный приём запроса выстрела от пилота (гейты В17). Атрибут
    /// как у `SubmitInputToServer` (В15 п.1): AnyPeer, CallLocal=false, надёжный,
    /// канал 1 — выстрелы редки и терять их нельзя, в отличие от кадров ввода.</summary>
    [Rpc(MultiplayerApi.RpcMode.AnyPeer, CallLocal = false,
         TransferMode = MultiplayerPeer.TransferModeEnum.Reliable, TransferChannel = 1)]
    public void RpcRequestFire(int shipNetId, uint tick, Vector3 aimPoint)
    {
        AcceptFireFrom(Multiplayer.GetRemoteSenderId(), shipNetId, tick, aimPoint);
    }

    /// <summary>Серверные гейты выстрела + учёт. Возвращает true, если выстрел
    /// принят. Гейты (В17): только сервер и авторитет; адрес корабля; отправитель
    /// = пилот; монотонность тика; кулдаун `FireCooldownSec`; угловая сверка
    /// `aimPoint` с СЕРВЕРНЫМ лучом носа (`-Basis.Z`) в допуске `AimToleranceM`.
    /// Счётчики принявших/отклонённых — для assert'ов п.18-п.20.</summary>
    private bool AcceptFireFrom(int senderPeer, int shipNetId, uint tick, Vector3 aimPoint)
    {
        if (NetworkManager.Instance is not { IsServer: true })
            return false; // только сервер авторизует выстрел (В14=B)
        if (Net == null || Net.ShipNetId != shipNetId)
            return false; // выстрел про другой корабль (адрес важнее пути)
        if (!HasAuthority)
        {
            GD.PrintErr($"ship#{Net.ShipNetId}: запрос выстрела пришёл пиру, который не " +
                        $"является авторитетом корабля (auth = {GetMultiplayerAuthority()}) — отказ");
            RejectedFireCount++;
            return false;
        }

        if (senderPeer != PilotPeerId)
        {
            GD.PrintErr($"ship#{Net.ShipNetId}: запрос выстрела от пира {senderPeer}, а пилот " +
                        $"= {PilotPeerId} — отказ (В17 п.1)");
            RejectedFireCount++;
            return false;
        }

        // Монотонность тика по образцу ввода: устаревший/дубликат выстрела — отказ.
        if (_hasAcceptedFireTick && tick <= _lastAcceptedFireTick)
        {
            RejectedFireCount++;
            return false;
        }

        // Гейт В17 п.2 — кулдаун: не чаще FireCooldownSec от последнего ПРИНЯТОго.
        // Отсчёт от серверных часов (одни часы у авторитета), поэтому тест
        // укладывается в допуск, чередуя тики и кадры.
        if (_hasLastFireTime)
        {
            double now = Time.GetTicksMsec() / 1000.0;
            if (now - _lastFireTimeSec < FireCooldownSec)
            {
                RejectedFireCount++;
                return false;
            }
        }

        // Гейт В17 п.3 — сверка намерения с СЕРВЕРНЫМ лучом носа. Сервер стреляет
        // по своему `-Basis.Z`, а чужая точка годится лишь подтвердить намерение:
        // если вектор к aimPoint вне конуса AimToleranceM вокруг носа — отказ.
        Vector3 serverForward = -GlobalTransform.Basis.Z;
        Vector3 toAim = aimPoint - BeamOriginGlobal();
        if (toAim.LengthSquared() < 1e-6f ||
            serverForward.AngleTo(toAim.Normalized()) > AimToleranceM)
        {
            GD.PrintErr($"ship#{Net.ShipNetId}: aimPoint вне допуска {AimToleranceM:F3} рад " +
                        $"от серверного носа — отказ (В17 п.3)");
            RejectedFireCount++;
            return false;
        }

        // Этап 6, шаг 4: энергия орудия (`Weapon.EnergyCost`, каталог оружия).
        // Сервер — единственный списывающий: гейт по энергии + списание при
        // ПРИНЯТИИ выстрела. Нет узла здоровья (TestStand) — гейт пропускается.
        var fireHealth = GetNodeOrNull<ShipHealthState>("ShipHealthState");
        if (fireHealth != null && fireHealth.Energy < Weapon.EnergyCost)
        {
            RejectedFireCount++;
            return false; // энергии не хватило — выстрел отклонён
        }

        // Все гейты пройдены — выстрел принят. Кладём в очередь хитскана (риск
        // №3 плана: сам луч исполнится в `_PhysicsProcess` авторитета, а не здесь),
        // урон и RPC подтверждения добавит шаг 3.6.
        _lastAcceptedFireTick = tick;
        _hasAcceptedFireTick = true;
        _lastFireTimeSec = Time.GetTicksMsec() / 1000.0;
        _hasLastFireTime = true;
        AcceptedFireCount++;
        ShotsFired++;
        // Списываем энергию после принятия (сторона авторитета — тот, кто решает).
        if (fireHealth != null)
            fireHealth.Energy -= Weapon.EnergyCost;
        _pendingFires.Enqueue((tick, aimPoint));
        return true;
    }

    /// <summary>Сколько выстрелов принял/отклонил сервер (автотесты п.18-п.20) и
    /// сколько выстрелов вообще засчитано (счётчик для дебаг-строки шага 3.7).</summary>
    public int AcceptedFireCount { get; private set; }
    public int RejectedFireCount { get; private set; }
    public int ShotsFired { get; private set; }
    /// <summary>Число подтверждений попадания (счётчик для строки «Fire: shots/hits/rejected», шаг 3.7).</summary>
    public int HitsRegistered { get; private set; }

    // ═══════════ Этап 5 (шаги 5.5/5.6): запрос стыковки (F) ═══════════
    // Копия связки RequestFire/SubmitFireToServer/RpcRequestFire/AcceptFireFrom
    // (В15 п.1, В17): клиент-пилот шлёт намерение, сервер гейтит и решает.

    /// <summary>Хитскан нашёл тело с `TargetState`, но его НЕТ в реестре мишеней —
    /// попадание проигнорировано (п.25, риск №7: «мишень удалили, пока луч летел»).
    /// Счётчик — детерминированный шов теста (ловля warning'а хрупка).</summary>
    public int GhostHitsIgnored { get; private set; }

    /// <summary>Начало луча — ствол (Muzzle), если он есть в сцене; иначе корпус.</summary>
    private Vector3 BeamOriginGlobal()
        => (_muzzle ?? (Node3D)this).GlobalPosition;

    /// <summary>Серверный хитскан принятых выстрелов (шаг 3.5, риск №3 плана).
    /// Вызывается из `_PhysicsProcess` авторитета — то есть ПОСЛЕ шага физики,
    /// когда `PhysicsDirectSpaceState3D` видит актуальные позы тел, а не позапрошлого
    /// кадра. Луч: от серверного `Muzzle` по серверному `shipForward (-Basis.Z)`
    /// на `LaserRange`; `Basis` сервера уже содержит прицел (он интегрировал
    /// LookYaw/LookPitch пилота), поэтому `aimPoint` клиента тут не нужен — он
    /// проверен на угол в гейте В17 п.3. Маска `LaserMask` (Station | Target).
    /// Тело попадания сопоставляется с мишенью ЧЕРЕЗ узел-компонент `TargetState`
    /// (а не по имени/пути): есть `TargetState` — это мишень (п.21, событие
    /// `HitConfirmed`); станция без `TargetState` (TestStand, слой Station) —
    /// попаданием в цель НЕ считается (п.22); пустота — `IntersectRay` пуст (п.23).</summary>
    private void ProcessPendingFires()
    {
        if (_pendingFires.Count == 0)
            return;

        PhysicsDirectSpaceState3D? space = GetWorld3D().DirectSpaceState;
        if (space == null)
        {
            GD.PushWarning($"ship#{Net?.ShipNetId ?? 0}: нет PhysicalSpace3D — хитскан пропущен");
            _pendingFires.Clear();
            return;
        }

        Vector3 from = BeamOriginGlobal();      // серверный ствол (не клиентский!)
        Vector3 fwd = -GlobalTransform.Basis.Z; // серверный прицел (уже в Basis)

        // Убираем из трассы собственное тело, чтобы луч не стартовал внутри корпуса
        // (ствол лежит на передней грани и может её зацепить).
        var exclude = new Godot.Collections.Array<Rid> { GetRid() };

        while (_pendingFires.Count > 0)
        {
            // ЭТАП 6, фикс «попадание ниже центра»: хитскан раньше игнорировал
            // точку прицела из очереди (всегда стрелял по носу -Basis.Z) — луч
            // расходился с нарисованным прицелом. Теперь трасса = от ствола К
            // ПРИНЯТОЙ точке прицела: гейт В17 п.3 уже проверил её угол относительно
            // носа, поэтому направление до неё проходит допуск и совпадает с тем,
            // куда смотрит пилот (и с линией визуала).
            (uint tick, Vector3 aimPoint) = _pendingFires.Dequeue();
            Vector3 toAim = aimPoint - from;
            Vector3 dir = toAim.LengthSquared() > 1e-6f
                ? toAim.Normalized()
                : fwd; // страховка: выродившийся вектор — снова по носу
            Vector3 to = from + dir * LaserRange;
            var query = PhysicsRayQueryParameters3D.Create(from, to, CollisionLayers.LaserMask, exclude);
            Godot.Collections.Dictionary hit = space.IntersectRay(query);
            if (hit.Count == 0)
                continue; // п.23: выстрел в пустоту — подтверждения нет

            // result.GetCollider(): попадание → тело (PhysicsBody3D), не имя/путь.
            if (hit["collider"].AsGodotObject() is not PhysicsBody3D body)
                continue;

            // ─── фикс «нет урона по станции и кораблям»: хитскан раньше
            // признавал ТОЛЬКО мишени (TargetState) и молча пропускал всё
            // остальное. Теперь три kinds: мишень (TargetState), чужой корабль
            // (ShipHealthState) и станция (StationState). Событие HitConfirmed,
            // счётчик HitsRegistered, реестровая сверка и RPC по мишеням — НЕ
            // изменились: автотесты п.21-п.25 Stage3 завязаны на них и на том,
            // что TestStand (слой Station, БЕЗ StationState) попаданием не
            // считается — у стенда нет ни одного буфера состояния.
            TargetState? state = body.GetNodeOrNull<TargetState>("TargetState");
            if (state != null && state.TargetNetId != 0)
            {
                ApplyLaserToTarget(state, hit["position"].AsVector3(), tick);
                continue;
            }

            var health = body.GetNodeOrNull<ShipHealthState>("ShipHealthState");
            if (health != null && health.MaxHp > 0)
            {
                ApplyLaserToShip(health, hit["position"].AsVector3(), tick);
                continue;
            }

            var station = body.GetNodeOrNull<StationState>("StationState");
            if (station != null && station.StationNetId != 0)
            {
                ApplyLaserToStation(station, hit["position"].AsVector3(), tick);
                continue;
            }
            // Ни одного буфера состояния (TestStand, декорации) — промах «в
            // стену»: попадания нет, урона нет (п.22/п.23 Stage3).
        }
    }

    /// <summary>Шаг 3.6 (поведение без изменений): подтверждённое попадание по
    /// мишени — сверка с реестром (риск №7), урон, RPC-картинка, событие теста,
    /// уничтожение при Hp&lt;=0.</summary>
    private void ApplyLaserToTarget(TargetState target, Vector3 hitPoint, uint tick)
    {
        // Шаг 3.6, риск №7: реестр — единственный владелец живых мишеней.
        // Если мишень уже снята (удаляется в этом же кадре / гонка с чужим
        // выстрелом), FindTarget вернёт null — это warning, а не исключение
        // (п.25). Урон наносим по записи реестра, а не по «сырому» телу.
        var nm = NetworkManager.Instance;
        if (nm != null && nm.FindTarget(target.TargetNetId) == null)
        {
            GhostHitsIgnored++;
            GD.PushWarning($"ship#{Net.ShipNetId}: хитскан в мишень " +
                           $"#{target.TargetNetId}, её НЕТ в реестре — попадание " +
                           $"игнорируется (риск №7: удаление во время полёта)");
            return;
        }

        HitsRegistered++;

        // ─── шаг 3.6: урон наносит ТОЛЬКО сервер (единый источник истины) ───
        // Этап 6, шаг 3 (правило каталога оружия): урон по корпусу = HullDamage.
        target.Hp = System.Math.Max(0, target.Hp - Weapon.HullDamage);

        // Рассылка подтверждения всем пирам (Reliable, канал 1): картинке —
        // вспышка в hitPoint; счёт HP — репликой Hp, параметр damage здесь
        // только для визуала/логов (риск №5: не второй источник истины).
        // Offline (peer == null) — рассылать некому: там работает локальный
        // шов HitConfirmed и локальная вспышка ниже.
        if (Multiplayer.GetMultiplayerPeer() != null)
            Rpc(nameof(RpcOnHitConfirmed), target.TargetNetId, FireDamage,
                hitPoint, Net.ShipNetId, tick);

        GD.Print($"ship#{Net.ShipNetId}: попадание в мишень #{target.TargetNetId} " +
                 $"(tick={tick}, HP {target.Hp}/{target.MaxHp})");

        // Локальный шов теста/интерфейса (п.21-23 слушают именно его).
        HitConfirmed?.Invoke(target.TargetNetId, tick, hitPoint);

        // Уничтожение: сервер QueueFree — MultiplayerSpawner сам снимет узел
        // у всех пиров; реестр чистит _ExitTree мишени.
        if (target.Hp <= 0)
        {
            GD.Print($"мишень #{target.TargetNetId} уничтожена (стрелок " +
                     $"ship#{Net.ShipNetId})");
            target.GetParent()?.QueueFree(); // корень Target (RigidBody3D)
        }

        // Вспышка и на сервере (хост видит мир; dedicated — безвредно).
        ShowHitFlash(hitPoint);

        // FACTIONS-plan (Этап A, п.7): эпизод «Атаковали корабль» (Q4) —
        // авторитет начисляет −1 за эпизод (окно 20 с) паре родов атакующего
        // и жертвы. мишень без рода (None) — модификатор не начисляется.
        FactionRelations.Instance?.RegisterAttack(
            (FactionId)Net.FactionIdValue, (FactionId)target.FactionIdValue);
    }

    /// <summary>Фикс урона: попадание лазера по чужому кораблю. Этап 6, шаг 3
    /// (правило каталога оружия, <see cref="WeaponSpec"/>): ПОКА Щит &gt; 0 урон
    /// идёт ТОЛЬКО по щиту (<see cref="WeaponSpec.ShieldDamage"/>) и НЕ перетекает
    /// в корпус; как только щить упал — урон идёт по корпусу
    /// (<see cref="WeaponSpec.HullDamage"/>). Пишущий — только авторитет.
    /// GodMode — вспышка без урона. Hp&lt;=0 — серверная смерть тем же путём,
    /// что урон от столкновения со станцией (<see cref="ServerDieShip"/>).</summary>
    private void ApplyLaserToShip(ShipHealthState health, Vector3 hitPoint, uint tick)
    {
        int shipNetId = health.Owner?.Net?.ShipNetId ?? 0;
        if (health.GodMode)
        {
            ShowHitFlash(hitPoint);
            GD.Print($"ship#{Net.ShipNetId}: попадание в корабль #{shipNetId} " +
                     $"— GodMode, урона нет (tick={tick})");
            return;
        }

        // Правило щита/корпуса (шаг 3 плана): щит > 0 → только щит; щит == 0 → корпус.
        int appliedDamage;
        if (health.Shield > 0)
        {
            appliedDamage = Weapon.ShieldDamage;
            health.Shield = System.Math.Max(0, health.Shield - appliedDamage);
        }
        else
        {
            appliedDamage = Weapon.HullDamage;
            health.Hp = System.Math.Max(0, health.Hp - appliedDamage);
        }
        health.LastDamage = appliedDamage;
        health.DamageTakenCount++;
        health.LastDamageTimeSec = Time.GetTicksMsec() / 1000.0;

        // Картинка пирам — тот же паттерн, что RpcOnHitConfirmed: параметры для
        // вспышки, счёт HP/щита — только репликой (риск №5).
        if (Multiplayer.GetMultiplayerPeer() != null)
            Rpc(nameof(RpcOnHitOnShip), shipNetId, appliedDamage, hitPoint,
                Net.ShipNetId, tick);
        GD.Print($"ship#{Net.ShipNetId}: попадание в корабль #{shipNetId} " +
                 $"(tick={tick}, щит {health.Shield}/{health.MaxShield}, " +
                 $"HP {health.Hp}/{health.MaxHp})");
        HudEventBus.Report($"Damage {appliedDamage} — ship#{shipNetId} " +
                           $"shield {health.Shield}/{health.MaxShield}, " +
                           $"hull {health.Hp}/{health.MaxHp}");
        ShowHitFlash(hitPoint);

        if (health.Hp <= 0 && health.Owner != null && health.Owner.Net != null &&
            health.Owner.Net.ShipNetId != 0 && Net.ShipNetId != health.Owner.Net.ShipNetId)
        {
            // FACTIONS-plan (Этап A, п.7): уничтожение корабля — отдельный
            // инкрементальный модификатор «Уничтожен корабль» −10 (Q4), тем же
            // окном эпизода, что и «Атаковали». Роды берём из корабельных
            // NetState; ролевой Faction (Player/Hostile/Ally) здесь не Used.
            FactionRelations.Instance?.RegisterShipDestroyed(
                (FactionId)Net.FactionIdValue,
                (FactionId)health.Owner.Net.FactionIdValue);
            GD.Print($"ship#{health.Owner.Net.ShipNetId} уничтожен выстрелом " +
                     $"ship#{Net.ShipNetId}");
            health.Owner.ServerDieShip();
        }
    }

    /// <summary>Фикс урона: попадание лазера по станции. Этап 6, шаг 3: пока
    /// щит станции &gt; 0 — урон только по щиту (ShieldDamage), без перетекания;
    /// щит = 0 — урон по корпусу (HullDamage). Станция разрушаема до Hp=0,
    /// но НЕ удаляется — это постоянный объект мира.</summary>
    private void ApplyLaserToStation(StationState station, Vector3 hitPoint, uint tick)
    {
        int appliedDamage;
        if (station.Shield > 0)
        {
            appliedDamage = Weapon.ShieldDamage;
            station.Shield = System.Math.Max(0, station.Shield - appliedDamage);
        }
        else
        {
            appliedDamage = Weapon.HullDamage;
            station.Hp = System.Math.Max(0, station.Hp - appliedDamage);
        }

        if (Multiplayer.GetMultiplayerPeer() != null)
            Rpc(nameof(RpcOnHitOnStation), station.StationNetId, appliedDamage,
                hitPoint, Net.ShipNetId, tick);
        GD.Print($"ship#{Net.ShipNetId}: попадание в станцию #{station.StationNetId} " +
                 $"(tick={tick}, щит {station.Shield}/{station.MaxShield}, " +
                 $"HP {station.Hp}/{station.MaxHp})");
        HudEventBus.Report($"Damage {appliedDamage} — station#{station.StationNetId} " +
                           $"shield {station.Shield}/{station.MaxShield}, " +
                           $"hull {station.Hp}/{station.MaxHp}");
        ShowHitFlash(hitPoint);

        // FACTIONS-plan (Этап A, п.7, Q6): станция имеет «командира» (пассивный
        // эквивалент NPC-пилота) — обстрел станции даёт тот же модификатор
        // «Атаковали корабль», что и по кораблю. Станция без рода (None) —
        // не участвует.
        FactionRelations.Instance?.RegisterAttack(
            (FactionId)Net.FactionIdValue, (FactionId)station.FactionIdValue);
    }

    /// <summary>Шаг 3.6: подтверждение попадания от сервера всем пирам.
    /// `RpcMode.Authority` — право отправлять только у авторитета узла (сервер,
    /// id=1); Reliable, канал 1 (как служебные события). Параметры — КАРТИНКЕ:
    /// вспышка в `hitPoint`; счёт HP — только репликой `Hp` (риск №5: параметр
    /// `damage` здесь не трогает локальный Hp — второго источника истины нет).</summary>
    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false,
         TransferMode = MultiplayerPeer.TransferModeEnum.Reliable, TransferChannel = 1)]
    public void RpcOnHitConfirmed(int targetNetId, int damage, Vector3 hitPoint,
                                  int shooterNetId, uint tick)
    {
        // Только картинка: вспышка у чужого выстрела тоже видна (в т.ч. стрелку).
        ShowHitFlash(hitPoint);
        GD.Print($"[hit] ship#{shooterNetId} → мишень #{targetNetId}: " +
                 $"-{damage} (HP реплицируется), tick={tick}");
    }

    /// <summary>Фикс урона: картинка попадания в чужой корабль для всех пиров.
    /// Тот же контракт, что у <see cref="RpcOnHitConfirmed"/>: только вспышка,
    /// счёт Hp/щита — исключительная реплика ShipHealthState (риск №5).</summary>
    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false,
         TransferMode = MultiplayerPeer.TransferModeEnum.Reliable, TransferChannel = 1)]
    public void RpcOnHitOnShip(int shipNetId, int damage, Vector3 hitPoint,
                               int shooterNetId, uint tick)
    {
        ShowHitFlash(hitPoint);
        GD.Print($"[hit] ship#{shooterNetId} → корабль #{shipNetId}: " +
                 $"-{damage} (Hp/щит реплицируются), tick={tick}");
    }

    /// <summary>Фикс урона: картинка попадания в станцию. Контракт тот же:
    /// Hp/щит станции — только репликой StationState.</summary>
    [Rpc(MultiplayerApi.RpcMode.Authority, CallLocal = false,
         TransferMode = MultiplayerPeer.TransferModeEnum.Reliable, TransferChannel = 1)]
    public void RpcOnHitOnStation(int stationNetId, int damage, Vector3 hitPoint,
                                  int shooterNetId, uint tick)
    {
        ShowHitFlash(hitPoint);
        GD.Print($"[hit] ship#{shooterNetId} → станция #{stationNetId}: " +
                 $"-{damage} (Hp/щит реплицируются), tick={tick}");
    }

    /// <summary>Краткая эмиссивная сфера в точке попадания (картинка, шаг 3.6).
    /// Живёт ~0.3 с и удаляется сама — приём тот же, что у луча прицела.</summary>
    private void ShowHitFlash(Vector3 at)
    {
        var parent = GetParent();
        if (parent == null || !IsInsideTree())
            return;
        var flash = new MeshInstance3D
        {
            Name = "HitFlash",
            Mesh = new SphereMesh { Radius = 0.6f, Height = 1.2f },
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                AlbedoColor = new Color(1f, 0.9f, 0.4f, 1f),
                EmissionEnabled = true,
                Emission = new Color(1f, 0.8f, 0.2f, 1f),
                EmissionEnergyMultiplier = 2f,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            },
        };
        parent.AddChild(flash);
        flash.GlobalPosition = at;
        var timer = GetTree()?.CreateTimer(0.3);
        if (timer != null)
        {
            timer.Timeout += () =>
            {
                if (GodotObject.IsInstanceValid(flash)) flash.QueueFree();
            };
        }
        else
        {
            flash.QueueFree();
        }
    }

    /// <summary>Перестроить/обновить трассер выстрела (шов п.17 без aim-гейта:
    /// точка прицела считается заново через `AimPointWorld`). BUG-015: основной
    /// путь — перегрузка с точкой хитскана, отданной `TryFire`.</summary>
    private void ShowAimingBeam()
        => ShowAimingBeam(AimPointWorld());

    /// <summary>Трассер выстрела (0.2 c, самоудаляемый узел-потомок), BUG-015:
    /// от турели (`Muzzle`) до точки хитскана — той самой aimPoint, с которой
    /// реально ушёл выстрел; если на этой трассе раньше встречается препятствие
    /// по `LaserMask`, трасса обрывается на фактическом попадании.</summary>
    private void ShowAimingBeam(Vector3 hitscanPoint)
    {
        Vector3 start = BeamOriginGlobal();
        // Шаг 5 + BUG-015: трасса = реальное направление хитскана (в точку
        // aimPoint этого выстрела), а не строгий нос: визуал обязан совпадать
        // с тем, куда ушёл урон (иначе марка на HUD и выстрел расходятся —
        // тот же баг «ниже центра»).
        Vector3 aimDir = hitscanPoint - start;
        Vector3 fwd = aimDir.LengthSquared() > 1e-6f
            ? aimDir.Normalized()
            : -GlobalTransform.Basis.Z; // фолбэк — курс (headless)

        // Фиксируем КОНЕЦ в мировом луче в момент выстрела (а не «дочерним узлом,
        // который наследует поворот корабля»): раньше узел был обычным child'ом
        // корабля, поэтому при довороте носа к курсору (PilotAim) луч «ехал» за
        // курсором. Направление — вдоль трассы выстрела, дальше луч обрезаем
        // первым препятствием по `LaserMask` (визуал = трасса выстрела), иначе
        // фиксированная длина `AimingBeamLength`.
        Vector3 end = start + fwd * AimingBeamLength;
        var space = GetWorld3D()?.DirectSpaceState;
        if (space != null)
        {
            var exclude = new Godot.Collections.Array<Rid> { GetRid() };
            var query = PhysicsRayQueryParameters3D.Create(
                start, start + fwd * LaserRange, CollisionLayers.LaserMask, exclude);
            Godot.Collections.Dictionary hit = space.IntersectRay(query);
            if (hit.Count > 0)
                end = hit["position"].AsVector3(); // зафиксированная точка попадания
        }

        Vector3 dir = end - start;
        float len = dir.Length();
        if (len < 0.001f)
            return;

        // Узел живёт фиксированное время и удаляется сам (SceneTreeTimer). Новый
        // выстрел убирает старый луч, чтобы не плодить узлы при спаме ЛКМ.
        _aimBeam?.QueueFree();
        var beam = new MeshInstance3D
        {
            Name = "BeamVisual",
            // TopLevel: НЕ наследует трансформацию родителя (корабля) — узел
            // остаётся child'ом корабля (тест п.17 ищет BeamVisual под ним), но
            // стоит в МИРОВЫХ координатах и не поворачивается вместе с носом.
            TopLevel = true,
        };
        var cyl = new CylinderMesh
        {
            TopRadius = AimingBeamRadius,
            BottomRadius = AimingBeamRadius,
            Height = len,
        };
        beam.Mesh = cyl;
        // Светящийся трассер цветом ОРУДИЯ (WeaponSpec.BeamColor, этап «наводки»:
        // красное орудие — красный луч, зелёное — зелёный; лазер — исторический
        // белый). Картинка, не физический объект (нет коллизии).
        var mat = new StandardMaterial3D
        {
            EmissionEnabled = true,
            Emission = Weapon.BeamColor,
            EmissionEnergyMultiplier = 2.0f,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        };
        beam.MaterialOverride = mat;

        AddChild(beam);
        // Ориентация: локальная Y цилиндра — вдоль луча. LookAt даёт -Z, поэтому
        // доворачиваем базис: Y←нормаль луча. start/end мировые и ЗАФИКСИРОВАНЫ —
        // луч стоит на месте, куда стреляли, пока корабль доворачивается.
        beam.GlobalPosition = (start + end) * 0.5f;
        Vector3 up = dir.Normalized();
        // Строим базис, где Y=up, а X/Z — любые перпендикуляры (радиус симметричен).
        Vector3 refAxis = Mathf.Abs(up.Dot(Vector3.Right)) < 0.9f ? Vector3.Right : Vector3.Up;
        Vector3 x = up.Cross(refAxis).Normalized();
        Vector3 z = x.Cross(up).Normalized();
        beam.GlobalTransform = new Transform3D(new Basis(x, up, z), beam.GlobalPosition);

        _aimBeam = beam;

        // Самоудаление, этап 6 шаг 6 (план PLAN_stage6 п.3): линия УЖЕ вдвое
        // короче базовой `AimingBeamLifetime` — множитель `* 0.5` (коммит 9dec6eb)
        // оставлен без правки; шаг только фиксирует это assert-ом в тесте.
        // Вспышка короткая, не «висит» до конца кулдауна. Замыкание ловит
        // конкретный узел: если его уже сняли раньше (новый выстрел) — IsValid.
        double secs = AimingBeamLifetime * AimingBeamLifetimeFactor;
        var timer = GetTree()?.CreateTimer(secs);
        if (timer != null)
        {
            timer.Timeout += () =>
            {
                if (GodotObject.IsInstanceValid(beam))
                    beam.QueueFree();
                if (ReferenceEquals(_aimBeam, beam))
                    _aimBeam = null;
            };
        }
    }

}
