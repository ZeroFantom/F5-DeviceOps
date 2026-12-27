---
name: f5-diagnostics
description: Use when troubleshooting F5 DeviceOps, станция не в сети, команда зависла в очереди, расходятся статусы Agent и Service, обновление HTTPS или SSH не начинается.
---

# Диагностика F5

Начни с AGENTS.md и `docs/API-DIAGNOSTICS.md`. Зафиксируй версию, идентификатор тестовой станции, задачу, роль исполнителя, время UTC и последнее подтверждённое событие. Для разбора журналов из авторизованной панели используй `GET /api/v1/admin/diagnostics/stations` с `stationId` и `component`. Обезличивай вывод.

| Симптом | Что сверять |
|---|---|
| Агент недоступен | `online`, `lastSeen`, процесс F5.Agent в интерактивном сеансе, `src/F5.Agent/Presentation/Admin/Connection/LocalWindow.Polling.cs` и `src/F5.Server/Endpoints/Agent/HeartbeatEndpoints.cs` |
| Служба недоступна | `serviceOnline`, `serviceLastSeen`, состояние `F5DeviceOpsService` и `src/F5.Server/Endpoints/Service/HeartbeatEndpoints.cs` |
| Задание стоит | В `src/F5.Server/Persistence/Stations` проследи `Store.Scheduling.cs` → `Store.Polling.cs` → `Store.Completion.cs` по одному ID |
| Обновление | `docs/SELF-UPDATE.md`, фактические версии и применимые условия текущей ветки |

**Пример.** Если служба на связи, а время последнего отчёта Agent старое, проверь, кто выполняет команду. Для работы в окне нужен интерактивный агент. На разрешённой тестовой машине доступны чтение `Get-Service -Name F5DeviceOpsService` и `Get-Process -Name F5.Agent`. Не смешивай службу с процессом в сеансе гостя.

1. Раздели создание задания, выбор получателя, возврат из Poll, выполнение и приём результата. Запиши причину первого пропущенного перехода. Доставка сама по себе не подтверждает успех.
2. Для обновлений проверь назначение версии, готовность службы, доступность пакета и конкретное решение о перезагрузке. Для конфликта SSH сначала сверь адрес и доверенный отпечаток. Не сбрасывай доверие, подпись, UWF или очередь ради эксперимента.
3. Воспроизведи в изолированном стенде с синтетическими данными. `tests/station_tools.mjs` требует тестового сервера из `.github/workflows/ci.yml`. Проверки решений SSH есть в `tests/managed_ssh.ps1`. Отдельно укажи, что наблюдалось на реальном ПК и что требует проверки.
