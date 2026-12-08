# Контракты интерфейсов F5 DeviceOps 1.1

## REST
Основной контракт: [OpenAPI](../src/F5.Server/wwwroot/openapi.json), доступен через GET /api/openapi.json. 207 операций после пополнения инвентаря (150 ранее, 57 добавлены). tests/api_contract.py проверяет буквальные MapGet/Post/Put/Delete/Patch/Head/Options, нормализует ограничения параметров, запрещает новый недокументированный маршрут и неизвестную группу. Не заменяет runtime-тесты, проверку сериализации DTO, всех статусов или динамических маршрутов. Некоторые сложные ответы ещё описаны семантически, без полной схемы полей; не использовать как гарантию готовности генерации SDK. Авторизация: административный bearer-ключ либо браузерный маркер вместе с HttpOnly cookie; Agent/Service — токен соответствующей роли и станции; Telegram — подписанный X-Telegram-Init-Data, область клуба и права. Не передавать учётные данные в URL, логи или примеры. Не повторять изменяющие вызовы при неизвестном результате без сверки состояния.

## MCP
- Серверный offline-режим ScenarioMcp: JSON-RPC 2.0 по stdio, версия 2025-11-25, одна строка до 32768 символов, глубина JSON до 16. initialize, notifications/initialized, ping, tools/list, tools/call. Только f5_scenario_catalog и f5_scenario_draft. Черновики не подписываются, не публикуются и не выполняются, ID не резервируется.
- Гостевой локальный MCP — отдельный интерфейс, не расширение административного REST. Список инструментов и условия согласия: [GUEST-MCP.md](GUEST-MCP.md). FACEIT-перезагрузка не является универсальным MCP-инструментом.
- Проверки: tests/scenario_mcp.mjs и guest-profile-self-test. Не считать наличие инструмента разрешением на действие.

## SignalR
/hubs/f5: SubscribeAdmin(token), SubscribeRelay(id,token), SubscribePc(id,token,service) возвращают bool. Одна роль на соединение; при отказе соединение прерывается. Relay использует токен Service, подписывается на две роли своей станции. События без аргументов JobAvailable (станция), FleetChanged и EventsChanged (администратор). Уведомления объединяются и могут теряться при обрыве, REST остаётся источником истины. Проверки: tests/realtime_server.mjs и tests/realtime_client.cjs. См. [REALTIME.md](REALTIME.md).

## IPC
F5.DeviceOps.Agent.v1: один запрос/ответ на соединение, 4-байтовая little-endian длина, UTF-8 JSON, 1–2097152 байта, PascalCase для полей Id, Token, Method, Path, Body и Status/Body. Обычный запрос требует GUID N станции, 64 hex токен, GET/POST/WAIT, разрешённый путь; POST до 512 Ки символов Body. WAIT wake ожидает изменение версии до 10 секунд, общий дедлайн соединения 15 секунд. LOCAL отдельно проверяет административную роль и разрешённые операции; не доступен через обычный валидатор. ACL запрещает удалённый доступ, не заменяет проверку роли. Список путей — LocalTransport.Valid и LocalAgentBridge. Не журналировать кадры или токены.

UIA worker-протоколы — внутренние, не публичные API: GuestUiaIsolation (guest/recorder, stdio, guard), StudioUiaWatchdog (scan/invoke, stdio), InstallerWatchdog (progress/pulse/result, NamedPipe CurrentUserOnly). Все используют ограниченные кадры LocalTransport; наследуют текущие права, не принимают произвольные команды. Таймаут не доказывает отмену уже переданного действия. См. [IPC-AND-JOURNAL.md](IPC-AND-JOURNAL.md) и [AUTOMATION.md](AUTOMATION.md).

## Границы проверки
Эта ревизия описывает маршруты и транспорт по исходникам, не подтверждает полное покрытие всех DTO, исключений, физического UIA, актуальность внешних ресурсов или безопасность каждого вызова. Любое расширение API требует явной ревизии прав и негативных тестов.
