<p align="center">
  <a href="README.md">English</a> | <b>Русский</b>
</p>

# Билдер Android-порта для Casualties: Unknown

Превращает вашу Windows-копию Casualties: Unknown в нативный Android-APK.

Собирать нужно на Linux x86_64, свободного места около 20 ГБ, первая сборка занимает от 20
до 25 минут. Телефону нужен Android 8.0 (API 26) или новее, arm64, и около 2 ГБ свободного
места. На выходе `build/CasualtiesUnknown.apk`, примерно 620 МБ.

> Это неофициальный фанатский проект, с Orsoniks и Oro Interactive он не связан. Игра
> должна быть у вас, а APK предназначен только для личного использования. Распространять
> его запрещено. Подробности в [LEGAL.md](LEGAL.md).

## Подготовка системы

Нужны Unity 2022.3.62f3 с модулем Android Build Support (IL2CPP), Android SDK (build-tools,
platform 33+), Android NDK 27.2.12479018, .NET SDK 10 и Python 3.

### Arch Linux

```bash
sudo pacman -S --needed git python dotnet-sdk unzip
dotnet tool install -g ilspycmd --version 11.2.0.10050
export PATH="$HOME/.dotnet/tools:$PATH"
```

Unity 2022.3.62f3 ставится через Unity Hub (Installs → Archive), при установке отметьте
Android Build Support и Android SDK & NDK Tools. SDK и NDK можно поставить отдельно,
например из AUR (`android-sdk`, `android-ndk`), но версия NDK должна быть 27.2.12479018.

### Ubuntu / WSL

```bash
sudo apt update
sudo apt install -y git python3 python3-venv unzip curl
curl -fsSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 10.0
export PATH="$HOME/.dotnet:$HOME/.dotnet/tools:$PATH"
dotnet tool install -g ilspycmd --version 11.2.0.10050
```

Unity 2022.3.62f3 ставится как Linux-редактор с Android Build Support. Android SDK и NDK
27.2.12479018 берутся через Android Studio или SDK Manager.

## Сборка

```bash
git clone https://github.com/pavelebanavel/cu-android-builder.git
cd cu-android-builder

# проверить окружение (быстро, без сборки)
python3 make_apk.py --check

# собрать APK; путь — папка игры с CasualtiesUnknown_Data
python3 make_apk.py "/путь/к/Casualties Unknown"
```

Если игра лежит в `input/game/`, путь можно не указывать:

```bash
python3 make_apk.py
```

Если Unity, SDK или NDK стоят не в стандартном месте, передайте пути:

```bash
python3 make_apk.py \
  --unity ~/Unity/2022.3.62f3 \
  --sdk ~/Android/Sdk \
  --ndk ~/Android/ndk/27.2.12479018 \
  "/путь/к/Casualties Unknown"
```

Когда сборка закончится, скрипт напечатает путь к APK и подождёт нажатия клавиши.

## Моды

Билдер сам находит моды в `BepInEx/plugins` внутри папки игры и спрашивает
`Build with mods? [Y/n]`. Enter или `y` собирает с модами, `n` без них.

Другая папка с модами:

```bash
python3 make_apk.py --mods "/путь/к/модам" "/путь/к/Casualties Unknown"
```

