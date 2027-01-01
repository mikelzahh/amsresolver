# AMSResolver

Сервис мониторинга и диагностики обменов между АС ТОиР (AMOS), 1С УПП, ЗУП, АЛТАН, MES и АСД.
Работает как фоновая Windows-служба (`.NET 8` + `ASP.NET Core Minimal API`) со встроенным веб-интерфейсом (`React 19` + `TypeScript` + `Vite`), читает SQL Server AMOS с правами только на чтение (`ams_monitor`).

---

## Структура репозитория

```text
src/
  AMSResolver.Service/         # Бэкенд (.NET 8 Minimal API + фоновые службы)
    Endpoints/                 # REST API по доменам (Monitoring, Package, Route, Analytics, Generation)
    Routes/                    # Внешние профили маршрутов, SQL-шаблоны, справочники (JSON)
      routes.json              # Профили маршрутов и правила M04–M08
      monthly-coverage.json    # Карточки расчёта полноты обмена за месяц
      reference-catalog.json   # Единый каталог справочников AMOS → каналы (для разбора FK_absent/GUID)
    Database/                  # SQL-миграции отдельной базы истории
    appsettings.example.json   # Эталонный шаблон всех настроек конфигурации
    Install-ProductionService.ps1
    Update-ProductionMonitor.ps1
  AMSResolver.Web/             # Веб-интерфейс (React 19 + TypeScript + Vite)
tests/
  AMSResolver.Service.Tests/   # xUnit-тесты (API, права доступа, кэш, классификация ошибок, профили)
Build-ProductionPackage.ps1    # Сборка фронта + тесты + Release publish + упаковка prod-архива
archive/                       # Устаревшие прототипы, скриншоты, старые версии ТЗ и референсы
```

---

## Быстрый старт для разработчика

### Требования
- **.NET 8 SDK**
- **Node.js 20+** (для сборки `src/AMSResolver.Web`)

### 1. Локальный запуск бэкенда
Задайте строку подключения через переменную окружения (секреты не хранятся в репозитории):

```powershell
$env:ConnectionStrings__Amos = "Server=tcp:SQL_HOST,1433;Database=amos;User ID=ams_monitor;Password=...;Encrypt=True;TrustServerCertificate=False;Connect Timeout=8"
dotnet run --project src/AMSResolver.Service
```

Без доступа к AMOS можно запустить в режиме чтения истории (`History__ReadOnly=true`):
```powershell
$env:History__ReadOnly = "true"
dotnet run --project src/AMSResolver.Service
```

### 2. Локальный запуск фронтенда (с hot-reload)
```powershell
cd src/AMSResolver.Web
npm ci
npm run dev
```
Vite проксирует `/api/*` на `http://127.0.0.1:8780` (можно переопределить через `AMSRESOLVER_API`).

### 3. Запуск автотестов
```powershell
npm.cmd --prefix src/AMSResolver.Web test
npm.cmd --prefix src/AMSResolver.Web run build
npm.cmd --prefix src/AMSResolver.Web run test:e2e
dotnet test tests/AMSResolver.Service.Tests/AMSResolver.Service.Tests.csproj
```

---

## Сборка production-архива (одной командой)

```powershell
.\Build-ProductionPackage.ps1 -OutputZip (Join-Path $PWD ("AMSResolver-" + [guid]::NewGuid() + ".local.zip"))
```

Скрипт автоматически:
1. Собирает React-клиент (`npm run build`).
2. Запускает тесты Node и .NET. Браузер и изолированный SQL проверяются отдельно по [инструкции](AMSResolver_testing.md).
3. Публикует Release в новом каталоге `build.local.<GUID>/publish`.
4. Упаковывает `payload/` и скрипты установки и обновления, проверяет содержимое, выводит SHA-256. Существующий архив сохраняется, нужен новый путь.

Доступные ключи: `-NoRestore` (офлайн-сборка без NuGet), `-SkipTests`, `-OutputZip <путь>`.

### Обновление на боевом сервере
Только после отдельного допуска и проверки [процедуры отката](AMSResolver_operations.md) распакуйте проверенный архив и выполните от имени администратора на целевом сервере
```powershell
.\Update-ProductionMonitor.ps1
```
Скрипт проверяет контрольные суммы runtime-метаданных, делает резервную копию текущей версии, обновляет `AMSResolver.Service.dll`, `monitor/` и `Routes/`, проверяет `/api/status` и при сбое пытается вернуть предыдущую версию. Обязательно сверить локальные изменения маршрутов до замены.

