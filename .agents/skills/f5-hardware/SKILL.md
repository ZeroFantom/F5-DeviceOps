---
name: f5-hardware
description: Use when investigating F5 DeviceOps hardware telemetry, подсветка мыши или клавиатуры, зоны Logitech G HUB, Redragon UCAL, OpenRGB, MSI Center or disconnected peripherals.
---

# Телеметрия подсветки

Начни с AGENTS.md. Раздели заданный цвет, принятую команду, активную передачу и показания контроллера. Из программных данных нельзя заключить, что светодиод физически горит.

| Источник | Что действительно известно |
|---|---|
| G HUB | В `src/F5.Agent/Infrastructure/Maintenance.cs` поле `AcceptedMouse` хранит последнюю принятую команду, время и число зон SDK |
| Redragon UCAL | `src/F5.Shared/Lighting/UcalLighting.cs` отдаёт `ActiveColor` только для активной передачи по USB |
| OpenRGB | `src/F5.Agent/Hardware/Lighting/OpenRgb/OpenRgbSdk.Peripherals.cs` читает буфер Direct для единственного контроллера своего типа. 5 означает клавиатуру, 6 — мышь |

**Пример.** Ответ G HUB 2/3 означает, что SDK принял команду для двух из трёх зон. Покажи время и число зон. Не заявляй о неисправности третьей зоны. Если USB-передача остановилась, цвет UCAL больше не подтверждён этим источником. Разные цвета диодов в Direct отличай от отсутствия показаний.

**Проследи путь данных.**

1. Проверь формирование снимка в `src/F5.Agent/Presentation/Admin/Connection/LocalWindow.Polling.cs`. Не запускай дополнительное управление устройством ради чтения.
2. Проверь необязательные поля `PeripheralLight` в `src/F5.Shared/Lighting/LightingContracts.cs`. Старый агент может их не отправлять.
3. Проверь `SameSnapshot` в `src/F5.Server/Persistence/Stations/Store.ReadModels.cs` при изменении только мыши или клавиатуры.
4. Сопоставь `snapshot.rgb` с `src/F5.Web/src/features/stations/lighting/readings.ts`. При потере связи, устаревании или подтверждённом отключении убери образец. Палитра и целевой цвет на перезагрузку не доказывают состояние.

**Проверки.** Выполни `npm test --prefix src/F5.Web`. В изолированной среде по `.github/workflows/ci.yml` проверь `tests/RgbSdk/Test.ps1`, `--scenario-self-test` и `tests/station_tools.mjs` с тестовым сервером. В отчёте отдели эмуляцию SDK от проверки реальных зон, USB и смены профиля.
