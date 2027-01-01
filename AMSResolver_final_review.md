# AMSResolver · итоговая проверка рабочей копии

**Решение о допуске** — передать в изолированное приёмочное окружение. Допуск к опытно-промышленной эксплуатации пока не подтверждён. Главный пробел — выполнение и стоимость изменённых SQL-запросов на данных, близких к целевым. Существующие рабочие базы, службы, процедуры и уведомления не использовались.

## Что изменилось

Общий счётчик теперь формирует правильный первый запрос даже после частного просмотра. Состав открытых ошибок определяется до пагинации и детализируется по ID. В сводке различаются текущая оценка, статистика периода и исторические записи. Возврат в каталог сохраняет выборку и позицию. Потеря связи убирает положительную оценку. Оператор может перейти от канала к ожидающему пакету, проверке наряда и инциденту. Его отметка сохраняется отдельно от технического результата. Нулевое число ожидаемых документов не даёт 100%.

Серверные изменения сосредоточены в Journal, JournalPeriod, SqlMonitorSource, SqlDeliveryErrors и обработчиках API. Состояние читается целиком, тяжёлые вычисления ограничены, изменения оператора протоколируются. На клиенте общие правила навигации и показателей отделены от экранов. Полное описание см. в [архитектуре](AMSResolver_architecture.md) и [словаре](AMSResolver_status_rules.md).

## Сверка с обоими ревью

Нумерация из [повторной проверки](AMSResolver_review_2026-12-31_recheck.md) и [исходного ревью](AMSResolver_review_2026-12-31.md). Некоторые механизмы уже работали в исходной копии и проверены повторно.

|Пункты|Результат|Доказательство и граница|
|---|---|---|
|1, 3, 5|Проверено на модели|Раздельные пакет и приём, конфликт, отключение, отказ API и SQL. При сохранении 24 строк нет счётчика нормы.|
|2, 6|Частично|Общий запрос больше не наследует 220_TEST. История и активные различаются. Для 600 ссылок одна отметка даёт 599 до курсора. Переходы по журналам работают с синтетическими ответами. Выполнение SQL и последующие изменения между страницами требуют сверки.|
|4|Частично|Тест смены года, локальное время SQL, UTC и зона отображения. Настройку промышленного пояса не проверяли.|
|7, 8, 9, 10|Проверено на модели|Прямой и обратный порядок 217/219, общие и индивидуальные переходы, возврат назад и вперёд и восстановление прокрутки таблицы.|
|11, 13|Проверено визуально|Код отделён от имени. В сравнении 1366×768 видны примерно 8 строк вместо 3 при свёрнутом списке отклонений.|
|12|Частично|Отдельная страница, 65 открытых, просмотр № 1 и отметки в браузере. Запрос истории без предварительного TOP требует SQL-прогона.|
|14, 17|Проверено на модели|Сводка и фильтр охватывают 217, 219, 222 и 224, включая очередь и конфликт. Серверный статус сохраняется при смене периода.|
|15, 16|Не подтверждено на SQL|Подготовлен отдельный тест, ограничен кэш и выделена группировка. Полные агрегации остаются. Нет планов, замеров чтений и сопоставления до/после на СУБД.|
|18|Проверено на основных маршрутах|Приоритет параметров и запись history.state до восстановления фильтров. Сложные сочетания вкладок и медленной загрузки требуют дополнительного прогона.|
|19|Частично|500 вызовов отказа состояния и восстановление, в браузере проверены четыре режима. Это не многочасовой отказ SQL или сети.|
|20|Расширено и проверено|Вместо 43 .NET и 6 Node на старте прошли 54 и 12, выполнен сценарий Chrome. Один SQL-тест пропущен в основном запуске и заблокирован при отдельном запуске.|

## Оценки

«Было» и «Цель» взяты из задания. «Стало» — экспертная оценка в пределах локальной проверки по предложенной шкале. Для производительности и безопасности не выставлен общий балл без эксплуатационных данных. Повторный аудит выполнен в рамках той же работы, внешней независимой приёмки не было.

