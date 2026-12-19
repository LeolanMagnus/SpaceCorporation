# AGENTS.md — карта проекта для агентов

> Быстрая навигация по Space Corporation. Читать первым; детали — в linked-доках.

## Что это

Многопользовательский космический симулятор-прототип: невесомость, полёт на кораблях,
стыковка к станциям/площадкам, зацепление (локальные системы отсчёта), EVA в скафандре,
шлюзы, хитскан-бой, кооп на listen-server до 8 игроков.

- **Движок:** Godot 4.7.2-stable.mono, C# / .NET 8 (`SpaceCorporation.csproj`).
- **Стартовая сцена:** `scenes/main/Main.tscn`.
- **Автолоады (autoload):** `NetworkManager`, `DebugInfoBus`, `HudEventBus`, `AudioManager`.

## Как запускать

| Действие | Команда |
|---|---|
| Автотесты (build + headless) | `./run-tests.sh` или `./run-tests.sh res://tests/<X>Test.tscn` |
| Вся проверка разом | `./run-all.sh` |
| Сетевое демо (2 игрока) | `./run-net-demo.sh`, см. `docs/HOWTO-two-players.md` |
| Запуск игры | main scene `scenes/main/Main.tscn` |

Godot бинарь: `${GODOT:-/f/Godot_v4.7.2-stable_mono_win64/...console.exe}` (см. `run-tests.sh`).

## Главный принцип архитектуры

Почти каждая механика — это 4 слоя (подробно: `MECHANICS.md` §0):

1. **Чистое правило** без Godot-узлов, детерминированное, тестируется без движка:
   `FlightModel.Step`, `Docking.*`, `CaptureRules.Evaluate`, `SuitModel.Step`,
   `CollisionDamage`, `WeaponAim.ClampToCone`. Баланс правится в одной точке
   (`Docking.Tuning`, `CaptureTuning`, `ShipStatCatalog`, `ModuleCatalog`, `WeaponTypes`).
2. **Тонкий компонент-носитель** (`Ship*.cs`, `Player.*.cs`) — хранит состояние,
   вызывает правила на нужной стороне (авторитет / предсказание).
3. **Репликация** через `NetState`: поля `Replication (Spine|Optional)` ×
   `SyncMode (EveryTick|OnChange)`; редкие переходы — дельты или надёжные RPC.
4. **UI только читает** реплики/реестры и шлёт *запросы* (RPC); решение — у авторитета.

Симметрия сторон: `IsAuthority / IsServerSide / IsSuitAuthoritySide` — определяет,
какая механика где считается. Сервер авторитетен всегда; клиент — предсказание +
`Rollback`/реплей по кольцу кадров ввода.

## Карта: система → файлы

| Система | Файлы | Детали |
|---|---|---|
| Коллизии (слои/маски) | `scripts/core/CollisionLayers.cs` | MECHANICS §1.1 — единственная точка правки матрицы |
| Мир/спавн | `scripts/net/NetworkManager.Registries.cs`, `scenes/main/Main.tscn`, `Station.tscn` | MECHANICS §1.2 |

### Карта сцен (`scenes/`)

