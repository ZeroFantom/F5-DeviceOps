---
name: f5-release
description: Use when preparing or verifying a F5 DeviceOps release, версия, совместимость обновлений, CI, GitHub Actions, тег, аудит, установщик и SHA-256.
---

# Выпуск F5 DeviceOps

Прочитай AGENTS.md и действующие workflow. Публикация требует поручения владельца. Отдельно согласуется развёртывание на станциях.

| Этап | Источники |
|---|---|
| Версия и совместимость | `Directory.Build.props`, `src/F5.Shared/Configuration/ReleaseVersion.cs`, `scripts/Test-WindowsUpdater.ps1` |
| Сборка и проверки | `.github/workflows/ci.yml`, `tests/release_099.py` |
| Публикация | `.github/release-request.json` и `.github/workflows/release-candidate.yml` |

1. Сверь `git status -sb`, актуальный `origin/main`, PR, последний опубликованный тег и незавершённые проверки. Работай в отдельной ветке. Обнови версию, сохрани совместимые версии протокола и проверь пару предыдущая → новая в тесте обновления. Обнови только относящиеся к выпуску фикстуры. Запусти `python3 scripts/sync_contracts.py`.
2. У запроса выпуска два поля, `tag` и `notes`. Раздели изменения для пользователей, ограничения и физическую приёмку. Не переноси историю релизов в README. Запусти `git diff --check`, `python3 scripts/sync_contracts.py --check`, `python3 tests/api_reference.py`, `python3 tests/release_099.py` и целевые тесты.
3. Проверь именно последний коммит ветки и соответствующий PR. После слияния заново прочитай SHA main. В `gh run list --branch main --json name,event,headSha,status,conclusion,url` найди успешные сборку и аудит события push для этого SHA. Проверь Windows, Chromium и Selenium. Убедись, что штатная публикация workflow_run использовала артефакт этой сборки. При новом SHA повтори сверку.
4. Проверь ссылку, тег, признак предварительного выпуска и состав файлов на GitHub. Скачай в пустой каталог установщик Server и `SHA256SUMS.txt`. Проверь точное имя файла и `sha256sum -c SHA256SUMS.txt` либо сравни через `Get-FileHash -Algorithm SHA256`. Укажи хеш установщика, SHA коммита, ссылки на CI и непроверенное оборудование.

**Пример ошибки.** После squash SHA ветки меняется. Зелёный PR не подтверждает сборку main. Если тег указывает на другой коммит, остановись и сообщи расхождение. Не перемещай опубликованный тег и не подменяй артефакт локальной сборкой.