| Критерий | Было | Цель | Стало | Подтверждение | Что осталось |
|---|---:|---:|---:|---|---|
|Архитектура приложения|8,3|9,5|8,5|Единая проекция журнала, слой API и отдельные профили|Уменьшить дублирование SQL повторов|
|Серверная архитектура|8,5|9,5|8,5|Атомарная замена среза, защита API, отмена ожидания|Конкурентные записи и сбои на реальном SQL|
|Клиентская архитектура|8,0|9,5|8,5|Общее состояние переходов, форматирование и серверная оценка|Дальнейшее разделение operations и журналов|
|Расширяемость|8,5|9,5|8,5|Профили сохранены, добавлены параметры порога и пояса|Проверить другое предприятие и специальные правила|
|Поддерживаемость|8,0|9,5|8,5|Проверяемые функции периода, проекции и сборки|Проверить чистую копию, сократить крупные файлы|
|Визуальный дизайн|8,5|9,5|8,5|Снимки до и после, сводка и таблица|Длинные реальные подписи и экспертная приёмка|
|Простота освоения|8,0|9,5|8,0|Явные причины и инструкция первой линии|Тест с новыми операторами|
|Удобство ежедневной работы|8,0|9,5|8,5|Ctrl+K, фильтры, история, возврат к позиции|Проверить на полной смене|
|Информационная архитектура|8,0|9,5|8,5|Связаны канал, ошибка, наряд и инцидент|Поиск любых документов и архивов|
|Диагностика|8,0|9,5|8,0|Очередь по ID, зависимости и этапы наряда|Получатель, многострочные повторы|
|Адаптивность|6,5|9,0|8,0|8 разрешений, 3 серии снимков|Реальный масштаб, устройства и длинные таблицы|
|Достоверность отображаемых данных|6,5|10,0|7,5|599 после ручной отметки, переходы и деградация|Сверка с SQL и пограничными данными|
|Согласованность бизнес-правил|7,0|10,0|8,0|ChannelHealth, единый отбор внимания и открытых ID|Утвердить повторы, пороги и окно приёма|
|Автоматизированное тестирование|7,5|9,0|8,5|54 .NET, 12 Node, Playwright|Один SQL-тест не выполнен, нет полного сквозного стенда|
|Производительность|—|9,0|Частично|p95 5,131 мс на сохранённый срез 500 каналов|SQL, одновременные клиенты и длительный прогон|
|Информационная безопасность|—|9,0|Частично|Отказы API, аудит, проверка ZIP|Идентификация, ACL, прокси и журналы целевого контура|
|Готовность к эксплуатации|6,5|9,5|7,0|Release, проверенный архив и порядок отката|Развёртывание, возврат и пилот|
|Техническая документация|8,0|9,5|8,5|10 документов, связи с кодом и командами|Повторение другим специалистом|

## Проверки и материалы

* [Методика и команды](AMSResolver_testing.md). Финальная сборка прошла без предупреждений. Успешны TypeScript, Vite, 12 клиентских тестов и 54 серверных. Ноль падений обычного набора. Один пропуск. При целевом запуске LocalDB остановился до подключения. Отсутствие результата SQL не трактуется как успех.
* [Chrome 159.0.8154.113](verification/browser.json). Первая строка за 230 мс. Перерисовка 500 каналов за 201–238 мс, медиана 210 мс. Ошибок JavaScript и измеренных переполнений страницы или каталога нет. Сценарий использует готовый клиент с моделью API. Реальные масштаб браузера и мобильное устройство не проверены.
* [Замеры и анализ SQL](AMSResolver_performance.md). Сохранённый срез на 500 каналов p50 3,080 мс и p95 5,131 мс. Измерялось чтение через loopback без SQL. Полный цикл опроса и диагностика по этим цифрам не оцениваются.
* [Описание и SHA-256](AMSResolver_release_notes.md) · [итоговый архив](verification/AMSResolver-pilot-check.local.zip) · [план](AMSResolver_improvement_plan.md) · [дизайн](AMSResolver_design_system.md) · [инструкция оператору](AMSResolver_user_guide.md) · [обновление и откат](AMSResolver_operations.md).

### Снимки

[Обзор до правок](verification/before.png) · [Мобильные строки после прокрутки](verification/catalog-390.png). Все подписи и записи в тестовом наборе синтетические.

|Представление|1920×1080|1366×768|390×844|
|---|---|---|---|
|Состояние обменов|[1920](verification/overview-1920.png)|[1366](verification/overview-1366.png)|[390](verification/overview-390.png)|
|Инциденты|[1920](verification/incidents-1920.png)|[1366](verification/incidents-1366.png)|[390](verification/incidents-390.png)|
|Полнота|[1920](verification/coverage-1920.png)|[1366](verification/coverage-1366.png)|[390](verification/coverage-390.png)|
|Аналитика|[1920](verification/analytics-1920.png)|[1366](verification/analytics-1366.png)|[390](verification/analytics-390.png)|
|Пакеты|[1920](verification/delivery-errors-1920.png)|[1366](verification/delivery-errors-1366.png)|[390](verification/delivery-errors-390.png)|
|Приём|[1920](verification/intake-1920.png)|[1366](verification/intake-1366.png)|[390](verification/intake-390.png)|
|Наряд|[1920](verification/work-order-1920.png)|[1366](verification/work-order-1366.png)|[390](verification/work-order-390.png)|
|История опросов|[1920](verification/history-1920.png)|[1366](verification/history-1366.png)|[390](verification/history-390.png)|
|Настройки|[1920](verification/settings-1920.png)|[1366](verification/settings-1366.png)|[390](verification/settings-390.png)|
|Генерация|[1920](verification/channels-1920.png)|[1366](verification/channels-1366.png)|[390](verification/channels-390.png)|

