---
name: f5-design
description: Use when changing or reviewing F5 DeviceOps UI, station cards, гостевой лаунчер, панель администратора, плотность таблиц, масштабирование, React или Avalonia.
---

# Интерфейсы F5

Начни с действия человека. Запиши, кто его выполняет, на одном ПК или на группе, и что он увидит при успехе и сбое. Прочитай AGENTS.md в корне текущего проекта.

| Задача | Где искать |
|---|---|
| Карточки ПК, выбор и переходы | `src/F5.Web/src/features/stations/StationsPanel.tsx` и `src/F5.Web/src/features/stations/StationWorkspace.tsx` |
| Подсветка | `src/F5.Web/src/features/stations/lighting/StationLighting.tsx` и соседние `PeripheralLights.tsx`, `readings.ts` |
| Гость, Avalonia | `src/F5.Agent/Presentation/Guest/GuestLauncher.cs` и `src/F5.Agent/Presentation/Guest/GuestExperience.Navigation.cs` |
| Структура и соглашения | `docs/WEB-ARCHITECTURE.md` и `docs/AGENT-ARCHITECTURE.md` |

1. Проследи привязку от ответа сервера до подписи. Используй общий компонент и чистую функцию представления для повторяющихся состояний. Сохрани разрешения, простое представление, локализацию и CSP.
2. Проверь узкую и широкую рабочую область, клавиатурный фокус, длинные русские подписи и крупный шрифт. На широкой панели свяжи выбор диапазона с видимым списком. В агенте проверь доступность нижних кнопок при высоком DPI.
3. Проверь загрузку, пустые данные, отсутствие связи, переходы и ошибки. Передавай статус ещё и текстом.

**Пример.** Если `desiredRgb` зелёный, а последняя подтверждённая команда мыши синяя, показывай цель отдельно. Сопоставь подписи на карточке, в обзоре и на вкладке подсветки. Смотри `snapshot.rgb.mouse.color` и `acceptedAt`. Порог свежести задаёт `liveLighting` в `readings.ts` по разнице `lastSeen` и `snapshot.rgb.at`. При устаревшем отчёте убери образец. Эти поля относятся к веб-панели. Превью палитры не подтверждает цвет устройства.

**Проверки.** Из корня выполни `npm test --prefix src/F5.Web`, `npm run typecheck --prefix src/F5.Web` и после сборки панели `python3 tests/react_preview.py`. Для гостя проверь `dotnet run --project tests/AgentLauncher -c Release` и `dotnet run --project tests/AgentGameHub -c Release` по условиям CI. Укажи фактически проверенные размеры окна и ОС. Отдельно отметь оставшиеся проверки на Windows.
