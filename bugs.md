# Баги

Формат: ID, статус (`open` / `fixed`), symptom → cause → fix → как проверено.

---

## BUG-001 — Дебаг-панель уезжает за экран, текст и подпись чекбокса невидимы

- **Статус:** fixed
- **Компонент:** `scenes/debug/DebugLayer.tscn` (DebugLayer, этап 1)
- **Симптом:** при нажатии F3 и открытии панели дебаг-меню: поля тёмные и без текста,
  окно панели выезжает за пределы экрана (за левый край), чекбокс паузы без подписи.
- **Причина:** у `LblDebugInfo` информационный текст (FPS/camera + строки Ship/Player/Net)
  был без переноса — одна строка шириной до ~850 px раздувала минимальную ширину панели
  до 858 px. У `DebugPanel` стояло `grow_horizontal = 0` / `grow_vertical = 0`
  (GROW_BEGIN — рост от правого/нижнего края влево/вверх), поэтому панель шириной 858 px
  при открытии прирастала влево от якоря и уезжала за левый край окна
  (`pos.x = -530` при якоре x=8). За экраном оказывались весь текст, кнопки и подпись
  `Pause world` чекбокса — наружу торчал только тёмный фон панели.
- **Исправление:**
  - `LblDebugInfo`: добавлен `autowrap_mode = 2` (перенос по словам) — минимум по ширине
    упал с 858 px до ~1 px, панель держится за заданные 320 px;
  - `DebugPanel`: `grow_horizontal = 1`, `grow_vertical = 1` — если контента станет
    больше, панель растёт вправо/вниз, а не за левый край.
- **Проверка:** проба `tests/probes/probe_dbgui.gd/.tscn` (геометрия дебаг-UI, оставлена
  как регрессия): до — `panel pos=(-530, 42) size=(858, 258)`; после —
  `panel pos=(8, 44) size=(320, 310)`, метка переносится, `chk text='Pause world'`
  и кнопки `Start Server / Join / Disconnect / Test` с текстами внутри панели.
  `Main.tscn` в headless грузится без ошибок.

---

## BUG-002 — Кнопки дебаг-меню уезжают за нижний край экрана

- **Статус:** fixed
- **Компонент:** `scenes/debug/DebugLayer.tscn` + `scripts/debug/DebugLayer.cs` (DebugLayer, этап 1)
- **Симптом:** при открытии дебаг-панели кнопки (`Start Server / Join / Disconnect / Test`
  и динамические из `RegisterDebugButton`) уходят за нижний край экрана — часть кнопок
  недоступна. Виноват и длинный debug-info текст: он растягивает VBox панели вниз.
- **Причина:** панель `DebugPanel` подстраивала высоту под содержимое (`VBox` без
  ограничения), а в `VBox` поверх кнопок лежал `LblDebugInfo` с многострочным текстом.
  Высота панели = info + чекбокс + все кнопки → при 10+ кнопках или длинном тексте
  панель выходила за нижний край.
- **Исправление:**
  - кнопки перенесены в `ScrollContainer` (`VBox/Scroll/Buttons`) — панель фиксированной
    высоты (offset_bottom = 300, т.е. 256 px), список кнопок скроллится внутри;
  - debug-info вынесена в отдельное окно `DebugInfoPanel` под основной панелью,
    раскрывается toggle-кнопкой «Debug Info» (`toggled → ToggleInfoPanel(bool)` в
    `DebugLayer.cs`); `LblDebugInfo` больше не влияет на высоту панели с кнопками;
  - `ChkPauseWorld` и `BtnDebugInfo` — в одной строке `HBoxTop` над сепаратором;
  - `ClosePanel()` закрывает и инфо-окно, снимая `pressed` с кнопки (иначе при повторном
    открытии панели кнопка осталась бы «нажатой», а окно — скрытым).
- **Проверка:** регресс-проба `tests/probes/probe_dbgui.gd/.tscn`: панель держит
  `size=(320, 256)` при 16 кнопках (`buttons minsize=(100, 556)` скроллятся в
  `scroll size=(320, 213)`); раскрытие «Debug Info» даёт отдельное окно
  `pos=(8, 308) size=(320, 127)` и **не** меняет размер панели (`panel size after
  info=(320, 256)`). `dotnet build` — 0 ошибок; `Main.tscn` в headless грузится без ошибок.

---

## BUG-003 — Смена роли (Start Server) роняет debug-info: ObjectDisposedException на освобождённом Player

- **Статус:** fixed
- **Компонент:** `scripts/core/Player.cs` + `scripts/core/DebugInfoBus.cs` (шина дебага, §3.11 п.9)
- **Симптом:** при нажатии `Start Server` в дебаг-меню отладчик сыплет ошибкой каждый кадр:
  `DebugInfoBus: источник «Player» упал: System.ObjectDisposedException: Cannot access a
  disposed object. Object name: 'SpaceCorporation.Player'` — стек идёт через
  `Player.<_Ready>b__...` → `Node.GetParent()` → `DebugInfoBus.BuildInfoText()` →
  `DebugLayer.UpdateDebugInfo()`.
- **Причина:** `WorldSpawner.OnRoleChanged` при переходе `Offline → Dedicated` зовёт
  `RemoveOfflinePlayer()` → `Player.QueueFree()` (одиночный игрок с авторитетом 1 в сети
  быть не может, §2.4). Но `Player._Ready` регистрирует в `DebugInfoBus` источник текста
  `"Player"` — лямбду, захватившую этот узел (`GetParent()`, `AttachedTo`, `GlobalPosition`),
  и кнопки `Detach Player` / `Attach Player to Seat`. У `Player` **не было `_ExitTree`**,
  поэтому регистрации оставались в `_infoSources` вечно. `DebugInfoBus.BuildInfoText()`
  каждый кадр вызывал мёртвую лямбду → `GetParent()` на освобождённом объекте →
  `ObjectDisposedException`. Тот же латентный баг был у `Ship`: он регистрирует источник
  `Ship#{ShipNetId}` и не снимал его при `DespawnShip` (§3.9 п.16).
- **Исправление:**
  - `Player._ExitTree`: снимает регистрации — `DebugInfoBus.RemoveInfoSource("Player")`
    и (для `_isLocal`) `RemoveDebugButton("Detach Player")` / `RemoveDebugButton("Attach Player to Seat")`,
    **но только при реальном удалении узла** (`if (!IsQueuedForDeletion()) return;`).
    Первая версия снимала их безусловно, и это само по себе было регрессией: `_ExitTree`
    срабатывает и при `Reparent` (пристёжка/отстёжка переносит игрока между точкой и
    мировым корнем, §3.5), а `_Ready` после `Reparent` повторно не вызывается — кнопки
    и источник терялись после первой же пристёжки (обнаружено в `Stage1Test`, шаги 17–19).
    `IsQueuedForDeletion() == true` ровно когда узел помечен `QueueFree` — это и есть путь удаления;
  - `Ship._ExitTree`: снимает `RemoveInfoSource($"Ship#{Net?.ShipNetId ?? 0}")` и
    `RemoveDebugButton("Nudge Ship")` — страховка для путей удаления корабля без обёртки `DespawnShip`
    (Reparent к кораблям не применяется, поэтому безусловная проверка там не нужна);
  - лямбда источника `"Player"` усилена guard'ом `if (!GodotObject.IsInstanceValid(this)) return string.Empty;`
    — защита от гонки «Start+Disconnect в одном кадре», когда отложенный `_ExitTree` старого
    игрока мог бы снять источник свежезаспавненного (QueueFree освобождает узел только в конце кадра).
- **Проверка:** `dotnet build` — 0 ошибок. `./run-tests.sh res://tests/NetTest.tscn` →
  `checks=68 failures=0`; тест п.15 проходит путь `Offline → Dedicated` (удаление одиночного
  игрока) и подтверждает, что источники `Ship#1`/`Ship#2` остаются живы. В выводе прогона
  **нет** `ObjectDisposedException` и строки «источник … упал». `Stage1Test` шаги 17–19
  (кнопки Detach/Attach Player) зелёные.

---

## BUG-004 — Start Server: после удаления одиночного игрока экран гаснет (нет активной камеры)

- **Статус:** fixed
- **Компонент:** `scripts/core/WorldSpawner.cs` + `scenes/player/Player.tscn` (камера, §3.11 п.10)
- **Симптом:** при нажатии `Start Server` в дебаг-меню мир пропадает из виду — экран
  чёрный/пустой («игрок не видит сцену»), хотя процесс жив и сервер поднялся.
- **Причина:** единственная `Camera3D` во всём проекте живёт внутри `Player.tscn`
  (`current = true`). При переходе `Offline → Dedicated` `WorldSpawner.OnRoleChanged`
  зовёт `RemoveOfflinePlayer()` → `Player.QueueFree()` (одиночный игрок с авторитетом 1
  в сети быть не может, §2.4), и вместе с игроком удаляется его камера. Godot **не**
  выбирает новую `current`-камеру автоматически: в дереве не остаётся ни одной активной
  камеры, viewport теряет источник вида → экран гаснет. Дизайн (§3.11 п.10) прямо
  описывает это состояние: «окно живёт, а игрока нет» — значит мир обязан оставаться видимым.