| Папка | Сцены |
|---|---|
| `main/` | `Main.tscn` — стартовая: инстансы Environment, TestStand, Ship*, Player, DebugLayer, HudLayer, MainMenu |
| `environment/` | `Environment.tscn`, `TestStand.tscn` |
| `ships/` | `Ship.tscn` (курьер) + наследники `ShipHauler/ShipContainerFreighter`, `Ship*Replication.tres` |
| `station/` | `Station.tscn`, `StationReplication.tres` |
| `player/` | `Player.tscn` |
| `target/` | `Target.tscn`, `TargetReplication.tres` |
| `world/` | `LandingPad.tscn`, `AlignOverlay.tscn` |
| `interactables/` | `Airlock/Door/Seat/ControlPanel/InteractPanel/PanelButton/WeaponTurret.tscn` |
| `ui/` | `HudLayer.tscn`, `RadialMenu.tscn`, `MainMenu.tscn`, `SettingsMenu.tscn` |
| `debug/` | `DebugLayer.tscn` |
| Дебаг (F3, пауза мира) | `scripts/debug/DebugLayer.cs`, `scripts/core/DebugInfoBus.cs`, `Ship.Debug.cs` | MECHANICS §1.3; автотесты требуют `RegisterInfoSource/Denial` |
| Полёт 6DOF | `scripts/core/FlightModel.cs` (+ `Ship.Physics.cs`; `AdvanceFlight` — единая точка шага) | MECHANICS §2.1 |
| Модули/loadout | `scripts/core/ModuleCatalog.cs`, `ShipLoadout.cs` | MECHANICS §2.2 |
| Типы кораблей | `scripts/entities/ShipTypes.cs`, `Ship.cs`, `ShipStatCatalog` | Courier/Hauler/Freighter; MECHANICS §2.3 |
| Стыковка/посадка | `scripts/core/Docking.cs`, `Ship.Docking.cs`, `LandingPad.cs` | фазы None→…→Docked; MECHANICS §3 |
| Таран/урон контакта | `scripts/core/CollisionDamage.cs` | MECHANICS §3.4 |
| Зацепление (capture) | `scripts/core/CaptureRules.cs`, `Ship.Capture.cs` | v_frame-модель; MECHANICS §4 |
| Кресла/attach | `scripts/entities/AttachPoint.cs`, `Player.Attach.cs`, `Player.Docked.cs` | MECHANICS §5 |
| EVA (Jetpack/Boots/Seat) | `scripts/core/SuitModel.cs`, `Player.Eva.cs`, `Player.Eva.Net.cs` | MECHANICS §6 |
| Шлюзы/двери | `scripts/entities/Airlock.cs`, `Door.cs`, `Player.Hatch.cs` | MECHANICS §7 |
| Бой: оружие/наводка/огонь | `scripts/entities/Ship.Combat.cs`, `scripts/core/WeaponAim.cs`, каталог `WeaponTypes` | MECHANICS §8.1–8.3 |
| HP/щит/энергия | `scripts/entities/ShipHealthState.cs` | MECHANICS §8.4 |
| Сеть: топология, каналы | `scripts/net/NetworkManager.cs` (+ `.Docking/.Identity/.Registries/.Stats.cs`) | порт 24567; каналы 0/1/2; MECHANICS §9.1 |
| Ввод/предсказание | `scripts/net/InputFrame.cs`, `Ship.Net.cs`, `Ship.Sync.cs` | MECHANICS §9.2 |
| Снапшоты/AOI-тиринг | `scripts/net/SnapshotBroadcaster.cs`, `SpatialIndex.cs`, `ShipRecordCodec.cs` | near 20 Гц / mid 10 / far 3; MECHANICS §9.4 |
| Пилот: ввод/камера/ассист | `scripts/core/PilotInput.cs`, `PilotAim.cs`, `Ship.PilotCam.cs` | PilotAssist — флаг P, репликация OnChange |
| UI: HUD | `scripts/ui/HudLayer.cs`, `AlignOverlay.cs`, `DockArrow.cs`, `AimReticle.cs`, `RollHorizon.cs`, `AltitudeIndicator.cs`, `OffsetIndicator.cs` | MECHANICS §10 |
| UI: таргетинг | `scripts/ui/TargetingService.cs`, `TargetOverlay.cs` | клавиша Y |
| UI: радар | `scripts/ui/RadarModel.cs` (чистая), `RadarPanel.cs`, `RadarSource.cs` | дальность = Radar-модуль |
| Фракции | `scripts/core/FactionRelationsCore.cs`, `scripts/net/FactionRelations.cs` (autoload), `scripts/ui/DiplomacyPanel.cs`, `scripts/debug/FactionsTestRig.cs` | opinion ±200, модификаторы, снимок отношений; MECHANICS §П.10; риг — только по явному запуску |
| UI: коммлинк/радиоменю | `scripts/ui/CommlinkMenu.cs`, `HudEventBus.cs`, `RadialMenu.cs` | Tab = радиоменю |
| Аудио | `scripts/audio/AudioManager.cs`, `ShipAudio.cs`, `assets/audio/` | docs/audio-plan.md |
| UI: Esc-меню/настройки | `scenes/ui/MainMenu.tscn`, `scenes/ui/SettingsMenu.tscn`, `scripts/ui/MainMenu.cs`, `SettingsMenu.cs`; громкости — `user://settings.cfg` | Esc = ui_cancel; слайдеры Master/SFX/Engines/Ambient; DebugInfoBus.OpenDebugPanel → DebugLayer.OpenFromMenu |

## Сквозные инварианты

1. **Масса — валюта правил:** `ShipTypeSpec.mass` → импульсы физики, `massRatio` зацепа (≥3), док.
2. **PilotPeerId — право действия:** огонь, отстыковка, смена PilotAssist, вход в чужое кресло, EVA-авторитет.
3. **Гасфазы:** Docked/Captured исключают соседние механики (пружина дока vs захват; глубина цепочки зацепа ≤1).
4. **Каналы сети:** 0 — снапшоты Unreliable (интерполяция); 1 — надёжные события/RPC; 2 — EVA-поза Unreliable ~30 Гц.
5. **UI не пишет game state** — только читает реплики и шлёт запросы (RPC с гейтами авторитета).
6. **Фикс. такт физики** `FlightModel.FixedDt = 1/60`; счёт тиков везде.

## Тесты

- Приёмка и юнит-тесты: `tests/*Test.tscn` (Stage1…Stage5, Airlock*, Capture*, NetTest, HabDeck, Decks…).
  Запуск: `./run-tests.sh [путь_к_сцене]` (dotnet build + headless-прогон, exit 0 = ок).
- Одноразовые диагностики: `tests/probes/` — не часть прогона.
- Перед коммитом: `./run-tests.sh`.

## Документация

- `MECHANICS.md` — **главный технический документ**: все механики, константы,
  карта взаимозависимостей (§11), где балансировать (§12).
- `DEVELOPMENT.md` — хронологический журнал этапов (что и когда сделано).
- `docs/` — планы систем: stage0–6, net-refactor, eva, hud, radar, factions, landing/undock,
  weapon-aim и т.д. Планы с префиксом `!TBD` — ещё не сделаны.
- `bugs.md` — журнал багов; `ship-scene-guide.md`, `FACTIONS-plan.md` — в корне.

## Подсказки по работе в репозитории

- Не дублировать константы: баланс — в каталогах (`ShipStatCatalog`, `ModuleCatalog`,
  `WeaponTypes`, `Docking.Tuning`, `CaptureTuning`).
- Новая механика = чистое правило в `scripts/core/` + тест в `tests/` + тонкий
  компонент в `scripts/entities/`; сетевые поля — через `Replication`/`SyncMode`.
- Каждая механика регистрирует строку в `DebugInfoBus` (`RegisterInfoSource/Denial`) —
  иначе автотесты не достанут её состояние.
- UI-деревья объявляются в `.tscn`, а не в коде (нюанс про Button offsets — DEVELOPMENT.md §1.1).
- Временные каталоги `.slopcoder/`, `.godot/`, `bin/`, `obj/` — в .gitignore, не коммитить.