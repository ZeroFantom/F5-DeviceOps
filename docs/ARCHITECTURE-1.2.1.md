# F5 DeviceOps 1.2.1 · карта проекта

## Где изменить настройки

Начните с [DeviceOpsDefaults](../src/F5.Shared/Configuration/DeviceOpsDefaults.cs). Это один статический класс с отдельными файлами по назначению. Изменения констант вступают в силу после сборки. Значения переменных окружения берутся на целевой машине. Пароли, ключи выпуска и токены в исходники не попадают.

| Раздел класса | Чем управляет |
| --- | --- |
| [Protocol, Server, Storage](../src/F5.Shared/Configuration/DeviceOpsDefaults.cs) | Адреса групп API, события SignalR, порт, лимиты запросов и заданий, интервалы, имя базы и ожидание SQLite |
| [Commands, Station](../src/F5.Shared/Configuration/DeviceOpsDefaults.Commands.cs) | Идентификаторы команд и имена файлов станции |
| [Variables](../src/F5.Shared/Configuration/DeviceOpsDefaults.Variables.cs) | Имена переменных окружения |
| [Web](../src/F5.Shared/Configuration/DeviceOpsDefaults.Web.cs) | Переподключение, опрос, размер страниц и ограничения формы |
| [Agent](../src/F5.Shared/Configuration/DeviceOpsDefaults.Agent.cs) | Обмен, таймер, инспектор, страницы, инструменты гостя и подписи в трее |

После изменения настроек выполните из корня проекта

```sh
python scripts/sync_contracts.py
python scripts/sync_contracts.py --check
```

Первая команда перегенерирует TypeScript и метаданные публикации. Вторая только проверяет их. Например, для изменения лимита массового задания отредактируйте `Server.MaxStationsPerBatch`. Поле `limits.stationBatch` изменится при генерации. Для отдельных действий по-прежнему действуют более строгие ограничения каталога.

Версия сборки находится в [Directory.Build.props](../Directory.Build.props). Допуск протокола проверяется отдельно в [ReleaseVersion](../src/F5.Shared/Configuration/ReleaseVersion.cs). Новое имя команды само по себе не даёт прав на запуск. При изменении сетевых имён проверьте совместимость со станциями предыдущего выпуска.

## Как проходит команда

1. [Веб-панель](WEB-ARCHITECTURE.md) формирует запрос с идентификатором из сгенерированного каталога. Для массовых операций это `POST /api/v1/admin/jobs/batch`.
2. [HttpPipeline](../src/F5.Server/Startup/HttpPipeline.cs) проверяет транспорт, состояние инициализации и доступ. [BatchEndpoints](../src/F5.Server/Endpoints/Admin/BatchEndpoints.cs) проверяет цели, параметры и подтверждения до записи.
3. [Store.Batch](../src/F5.Server/Persistence/Stations/Store.Batch.cs) проверяет каждую станцию. Части Store используют одну блокировку и общее состояние. [Database](../src/F5.Server/Persistence/Sqlite/Database.cs) сохраняет существующую схему SQLite, WAL и явные транзакции.
4. [RealtimeSignals](../src/F5.Server/Services/Realtime/RealtimeSignals.cs) накапливает сигналы об изменениях. [RealtimeDispatch](../src/F5.Server/Services/Realtime/RealtimeDispatch.cs) уведомляет подписчиков. [F5RealtimeHub](../src/F5.Server/Hubs/F5RealtimeHub.cs) проверяет права на подписку. Содержимое команд и токены не проходят через сообщения о пробуждении.
5. [Store.Poll](../src/F5.Server/Persistence/Stations/Store.Polling.cs) выбирает задание для конкретной роли. Интерактивный [Agent](AGENT-ARCHITECTURE.md) и служба Windows работают с разными токенами. [Store.Complete](../src/F5.Server/Persistence/Stations/Store.Completion.cs) записывает результат.

## Разделение ответственности сервера

| Каталог в F5.Server | Назначение |
| --- | --- |
| [Startup](../src/F5.Server/Startup) | Командная строка, блокировка данных, HTTPS, порядок middleware и привязка маршрутов |
| [DI](../src/F5.Server/DI) | Срок жизни зависимостей, регистрация общих экземпляров и фоновых задач |
| [Abstractions](../src/F5.Server/Abstractions) и [Security](../src/F5.Server/Security) | Контракт доступа и его реализация, проверка сессий персонала и гостей |
| [Endpoints](../src/F5.Server/Endpoints) | HTTP-адаптеры для панели, агента, службы, мастера и внешних интеграций |
| [Models](../src/F5.Server/Models) и [контракты](../src/F5.Shared/Contracts) | Внутренние записи сервера и межпроцессные модели |
| [Services](../src/F5.Server/Services) | Предметная логика, проверки и фоновые задачи по функциям |
| [Hubs](../src/F5.Server/Hubs) и [Services/Realtime](../src/F5.Server/Services/Realtime) | Подписки и доставка изменений |
| [Persistence](../src/F5.Server/Persistence) | Транзакции SQLite, реестр станций и очередь |

## Как дополнить API

Добавьте обработчик в подходящий модуль, опишите вход, права, коды ответа и безопасный пример в [OpenAPI](../src/F5.Server/wwwroot/openapi.json). Страница **Администрирование → Документация API** читает локальный контракт. [Руководство по справочнику](API-DIAGNOSTICS.md) объясняет поиск, ссылки на модели и диагностику отказов.

```sh
python tests/api_contract.py
python tests/api_reference.py
python tests/api_reference_ui.py
dotnet build F5.DeviceOps.slnx -c Release
```

Для последней проверки интерфейса нужны зависимости панели, Playwright и Chromium. Для TypeScript запустите в `src/F5.Web` команды `npm ci`, `npm test`, `npm run typecheck` и `npm run build`.
