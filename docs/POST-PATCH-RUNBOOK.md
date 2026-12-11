# Runbook: день патча (PoE2 major update)

Порядок действий после крупного патча. Проверен на 1.0 (2026-12-11): из 6 AOB-паттернов
сломался ровно один, и без его починки оверлей вообще не стартовал.

> Главное правило: **сначала паттерны, потом запуск оверлея**. `PatternFinder` бросает исключение,
> если не найден хотя бы один паттерн, и в `Error.log` останется одна строка вида
> `Couldn't find 1/6 patterns. Missing: AreaChangeCounter` — без конкретики, что именно искать.

## 0. Бэкап

```powershell
Copy-Item C:\GameHelper\GameOffsets.dll C:\GameHelper\GameOffsets.dll.bak-<дата>
```

## 1. Паттерны (2 минуты, оверлей НЕ нужен)

```powershell
cd <repo>
dotnet run --project tools/PatternProbe -c Release
```

Ожидание: 6 строк, у каждой `matches = 1`.

| Ситуация | Что значит | Действие |
|---|---|---|
| все `1 найден` | статические оффсеты живы | шаг 2 |
| `MISSING` | код функции изменился | чинить (ниже) |
| `AMBIGUOUS` (2+) | паттерн перестал быть уникальным | удлинить паттерн байтами после `^` |

### Починка `AreaChangeCounter` (автоматически)

```powershell
dotnet run --project tools/PatternProbe -c Release -- --find-counter
```

Инструмент реализует документированную процедуру: ищет строку
`Got Instance Details from login server` → `lea`-xref на неё → `inc dword ptr [rip+disp]`
в радиусе `--window` (по умолчанию 0x300) от xref. Кандидат с маленьким ненулевым значением
(счётчик зон) — нужный.

Проверка уникальности найденного:

```powershell
dotnet run --project tools/PatternProbe -c Release -- --dump --at 0x<rva> --from 12 --len 44
```

`--dump` печатает байты вокруг и число совпадений окна шириной 12/16/20/24.
Уникальное окно → из него собирается новый паттерн (`??` на все disp32, `^` на нужный displacement).

Пример 1.0: `49 8B 16` (mov rdx,[r14]) превратилось в `49 8B 14 24` (mov rdx,[r12]),
паттерн стал `FF 05 ^ ?? ?? ?? ?? 49 8B 14 24 44 0F B6 8A`, `rva 0x11D1C83`.

### Починка остальных 5 паттернов

Рядом с каждым паттерном в `GameOffsets/StaticOffsetsPatterns.cs` лежит блок `<HowToFindIt>`
с точной процедурой (какую строку искать в Ghidra/CE и что искать в найденной функции).
Для `Game States` / `File Root` / `AreaChangeCounter` процедура общая и описана в начале файла.

## 2. Сборка и деплой offsets

```powershell
dotnet build GameOffsets/GameOffsets.csproj -c Release
Copy-Item GameOffsets\bin\Release\net10.0-windows\win-x64\GameOffsets.dll C:\GameHelper\GameOffsets.dll -Force
```

Оверлей должен быть закрыт (DLL загружена в процесс). Пересобирать весь оверлей не нужно —
`GameOffsets.dll` подключается отдельной сборкой.

## 3. Запуск и что смотреть

- Запускать `GameHelper.exe` с теми же правами, что игра (обычно от админа).
- Единственный лог ядра — `C:\GameHelper\Error.log` (пишется только на фатальных ошибках).
  `Console.WriteLine` в ядре никуда не попадает: `OutputType = WinExe`, консоли нет.
- Если оверлей стартовал и рисует меню, но в игре пусто — идти по шагу 4.

## 4. Структурные оффсеты (главный риск патча)

Статические адреса находятся по AOB и почти не меняются. Всё остальное — `FieldOffset` в
`GameOffsets`, добытые вручную, и именно они разъезжаются. Самые нагруженные структуры:

| Структура | Полей | Кто страдает |
|---|---|---|
| `Actor` | 47 | всё, что читает игрока/монстров |
| `AreaInstance` | 28 | игрок, зоны, переходы |
| `Shrine` | 17 | Altar/Shrine-фичи |
| `Buffs` / `Inventory` | 15 / 15 | аура-трекер, сташ |
| `UiElementBase` | 14 | все UI-плагины |
| `Entity` / `Life` | 14 / 14 | HP-бары, радар |
| `ModsAndObjectMagicProperties` | 12 | редкость, цены |
| `InGameState` | 10 | вся цепочка состояния |
| `ImportantUiElements` | 10 | карта, инвентарь |

Порядок проверки:

1. `Core.States.GameCurrentState == InGameState` — если нет, смотреть `GameStateOffsets`/`InGameStateOffset`.
2. Персонаж: `AreaInstance` → `LocalPlayer` → `Render` (позиция). Радар/HP-бары.
3. Сущности: `AwakeEntities` map, `Life`, `Render`. Радар.
4. UI: `UiElementBaseOffset` — `Children 0x10`, `Parent 0xB8`, `RelativePosition 0x100`,
   `Flags 0x168`, `UnscaledSize 0x270`, `Text 0x360`
   (на 2026-09-05 поля сдвинулись на −0x18, а `Text` — на −0x30; на 1.0 проверены для окна Favours).
5. Инвентарь/сташ: `InventoryOffset`, `InventoryItem`.

## 5. Плагины: порядок починки

1. **Radar** — без него играть больно.
2. **RitualHelper / LootValue** — цены.
3. **Atlas / Atlas2** — карты.
4. **SekhemaHelper / RunecraftHelper / RuneforgeHelper** — лиговые механики.
5. Остальное (AutoPot зависит только от `Life`, обычно переживает патч).

## 6. Известные хрупкие места в плагинах

- **UI-флаги-фингерпринты**: `0x00502EF1`, `0x00542EF1`, `0x00402EF3` и т.п. в `Atlas`,
  `RuneforgeHelper`, `LootValue`. Меняются почти каждый патч. Ищутся перебором флагов видимых
  элементов (см. `Runeforge.PanelFlagFingerprints`).
- **Индексы `root[N].children[M]`**: на 0.5 → 1.0 окно Favours переехало с `root[76]` на `root[75]`,
  индекс ребёнка (13) не изменился. Всегда проверять, а не доверять.
- **Hex-константы по плагинам** (сколько ссылок `0x…` в коде):
  `RunecraftHelper` 381, `Atlas` 358, `SekhemaHelper` 234, `RuneforgeHelper` 122,
  `LootTracker` 94, `Atlas2` 74.
- **RitualHelper** уже само-исцеляющийся: пробует `0x4E0`/`0x4F8` для предмета и `0x360`/`0x390`
  для текста, защёлкивает валидный вариант, пишет `diag.log` и `ui_probe.txt`.

## 7. Инструменты

| Инструмент | Что делает |
|---|---|
| `tools/PatternProbe` (обычный запуск) | проверяет все AOB-паттерны по живому процессу или по файлу (`--file`) |
| `tools/PatternProbe --find-counter` | ищет `AreaChangeCounter` через строку лога и xref |
| `tools/PatternProbe --dump --at 0x… ` | байты вокруг адреса + уникальность окна (для сборки нового паттерна) |
| RitualHelper → Advanced → Diagnose Pricing | пишет `ui_probe.txt`: реальные оффсеты текста/предметов и путь окна от корня |