- **Исправление:** в `WorldSpawner` добавлена запасная мировая камера `ServerCamera`
  (создаётся лениво, кладётся в мировой корень `WorldRoot`, а не под игрока):
  - `OnRoleChanged` при уходе из `Offline` перед `RemoveOfflinePlayer()` снимает мировой
    трансформ камеры последнего локального игрока (`CaptureLocalPlayerCamera`) и после
    спавна мира включает запасную камеру (`ActivateFallbackCamera`, `Current = true`) —
    она встаёт ровно на место камеры игрока, поэтому вид не «прыгает»;
  - при возврате в `Offline` (`Disconnect`) игрок восстанавливается, его камера из
    `Player.tscn` (`current = true`) перехватывает viewport, а запасная гасится
    (`DeactivateFallbackCamera`) — двух `current`-камер не возникает (§3.11 п.4);
  - CLI-dedicated (`--server`) этот путь не проходит: мир спавнится прямо из `_Ready`
    (`RoleChanged` сработал до `Ready` сцены), поэтому запасная камера создаётся только
    при оконном `Start Server` через кнопку — в headless без окна лишняя камера не нужна.
- **Проверка:** `dotnet build` — 0 ошибок. В `tests/NetTest.cs` п.15 добавлен assert
  `GetTree().Root.GetCamera3D() != null` после `StartServer()`. Прогон
  `./run-tests.sh res://tests/NetTest.tscn` → `checks=68 failures=0`, новый assert
  `PASS п.15: после StartServer в viewport есть активная камера (мир виден без игрока)`.
  Камерные assert'ы `Stage1Test` («в корне Main нет самодельных узлов камеры», «камера
  игрока активная») остаются зелёными.

---

## BUG-005 — Stage1Test падает: устаревшие пути панели дебага после переработки BUG-002

- **Статус:** fixed
- **Компонент:** `tests/Stage1Test.cs` (пути узлов панели дебага)
- **Симптом:** `./run-tests.sh res://tests/Stage1Test.tscn` падал с `checks=… failures=…`
  и `Node not found: "DebugRoot/DebugPanel/VBox/LblDebugInfo"` / `".../VBox/Buttons"` +
  `NullReferenceException`. Камерные assert'ы при этом были зелёными.
- **Причина:** после переработки панели дебага (BUG-002) структура сцены изменилась,
  а тест остался на старых путях:
  - `LblDebugInfo` вынесен из `DebugPanel/VBox` в отдельное окно `DebugInfoPanel`;
  - контейнер кнопок `Buttons` пересажен внутрь `ScrollContainer` (`VBox/Scroll/Buttons`);
  - `ChkPauseWorld` переехал в `VBox/HBoxTop/ChkPauseWorld`;
  - детей у `VBox` стало 3 (`HBoxTop`, `Separator`, `Scroll`), а тест ждал `>= 4`.
- **Исправление:** пути в `Stage1Test.cs` приведены к новой структуре сцены
  (`DebugRoot/DebugInfoPanel/LblDebugInfo`, `DebugRoot/DebugPanel/VBox/Scroll/Buttons`,
  `DebugRoot/DebugPanel/VBox/HBoxTop/ChkPauseWorld`); ожидание `VBox детей >= 4`
  заменено на `>= 3` и добавлен assert наличия `ScrollContainer`. Пути совпадают с
  `DebugLayer._Ready` (строки 53–56).
- **Проверка:** `dotnet build` — 0 ошибок; `./run-tests.sh res://tests/Stage1Test.tscn`
  → `checks=104 failures=0`.

---

## FEAT-001 — Модель «игрок нажал Start Server и сам остался играть» (Host)

- **Статус:** done
- **Компонент:** `scripts/core/NetworkManager.cs`, `scripts/core/WorldSpawner.cs`,
  `tests/NetTest.cs`
- **Задача:** раньше `Start Server` поднимал dedicated-сервер и **удалял** локального
  игрока (BUG-003/BUG-004 лечили симптомы: ObjectDisposedException и гаснущий экран).
  Теперь кнопка `Start Server` поднимает сервер и оставляет игрока в игре — процесс
  становится **Host**: сервер + локальный игрок с авторитетом 1 (= id сервера).
- **Что изменилось:**
  - `NetRole` получил значение `Host` (между `Dedicated` и `Client`).
  - `IsServer => Dedicated || Host` (серверная ветка кода общая); добавлен `IsHost`.
    `IsClient`/`HasRealPeer`/`IsActive` не менялись.
  - `StartServer(port, maxPlayers, withLocalPlayer=false)`: `false` → Dedicated
    (CLI `--server`, headless/CI — игрока нет, поведение стадии 0 не тронуто);
    `true` → Host. Кнопка `Start Server` вызывает `withLocalPlayer: true`.
  - Логика спавна вынесена в `SpawnPlayerForPeer(peerId, key)` (общая для клиентов и
    хоста) + `SpawnHostPlayer()` (слот 1) + `CaptureHostCandidateLastSeen()`.
  - `HandleRequestSpawn`: коллизия ключа клиента с ключом хоста (`holder == 1`) —
    хоста НЕ выгоняем, клиент получает гостевой ключ `key#<peerId>` (dev-прогон
    «два окна» с общим `user://identity.cfg`). Проверка идёт ДО ветки вытеснения.
  - `WorldSpawner.OnRoleChanged`: `Offline → Host` = capture LastSeen → SpawnWorld →
    RemoveOfflinePlayer → SpawnHostPlayer (игрок пересоздаётся через MultiplayerSpawner,
    реплика доезжает до клиентов) → DeactivateFallbackCamera (камера игрока current=true,
    запасная не нужна — мигания нет). `Host → Offline` (Disconnect): узел игрока
    остаётся и становится offline-игроком; сетевой слот 1 чистится в `Disconnect()`.
  - `GetNetInfoLine`: `players = peers.Length + (IsHost ? 1 : 0)` (свой игрок не в GetPeers).
- **Проверка:** `dotnet build` — 0 ошибок. `NetTest` расширен фазами п.H
  (`CheckHostStart`/`CheckHostPlayer`/`CheckHostDisconnect`): роль Host, IsServer/IsHost,
  ровно один живой игрок с авторитетом 1, слот 1 в таблицах, активная камера, после
  Disconnect — игрок остался offline-игроком, слот очищен. Итог:
  `NetTest checks=84 failures=0`, `Stage1Test checks=104 failures=0`,
  `run-net-demo.sh` — dedicated-путь цел (`OK: сервер принял пира(ов)`),
  `ObjectDisposedException`/«источник … упал» нет.

---

## BUG-005 — Host жмёт `Detach Player`: «пир 0 просит переместить чужого игрока (авторитет = 1) — отказ»

- **Статус:** done
- **Компонент:** `scripts/core/Player.cs` (кнопки Detach/Attach),
  `scripts/core/DebugInfoBus.cs` + `scripts/debug/DebugLayer.cs` (шина кнопок)
- **Симптом:** после FEAT-001 хост жмёт `Detach Player` от своего игрока (авторитет 1)
  и получает отказ: `Player: пир 0 просит переместить чужого игрока (авторитет узла = 1) —
  отказ`. Плюс при нажатии кнопки из старого (offline) игрока сыпался
  `ObjectDisposedException` (сирота-кнопка с колбэком на освобождённый узел).
- **Причина (две независимые):**
  1. `OnButtonDetach`/`OnButtonAttach` ветвились по `HasRealPeer` и для хоста уходили в
     клиентский RPC `RequestDetach`/`RequestAttach` (`CallLocal=false`). У хоста нет
     клиент→серверного перехода: обработчик отрабатывал НЕ из сети
     (`GetRemoteSenderId() == 0`), а `IsRequestFromOwner` сравнивал 0 с авторитетом 1 и
     отклонял запрос (§2.5 п.2). Хост — это и есть сервер, ему RPC «наверх» не нужен.
  2. `Player` снимал свои кнопки по МЕТКЕ (`RemoveDebugButton("Detach Player")`). При
     Offline→Host старый игрок удаляется `QueueFree` (его `_ExitTree` — в конце кадра),
     а новый игрок в том же кадре регистрирует кнопку с той же меткой. Снятие по метке
     либо не находило кнопку (Godot переименовывает коллизию имени в `@Button@N`), либо
     срезало кнопку НОВОГО игрока; кнопка СТАРОГО оставалась сиротой с колбэком на
     освобождённый узел. Отдельно: если кнопка была зарегистрирована ДО готовности
     `DebugLayer`, она лежала в очереди `_pendingButtons` и экземпляр `Button` вообще не
     был известен владельцу — снять её было нечем.
- **Фикс:**
  1. В `OnButtonDetach`/`OnButtonAttach` RPC шлём ТОЛЬКО настоящему клиенту
     (`NetworkManager.Instance is { IsClient: true }`); хост и offline вызывают
     `DetachServerSide`/`AttachServerSide` напрямую — тот же признак authoritySide, что в
     `_PhysicsProcess`.
  2. `DebugInfoBus.RegisterDebugButton` возвращает `DebugButtonHandle` — ручку на кнопку.
     `Player` хранит ручки и снимает СВОИ кнопки по ним в `_ExitTree`
     (`RemoveDebugButton(handle)`). Ручка работает и для отложенной заявки: снятие убирает
     либо готовый `Button`, либо запись в `_pendingButtons`, не задевая чужую кнопку с той
     же меткой. `RemoveDebugButton(string)` оставлен по-прежнему по имени/метке — он нужен
     `Ship` (у нескольких кораблей законно по своей «Nudge Ship», массовая чистка по метке
     ломала инерцию в `Stage1Test`).
