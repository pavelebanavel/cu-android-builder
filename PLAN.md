# Casualties: Unknown → Android — порт

Рабочая папка: `/home/pavelebanavel/Projects/cu-android`
Исходник (не трогаем): `/home/pavelebanavel/Games/Casualties Unknown`

## Recon (заполнено по факту, не по памяти)

| Что | Значение | Откуда |
|---|---|---|
| Unity | `2022.3.62f3`, changeset `96770f904ca7` | `strings UnityPlayer.dll`, services.api.unity.com |
| Backend | **Mono** (`Managed/*.dll`, нет GameAssembly/libil2cpp) | `CasualtiesUnknown_Data/Managed` |
| Пакеты | URP `14.0.12`, TMP `3.0.7`, 2D Animation/PixelPerfect/SpriteShape/TilemapExtras/IK/Common | `Managed/*.dll` |
| Цвет | **Linear** (`m_ActiveColorSpace = 1`) | `globalgamemanagers` |
| Разрешение | 1920×1080, сплэш выключен, 6 уровней качества | `PlayerSettings` |
| Графика | все шейдеры только D3D11 (`platforms = [4]`) | `Shader` объекты |
| Шейдеры | **68**: 40 stock (URP Hidden/*, TMP, URP 2D), **28 custom** `Shader Graphs/*` | `scripts/shaders_inventory.py` |
| Данные | нет Addressables; `resources.assets`, `sharedassets0/1`, `level0/1` | `CasualtiesUnknown_Data` |
| Читает рядом с данными | `dataPath + "/Lang/*.json"`, `dataPath + "/custommusic"` | `Assembly-CSharp` |
| Пишет | `persistentDataPath + "\\save.sv"`, `"\\console.json"`, `"/settings.json"` — **Windows-разделители** | `Assembly-CSharp` |
| Ввод | legacy Input Manager, 86× `Input.GetKey*`, 44× `Input.mousePosition`; Input System отсутствует | `Managed` |
| Плагины | `Plugins/x86_64/{lib_burst_generated,NativeNamedPipe,steam_api64,steam_api64_o}.dll` — на ARM не грузятся | `Plugins/x86_64` |
| Steam | Steamworks.NET + DiscordRPC присутствуют в Managed | `Managed` |
| Моды (desktop) | BepInEx 5.4.23.3: `CUGamepad`, `ComfortsUnknown.Performance`, `QoL.Unknown` | `BepInEx/plugins` |

## Ветки решения

- Backend **A (Mono)**: патчим `Managed/*.dll` через Cecil, BCL меняем на донорский.
- Шейдеры: Windows-only → нужен донор для stock (наш же пустой player, always-included) + конверсия 28 ShaderGraph.
- Контент: сериализованные assets, ничего переуказывать не надо.
- Ввод: keyboard-only → нужен шим; это и есть мод «геймпад».
- Мир 2D: лаунчер короткий, перф-работа узкая.

## Порядок работ

| # | Шаг | Артефакт | Доказательство |
|---|---|---|---|
| 1 | Recon | этот файл | версия, backend, ABI, шейдеры, пути |
| 2 | Пустой player 2022.3.62f3 (Mono, ARM64+x86_64, GLES3, Linear) + stock-шейдеры в Always Included | `build/baseline.apk` | ставится, показывает пустой экран; лог `always-included: N, 0 missing` |
| 3 | Трансплант данных + замена BCL + ретег API | `build/game-raw.apk` | доходит до своего меню, без `EntryPointNotFoundException` |
| 4 | Триаж загрузки | список фиксов | меню → геймплей |
| 5 | Играбельность (ввод) | тач/пад | можно двигаться и открывать меню |
| 6 | PortFix + HUD | `PortFix.dll` | fps/время кадра на скриншоте |
| 7 | Настройки + лаунчер | файл на каждый параметр | настройка меняет игру без adb |
| 8 | Замеры | числа в этом файле | кадр и каденс на холодном устройстве |

## Моды: цель и способ

BepInEx 5 x64 для ПК не переносится на этот Android-порт одним копированием папки `BepInEx/plugins`: desktop Doorstop/bootstrap привязан к Windows, а порт собран под ARM64 и IL2CPP. Сами C#-плагины содержат управляемый CIL/MSIL и не привязаны к x86_64/ARM64, если в них нет нативных зависимостей; однако плагин должен совпадать с runtime и API загрузчика, а его Harmony-патчи должны поддерживаться целевой средой.

### Моды: исследование и план поддержки

- На ПК Casualties: Unknown использует BepInEx 5 x64 на Mono; плагины лежат в `BepInEx/plugins/`.
- BepInEx — загрузчик плагинов Unity. Bootstrap/doorstop запускает загрузчик в процессе игры; загрузчик поднимает совместимую среду и сканирует каталог плагинов. DLL плагинов обычно содержат управляемый CIL/MSIL, который исполняет среда .NET/Mono.
- Плагины могут зависеть от Harmony, конфигураций, ресурсов, конкретного Unity API и Mono-поведения. Поэтому переносимость формата DLL не означает совместимость самого плагина.
- IL2CPP использует AOT и требует отдельного IL2CPP-совместимого пути загрузки, interop API и механизмов патчинга. BepInEx документирует раздельные Mono- и IL2CPP-плагины; Harmony runtime-патчинг также требует совместимой среды.
- **Решение по объёму:** поддержку модов не исключать из проекта; вынести её в отдельный исследовательский этап после стабилизации игрового запуска и меню. Сначала проверить один простой управляемый мод без нативных зависимостей и измерить, какие изменения нужны для загрузчика, Harmony и API игры.
- **Варианты реализации:** (1) встроенный Android/IL2CPP-загрузчик с каталогом `persistentDataPath/BepInEx/plugins/`; (2) проверка LemonLoader как возможного Android/IL2CPP bootstrap, отдельно подтвердив совместимость с Unity 2022.3.62f3 и этой игрой. Не обещать совместимость с готовыми BepInEx 5 Mono-модами до проверки.
- Ранее намеченный `PortFix` (Harmony + `Assembly.Load` из `persistentDataPath/BepInEx/plugins/*.dll`) остаётся прототипом/вариантом, а не подтверждённым решением: `Assembly.Load` сам по себе не даёт работающий загрузчик на IL2CPP.

| Мод | Поведение (из декомпиляции) | Перенос |
|---|---|---|
| CUGamepad | XInput → Harmony-патчи `Input.GetKey*`, курсор правым стиком, миниигры, вибрация | переписать ввод на Android-джойстик (`Input.GetAxisRaw`), вибрация через `Handheld`/JNI |
| QoL.Unknown / InDepthSave | полное сохранение состояния мира в именованные слоты | портировать `InDepthSave*` (открытый исходник) |
| ComfortsUnknown.Performance | FarAreas/FarLights/FarSounds/FarUpdates, FpsCounter, VideoSettings | взять то, что реально даёт кадры на телефоне |

## Пивот: только ARM64 → IL2CPP + сборка кода игры из декомпиляции

Телефон не поддерживает armeabi-v7a, а Mono в Unity 2022.3 для Android есть только под ARMv7
(`PlaybackEngines/AndroidPlayer/Variations/mono/*/Libs/armeabi-v7a`); IL2CPP — под arm64-v8a.
Значит единственный путь на устройство — IL2CPP, а IL2CPP требует, чтобы код игры был сборкой
внутри проекта. Поэтому:

- `scripts/make_game_source.py` превращает `decomp/game/Assembly-CSharp.decompiled.cs` в
  `unity/Port/Assets/Game/Game.cs` (+ заглушки `SteamManager`/`RPCManager`); правки — точным текстом,
  при расхождении скрипт падает, а не молча меняет игру.
- Имя сборки остаётся `Assembly-CSharp`, поэтому сериализованные MonoScript в данных игры
  резолвятся без переименований.
- Компиляция: 61k строк, 3 ошибки (2× устаревший `CollisionDetectionMode2D.None`, 1× CS0136) —
  все три закрыты в скрипте.
- Моды становятся правками исходников/отдельными asmdef в сборке: рантайм-загрузка DLL на IL2CPP
  невозможна. BepInEx-совместимость на Android-arm64 — только через LemonLoader, отдельная ветка.

## Эффекты экрана: обязательный этап, не косметика

28 кастомных `Shader Graphs/*` сейчас — заглушки (identity blit / noop / sprite). Значит слой
состояния тела в первой сборке отсутствует: `ScreenPass` (`_Pain`, `_BloodAmount`, `_Consciousness`,
`_FrostAmount`, `_OverheatAmount`, `_BadFocusAmount`, `_InsanityFX`, `_PosterizeSteps`,
`_SaturationMult`, `_NightVisAmount`, `_Dirtyness`, `_LowOxyAmt`), `DamageScreen`, `BonusPass`,
`AberrationShader` — всё identity. Игра запустится, но без чувственной обратной связи по здоровью.

### Что выяснено про байткод (2026-11-29)

Байткод вытащен полностью: `scripts/dump_shader_blobs.py` → `work/dxbc/` — 68 шейдеров,
735 DXBC (по одному на стадию, Unity дедуплицирует одинаковые стадии между проходами,
поэтому стадия определяется по типу программы в чанке `SHDR`, а не по позиции).

Конвейер проверен: DXBC → SPIR-V (`vkd3d-compiler -x dxbc-tpf -b spirv-binary`) → HLSL
(`spirv-cross --hlsl --shader-model 50`, собран из исходников в `work/tools/SPIRV-Cross/build`).
Для `Shader Graphs/ScreenPass` фрагментный шейдер даёт 717 строк валидного HLSL.

**Ограничение, которое меняет план:** Unity вырезает из шипнутых шейдеров чанк `RDEF`
(рефлексию), поэтому в байткоде нет имён — ни свойств материала, ни глобалов. Константные
буферы выглядят как `cb0_0_m0[84]` / `cb1_1_m0[12]`. Значит дословный перенос «DXBC → .shader»
невозможен без ручного восстановления имён, а раскладка `UnityPerMaterial` зависит от порядка
свойств в Shader Graph, который в байткоде не сохраняется.

Поэтому эффекты восстанавливаются **семантически**, байткод — как спецификация:
- имена и смысл свойств известны из декомпиляции (`ScreenPass.cs`: `_Pain = pain*0.01`,
  `_Consciousness = 1 - fogAmount`, `_PosterizeSteps = 124/800`, `_PlayerPos = position`, …);
- текстуры известны из материалов (`MainPassScreen`: `_ScreenIce` + 5 `_SampleTexture2D_*`;
  `DmgMat`: `_BrainTex`, `_RadTex`; `AberMat`: `aberrationTex`);
- из ассемблера берутся точные константы и структура: виньетки от `_Pain`/`_LowOxyAmt`,
  дизеринг-постеризация (hash + value/cellular noise), тинты по статусам, UV-скролл текстур.

Сверка — рендером тестовой сцены (Linux-плеер под Xvfb) и, когда появится телефон, скриншотами
на устройстве при известных значениях параметров.

Порядок: `ScreenPass` (оверлей, экран не читает — проще всего и даёт основное ощущение) →
`DamageScreen` → `BonusPass` → `AberrationShader` → `ScreenSpaceDistortion`/`ObserverShader` →
погода (`RadBackground`, `RadLine`, `Snowfall`, `RainShader`, `FogShader`) → мир/персонаж
(`HumanShader`, `Limb`, жидкости, `ProgressiveDestruct`).

## Журнал

- 2026-12-03: геймпад — убран самодельный оверлей курсора (рисовал указатель везде, где
  `PadCursor.Owns`) и постфикс `Bindings.ResolveSlots`: они меняли поведение мода вместо того,
  чтобы воспроизводить его. Осталось только то, чего у Android нет, а на ПК мод считает само
  собой разумеющимся:
  `BaseInput.mousePresent` — на ПК мышь есть всегда, на Android только с настоящей мышью, а
  `StandaloneInputModule` без неё вообще не обрабатывает pointer-события, поэтому не работает
  ни hover, ни клик, ни `WoundViewLimb.OnPointerEnter`, который единственный выставляет
  `limbLookingAt` → `PlayerCamera.selectedLimb` (то есть лечилась всегда одна конечность);
  `Bindings.EnsureResolved` перед `UIUtil.GetEventSystemRaycastResults` — мод разрешает ввод на
  первом `Input.GetKey*` кадра, а `PlayerCamera.Update` делает raycast раньше, поэтому нажатие
  LB/RB переносило курсор уже после raycast, игра искала предмет по старой позиции, не находила
  и мод через 0.25 с бросал перенос («отпускается через секунду»).
  В мосту: пад, не попавший в один скан `InputDevice`, больше не считается отключённым сразу
  (ждём 1.5 с), иначе одно пустое сканирование отпускало все кнопки и рвало перенос.
  Добавлен трейс: `PortPad` пишет keycode → SDL-индекс и список зажатых клавиш,
  `PadTrace` — смену битмаски кнопок, разрешённые действия, `carry`, `aim`, позицию курсора,
  `dragItem`, открытые панели. Трейс намеренно не вызывает `Bindings.EnsureResolved`: иначе он
  сам менял бы порядок «разрешить ввод → raycast» и скрывал бы то, что измеряет.

- 2026-11-29: исправлена ориентация BC7 → ASTC 4×4: UnityPy декодирует BC7 в верхнем начале изображения, поэтому перед GLES ASTC-кодированием строки нужно перевернуть. Полная повторная конвертация всех 45 текстур вернула исходную композицию меню; подтверждено на OPPO CPH1931 (720×1600, landscape). Ранее установленный APK использовал устаревший staging и сохранял перевёрнутые слои.
- 2026-11-28: recon, скачивание Unity 2022.3.62f3 (Android-модуль у Unity для Linux отдаётся как macOS `.pkg`, распакован 7z+cpio).
- 2026-11-28: Mono только ARMv7 → пивот на IL2CPP/arm64; код игры собран из декомпиляции (3 правки, `Assets/Game/Game.cs`).
- 2026-11-28: план восстановления экранных эффектов из DXBC (vkd3d-shader → spirv-cross), приоритет — `ScreenPass`.
- 2026-11-29: IL2CPP/ARM64 собрался (5:15, 0 ошибок), `global-metadata.dat` содержит `Assembly-CSharp`,
  `PlayerCamera`, `WorldGeneration`, `SaveSystem`; стадия + патч (68/68 шейдеров с GLES3, 45 текстур → ASTC 4×4) + упаковка → `build/game-il2cpp.apk` 387.8 МБ, подписан, zipalign проверен.
- 2026-11-29: Android-пути: `PortPaths` распаковывает `assets/Lang/` и `assets/custommusic/` из APK
  в `persistentDataPath` (на Android `Application.dataPath` — это файл APK), `save.sv`/`console.json`
  переведены на `/`, `OpenInFileBrowser` не вызывает `Process.Start` на Android.
- 2026-11-29: из байткода вытащены все 735 DXBC (`scripts/dump_shader_blobs.py`), проверен конвейер
  DXBC → SPIR-V → HLSL; выяснено, что Unity вырезает `RDEF`, поэтому имена восстанавливаются
  семантически (см. раздел про эффекты).
