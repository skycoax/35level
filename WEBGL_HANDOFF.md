# WebGL для itch.io

Сборка под браузер собирается одной командой и заливается на itch.io архивом.
Источник правды — `Assets/Editor/WebGLBuildTool.cs` (настройки) и
`Assets/WebGLTemplates/Itch/index.html` (страница вокруг канваса).

## Контекст

Unity **6000.5.9f1**, URP, Linear color space, только New Input System.
Модуль **WebGL Build Support** установлен (`B:\GameDevelopment\UnityEngine\6000.5.9f1`).

---

## Как собрать

**Из редактора:** `Tools > Build > WebGL for itch.io`.
Результат — `Builds/WebGL/` (папка в `.gitignore`), `index.html` лежит в её корне.

**Из консоли** (редактор должен быть закрыт — он держит проект):

```
"B:\GameDevelopment\UnityEngine\6000.5.9f1\Editor\Unity.exe" -quit -batchmode ^
  -projectPath "C:\Users\user\35level" ^
  -executeMethod WebGLBuildTool.BuildFromCommandLine ^
  -logFile "%CD%\Logs\webgl-build.log"
```

Ход сборки пишется в `Builds/webgl-build-status.txt` (`RUNNING` / `SUCCEEDED` / `FAILED`) —
по нему видно результат, не открывая редактор.

`Tools > Build > Apply itch.io WebGL settings (no build)` применяет только настройки,
если нужно собрать через обычное окно Build Profiles.

---

## Почему настройки именно такие

Каждая строка в `ApplySettings()` закрывает конкретную поломку на itch.io, а не «так принято».
Настройки переприменяются перед **каждой** сборкой: случайная правка в окне Player Settings
не должна тихо уехать в загруженную игру.

| Настройка | Зачем |
|---|---|
| **Brotli + Decompression Fallback** | itch.io отдаёт файлы статикой и **не ставит** заголовок `Content-Encoding`. Без fallback игра падает на `Unable to parse Build/*.framework.js.br`. С ним загрузчик распакует сам, а на нормальном хосте всё равно возьмёт быстрый нативный путь. |
| **Threads Support = off** | `SharedArrayBuffer` требует заголовков COOP/COEP, которых на itch.io нет. Сборка с потоками там просто не стартует. |
| **Initial memory 256 МБ, Geometric** | Дефолтные 32 МБ означают десяток расширений кучи за загрузку, и каждое — копирование всей кучи. Дешевле сразу начать там, где всё закончится. |
| **Power preference = High Performance** | Просит у браузера дискретную видеокарту. URP на встройке — вторая половина всех «у меня 10 fps». |
| **Graphics API = WebGL 2 (OpenGLES3)** | Проект в Linear color space, WebGL 1 так не умеет. Пусть это будет решением на этапе сборки, а не чёрным экраном у игрока. |
| **Managed stripping = Minimal** | Input System и TextMeshPro достают типы по имени в рантайме. Агрессивный stripping выкидывает то, что видит только рефлексия. |
| **Exceptions = Explicitly Thrown Only** | Ошибки в C# по-прежнему видны, но без размера и тормозов полной поддержки исключений. |
| **Name Files As Hashes = off** | Хэши в именах ломают кэш itch.io и делают частичную перезаливку невозможной. |

### Уровень качества: WebGL смотрит на профиль **PC**

`ProjectSettings/QualitySettings.asset` -> `m_PerPlatformDefaultQuality: WebGL: 1`.

По умолчанию Unity даёт вебу нулевой уровень — у нас это **Mobile**, а `Mobile_RPAsset` рендерит
в `m_RenderScale: 0.8`. То есть картинка в браузере приходила бы мыльной: рендер в 80 % и растяжка
обратно. На профиле PC — полное разрешение, тени 2048, четыре каскада, мягкие тени.

Игрок по-прежнему может переключиться на «Mobile» в настройках, если ему нужен fps.

**Про предупреждение в консоли.** В браузере всегда будет:

```
Shader 'Hidden/Universal Render Pipeline/Edge Adaptive Spatial Upsampling' is not supported
(in 'Blit FSR Upscaling'). PostProcessing render passes will not execute.
```