Для геймпада нужен мод Analog Expie, файл `GamepadSupport.dll`
([Nexus: scavprototype/mods/578](https://www.nexusmods.com/scavprototype/mods/578)). Вибрация
мода идёт в вибромотор телефона, с геймпадом и без него; на устройстве без вибромотора она
молчит. На телефоне без управления амплитудой она играет короткими импульсами с паузами,
чтобы мотор не гудел непрерывно. **Без этого мода вибрации нет вообще**: мотор телефона
на Android дёргает только он, поэтому сборка без `GamepadSupport.dll` не вибрирует. В Port
Settings есть переключатель **Force vibration off**, который выключает вибрацию мода.
Мини-игры работают и пальцем: лапа встаёт под
точку нажатия, поэтому цифры на кейпаде и осколки выбираются там, куда нажал.

Проверенные моды: `GamepadSupport` для геймпада, `QoL.Unknown` для инвентаря и интерфейса,
`ComfortsUnknown.Performance` для производительности. Остальные BepInEx-моды тоже
конвертируются, но без гарантии.

## Готовый APK

`build/CasualtiesUnknown.apk` ставится на телефон как обычный APK. Нужен Android 8.0+ и
arm64.

## Первый запуск

Первый старт занимает минуту-две, пока игра распаковывает данные.

Файлы игры лежат в:

```
/storage/emulated/0/Android/data/com.pavelebanavel.casualtiesunknown.port/files/
```

| Файл / папка | Содержимое |
|--------------|------------|
| `save.sv` | ваш сейв, скопируйте его перед удалением |
| `settings.json` | настройки игры |
| `Lang/`, `custommusic/` | языки и ваша музыка |
| `BepInEx/config/` | настройки модов, создаются при первом запуске |
| `padtrace.log` | лог геймпада, пишется при активном моде |

## Решение проблем

| Проблема | Что делать |
|----------|------------|
| `no game folder found` | Положите игру в `input/game/` или запустите `python3 make_apk.py "/путь/к/игре"` |
| `mods were not found` | DLL в `input/mods/` или `BepInEx/plugins`, либо `--no-mods` |
| Ошибка лицензии Unity | Откройте Unity Hub, войдите и активируйте Personal |
| `ilspycmd` not found | `dotnet tool install -g ilspycmd --version 11.2.0.10050`, потом переоткройте терминал |
| Сборка падает после обновления игры | Порт патчит точный код, и обновление может его сдвинуть. Сборка останавливается на `FAIL fix ...`; откройте issue с `logs/build.log` |
| Чёрный экран или краш при старте | Посмотрите `adb logcat`; если сборка прошла, пришлите `logs/build.log` |
| Геймпад не реагирует | Проверьте, что `GamepadSupport` попал в сборку, подключите пад до запуска и посмотрите `padtrace.log` |
| Мало FPS | В настройках игры поставьте лимит FPS `0` (максимум экрана) или `120`; vsync на Android выключен и ни на что не влияет. Включите *Pixelated rendering* и закройте фоновые приложения |

Логи сборки: `logs/build.log`, `logs/bootstrap.log`, `logs/patch_assets.log`,
`unity/Port/logs/modbuild.log`.

## FAQ

**Другие Unity-игры?** Нет, фиксы специфичны для Casualties: Unknown.

**Поделиться APK?** Нет, распространение APK запрещено по правилам DMCA.

**Нужен интернет?** Только для первой сборки, чтобы скачать Python-пакеты. Игра работает
офлайн.

**Мультиплеер?** Нет, Steam-функции (друзья, достижения, мультиплеер) заглушены.

**Другие моды?** Конвертируются, но могут не работать. Windows-only UI и нативные вызовы
обычно ломаются.

**Сейвы с PC пойдут?** Обычно да, если скопировать файлы в папку приложения. Сделайте
бэкап.

## Как это работает

1. `ilspycmd` декомпилирует `Assembly-CSharp.dll` из вашей копии
2. `make_game_source.py` накладывает Android-фиксы по точному совпадению текста
3. `prepare_mods.sh` собирает конвертер и переписывает моды: field accessors запекаются,
   путь контроллера переписывается под Android, Windows-only куски заменяются
4. Unity компилирует IL2CPP под arm64 и собирает плеер
5. Код плеера пересаживается в копию данных игры, после чего всё зипуется, выравнивается и
   подписывается

Ничего из игры здесь не хранится: нет декомпила, ассетов, APK и конвертированных модов.

Дорабатываете сам сборщик? [`ARCHITECTURE.md`](ARCHITECTURE.md) описывает, что за что
отвечает, а [`AGENTS.md`](AGENTS.md) — правила и проверенные команды.

## Благодарности

- Casualties: Unknown, Orsoniks / Oro Interactive
- Моды: QoL.Unknown, ComfortsUnknown.Performance, GamepadSupport
- Инструменты: Unity, BepInEx, Harmony, MonoMod, Mono.Cecil, Newtonsoft.Json. Лицензии в
  [THIRD_PARTY.md](THIRD_PARTY.md)

## Лицензия

Код билдера распространяется по MIT, см. [LICENSE](LICENSE). Лицензия не покрывает игру,
её ассеты и сторонние компоненты, см. [THIRD_PARTY.md](THIRD_PARTY.md).