- **Проверка:** `dotnet build` — 0 ошибок. `NetTest` расширен фазой п.H.detach
  (`CheckHostDetachButton`): у хоста ровно ОДНА живая кнопка `Detach Player` (нет мёртвых
  от старого игрока), нажатие открепляет СВОЕГО игрока без отказа. Итог:
  `NetTest checks=84 failures=0`, `Stage1Test checks=104 failures=0` (инерция корабля
  снова зелёная), в логе нет `ObjectDisposedException`, «источник … упал» и
  «просит переместить чужого игрока».

---

## BUG-006 — Тупик модели В3=B: серверное тело корабля заморожено, этапы 4 и 5 невозможны

- **Статус:** fixed (стадия 2, шаг 2.3: переход на В3=A выполнен; код проверен
  автотестами стадии — см. «Проверено» в конце блока)
- **Компонент:** `scripts/core/Ship.cs` (`ApplyAuthority`, `RpcReportNetStateToServer`),
  `scripts/core/NetworkManager.cs` (`AssignShipAuthority`)
- **Симптом:** при живом пилоте сервер НЕ интегрирует корабль: `Ship.ApplyAuthority`
  ставит `FreezeMode = Static` всем, кто не авторитет, а авторитет при В3=B — пир-пилот,
  то есть на сервере тело заморожено всегда, кроме момента, когда пилота нет.
  Позиция корабля на сервере живёт только в `NetState` (её присылает пилот через
  `RpcReportNetStateToServer`).
- **Причина:** выбор В3=B из rework-плана §4. Он корректен сам по себе, но делает
  сервер наблюдателем, а не симулятором. Дальше по плану идут этапы, которым нужен
  именно симулятор: этап 4 (сервер сам считает урон от столкновений — нужен контакт
  на теле, которое сервер интегрирует) и этап 5 (пружина стыковки через
  `CustomIntegrator` — физически не работает на замороженном теле).
  Второе следствие: канал `RpcReportNetStateToServer` противоречит
  `prototype-plan.md` §0 («Сервер никогда не доверяет клиентским позициям») —
  клиент шлёт позицию напрямую.
- **Исправление (стадия 2):** авторитет тела `Ship` всегда `1`; сервер интегрирует
  из входных кадров пилота; `AssignShipAuthority` → `SetPilot` (меняет только
  `PilotPeerId`, авторитет не трогает); `RpcReportNetStateToServer` и гейт по
  `_lastAcceptedReportTick` удаляются; отзывчивость пилота обеспечивается
  предсказанием и reconciliation, а не передачей авторитета тела.
- **Проверка:** `tests/Stage2Test.tscn` (детерминизм интегратора, сервер применяет
  ввод пилота и отклоняет чужой, откат/переигровка), `NetTest` (после `SetPilot`
  `PilotPeerId` меняется, а авторитет тела остаётся `1`).
- **Проверено (итог стадии 2):** переход на В3=A выполнен целиком:
  `AssignShipAuthority` и канал `RpcReportNetStateToServer` (с гейтом
  `_lastAcceptedReportTick`) из кода удалены — их имена не встречаются нигде,
  кроме исторических комментариев. Авторитет тела `Ship` не пересаживается
  (`Ship.ApplyAuthority` только читает `GetMultiplayerAuthority()`,
  `SetMultiplayerAuthority` в коде корабля нет), `Freeze = !HasAuthority` —
  заморожены все, кроме сервера; `CustomIntegrator = HasAuthority` — интегрирует
  только сервер; пилот-клиент предсказывает и реконсилирует (`_predicted`,
  снимки с `AppliedTick`). Серверный гейт по тикам пилота на очереди ввода
  сохранён (`_minAcceptedPilotTick` — прямая замена удалённого гейта репортов).
  Автотесты: NetTest п.15 «SetPilot НЕ меняет авторитет: Ship2 остаётся
  авторитетным для сервера» и «сервер-авторитет не заморожен, даже когда пилот —
  клиент» — PASS; Stage2Test (83 OK: применение ввода пилота сервером, откат/
  переигровка, отклонение чужого ввода) — зелёный. Итог прогона после фикса
  BUG-010/011: NetTest 123 PASS / 0 FAIL, Stage1 104, Stage2 83, Stage3 78,
  Stage4 84 — деградаций нет.

---

## BUG-007 — NetTest: ERROR «Unable to auto-spawn node with reserved name: @CharacterBody3D@N»

- **Статус:** fixed (stage 2, шаг бага-фикса; имя задаётся до `AddChild`)
- **Компонент:** `scripts/core/WorldSpawner.cs` (`SpawnPlayerAt`), `MultiplayerSpawner`
- **Симптом:** в логе `NetTest` (фазы п.8) трижды печатается
  `ERROR: Unable to auto-spawn node with reserved name: @CharacterBody3D@10. Make sure
  to add your replicated scenes via 'add_child(node, true)' to produce valid names.`
  со стек-трейсом; при этом все assert'ы фазы зелёные.
- **Причина:** `SpawnPlayerAt` делает `AddChild(player)` (без `force_readable_name`)
  и не задаёт узлу человекочитаемое имя, в отличие от спавна корабля, где есть
  `ship.Name = nameOverride`. `MultiplayerSpawner` при автоспавне на удалённой стороне
  не может дать узлу безымянного корня сцен-обёртки валидное имя и резервирует
  `@CharacterBody3D@N`.
- **Исправление:** задавать игроку имя до `AddChild` (по аналогии с кораблём:
  `Player#{peerId}` или по `playerKey`), либо `AddChild(player, true)`.
- **Проверка (когда будет сделано):** в логе `./run-tests.sh res://tests/NetTest.tscn`
  нет строки `reserved name`; `checks=84 failures=0` не деградирует.

---

## BUG-008 — Второй корабль реагирует на ввод игрока, хотя игрок к нему не пристёгнут
- **Статус:** fixed (реализован вариант «авторитетная сторона = сервер ИЛИ offline»
  + `PilotPeerId = 0` = «никто не пилотирует» в offline)
- **Компонент:** `scripts/core/Ship.cs` (`IsLocalPilot`, `ApplyAuthority`,
  `CollectInputFrame`), `scripts/core/Player.cs` (`AttachServerSide`),
  `scripts/core/NetworkManager.cs` (`SetPilot`, `SelfId`)
- **Симптом:** в offline-сцене (`Main.tscn`, два корабля) игрок пристёгнут только к
  одному кораблю, но WASD/мышь двигают ОБА корабля одновременно.