Формулировка Unity пугает сильнее, чем стоит. `Fsr1UpscalePostProcessPass` — **отдельный** пас со
своим `m_IsValid`; шейдера FSR в WebGL нет, поэтому выключается только он, а bloom, тонмаппинг и
виньетка живут в других пасах и работают. Текст сообщения общий для любого пост-пас-материала,
который не собрался, — читать его как «постобработки нет» неверно. Трогать тут нечего.

---

## Страница вокруг игры

Стоковый шаблон Unity рисует канвас фиксированного размера, серую рамку и футер с логотипом —
внутри iframe у itch.io это выглядит как игра в марке на конверте.
`Assets/WebGLTemplates/Itch/index.html` вместо этого:

- канвас на **100 %** окна, без скролла и без футера;
- экран загрузки в палитре меню (графит + `#FF9A2E`) с процентами;
- `devicePixelRatio` ограничен двойкой на десктопе и единицей на телефоне — retina иначе просит
  вчетверо больше пикселей и делит fps пополам;
- стрелки, пробел и Tab не прокручивают страницу itch.io (`preventDefault`, но никогда не
  `stopPropagation` — иначе клавиши перестанет видеть движок);
- правая кнопка мыши — игровая, контекстное меню отключено;
- канвас забирает фокус по клику, плюс подсказка «Кликните по игре, чтобы управлять»:
  в iframe без фокуса клавиатура не работает, и это самый частый баг-репорт на itch.io;
- ошибки загрузчика показываются баннером, а не молчаливым чёрным экраном;
- своя кнопка полноэкранного режима в углу.

---

## Что в браузере ведёт себя иначе

**Разрешение, режим окна и вертикалка** (`GameSettings.ScreenOptionsSupported`).
Канвас принадлежит странице, а частота кадров — `requestAnimationFrame`.
`Screen.SetResolution` внутри iframe прибивает канвас к размеру, которого у рамки не было, и игра
уезжает за край. В вебе эти три строки не пишутся в движок, не сохраняются в `PlayerPrefs` и
скрыты в окне настроек — обещание «здесь нет ручек, которые ничего не делают» остаётся в силе.

**Esc и захват курсора** (`CursorControl`, `PauseMenu.PointerLockEscaped`).
В браузере Esc тратится на выход из pointer lock: событие обрабатывает сам браузер, до игры
нажатие не доходит. Поэтому пауза ловит не клавишу, а **потерю захвата, который геймплей всё ещё
хочет** — для этого `CursorControl` помнит, что игра просила, отдельно от того, что у неё есть.
Отпустить курсор самой (выход из докинга) и потерять его по Esc — это теперь разные события.

Обратно захват просит `GamePause.Resume()`: клик по «Продолжить» — это пользовательский жест,
единственный момент, когда браузер вообще готов дать pointer lock. Если он всё же откажет,
движок переспросит на следующем клике игрока.

**Звук.** Браузер не даёт запустить AudioContext до первого клика по странице. В игру всё равно
входят через кнопку «Играть», так что вопрос закрыт сам собой.

---

## Заливка на itch.io

1. Удалить `Builds/WebGL/35level_BurstDebugInformation_DoNotShip` — Unity кладёт её рядом со
   сборкой, в игре она не нужна и весит зря.
2. Заархивировать **содержимое** `Builds/WebGL` так, чтобы `index.html` был в корне архива:

   ```powershell
   Remove-Item -Recurse -Force Builds\WebGL\*_BurstDebugInformation_DoNotShip -ErrorAction SilentlyContinue
   Compress-Archive -Path Builds\WebGL\* -DestinationPath Builds\35level-webgl.zip -Force
   ```

3. На странице проекта: **Kind of project → HTML**, загрузить zip, отметить у файла
   **This file will be played in the browser**.
4. **Embed options:**
   - Viewport — `1280 × 720` (шаблон растянется под любой, но 16:9 — то, подо что он писался);
   - **Fullscreen button** — включить;
   - **Mobile friendly** — выключить: игра под мышь и клавиатуру;
   - «Automatically start on page load» — по вкусу, загрузка не мгновенная.
5. Проверять открытой консолью браузера. Пустой чёрный канвас без ошибок в консоли — почти всегда
   не сборка, а забытая галочка из шага 3 (itch.io отдал zip как файл для скачивания, а не как игру).
