# Развёртывание коробочной версии AMSResolver на новом проекте (AMOS BS + Datagram)

Единый архив `AMSResolver-prod.local.zip` подходит для любого проекта со связкой **AMOS BS (`amos.*`) + Datagram (`web.*`)** без перекомпиляции.

---

## Этап 1. Подготовка read-only логина в SQL Server (2 минуты)

На целевой базе `amos` создайте учётную запись только на чтение (например, `ams_monitor`):

```sql
CREATE LOGIN [ams_monitor] WITH PASSWORD = N'<СЛОЖНЫЙ_ПАРОЛЬ>';
USE [amos];
CREATE USER [ams_monitor] FOR LOGIN [ams_monitor];
GRANT SELECT ON SCHEMA::[web] TO [ams_monitor];
GRANT SELECT ON SCHEMA::[amos] TO [ams_monitor];
GRANT VIEW DEFINITION ON SCHEMA::[web] TO [ams_monitor];
```
*(Право `VIEW DEFINITION` на схему `web` нужно, чтобы AMSResolver автоматически находил таблицы `web.<Канал>` и их ключевые поля для автопроверки исправленных ошибок).*

---

## Этап 2. Вариант А — Быстрый старт за 1 минуту («Чистый каталог»)

Если вы хотите сразу запустить мониторинг на новом сервере без предварительного заполнения JSON-файлов:

1. Распакуйте `AMSResolver-prod.local.zip` во временную папку (например, `C:\TEMP\AMS`) на целевом сервере.
2. Откройте PowerShell **от имени администратора** и выполните:

```powershell
cd C:\TEMP\AMS
.\Install-ProductionService.ps1 `
    -SqlServer "NEW-SQL-HOST.domain.local,1433" `
    -Database "amos" `
    -SqlUser "ams_monitor" `
    -DatagramServiceName "DatagramRelease" `
    -InstanceName "Новый проект · ТОиР" `
    -CleanCatalog
```
*(Если на SQL Server используется самоподписанный TLS-сертификат, добавьте флаг `-TrustServerCertificate`).*

Что произойдёт автоматически:
- Файлы из `payload/` будут скопированы в `C:\AMSResolver`.
- Включится `Monitoring.UseDefaultCatalog = false` — **никакие каналы и названия с другого проекта не появятся**.
- Сервис сам прочитает все реальные каналы и их направления (`L`/`U`) из `web.Channel`, `web.ChannelFilter` и `web.Delivery`.
- В `C:\AMSResolver\Routes\project-routes.marker` будет создан маркер проектной конфигурации, чтобы будущие обновления через `Update-ProductionMonitor.ps1` **никогда не затирали** ваши `Routes/*.json`.
- Откройте `http://127.0.0.1:8799/monitor/` — сразу будут работать сводка каналов, «Требуют внимания (30 дн.)», журнал ошибок пакетов и приёма, автоопределение повторов, просмотр JSON, экспорт CSV, задержанные очереди, SLA, `/healthz` и `/metrics`.

---

## Этап 2. Вариант Б — Установка сразу с подготовленным профилем проекта

В архиве лежит готовый стартовый набор шаблонов `templates/new-project/`:

1. Скопируйте `templates/new-project/` в рабочую папку (например, `C:\TEMP\MyProjectConfig\`).
2. В `project-config.template.json` заполните:
   - `Features.InstanceName` — название площадки в шапке интерфейса (чтобы не путать вкладки разных серверов);
   - `Features.EnableCoverage` / `EnableWorkOrderTrace` — `true` или `false`;
   - `Monitoring.ChannelCatalog` — русские названия ваших каналов и связи `DependsOn` для карты влияния;
   - `CoverageRules.DeptExecutors` — массив `DepartmentSectionID` из AMOS (оставьте `[]`, если в обмене участвуют все подразделения);
   - `WorkOrderTrace.ChannelMappings` — сопоставление ваших исходящих каналов нарядов (`"orderStages"`), планов (`"plan"`), оборудования (`"equipment"`).
3. **Настройка раздела «Полнота обмена» прямо через веб-интерфейс (без написания SQL):**
   - Включите в `appsettings.json`: `"RouteProfiles": { "EnableEditing": true }` и `"Features": { "EnableCoverage": true }`.
   - Откройте **Настройки → Полнота обмена** (`#/settings?tab=coverage`) и нажмите **«Найти вьюхи в БД (web.v*)»**.
   - Сервис сам просканирует схему `web`, найдёт все пары `web.v<Канал> ↔ web.<Канал>`, определит колонки ключей и дат.
   - Нажмите **«Подставить» → «Проверить расчёт» → «Добавить и сохранить»** — карточка сразу заработает в режиме `view` по реальным условиям вьюхи этого проекта (без зашитых ID статусов или подразделений).
   - Если для отдельного канала нужен глубокий разбор причин по `amos.*`, положите свой SQL-файл в `C:\AMSResolver\Routes\coverage\my-channel.sql` и выберите режим `sqlFile`.

4. Запустите установку с передачей ваших конфигов:

```powershell
.\Install-ProductionService.ps1 `
    -SqlServer "NEW-SQL-HOST.domain.local,1433" `
    -Database "amos" `
    -InstanceName "Площадка 2 · ТОиР" `
    -ProjectConfigPath "C:\TEMP\MyProjectConfig\project-config.template.json" `
    -ProjectRoutesDir "C:\TEMP\MyProjectConfig\Routes"
```

---

## Этап 3. Последующие обновления версий

При выходе новой версии `AMSResolver-prod.local.zip` обновление на **любом** проекте выполняется одинаково:

```powershell
.\Update-ProductionMonitor.ps1
```
*(Если служба установлена в нестандартную папку или на другой порт, передайте `-InstallDir`, `-ServiceName`, `-Port`).*

Скрипт:
- обновит бинарные файлы `.NET` и React-клиент;
- **автоматически сохранит** проектные `Routes/*.json` (по маркеру `project-routes.marker` или флагу `-PreserveRoutes`);
- проверит новый опрос SQL и HTTP-доступность, а при сбое автоматически вернёт предыдущую версию из резервной копии.
