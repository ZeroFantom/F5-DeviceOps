# Веб-панель F5 DeviceOps

Исходники находятся в [src/F5.Web/src](../src/F5.Web/src). Панель построена на React и TypeScript. Разделы сгруппированы по задачам администратора. Общие средства загрузки, авторизации, уведомлений и выбора станций находятся в `shared`.

## Где искать код

| Задача | Путь относительно `src/F5.Web/src` |
| --- | --- |
| Запуск панели и отдельного мастера настройки | `main.tsx`, `app/App.tsx`, `features/setup` |
| Вход, восстановление и завершение сеанса | `app/auth`, `shared/api/session.ts` |
| Каталог маршрутов, переходы и названия | `app/navigation/routeCatalog.ts`, `Navigation.tsx`, `pages.ts` |
| Контекстная справка и безопасные инструкции | `features/help`, [OPERATOR-HELP.md](OPERATOR-HELP.md) |
| Общее сопоставление поисковых запросов | `shared/search/match.ts` |
| Режим и раскладка профиля администратора | `app/workspace` |
| Станции, схема зала, множественный выбор | `features/stations`, `features/stations/fleet` |
| Команды, подтверждения и проверка результата | `features/stations/commands/catalog.ts`, `approval.tsx`, `batch.ts` |
| Подсветка, программы и процессы | `features/stations/lighting`, `software`, `processes` |
| Политики и рабочий стол | `features/policies`, `features/desktop` |
| Телеметрия, аналитика, устройства и сеть | `features/diagnostics`, `analytics`, `hardware`, `network` |
| Документация API | `features/docs` |
| Переиспользуемые элементы | `shared/ui`, `shared/stations`, `shared/charts` |

## Настройки и версии

| Что меняется | Источник | Генерируемый модуль |
| --- | --- | --- |
| Префиксы API и события SignalR | [DeviceOpsDefaults.cs](../src/F5.Shared/Configuration/DeviceOpsDefaults.cs) | `config/protocol.ts` |
| Идентификаторы команд | [DeviceOpsDefaults.Commands.cs](../src/F5.Shared/Configuration/DeviceOpsDefaults.Commands.cs) | `config/commands.ts` |
| Интервалы SignalR, опрос, лимиты файлов и размера выборки | [DeviceOpsDefaults.Web.cs](../src/F5.Shared/Configuration/DeviceOpsDefaults.Web.cs), [DeviceOpsDefaults.Server.MaxStationsPerBatch](../src/F5.Shared/Configuration/DeviceOpsDefaults.cs) | `config/runtime.ts` |
| Текущая версия и список проверенных выпусков | [Directory.Build.props](../Directory.Build.props), [ReleaseVersion.cs](../src/F5.Shared/Configuration/ReleaseVersion.cs) | `config/release.ts` |

После изменения источника запустите `python3 scripts/sync_contracts.py` из корня репозитория. При выпуске новой версии сначала проверьте совместимость и обновите список `StableV1`. При расхождении генератор остановится.

- [config/compatibility.ts](../src/F5.Web/src/config/compatibility.ts) хранит минимальные версии отдельных возможностей. Для проверки Discord Gateway достаточно версии 1.1.43 и выше. Для управления подсветкой платы и памяти дополнительно нужен выпуск из списка `stableVersions`. Для функций, требующих одинаковой версии панели и агента, используется `releaseVersion`.
- [config/updateKinds.ts](../src/F5.Web/src/config/updateKinds.ts) задаёт группы команд для установщиков с повышенными правами и импорта сценариев.
- [config/runtime.ts](../src/F5.Web/src/config/runtime.ts) генерируется из целочисленных значений C#. Указывайте интервалы в миллисекундах и размеры файлов в байтах. Максимальный размер группы станций берётся из серверного лимита. Сервер повторно проверяет запросы.
- [config/vendors.ts](../src/F5.Web/src/config/vendors.ts) содержит версии, указанные в диалогах согласия. Перед изменением сверьте их с утверждёнными установщиками.

## Как обновляются данные

1. Экран получает `PageProps`. Хук `useResource<T>(path, props, interval)` читает данные относительно административного API. Для приостановки чтения передайте `null` в качестве пути. Для списка станций есть `useFleet<T>`.
2. `RealtimeProvider` создаёт одно подключение к хабу на текущий сеанс. `shared/realtime/protocol.ts` собирает сообщения из фрагментов, проверяет подписку и принимает только известные события. Токен передаётся при подписке и не попадает в URL.
3. `shared/realtime/resourcePolicy.ts` определяет, какой список нужно перечитать. Пока предыдущий запрос выполняется, повторные уведомления объединяются. При смене страницы запросы отменяются. Фоновая вкладка приостанавливает периодический опрос.
4. Запись проходит через `useMutation` и HTTP API. Отправка команды вызывается явным действием администратора. `submitBatch` сверяет идентификаторы станций в ответе с выбранными. Если ответ неполный, перед повтором проверьте историю заданий.
5. Для ZIP, подписанных JSON и файлов NAS используется `adminTransfer`. Он сохраняет исходное тело запроса. Для скачивания файлов из браузера есть `downloadBlob` и `downloadJson`.

Для нового раздела добавьте компонент в тематическую папку `features`, зарегистрируйте маршрут в `app/navigation/routeCatalog.ts`, сопоставьте компонент в `pages.ts`, добавьте справочную тему в `features/help/helpContent.ts` и укажите, какие уведомления должны обновлять данные. Новые команды согласуйте с серверным каталогом и проверками пользователя и станции. Проверки интерфейса не заменяют авторизацию на сервере.

## Проверки

В корне репозитория выполните `python3 scripts/sync_contracts.py --check`. В каталоге `src/F5.Web` с Node.js 22.12 или новее выполните

```sh
npm ci
npm test
npm run typecheck
npm run build
```

Команда `npm test` проверяет обработку ответов HTTP, обрыв и восстановление SignalR, совместимость выпусков и состав результатов массовой команды. Тесты с анализом TypeScript проверяют ещё два правила.

- Модули `shared` не зависят от разделов панели и кода запуска приложения.
- В модулях станций и политик используйте `commandId` из `config/commands.ts`. При обнаружении строковой копии идентификатора тест выведет путь к файлу, номер строки и имя константы.

В `tsconfig.json` включены строгая типизация и поиск неиспользуемых локальных объявлений. Настройки форматирования лежат в `.prettierrc.json`.

Из корня репозитория запустите `python3 tests/react_preview.py` с установленными Playwright и Chromium. Проверка использует локальную сборку из `src/F5.Web/dist` и изолированные данные. Станции клуба в этой проверке не участвуют.