## Остаточные риски и условия допуска

1. **Обязательная проверка данных.** На изолированной копии выполнить SQL-тест, сверить типы полей, нормализацию кодов, права на метаданные, старое закрытие, все ID страниц, смену месяца, 216 и многострочные повторы. Одна совпавшая строка может скрыть нерешённую часть пакета. Для приёма более поздний успех канала не доказывает загрузку каждого документа.
2. **Согласование с владельцами.** Проверить назначение окна приёма, пяти минут ожидания, состав неподключённых каналов, правила M01–M09 и фактическую границу доставки. Общая аналитика причин не совпадает с полной рабочей выборкой по устройству расчёта. Единого договорного SLA, автоматической эскалации по времени реакции и категоризации всех задержек по нему не добавлено. Не задавать нормативы без согласования.
3. **Устойчивость.** Проверить нагрузку, конкуренцию, многосуточное восстановление, рост памяти и файлов, отказ записи истории и занятого диска. Проверить смену состава ошибок между срезом и детализацией. Полной атомарности между запросами нет.
4. **Доступ и аудит.** Проверить реальные роли, настройки локального доступа, защиту прокси и журналов. Отдельно проверить возврат при ошибке записи аудита. Файловый аудит хранит роль, действие, время и ID. Нет гарантии персональной атрибуции, неизменяемости или переноса на другой узел. Полная история текста комментариев не сохраняется.
5. **Рабочие места.** Проверить сложные тексты, несколько вкладок, крупные журналы, настоящий масштаб, клавиатуру и средства чтения с экрана. Поиск по номеру формирует адресный переход, универсального поискового индекса тел пакетов нет. Нет свободной настройки размеров всех колонок.
6. **Выпуск.** Подтвердить обновление и возврат на стенде. Проверить систему получателя и уведомления на имитаторе. После отдельного разрешения на целевом контуре сверить конфигурацию, права и время, контрольные документы, состояние истории, нагрузку и несколько реальных циклов в режиме наблюдения. Только затем принимать решение о пилоте.

## Файлы текущей доработки

Список указывает затронутые пути относительно корня. Он не приписывает этой работе весь накопленный diff. Ранее изменённые материалы и удаления не откатывались. Сгенерированные файлы сборки, node_modules и служебные каталоги не перечислены. Артефакты проверки перечислены выше.