[Правила показателей](AMSResolver_status_rules.md) · [Руководство](AMSResolver_user_guide.md) · [Результаты проверки](AMSResolver_final_review.md)

---

## Наблюдаемость, SLA и безопасность (v0.5+)

- **Healthcheck (`GET /healthz`)**: возвращает статус готовности службы (`ok` / `degraded`), версию и git-коммит сборки, возраст последнего опроса, здоровье локальных хранилищ (`resolved-errors.json`, `incident-notes.json`) и число незавершённых `.pending` записей аудита.
- **Prometheus / OpenMetrics (`GET /metrics`)**: экспортирует метрики `amsresolver_build_info`, `amsresolver_channels_total`, `amsresolver_open_package_errors_total`, `amsresolver_open_intake_errors_total`, `amsresolver_pending_packages_total`, `amsresolver_poll_consecutive_failures`, `amsresolver_sql_operation_p95_ms` и др. для подключения к Prometheus / Grafana / Zabbix.
- **SLA и MTTR (`GET /api/analytics/sla?days=30`)**: рассчитывает долю исправных каналов, успешность опросов, среднее время устранения инцидентов (MTTR), длительность старейшего открытого сбоя и число ошибок, закрытых оператором (отображается в разделе «Аналитика»).
- **Инкрементальный SQL-опрос (`Monitoring:UseIncrementalBaseline`)**: кэширует историческую базу завершённых пакетов старше текущего месяца (`BaselineRefreshMinutes`, по умолчанию 60 мин) и на регулярных 2-минутных опросах сканирует только дельту текущего месяца, сохраняя полную точность счётчиков и активных ошибок.
- **Экспорт CSV**: таблицы «Каналы обмена» и «Ошибки пакетов / приёма» выгружаются одной кнопкой в CSV с UTF-8 BOM и разделителем `;` для прямого открытия в Microsoft Excel.
- **Защита HTTP и аудит оператора**: ответы защищены заголовками `Content-Security-Policy`, `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`; при работе за локальным reverse-proxy с Windows Auth включение `AccessControl:TrustLocalProxyIdentity=true` записывает имя пользователя в журнал аудита (`OperatorAudit`), а прерванные `.pending` файлы автоматически восстанавливаются при старте службы.

---

## Адаптация под другое предприятие / коробочное внедрение (AMOS BS + Datagram)

Пошаговая инструкция развёртывания на новом сервере — в [AMSResolver_box_deployment.md](AMSResolver_box_deployment.md), а стартовые шаблоны лежат в `templates/new-project/` (и входят в `AMSResolver-prod.local.zip`).

Все проектно-зависимые параметры вынесены во внешние конфиги (перекомпиляция не требуется):
- **Быстрый запуск без чужих каналов:** `Install-ProductionService.ps1 -SqlServer <HOST,1433> -Database amos -InstanceName "Площадка 2" -CleanCatalog` включает `Monitoring:UseDefaultCatalog = false` и автоматически обнаруживает все реальные каналы из `web.*`.
- **Название площадки и включение разделов:** секция `Features` (`InstanceName`, `EnableCoverage`, `EnableWorkOrderTrace`).
- **Каталог каналов и направления:** секция `Monitoring` (`ChannelCatalog`, `Directions`, `MovementEvidenceChannels`) в `appsettings.json` (см. [appsettings.example.json](src/AMSResolver.Service/appsettings.example.json)).
- **Профили маршрутов и проверки M04–M08:** `Routes/routes.json` и SQL-файлы в `Routes/` (при обновлении через `Update-ProductionMonitor.ps1` проектные `Routes/*.json` автоматически сохраняются).
- **Карточки полноты и ID подразделений / статусов AMOS:** `Routes/monthly-coverage.json` (режимы `workOrder`, `workOrderClosed`, `material`, `labor`, `channelPair`) и секция `CoverageRules` в `appsettings.json` (`DeptExecutors: []` — все подразделения).
- **Справочники для разбора `FK_absent` и отсутствующих GUID:** `Routes/reference-catalog.json`.

---

## Документация

- [Техническая документация .NET-сервиса](src/AMSResolver.Service/README.md)
- [ТЗ v0.4](AMSResolver_TZ_v0.4.md)
- [Протокол приёмки v0.4](AMSResolver_acceptance_v0.4.md)
- [Паспорт канала 217](AMSResolver_217_passport.md)
- [Аудит от 31.12.2026](AMSResolver_review_2026-12-31.md)
