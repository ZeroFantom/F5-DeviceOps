# Интеграционный кандидат RC7 — рабочая ветка, не выпуск

База RC7: cdf43558513f0c0c98115bf0a42d92d6378b4d85

Входящая ревизия DeviceOps: 0fb0a3e7883b8c947e0ef4c15b81e017e0d4a1d4

Общий предок: 121a36e920927f4fdcecb2e168a049acaf86fd77

Перенесены 70 непересекающихся путей с исходными Git blob SHA, без механической замены изменённых в обеих ветках файлов. Запрос публикации перенесён в pending. Исходные PR и main не изменяются. Согласованы все 37 пересечений исходников и тестов; ветка не предназначена для установки до прохождения общего CI и приёмки.

## Пересечения, требующие согласования (37)

- [x] `.github/workflows/ci.yml` — трёхстороннее объединение неперекрывающихся изменений; исходные файлы воспроизведены и сверены.
- [x] `scripts/Test-WindowsUpdater.ps1` — объединены RC7 initialization/pause compatibility и DeviceOps repair/rollback tests.
- [x] `src/F5.Agent/Presentation/Guest/GuestExperience.cs` — сохранены guest account/access, heartbeat retry, Game Hub и диагностика периферии.
- [x] `src/F5.Agent/Presentation/Admin/Connection/LocalWindow.Polling.cs` — сохранены guest account/access, heartbeat retry, Game Hub и диагностика периферии.
- [x] `src/F5.Agent/Presentation/Admin/LocalWindow.Security.cs` — сохранены guest account/access, heartbeat retry, Game Hub и диагностика периферии.
- [x] `src/F5.Agent/Presentation/Admin/LocalWindow.cs` — сохранены обычный гостевой вход, управляемый запуск Agent, first preparation и тесты миграции.
- [x] `src/F5.Agent/Setup/Program.cs` — сохранены обычный гостевой вход, управляемый запуск Agent, first preparation и тесты миграции.
- [x] `src/F5.Agent/Setup/Upgrade.cs` — сохранены обычный гостевой вход, управляемый запуск Agent, first preparation и тесты миграции.
- [x] `src/F5.Server/Services/Enrollment/BootstrapEnrollment.cs` — трёхстороннее объединение неперекрывающихся изменений; исходные файлы воспроизведены и сверены.
- [x] `src/F5.Server/Services/Inventory/Hardware/HardwareStore.cs` — согласованы RC7 initialization/identity/club PIN и DeviceOps evidence/repair; Telegram Widget остаётся на RC7 до согласования TelegramClub.
- [x] `src/F5.Server/Program.cs` — согласованы RC7 initialization/identity/club PIN и DeviceOps evidence/repair; Telegram Widget остаётся на RC7 до согласования TelegramClub.
- [x] `src/F5.Server/Services/Deployment/RemoteDeployment.cs` — сохранены изменения обоих PR; требуется CI.
- [x] `src/F5.Server/Services/Deployment/SshDeployment.cs` — трёхстороннее объединение неперекрывающихся изменений; исходные файлы воспроизведены и сверены.
- [x] `src/F5.Server/Persistence/Stations/Store.cs` — согласованы RC7 initialization/identity/club PIN и DeviceOps evidence/repair; Telegram Widget остаётся на RC7 до согласования TelegramClub.
- [x] `src/F5.Server/Services/Telegram/TelegramClub.cs` — сохранены Widget, локальный long polling, приглашения и активная учётная запись; добавлена read-only команда /power. Старые WebApp routes не возвращены.
- [x] `src/F5.Server/Endpoints/Inventory/TelemetryEndpoints.cs` — сохранены изменения обоих PR; требуется CI.
- [x] `src/F5.Server/wwwroot/openapi.json` — структурное объединение JSON без конфликтующих значений; отключённые legacy Telegram endpoints не восстановлены.
- [x] `src/F5.Service/Inventory/Hardware/HardwareMonitor.cs` — согласованы обе ветки, сохранены compatibility/retry и preparation/restart evidence.
- [x] `src/F5.Service/Program.cs` — согласованы обе ветки, сохранены compatibility/retry и preparation/restart evidence.
- [x] `src/F5.Service/Runtime/Worker.cs` — согласованы обе ветки, сохранены compatibility/retry и preparation/restart evidence.
- [x] `src/F5.Shared/Transport/BootstrapPairing.cs` — сохранены обе группы контрактов, новые optional параметры добавлены после существующих RC7.
- [x] `src/F5.Shared/Contracts/StationContracts.cs` — сохранены обе группы контрактов, новые optional параметры добавлены после существующих RC7.
- [x] `src/F5.Shared/Inventory/Hardware.cs` — сохранены обе группы контрактов, новые optional параметры добавлены после существующих RC7.
- [x] `src/F5.Shared/Transport/LocalTransport.cs` — сохранены IPC origin recovery и гостевые маршруты RC7; добавлены два типизированных POST gaming-profile.
- [x] `src/F5.Updater/Runtime/FirstRun.cs` — сохранены fileless stdin grant, SSH policy и тесты доверия/восстановления.
- [x] `src/F5.Updater/Packages/Package.cs` — сохранены fileless stdin grant, SSH policy и тесты доверия/восстановления.
- [x] `src/F5.Updater/Program.cs` — сохранены fileless stdin grant, SSH policy и тесты доверия/восстановления.
- [x] `src/F5.Updater/Recovery/Updater.Recovery.cs` — объединены RC7 initialization/pause compatibility и DeviceOps repair/rollback tests.
- [x] `src/F5.Updater/Tests/Updater.Tests.cs` — объединены RC7 initialization/pause compatibility и DeviceOps repair/rollback tests.
- [x] `src/F5.Web/src/features/hardware/HardwarePanel.tsx` — сохранён интерфейс RC7, добавлены функциональные панели и команды DeviceOps без возврата старой навигации.
- [x] `src/F5.Web/src/features/stations/StationsPanel.tsx` — сохранён интерфейс RC7, добавлены функциональные панели и команды DeviceOps без возврата старой навигации.
- [x] `src/F5.Web/src/shared/stations/TelemetryUi.tsx` — сохранён интерфейс RC7, добавлены функциональные панели и команды DeviceOps без возврата старой навигации.
- [x] `src/F5.Web/src/main.tsx` — сохранён интерфейс RC7, добавлены функциональные панели и команды DeviceOps без возврата старой навигации.
- [x] `tests/admin_pin.mjs` — reconciled both test contracts.
- [x] `tests/admin_session.mjs` — reconciled both test contracts.
- [x] `tests/club_features.mjs` — reconciled test coverage and combined navigation.
- [x] `tests/react_preview.py` — reconciled test coverage and combined navigation.