- **Причина:** право пилотировать определяется как `Ship.IsLocalPilot =>
  PilotPeerId == NetworkManager.SelfId`. Значение по умолчанию у каждого корабля —
  `PilotPeerId = 1` (автопилот/сервер), а в offline `SelfId == 1`
  (`NetworkManager.LocalAuthorityId` возвращает 1 без peer'а). Значит
  `IsLocalPilot == true` для ВСЕХ кораблей сразу: каждый вызывает
  `SetProcessInput(true)` и в `_IntegrateForces`/`FrameForStep` читает один и тот же
  глобальный клавиатурный ввод (`CollectInputFrame` → `Input.IsActionPressed`).
  Пристёжка к кабине в offline НЕ меняет `PilotPeerId`: ветка `nm.SetPilot(...)` в
  `Player.AttachServerSide` обёрнута в `if (NetworkManager.Instance is { IsServer: true })`,
  а offline-роль — НЕ `IsServer` (`IsServer => Dedicated || Host`). Поэтому право
  управления вообще не привязано к факту «игрок сидит в этом кресле».
- **Исправление (предлагаемое):** в offline привязывать пилота к кораблю по факту
  пристёжки игрока, а не держать `PilotPeerId = 1` у всех. Варианты:
  - в `AttachServerSide`/`DetachServerSide` вызывать смену пилота и для offline
    (расширить гейт с `IsServer` на «авторитетная сторона = сервер ИЛИ offline»,
    тот же признак `authoritySide`, что в `Player._PhysicsProcess` и
    `OnButtonAttach/Detach`), при этом различать «офлайн-игрок» и «автопилот»,
    например отдельным значением `PilotPeerId = 0` для «никто не пилотирует»;
  - и/или гейт `IsLocalPilot` дополнить условием «к этому кораблю пристёгнут
    локальный игрок», чтобы `SetProcessInput` включался только у пристёгнутого.
- **Проверка (когда будет сделано):** в `Main.tscn` (offline, 2 корабля) WASD
  двигает только пристёгнутый корабль; второй стоит/дрейфует. В `Stage1Test`/`NetTest`
  не деградирует.
- **Рецидив (повторный симптом, тот же ID):** «при запуске спавнятся два корабля,
  второй тоже слушается WASD». Оказалось, что исходный фикс не применялся по двум
  причинам, и обе — вне того места, где его искали:
  1. `WorldSpawner.SpawnShipFromScene` писал `nm.SetInitialPilot(...)` в реестр
     пилотов **после** `AddChild(ship)`, а `Ship._Ready` читает этот реестр
     (`TryGetPilot` → `ApplyPilot`) **внутри** `AddChild`. В момент `_Ready` реестр
     пуст → `ApplyPilot` не вызывается, а сделанную позже запись не применяет уже
     никто. `PilotPeerId` оставался на дефолте `1`, `SelfId == 1` → `IsLocalPilot`
     true у обоих кораблей. **Фикс:** запись перенесена ДО `AddChild` (порядок
     прокомментирован на месте).
  2. `Player.AttachToDefaultPoint` звал чистый `AttachTo`, который дерево меняет,
     но пилота не назначает, — ветка `nm.SetPilot` живёт только в `AttachServerSide`.
     Автопристёгивание при спавне (в `Ship.tscn` точка `Seat` помечена
     `IsDefaultForPlayer`) поэтому оставляло пилота в состоянии «0 = никто»:
     починка №1 без этой правки убрала управление вообще с обоих кораблей.
     **Фикс:** при `best.OwnerNetId > 0` идёт `AttachServerSide(...)`; точки без
     сетевого адреса (`TestStand` автотестов, `OwnerNetId <= 0`) остаются на старом
     пути, иначе `AttachServerSide` не нашёл бы их в реестре и отказал бы в креплении.
- **Побочный эффект фикса (и его правка):** `ApplyPilot` теперь реально вызывается
  из `_Ready`, и его снятие кнопок **по метке** (`RemoveDebugButton("Nudge Ship")`)
  снимало кнопку ДРУГОГО корабля — метка у кораблей законно повторяется. В итоге
  кнопка импульса в `Stage1Test` п.25 толкала не тот корабль
  («инерция сохранилась: |v| = 0,00 м/с»). **Фикс:** кнопки корабля переведены на
  ручки (`_nudgeHandle`/`_godHandle`/`_interpHandle`, уже начатое в шаге 5.12 для
  `_teleportHandle`) и собираются в одном месте `BuildDebugButtons()`; `ApplyPilot`
  пересобирает их только при реальном изменении роли (`_debugButtonsAuthority`),
  а не «на всякий случай» (пересборка переставляет кнопку в конец панели).
- **Проверено (рецидив):** проба `tests/probes/ProbePilotAtSpawn.tscn` — offline-мир
  из `Main.tscn`, печать `PilotPeerId` / `IsLocalPilot` / ввода у обоих кораблей на
  5-м и 120-м кадрах. До: `ship#1 pilot=1 IsLocalPilot=True`, `ship#2 pilot=1
  IsLocalPilot=True inputOn=True`. После: `ship#1 pilot=1 inputOn=True` (игрок
  пристёгнут), `ship#2 pilot=0 IsLocalPilot=False inputOn=False`. Прогон тестов:
  Stage1Test 104/0, Stage2Test 83/0, Stage3Test OK, Stage4Test OK, Stage5Test OK,
  NetTest 123/0.
- **Рецидив №2 (сетевой, Host-режим):** «в сетевой игре второй корабль в главной
  сцене повторяет ввод игрока». Офлайн-фикс (`FreeShipPilotId = 0`) сети не касается:
  `FreeShipPilotId => Role == Offline ? 0 : 1`, то есть в сети «свободный корабль»
  имеет пилота-автопилота **1**, а хост — пир 1 (`SelfId == 1`). Значит
  `PilotPeerId == SelfId` снова true у обоих кораблей: `ApplyAuthority` включает
  `SetProcessInput(true)` второму, а `FrameForStep` у него читает глобальную
  клавиатуру (`CollectInputFrame`) — второй корпус повторяет WASD/мышь первого.
  Отличить «хост пристёгнут» от «автопилот» по номеру нельзя: `AttachServerSide`
  пишет пилоту хост-игрка то же 1. Клиент (`SelfId ≥ 2`) и offline не затронуты —
  потому баг виден только у хоста.
- **Исправление (рецидив №2):** гейт по факту крепления в `Ship.IsLocalPilot` —
  вариант «локальный игрок сидит в кабине», помеченный выше как второй: при
  `PilotPeerId == FreeShipPilotId` **и роли Host** право ввода даёт только
  `LocalPlayerSeatsInCockpit()` (тот же признак, что в `Player.PilotedShip`:
  `Player` с авторитетом нашего пира пристёгнут к креслу с `OwnerNetId` этого
  корабля). Гейт намеренно НЕ распространён на Dedicated: там у пира 1 клавиатуры
  нет, а на конвенции «пилот 1 = локальный пилот» держатся стендовый автопилот
  (OBS-002) и тесты (Stage3Test п.17) — распространение гейта на Dedicated ломало
  п.17 (проверено прогоном).
- **Проверено (рецидив №2):** `ProbePilotAtSpawn` дополнен фазой 3 (`-- --host`):
  offline-мир → `StartServer(withLocalPlayer: true)` → автопристёжка хост-игрка,
  второй заход газа уже в host-фазе. До фикса второй корабль при `PilotPeerId = 1`
  имел `IsLocalPilot = True, inputOn = True` и ехал от чужого газа; после —
  `[host] ship#1 ... IsLocalPilot = True |v| = 32,5, ship#2 pilot = 1
  IsLocalPilot = False inputOn = False |v| = 0`. Прогон: offline-проба PASS,
  host-проба PASS, Stage2/4/5/7Test 0 FAIL, Stage3Test 0 FAIL (было 2 с неверной
  шириной гейта — см. выше), Stage1Test 3 и NetTest п.7 — предсуществующие FAIL
  (воспроизведены на чистом `git stash`).

---

## BUG-009 — После открепления от корабля игрок продолжает им управлять (корабль должен дрейфовать)

- **Статус:** fixed (общий корень с BUG-008; исправлен тем же)
- **Компонент:** `scripts/core/Player.cs` (`DetachServerSide`),
  `scripts/core/Ship.cs` (`IsLocalPilot`, `ApplyPilot`)
- **Симптом:** игрок открепляется (`Detach Player`) от корабля, но продолжает
  гонять его WASD/мышью; корабль не переходит в свободный дрейф.
- **Причина:** `Player.DetachServerSide` возвращает пилота автопилоту
  (`nm.SetPilot(shipNetId, peerId: 1)`) только внутри
  `if (ship != null && ship.PilotPeerId == playerPeer && NetworkManager.Instance is
  { IsServer: true } nm)`. В offline роль НЕ `IsServer`, поэтому `SetPilot` не
  вызывается. Более того, в offline `PilotPeerId` корабля и так всегда `1`
  (пристёжка его не меняла — см. BUG-008), а `SelfId == 1`, поэтому
  `IsLocalPilot` остаётся `true` и после отстёжки: управление не снимается.
  Отстёжка в offline меняет только дерево (`Detach()` → Reparent в мировой корень),
  но не право пилотировать.
- **Исправление (предлагаемое):** то же, что в BUG-008 — в offline при отстёжке
  снимать пилота с корабля (переводить в «никто не пилотирует» / автопилот), и
  `IsLocalPilot` должен становиться `false`, чтобы `SetProcessInput(false)` и
  `SetPhysicsProcess` убрали локальный ввод; замороженное/автопилотное тело тогда
  просто дрейфует по инерции.
- **Проверка (когда будет сделано):** в offline: пристегнуться → корабль
  слушается; открепиться → `IsLocalPilot == false`, WASD не действует, корабль
  движется по инерции (`|v|` сохраняется, тяга = 0). Регресс в `Stage1Test`.

---

## BUG-010 — Q/E вращают корабль вокруг вертикальной оси Y (рыскание), а нужен крен вокруг продольной оси Z

- **Статус:** fixed (реализован вариант «Q/E → крен, рыскание переехало на C/V»)
- **Компонент:** `project.godot` (`[input]` `torque_yaw_left/right` = Q/E),
  `scripts/core/InputFrame.cs` (`InputMask.TorqueYawLeft/Right`,
  `AxisYawLeft/Right`), `scripts/core/FlightModel.cs` (`Step`, `localTorque`)
- **Симптом:** клавиши Q/E заставляют корабль вращаться вокруг мировой вертикали
  (рыскание, ось Y), тогда как по замыслу Q/E — это крен вокруг продольной оси
  корабля (локальная ось Z, направление «вперёд» = −Z).
- **Причина:** раскладка и модель задают Q/E как РЫСКАНИЕ по оси Y. В
  `project.godot` Q=`torque_yaw_left`, E=`torque_yaw_right`. В
  `FlightModel.Step` момент собирается так:
  `localTorque = (AxisPitchUp−AxisPitchDown, AxisYawRight−AxisYawLeft, 0f)` —
  то есть X = тангаж, Y = рыскание, а **Z (крен) всегда 0**. Отдельного действия и
  битов под крен (`torque_roll_*`, `InputMask.TorqueRoll*`, `AxisRoll*`) в проекте
  нет вовсе. Поэтому Q/E физически не могут дать вращение вокруг Z.
- **Исправление (предлагаемое):** либо переназначить Q/E на крен и завести
  отдельные клавиши под рыскание, либо (минимально) переименовать/переназначить
  действия так, чтобы Q/E управляли компонентом Z в `localTorque`:
  - добавить в `InputMask` биты `TorqueRollLeft/Right` и оси `AxisRollLeft/Right`
    (+ `FromMask`/`Merge`/сериализация, тест п.3 на размер кадра),
  - в `FlightModel.Step` поставить крен в Z: `localTorque.Z = AxisRollRight −
    AxisRollLeft` (знак — под «вперёд = −Z»),
  - в `project.godot` привязать Q/E к действиям крена, а рыскание — на другие
    клавиши; обновить гейт `IsInteractionMode` в `Ship.CollectInputFrame`.
- **Проверка (когда будет сделано):** проба/тест: удержание Q/E даёт
  `AngularVelocity` вдоль локальной Z корпуса (продольной), а не мировой Y;
  тангаж (Z/X) и рыскание (новые клавиши) работают по своим осям. `dotnet build`
  без ошибок, тесты стадии не деградируют.
- **Проверено:** раскладка: `torque_roll_left`=Q, `torque_roll_right`=E,
  `torque_yaw_left/right` перенесены на C/V. В `InputMask` добавлены биты
  `TorqueRollLeft/Right` (1<<11, 1<<12, входят в `AngularBits`), в `InputFrame` —
  оси `AxisRollLeft/Right` (размер сериализуемого кадра не изменился: 16 байт).
  `FlightModel.Step` ставит крен в Z: `localTorque.Z = AxisRollLeft − AxisRollRight`
  (при «вперёд = −Z» положительный момент вокруг +Z поднимает правый борт = крен
  влево). Stage2Test п.5 переписан под крен: удержание Q даёт `wLocal = (0, 0,
  12,33)` — ω строго вдоль локальной Z, `|wLocal.Y| = 0`; п.6c проверяет бит
  `TorqueRollLeft` в гейте режима взаимодействия. Прогон: Stage2Test 83 OK / 0 FAIL,
  NetTest 123 PASS, Stage1/3/4 — 104/78/84 PASS, деградаций нет.

---

## OBS-001 — Долг стадии 2: кадры ввода шли `Reliable, Channel 1`, канал 2 был объявлен и пуст

- **Статус:** fixed (закрыт рефакторингом неткода, шаг R8 плана `net-refactor-plan.md`
  = п.3.6 плана `stage3-plan.md`; фиксируется на шаге 3.0 стадии 3, потому что именно
  в плане стадии 3 этот долг был записан как задача)
- **Компонент:** `scripts/core/Ship.cs` (`RpcSubmitInput`), `scripts/core/NetworkManager.cs`
  (`ChannelCount`), `scripts/core/SnapshotBroadcaster.cs`
- **Симптом:** `NetworkManager` объявляет 3 канала (`ChannelCount = 3`), но по факту
  весь трафик (ввод, снапшоты, события) шёл по каналу 1 как `Reliable`. Кадр ввода —
  это состояние, которое перекрывается следующим кадром; надёжная доставка при потерях
  собирает очередь устаревших команд, и «команда приходит через 400 мс» хуже, чем
  «команда потеряна». При этом канал 2 был пуст — бюджет unreliable-транспорта
  фактически не использовался.
- **Причина:** транспорт ввода выбран на ранней стадии (до появления батчей снапшотов),
  когда ещё не было аварийного репорта состояния; перевод на `Unreliable` откладывался,
  чтобы не шатать пройденную реконсиляцию без замещающего пути доставки состояния.
- **Исправление:** `Ship.RpcSubmitInput` — `[Rpc(AnyPeer, CallLocal = false,
  TransferMode = Unreliable, TransferChannel = 2)]` (фактически `Ship.cs:992-993`).
  Условие безопасности выполнено: состояние пилота теперь приходит батчем
  (`SnapshotBroadcaster`, тоже канал 2) и аварийным репортом (`RpcRequestFullSnapshot`,
  надёжный канал 1), поэтому потерянный кадр ввода не оставляет пилота без эталона
  (шаги R3–R5 сделаны раньше R8).
- **Проверка:** `./run-tests.sh res://tests/NetTest.tscn` → `checks=123 failures=0`
  (реконсиляция, `predErr`, `hardRollbacks` без регресса);
  `./run-tests.sh res://tests/Stage2Test.tscn` → `82 OK, 0 FAIL`;
  `LATENCY=100 ./run-net-demo.sh 2` — `predErr` не хуже таблицы §2.6,
  `LastAcceptedInputTick` продолжает расти (кадры идут, несмотря на потери).

---

## BUG-011 — ERROR в логе Stage1Test: `RPC 'RpcRequestFullSnapshot' on yourself is not allowed by selected mode`

- **Статус:** fixed (гейт по реальному соединению; та же болезнь в Ship тоже устранена)
- **Компонент:** `scripts/core/SnapshotBroadcaster.cs` (`ClientGapWatch`, строка 140),
  `scripts/core/Ship.cs` (`RpcRequestFullSnapshot`)
- **Симптом:** в прогоне `./run-tests.sh` (Stage1Test) в выводе появляется
  `ERROR: RPC 'RpcRequestFullSnapshot' on yourself is not allowed by selected mode.`
  со стеком `SnapshotBroadcaster.ClientGapWatch` → `_Process`. Тест при этом зелёный
  (`checks=104 failures=0`) — ошибка не валит assert'ы, но засоряет лог и означает,
  что пир шлёт RPC «сам себе» в режиме, где это запрещено.
- **Причина:** сторож `ClientGapWatch` заводится на пире, который ждёт снимки своего
  корабля, и по порогу 0.5 с шлёт `RpcId(peer, nameof(RpcRequestFullSnapshot), …)`.
  В конфигурации, где ожидающий пир и есть адресат (single-process/`Offline`-подобный
  стенд, `self == 1` и сервер = 1), `RpcId` на собственный peer_id запрещён режимом
  `MultiplayerApi` — вместо локального вызова нужен прямой вызов метода.
- **Исправление (предлагаемое):** в `ClientGapWatch` перед `RpcId` гейт
  `if (peer == Multiplayer.GetUniqueId()) { <прямой серверный путь запроса>; return; }`
  (или общий хелпер `SendToPeerOrSelf`), плюс assert в тесте, что в выводе прогона нет
  этой строки.
- **Проверка (когда будет сделано):** `./run-tests.sh` — в stdout нет
  «on yourself is not allowed»; `grep -c "RpcRequestFullSnapshot" log` = 0 ошибок;
  тестовый assert «пир получает полный снимок и в single-process конфигурации».
- **Проверено (фикс):** вместо «прямого вызова» выбран отказ от запроса вообще:
  в Offline-роли сервер — это мы, репликационных снимков нет и терять эталон
  негде, поэтому gap-watch там не на что точить. Гейт `nm.HasRealPeer` в
  клиентской ветке `SnapshotBroadcaster._Process` (`else if (!nm.IsServer &&
  nm.HasRealPeer)`). Та же болезнь оказалась у `Ship.SubmitInputToServer`
  (ERROR `RpcSubmitInput on yourself` в Stage2Test/Stage4Test): добавлен тот же
  гейт (`NetworkManager.Instance is not { HasRealPeer: true } → return`) —
  в offline ввод серверу и не нужен, сервер интегрирует то же состояние сам.
  Прогон: Stage2Test 83 OK / 0 FAIL и 0 ошибок `on yourself` (было 3),
  NetTest 123 PASS / 0 ERROR, Stage1/Stage3 — без изменений. В Stage4Test
  остаются 7 ошибок `RpcSubmitInput on yourself` — это артефакт п.11/п.27
  (`TestSimulateAuthorityOwnerForTest(999)`: host-пилот намеренно эмулирует
  чужой авторитет 999 на действующем host-соединении), они были и в базовой
  линии до фикса, к offline-ветке отношения не имеют.

---

## OBS-002 — Автопилот стенда разгоняет корабль: гейт скорости читает `_predicted` там, где он неактуален

- **Статус:** fixed (стендовый гейт по роли, шаг перед 3.1; пересдача §2.6 на 3 игроках — шаг 3.9).
  Фикс в `Ship.cs` (`_PhysicsProcess`, гейт автопилота): added condition
  `NetworkManager.Instance?.Role != NetRole.Dedicated`. Замер после фикса
  (`LATENCY=100 ./run-net-demo.sh 2`, 2 прогона): `hardRollbacks` пилота стабилен
  **3–4 за 14–22 с** (было 21…79) ≈ 0,2/с — критерий (б) ≤1/с выполнен с запасом;
  `predErr` установившегося полёта 0,05…0,24 м (пик окна 0,305 — bang-bang стенда на
  редких доворотах рысканьем, см. примечание ниже), `LastAcceptedInputTick` растёт.
  `maxHullDelta ≈1 м` у стороннего наблюдателя НЕ изменился — это долг §2.7 (шаг 3.9),
  не относится к OBS-002.
  - **Почему фикс по роли, а не (A)/(C):** на dedicated-сервере локальный пир `SelfId=1`
    никогда не является целевым пилотом в бою; сервер обязан брать ввод из очереди кадров
    пилота (`FrameForStep`), а не из автопилота. Дефолт `PilotPeerId = 1` (Ship.cs:42) +
    `SelfId = 1` (dedicated) делали `IsLocalPilot` ложно-true у бесхозного корабля до
    attach клиента — сервер гонял `ThrustF` каждый физшаг ~8 с (трения в космосе нет) и
    уводил корабль на ~950 м ещё ДО первого снимка пилоту; первая реконсиляция давала
    `err ≈ 955 м` → жёсткий откат → резонанс регулятора с частотой снимков.
- **Компонент:** `scripts/core/Ship.cs` — автопилот стенда (`AutopilotMask`, ~строка 711),
  `_predicted` (строка 217), серверный `_PhysicsProcess` для «бесхозного» корабля
- **Симптом:** перепроверка критериев §2.6 (`LATENCY=100 ./run-net-demo.sh 2`) даёт
  разброс от прогона к прогону: `hardRollbacks = 21…79 за 22 с` (порог ≤1/с),
  `predErr` пилота в полёте 0,3…2,4 м (порог 0,3 м). Диагностика `[recon ship#N]`
  (пишется при `err > 0,3`) показывает первую сверку уже с `err ≈ 955 м`:
  `serverPos.z ≈ -961` при клиентском предсказании `(0, 0, -6)`, `appliedTick = 0`.
  Серверный корабль улетает в ~10 раз быстрее крейсерской цели стенда (6 м/с).
- **Причина (три слоя):**
  1. Гейт автопилота берёт скорость из `_predicted.LinearVelocity.Length()`, но `_predicted`
     корректен только у пилота-клиента. Сервер до пристёгивания пилота ведёт «бесхозный»
     корабль как `IsLocalPilot` (`PilotPeerId = 1`) — там `_predicted` ведётся, но
     после пристёгивания серверная симуляция идёт из очереди кадров, а `_predicted`
     сервера по чужому кораблю не обновляется; при сбросе `_predicted`/первой реплике
    Bang-bang-регулятор (тяга если `speed < 6`, тормоз если `speed > 9,6`, без D-составляющей)
     входит в резонанс с частотой снимков 30 Гц и порождает пачки откатов.
  2. Пока клиент подключается (~8 с на стенде), сервер жмёт `ThrustF` каждый физшаг:
     в космосе трения нет, скорость растёт линейно (≈120 м/с к моменту attach).
  3. Первый снимок пилота приходит с RTT 100 мс, серверный корабль уже в сотнях метров —
     предсказание пилота стартует из точки спавна → гарантированный жёсткий откат,
     а дальше каждый дрейф в субкадр при скорости >30 м/с пробивает `ReconcileThreshold = 0,3`.
- **Это НЕ регрессия рефакторинга:** на замерах стадии 2 та же механика давала «7 откатов
  за 22 с», потому что спавн/attach успевали раньше разгона; порядок таймеров меняет исход
  (21 vs 79). Код гейта идентичен в 93331c7 и 9ecced4 (`diff` автопилот-блока пуст).
- **Кандидаты фикса (шаг 3.9):** (A) сервер-авторитет читает скорость из тела
  (`LinearVelocity`), а не из `_predicted`; (B) автопилот сервера молчит, пока
  `AcceptedInputCount == 0` (не гонять бесхозный корабль); (C) первый снимок = стартовая
  точка предсказания пилота (спавн в позицию серверного тела).
- **Проверка (когда будет сделано):** `LATENCY=100 ./run-net-demo.sh 2` ≥ 2 прогона:
  `hardRollbacks ≤ 22` (≤1/с) и `predErr ≤ 0,3 м` в установившемся полёте;
  первая строка `[recon ship#N]` (если появится) с `err` того же порядка, что в полёте.

## OBS-003 — Голодание интерполяционного буфера наблюдателя при ≥3 кораблях (долг §2.7, шаг 3.9)

- **Статус:** fixed (шаг 3.9, стадия 3). Метрика: адаптивный `InterpDelay` + штамп
  снимка по журнал-времени доставки.
- **Симптом:** `LATENCY=100 ./run-net-demo.sh 3` — у стороннего наблюдателя
  `maxHullDelta` до ~1.9 м (в худших прогонах §2.7 — до 3 м) при пороге §2.6 (в)
  < 0.15 м; `interpBuf` проседал до 1–3 снимков (порог ≥2). На 2 игроках (стенда
  §2.6) в плохих окнах тоже проседает до 3. Пилота не касается (у пилота откат,
  не интерполяция).
- **Причина (два слоя, оба в `Ship.cs` клиент-наблюдатель):**
  1. **Штамп по `now`.** `DrainRecvBufferForObserver` клал снимок в `_interpBuf` со
     временем `now`. После сетевой заминки (RTT≈200 мс + разделение потока на 3
     игрока) за один кадр «дозревает» ПАЧКА снимков; все они получают одну и ту же
     отметку → вырожденные сегменты с нулевым интервалом, hull перескакивает на весь
     путь пачки за один кадр (скачок = весь пройденный за голодный зазор путь).
  2. **Фиксированная задержка.** `InterpDelay = 0.1` при 3 игроках меньше фактического
     периода приёма снимков (~0.25 с/корабль: 3 потока × 30 Гц делят пропускную
     способность канала + очередь задержки). render-момент `now − delay` выезжает за
     самый свежий снимок → картинка мёрзнет в последнем снимке, а с приходом
     следующего прыгает назад в сегмент с α≈0.6 (скачок 1.0–1.9 м).
- **Фикс:**
  1. Снимок штампуется ЖУРНАЛЬНЫМ временем доставки `DueSec` (из буфера приёма), а
     не `now` — пачка сохраняет ровный шаг приёма, вырожденные сегменты и скачок
     пачки исчезают. Окно буфера держит `≥2` снимка и режется по
     `2.5 × max(InterpDelay, _interpDelay)`.
  2. Адаптивная задержка (`AdaptInterpDelay`, ОДИН пересчёт за кадр, не за снимок):
     `target = clamp(2 × наихудший_недавний_зазор, 0.1, 0.6)`, где зазор — EMA(0.4)
     шага между снимками + пик-холд с медленным спадом (×0.995), чтобы единичный
     быстрый зазор не ронял задержку (иначе render снова выезжает за свежий снимок →
     самоподдерживающаяся осцилляция). Первый замер — bootstrap (ставим сразу в
     цель, без рампы), дальше гистерезис с мёртвой зоной: реагируем вверх при
     |Δ|>0.05 с шагом 0.06/кадр, вниз — при |Δ|>0.15 шагом 0.02 (голодание лечим
     быстро, перерасход снимаем осторожно). Скачок самой задержки сам по себе
     сдвигает hull (v×Δdelay), поэтому рост/спад ограничены по шагу.
- **Почему метрика не «читерит» тесты:** шов `TestPushSnapshot` (NetTest п.13/п.18)
  кладёт снапшот мимо дренажа → `_adaptPending` не выставляется, адаптив не
  включается, `InterpDelaySec` остаётся ровно 0.1 — assertion'ы п.13/п.18 целы.
  Гейт скорости автопилота стенда (OBS-002, `TargetSpeed = 6 м/с`) держит
  калибровочный режим §2.6(v): без него плавное движение на ~27 м/с даёт ~0.9 м/кадр
  само по себе и порог 0.15 недостижим без «резинга».
- **Замер (после фикса):** `LATENCY=100 ./run-net-demo.sh 3` (24 с) — у стороннего
  наблюдателя `maxHullDelta = 0.066…0.125 м` (< 0.15), `interpBuf = 6` устойчиво
  (≥2, не опустошается), `interpDelay → 0.57–0.58`, `snapPeriod ≈ 0.25`. Регресс
  2 игроков: `maxHullDelta ≈ 0.06`, `interpBuf = 6` (было проседание до 3). Пилот
  (§2.6 а/б) не затронут: `hardRollbacks` кумулятивный 22→23/24 с (≤1/с),
  `predErr` в таблице §2.6.
- **Регресс-наборы:** Stage1 104/0, Stage2 82/0, Stage3 78/0, NetTest 123/0;
  CodecTest 103046/0 (R1), BroadcasterTest 27/0 (R3), SpatialIndexTest 25/0 (R2),
  StandTest R9 11/0.

## OBS-004 — `IntersectShape` из C# не отдаёт `depth`/`normal`/`point` для станции (Этап 4, шаг 4.4/4.7)

- **Статус:** fixed (обходной путь зафиксирован, стадия 4). Кандидат из плана 4.12
  («`ComputePenetration` … возвращает ноль или неверную нормаль — проверить пробом
  до шага 4.7») подтвердился в другой форме.
- **Симптом:** проба `tests/probes/ProbeStationPen.tscn` (Godot 4.7, C#):
  `space.IntersectShape` по сферам возвращает словарь только с ключами
  `rid, collider_id, collider, shape` — `depth`, `direction`, `normal`, `point`
  отсутствуют (`depth=<нет>`). Для статического `StaticBody3D` толерантный контакт
  из C#-биндинга оценить нельзя.
- **Причина:** в C#-биндинге `PhysicsShapeQueryParameters3D.Margin = 0.0` +
  `CollideWithBodies` для статики не заполняет поля глубины; документированного
  эквивалента `ComputePenetration` (устаревший `compute_contacts`) в 4.x C# нет.
- **Фикс (обход):** в `Ship.HandleStationContacts` геометрия контакта считается
  аналитически: внешняя нормаль = `shipPos - station.GlobalPosition` (для цилиндра
  станции этого достаточно для знака `vn` и отскока; вырожденный случай d≈0 —
  нормаль от носа корабля). Урон/отскок от формы проникновения не зависят —
  только от `vn` (`CollisionDamage.ApproachSpeed`). Глубина проникновения не
  используется, поэтому отсутствие `depth` на результаты не влияет.
- **Как проверено:** Stage4Test п.17–п.20 (детерминированный таран: 40 м/с →
  `Hp=44`, отскок `vel.X<0`; 2 м/с — урона нет, но отскок есть; кулдаун; god-режим
  — урон 0 при сохранённом отскоке); проб `ProbeStationPen` остаётся в репозитории
  как регресс-документация поведения биндинга.

## OBS-005 — Тело с `Freeze = true` не вызывает `_IntegrateForces`: пружину стыковки нельзя вешать на замороженный корабль (Этап 5, шаг 5.8/5.10)

- **Статус:** fixed (конструктивное ограничение зафиксировано пробом, стадия 5).
  Кандидат из плана 5.10 («dock-заморозка не должна глушить серверную пружину»)
  подтвердился как ловушка в сторону «никогда не морозить раньше времени».
- **Симптом/факт:** проба `tests/probes/probe_freeze_integrator.tscn` (Godot 4.7.2
  mono, C#): у `RigidBody3D` с `Freeze = true` + `FreezeMode = Static` +
  `CustomIntegrator = true` метод `_IntegrateForces` не вызывается ни разу
  (`PROBE integrator calls with Freeze=true: 0`, 30 физкадров). Движок будит
  кастомный интегратор только у **незамороженного** тела.
- **Чем это грозило:** если бы `Freeze` ставился уже на фазах Capturing/Latched
  («прицепили — держим»), пружина `a = k·Δx − c·v` (шаг 5.8) молча перестала бы
  выполняться, и сделка зависла бы на Capturing без ошибок в логе — молчаливый
  клин процесса стыковки.
- **Фикс (конструкция):** заморозка — только финальный замок `Docked`
  (`Freeze = !HasAuthority || dockLocked`, единственная точка записи —
  `ApplyAuthority`, шаг 5.10). На Capturing/Latched авторитетное тело разморожено
  и интегрируется: пружина живёт в `_IntegrateForces`, фазы двигает
  `TickDockPhases` после шага модели. Проб остаётся в репозитории как
  регресс-документация поведения движка.
- **Как проверено:** Stage5Test п.21–п.23 (пружина из 60 м доходит до latch-гейта
  3 м за 2 с, без осцилляции, доходит до `Docked`), п.29 (после `Docked` —
  `Freeze == true` у авторитета, скорости в нуль, поза в точке стыка).

---

## BUG-012 — Скорость вращения корабля не соответствует ShipType (Курьер крутился как неповоротливый)

- **Статус:** fixed
- **Компонент:** `scripts/entities/ShipTypes.cs` (каталог типов, Этап 6.1)
- **Симптом:** вопрос пользователя: «Скорость вращения корабля не соответствует
  ShipType. Почему?» — курьер на практике вращался заметно медленнее, чем
  должен по описанию типа («юркий: до своего предела вращения (3.5 рад/с) —
  быстро разворачивается к курсору»), на уровне неповоротливых баржи/фрейтера.
- **Причина:** рассинхрон данных в каталоге спецификаций: у записи Courier
  стояло `MaxAngularSpeed = 0.5f`, хотя комментарий рядом и тест Stage1Test
  п.33 (`обратная смена вернула курьера`) ждут 3.5 рад/с. Сам механизм
  доставки корректен — `ShipFlight.MaxAngularSpeed` пишется прямо из
  `ShipTypeSpec` (ApplyShipTypeSpec), так что «потери» по пути нет: неверен
  только источник — значение в каталоге. 0.5f — опечатка/обломок старой
  балансировки, переживший смену замысла (комментарий правили, число — нет).
- **Исправление:** `Courier.Base.MaxAngularSpeed = 0.5f` → `3.5f` (Hauler
  1.6f и Freighter 0.9f своих проверок не ломали — их значения совпадали с
  ожиданиями теста; упал только курьер, что и подтвердило диагноз).
- **Как проверено:** Stage1Test п.33 (`s33.Flight.MaxAngularSpeed == 3.5f`) —
  зелёный; весь Stage1Test: 135 проверок, 0 провалов. Динамические проверки
  п.25–31 (разворот к assist-цели) читают предел из самого корабля и остались
  честными регрессиями поведения, а не числами.

---

## BUG-013 — Прицел HUD и трасса урона расходились: «попадание ниже центра» + автоогонь + энергогейт

- **Статус:** fixed
- **Компонент:** `scripts/entities/Ship.Combat.cs`, `Ship.PilotCam.cs`
  (ShipMouseCatcher), `Ship.Sync.cs`, `ShipHealthState.cs`,
  `scenes/ships/ShipHealthReplication.tres` (Этап 6.1, шаг 4–5)
- **Симптом:** (а) попадало не туда, куда наведена марка прицела — промахи/
  попадания «ниже центра» экрана: урон шёл строго по носу корабля, а курсор
  пилота смотрел в другую точку; (б) одиночный клик ЛКМ — единственный
  выстрел, зажатие ничего не даёт; (в) у огня не было стоимости: энергия
  реактора ни на что не влияла.
- **Причина:**
  - `AimPointWorld()` возвращал `ствол + нос(-Basis.Z) × длина луча` — трасса
    и хитскан «приклеены» к курсу, хотя пилот наводит мышью (`PilotInput.
    LastMousePx`); нос доводится к курсору ассистом с допуском, и пока пилот
    не совпал, урон летел мимо марки;
  - в `ShipMouseCatcher._Input` был только `IsActionPressed("fire")` без
    Released и без флага удержания — автоогня нет;
  - `TryFire` возвращал `void`, флаговому пути нечем было сигнализировать
    успех; в `ProcessPendingFires` присланный `aimPoint` изымался из очереди
    и игнорировался (луч всегда `-Basis.Z`);
  - гейт порядка в `AcceptFireFrom`: допуск прицела проверялся ПОСЛЕ записи
    `_lastAcceptedFireTick` и enqueue — отклонённый «не туда» выстрел всё
    равно сжигал монотонный тик и оставался в pending;
  - урона орудия как класса не существовало (голый `FireDamage=25`), щит
    «поглощал» урон с переносом остатка в корпус — непредсказуемо;
  - `Energy/MaxEnergy` в `ShipHealthState` были, но не реплицировались
    (в `ShipHealthReplication.tres` — только пропы 0–6), `TickEnergyRegen`
    нигде не вызывался, цену выстрела никто не брал.
- **Исправление:**
  - класс орудия `scripts/entities/WeaponTypes.cs`: `WeaponSpec` + `WeaponCatalog`
    (Лазерная турель: дальность 400 м, щит 10, корпус 20, энергия 10,
    2 выстр/с, интервал 0.5 с); `ShipTypeSpec.Weapon` (`Courier = LaserTurret`),
    `Ship.ApplyWeaponSpec` зеркалит в `FireCooldownSec/LaserRange/FireDamage`;
  - `AimPointWorld()` (публичный) — приоритет: захваченная цель `TargetingService`
    (если уже в допуске В17 вокруг носа) → луч камеры через курсор, точка на
    дистанции `LaserRange` → фолбэк нос; `ShowAimingBeam` и серверный хитскан
    (`ProcessPendingFires`: `dir = (aimPoint - ствол).Normalized()`) идут по
    одному вектору;
  - `TryFire() → bool`; ShipMouseCatcher: Pressed → `SetFireHeld(true)` +
    выстрел, Released → `false`; в `Ship.Sync._PhysicsProcess` (до ветки
    авторитета — гейты «локальный пилот + не интеракция» внутри `RequestFire`)
    флаговый автоогонь с темпом кулдауна;
  - конус прицела в `AcceptFireFrom` — ДО мутаций/очереди;
  - урон по правилам класса: щит>0 → `Shield -= ShieldDamage` (без перелива),
    щита нет → `Hp -= HullDamage`;
  - энергия: пропы 7/8 `Energy`/`MaxEnergy` (spawn=true, mode 2) в
    `ShipHealthReplication.tres`; гейт цены в `TryFire` (клиентская
    предфильтрация) и в `AcceptFireFrom` (авторитет), списание на авторитете;
    `TickEnergyRegen(delta)` в авторитетном `_PhysicsProcess` после хитскана.
- **Как проверено:** Stage3Test: п.17 (линия удалена в окне 0.1–0.2 с —
  assert множителя `AimingBeamLifetimeFactor=0.5`); п.24 переведён на турель:
  5 выстрелов × 20 = 100, HP-последовательность «80/60/40/20/0», принято 5,
  `HitsRegistered +5`, тики 24–28; п.25 (призрак) — тик 29u. Перед п.24/п.25
  буфер энергии пира выравнивает тестовый хелпер `FullEnergy` (проверки не
  про энергию). Прогон: Stage1 135/0, Stage2 177/0, Stage3 78/0, Stage4 84/0,
  Stage5 139/0, Stage6 63/0, Stage7 153/0.

---

## BUG-014 — Хитскан уходил не в точку перекрестия: прицел в объект, луч мимо (параллакс камеры)

- **Статус:** fixed
- **Компонент:** `scripts/entities/Ship.Combat.cs` (`AimPointWorld`, `ProcessPendingFires`)
- **Симптом:** перекрестие (рейкаст камеры в курсор) упирается в объект — станцию,
  корабль, мишень, — а выстрел проходит мимо или попадает в другую точку. Особенно
  заметно вблизи и при large смещении курсора от центра: марка на объекте, урон «рядом».
- **Причина:** `AimPointWorld()` (пункт 2, после фикса BUG-013) брал не точку
  ПОПАДАНИЯ рейкаста игрока, а дальнюю точку луча камеры на дистанции `LaserRange`
  (`o + d * LaserRange`) — направление «ствол → эта дальняя точка» из-за параллакса
  «ствол ≠ камера» (chase-камера в 12 м за кормой, ствол на −2 м по носу, то есть
  ~14 м разницы вдоль оси) пересекает луч игрока в стороне от объекта: чем ближе
  цель и чем дальше курсор от центра экрана, тем больше угловое расхождение, и хитскан
  от ствола к дальней точке проходит мимо того, во что реально уперся рейкаст.
- **Исправление:** в `AimPointWorld()` пункт 2 теперь делает `IntersectRay` ровно тем
  же рейкастом игрока (`cam.ProjectRayOrigin/Normal(LastMousePx)`, от камеры до
  `o + d * LaserRange`, маска `LaserMask`, своё тело в exclude). Целью становится
  **фактическая точка попадания** `hit["position"]`, если рейкаст во что-то упёрся;
  только при промахе в пустоту — прежняя дальняя точка. Точка цели ближе, чем
  `LaserRange`, поэтому серверный `to = ствол + dir * LaserRange` в `ProcessPendingFires`
  гарантированно накрывает объект (луч проходит дальше точки попадания). Захват
  цели (Tab) и фолбэк «по носу» (headless) — без изменений.
- **Как проверено:** `dotnet build` — 0 ошибок. Регрессия не сломана: Stage3 78/0,
  Stage6 63/0, Stage7 153/0, Stage1 135/0, Stage2/4/5 — OK. Визуал `ShowAimingBeam`
  и сетевой гейт В17 п.3 (угол aimPoint относительно носа ≤ 0.15 рад) не затронуты:
  нос доводится к курсору ассистом PilotAim, а рейкаст и нос смотрят в одну точку
  прицела, поэтому угловой допуск проходит (в прогоне Stage3 — тот же единственный
  штатный отказ п.20 с намеренным отклонением 1 рад).

---

## BUG-015 — Автоогонь: белая линия лазера висит весь зажим ЛКМ, а не только в момент выстрела

- **Статус:** fixed
- **Компонент:** `scripts/entities/Ship.Combat.cs` (`RequestFire`, `TryFire`, `ShowAimingBeam`)
- **Симптом:** при зажатой ЛКМ (автоогонь, `HudEventBus.FireHeld` → каждый физшаг)
  белая трасса `BeamVisual` перерисовывается НЕПРЕРЫВНО всё время зажима — и в
  те шаги, когда выстрела не было (кулдаун `FireCooldownSec` / нехватка энергии).
  Вместо дискретных вспышек в такт выстрелам — сплошная линия + визуальная
  рассинхронизация с фактическим темпом орудия.
- **Причина:** в `RequestFire()` порядок был `ShowAimingBeam(); return TryFire();` —
  луч рисовался ДО прохода гейтов выстрела. `TryFire` отказывает по кулдауну почти
  в каждом шаге зажима (темп 1/`FireIntervalSec`), но beam при этом уже
  пересоздавался каждый физшаг.
- **Исправление:**
  1. Порядок перевёрнут: сначала `TryFire(...)`, луч — только при успешном
     выстреле (`if (!TryFire(out aim)) return false; ShowAimingBeam(aim);`).
     Трасса теперь дискретна: одна вспышка = один выстрел, длительность
     `AimingBeamLifetime` (0.2 с, самоудаляемый узел).
  2. `TryFire` при успехе отдаёт aimPoint, с которым реально ушёл выстрел
     (перегрузка `TryFire(out Vector3)`), и `ShowAimingBeam(Vector3
     hitscanPoint)` рисует трасса **от турели (`Muzzle`) до точки хитскана** —
     той же aimPoint из фикса BUG-014 (рейкаст камера→курсор, точка попадания
     в объект). Внутри — та же обрезка по фактическому `IntersectRay`
     (`LaserMask`, своё тело в exclude): трасса обрывается на препятствии на
     трассе выстрела.
  3. Бесточечная перегрузка `ShowAimingBeam()` осталась только для шва п.17
     (`TestFireRequest`, headless-тест без курсора) — считает aimPoint заново.
- **Побочный эффект (полезный):** трасса больше не рисуется при промахах
  предикта-клиента по энергии/кулдауну — меньше ложных вспышек и лишних
  `IntersectRay` на каждый физшаг зажима.
- **Как проверено:** `dotnet build` — 0 ошибок. Регрессия: Stage3 78/0 (п.17
  живой `BeamVisual` после выстрела + самоудаление за половину lifetime —
  работает), Stage4/5 OK, Stage6 63/0, Stage7 153/0. Шов `TestFireRequest`
  сохранён и проверен тестом п.17.

---

## BUG-016 — `Quaternion ..ctor(Vector3 axis, …): Argument is not normalized (axis)` в `_IntegrateForces` → у корабля «пропадало управление вращением»

- **Статус:** fixed
- **Компонент:** `scripts/entities/Ship.Physics.cs` (`_IntegrateForces`, отмена пред-вращения движка)
- **Симптом:** изредка в логе `System.ArgumentException: Argument is not
  normalized. (Parameter 'axis')` из `new Quaternion(axis, angle)` на
  `Ship.Physics.cs:83`, и с этого момента корабль перестаёт реагировать на
  вращение (Q/E, рыскание, мышь), хотя линейно продолжает двигаться по
  инерции. Ошибка — одна на каждый физкадр после первого падения.
- **Причина:** на `Ship.Physics.cs:83` отмена пред-вращения движка защищалась
  сравнением `if (w0 != Vector3.Zero)` и нормализовала ось через
  `w0.Normalized()`. Демпфирование модели (`ω *= exp(−damping·dt)` и τ-спад
  режима следования) экспоненциально и **никогда не обнуляет ω ровно**: через
  десятки секунд свободного вращения в `AngularVelocity` остаётся денормально
  малое ω ≠ 0 (например ~1e-9 рад/с). Так как вектор «не нулевой», условие
  проходило, но `Vector3.Normalized()` у слишком короткого вектора возвращает
  `Vector3.Zero`, а конструктор `Quaternion(axis, angle)` бросает исключение
  ненормализованной оси. Исключение обрывало `_IntegrateForces` ДО шага модели
  и ДО финальной записи `sd.Transform/velocities` (она финальна для шага) —
  каждый следующий кадр ω в теле оставалось тем же, падение повторялось,
  модель не двигалась вовсе. Линейное движение при этом сохранялось:
  пред-интегрирование позицией от движка оставалось НЕотменённым (локальная
  отмена `start.Origin -= v0·dt` не доходит до тела — исключение вспыхивает
  до записей в `sd`), корпус продолжал лететь по инерции — отсюда ощущение
  «пропало именно вращение».
- **Исправление:**
  1. Порог `Ship.MinAngularSpeed = 1e-6f` вместо сравнения с нулём: кватернион
     строится делением `w0 / w0Len` (гарантированно единичная ось) только при
     `w0Len > MinAngularSpeed` — тот же порог, что уже используется в
     `FlightModel.Step` (`wLen > 1e-8f`) и `Ship.Docking.cs` (`wLen > 1e-6f`).
  2. Санитайзер на обоих концах: денормальное ω при входе в состояние шага и
     при финальной записи `sd.AngularVelocity` заменяется на `Vector3.Zero`,
     чтобы хвост экспоненты не оседал в теле и не порождал те же состояния в
     сети/предсказании (1e-6 рад/с = оборот за ~6 суток, физически ноль).
- **Как проверено:** `dotnet build` — 0 ошибок; Stage2Test 177 OK / 0 FAIL;
  Stage4Test 84 проверок / 0 провалов (STAGE4TEST OK; RPC-шум в конце лога —
  известный BUG-011, к фиксу отношения не имеет).

BUG-017: точка прицеливания не центрируется после уничтожения выделенной цели.
---

## BUG-017 — SettingsMenu: «зависание» после изменения громкости эмбиента (дубль script + нет OnBack)

- **Статус:** fixed
- **Компонент:** `scenes/ui/SettingsMenu.tscn` + `scripts/ui/SettingsMenu.cs` + `scripts/ui/MainMenu.cs`
- **Симптом:** в меню настроек после движения слайдера Ambient игра «виснет».
- **Причина (две независимые, обе — сломанный Back-путь настроек):**
  1. В `SettingsMenu.tscn` у корня было **два** `script = ExtResource("1_settings")` —
     Godот не мог корректно привязать скрипт (`can't attach script twice`), и узел
     оставался фактически без C#-скрипта: `Open/CloseMenu/OnBack` не существовали,
     а connection `BtnBack → OnBack` не мог забиндиться. После любых движений
     слайдера (которые пишут `user://settings.cfg`) меню не могло ни закрыться,
     ни что-то сохранить — выглядело как зависание/мёртвый UI;
  2. обработчик `OnBack` в `SettingsMenu.cs` отсутствовал вовсе (в .tscn он
     был подключён), «Назад» не работал никогда.
- **Исправление:**
  - из корня `SettingsMenu.tscn` удалён дубль строки `script`;
  - `SettingsMenu.OnBack()` (приватный): `CloseMenu()` + возврат в главное меню
    через новый публичный `MainMenu.OpenMainMenu()` (показывает `Root`, не трогая
    `IsOpen`/паузу — Esc-меню остаётся открытым).
- **Проверка:** `tests/ProbeMenu.tscn` → `checks=15 failures=0` (включая новые
  шаги: `SettingsMenu.Open`, эмуляция `OnBack`, возврат Root и IsOpen);
  `tests/ProbeAmbient.tscn` (headless: инстанс SettingsMenu + движение слайдера
  Ambient → запись конфига) — OK, без ошибок/подвешивания; `dotnet build` — 0 ошибок.