- [.gitignore](.gitignore)
- [AMSResolver_architecture.md](AMSResolver_architecture.md)
- [AMSResolver_design_system.md](AMSResolver_design_system.md)
- [AMSResolver_final_review.md](AMSResolver_final_review.md)
- [AMSResolver_improvement_plan.md](AMSResolver_improvement_plan.md)
- [AMSResolver_operations.md](AMSResolver_operations.md)
- [AMSResolver_performance.md](AMSResolver_performance.md)
- [AMSResolver_release_notes.md](AMSResolver_release_notes.md)
- [AMSResolver_status_rules.md](AMSResolver_status_rules.md)
- [AMSResolver_testing.md](AMSResolver_testing.md)
- [AMSResolver_user_guide.md](AMSResolver_user_guide.md)
- [Build-ProductionPackage.ps1](Build-ProductionPackage.ps1)
- [README.md](README.md)
- [src/AMSResolver.Service/AMSResolver.Service.csproj](src/AMSResolver.Service/AMSResolver.Service.csproj)
- [src/AMSResolver.Service/AnalyticsCache.cs](src/AMSResolver.Service/AnalyticsCache.cs)
- [src/AMSResolver.Service/ApiSafety.cs](src/AMSResolver.Service/ApiSafety.cs)
- [src/AMSResolver.Service/Endpoints/AnalyticsEndpoints.cs](src/AMSResolver.Service/Endpoints/AnalyticsEndpoints.cs)
- [src/AMSResolver.Service/Endpoints/EndpointHelpers.cs](src/AMSResolver.Service/Endpoints/EndpointHelpers.cs)
- [src/AMSResolver.Service/Endpoints/MonitoringEndpoints.cs](src/AMSResolver.Service/Endpoints/MonitoringEndpoints.cs)
- [src/AMSResolver.Service/Endpoints/PackageEndpoints.cs](src/AMSResolver.Service/Endpoints/PackageEndpoints.cs)
- [src/AMSResolver.Service/IncidentNotesStore.cs](src/AMSResolver.Service/IncidentNotesStore.cs)
- [src/AMSResolver.Service/Journal.cs](src/AMSResolver.Service/Journal.cs)
- [src/AMSResolver.Service/JournalPeriod.cs](src/AMSResolver.Service/JournalPeriod.cs)
- [src/AMSResolver.Service/MonitorWorker.cs](src/AMSResolver.Service/MonitorWorker.cs)
- [src/AMSResolver.Service/OperatorAudit.cs](src/AMSResolver.Service/OperatorAudit.cs)
- [src/AMSResolver.Service/Program.cs](src/AMSResolver.Service/Program.cs)
- [src/AMSResolver.Service/ResolvedErrorsStore.cs](src/AMSResolver.Service/ResolvedErrorsStore.cs)
- [src/AMSResolver.Service/ServiceRegistration.cs](src/AMSResolver.Service/ServiceRegistration.cs)
- [src/AMSResolver.Service/SqlAnalyticsSource.cs](src/AMSResolver.Service/SqlAnalyticsSource.cs)
- [src/AMSResolver.Service/SqlDeliveryErrors.cs](src/AMSResolver.Service/SqlDeliveryErrors.cs)
- [src/AMSResolver.Service/SqlHistoryStore.cs](src/AMSResolver.Service/SqlHistoryStore.cs)
- [src/AMSResolver.Service/SqlMonitorSource.cs](src/AMSResolver.Service/SqlMonitorSource.cs)
- [src/AMSResolver.Service/appsettings.example.json](src/AMSResolver.Service/appsettings.example.json)
- [src/AMSResolver.Web/e2e/monitor.mjs](src/AMSResolver.Web/e2e/monitor.mjs)
- [src/AMSResolver.Web/package-lock.json](src/AMSResolver.Web/package-lock.json)
- [src/AMSResolver.Web/package.json](src/AMSResolver.Web/package.json)
- [src/AMSResolver.Web/src/analytics.tsx](src/AMSResolver.Web/src/analytics.tsx)
- [src/AMSResolver.Web/src/api.ts](src/AMSResolver.Web/src/api.ts)
- [src/AMSResolver.Web/src/app.tsx](src/AMSResolver.Web/src/app.tsx)
- [src/AMSResolver.Web/src/channel-logic.test.ts](src/AMSResolver.Web/src/channel-logic.test.ts)
- [src/AMSResolver.Web/src/channel-logic.ts](src/AMSResolver.Web/src/channel-logic.ts)
- [src/AMSResolver.Web/src/channels.tsx](src/AMSResolver.Web/src/channels.tsx)
- [src/AMSResolver.Web/src/coverage.tsx](src/AMSResolver.Web/src/coverage.tsx)
- [src/AMSResolver.Web/src/delivery-errors.tsx](src/AMSResolver.Web/src/delivery-errors.tsx)
- [src/AMSResolver.Web/src/diagnostics.tsx](src/AMSResolver.Web/src/diagnostics.tsx)
- [src/AMSResolver.Web/src/global-search.tsx](src/AMSResolver.Web/src/global-search.tsx)
- [src/AMSResolver.Web/src/impact-map.tsx](src/AMSResolver.Web/src/impact-map.tsx)
- [src/AMSResolver.Web/src/labels.ts](src/AMSResolver.Web/src/labels.ts)
- [src/AMSResolver.Web/src/operations.tsx](src/AMSResolver.Web/src/operations.tsx)
- [src/AMSResolver.Web/src/overview.tsx](src/AMSResolver.Web/src/overview.tsx)
- [src/AMSResolver.Web/src/package-dialog.tsx](src/AMSResolver.Web/src/package-dialog.tsx)
- [src/AMSResolver.Web/src/styles.css](src/AMSResolver.Web/src/styles.css)
- [src/AMSResolver.Web/src/ui.tsx](src/AMSResolver.Web/src/ui.tsx)
- [src/AMSResolver.Web/src/use-monitor.ts](src/AMSResolver.Web/src/use-monitor.ts)
- [src/AMSResolver.Web/src/use-persisted-state.ts](src/AMSResolver.Web/src/use-persisted-state.ts)
- [src/AMSResolver.Web/src/work-order.tsx](src/AMSResolver.Web/src/work-order.tsx)
- [tests/AMSResolver.Service.Tests/ApiIntegrationTests.cs](tests/AMSResolver.Service.Tests/ApiIntegrationTests.cs)
- [tests/AMSResolver.Service.Tests/JournalTests.cs](tests/AMSResolver.Service.Tests/JournalTests.cs)
- [tests/AMSResolver.Service.Tests/LocalSqlTests.cs](tests/AMSResolver.Service.Tests/LocalSqlTests.cs)