## Намеренно не перенесены

- `src/F5.Server/wwwroot/telegram/index.html` — устаревшие ресурсы Telegram WebApp, не должны возвращать отключённый маршрут; поддерживается Telegram Widget.
- `src/F5.Server/wwwroot/telegram/mini.js` — устаревшие ресурсы Telegram WebApp, не должны возвращать отключённый маршрут; поддерживается Telegram Widget.

Обе исходные ревизии включены в историю интеграционного кандидата. Исключения перечислены выше; все пересечения согласованы на уровне исходников. Общий CI и физическая приёмка остаются обязательными.

Guest gaming-profile transfer routes now use the RC7 live-profile endpoint filter; integration fixtures cover denied access before registration and authenticated redemption. Full integration CI is required; the source reconciliation is not release acceptance.

## Синхронизация Telegram после первоначального объединения

- Исходный интеграционный CI [48737292724](https://github.com/ZeroFantom/F5-DeviceOps/actions/runs/48737292724) завершился успешно на `c3427b581e6593d7571feed1bc3390d37afd2df2` до последующих изменений Telegram.
- Из RC7 `163818d3eda53f2ae21297e247e09a049e2ac954` перенесены шесть файлов: TelegramClub.cs (согласованы три пересекающихся участка с сохранением /power), TelegramWidgets.cs, telegram-admin.js, TelegramPanel.tsx, telegram_ui.py и TELEGRAM.md. Пять непересекающихся файлов перенесены без изменения содержимого исходных blob. Нативный Widget, личные настройки уведомлений и раздельная диагностика отправки сохранены. Mini App не возвращён.
- Последняя проверяемая ревизия должна включать и эти изменения; предыдущий PASS не считается проверкой нового HEAD. Реальный бот, получатели, Widget и физическая приёмка остаются неподтверждёнными. Публикация не активируется.
