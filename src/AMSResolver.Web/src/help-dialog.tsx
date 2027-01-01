import { useEffect, useRef, useState } from "react"
import { ArrowRight, BookOpen, Check, CheckCircle2, ClipboardList, Copy, FileCode2, HelpCircle, Wrench, X } from "lucide-react"
import { Badge, Button, CardHeader, Table } from "./ui"

type HelpTab = "start" | "playbooks" | "cheatsheet" | "coverage-sql" | "glossary"

const coverageSqlTemplate = `-- 1) Быстрый подсчёт для круговой диаграммы (@SummaryOnly = 1)
WITH SourceRows AS (
    SELECT d.DocID AS ItemID,
           d.CreatedDate AS SourceDate,
           d.DocNumber AS WONo,
           CASE
               WHEN d.StatusID <> 2 THEN N'Документ не утверждён'
               WHEN d.OrgGUID IS NULL THEN N'У организации не заполнен GUID'
           END AS BlockReason
    FROM amos.MyDocumentTable AS d
    WHERE d.CreatedDate >= @From AND d.CreatedDate < @To
),
Delivered AS (
    SELECT DISTINCT itemID AS ItemID FROM {{WebTable}}
)
SELECT
    CASE WHEN @SummaryOnly = 1 THEN COUNT_BIG(*) ELSE 0 END AS Eligible,
    CASE WHEN @SummaryOnly = 1 THEN COUNT_BIG(w.ItemID) ELSE 0 END AS InWeb
FROM SourceRows AS src
LEFT JOIN Delivered AS w ON w.ItemID = src.ItemID
WHERE @SummaryOnly = 1;

IF @SummaryOnly = 1 RETURN;

-- 2) Детализация пропусков для кнопки «Причины» (@SummaryOnly = 0)
WITH SourceRows AS (
    SELECT d.DocID AS ItemID,
           d.CreatedDate AS SourceDate,
           d.DocNumber AS WONo,
           CASE
               WHEN d.StatusID <> 2 THEN N'Документ не утверждён'
               WHEN d.OrgGUID IS NULL THEN N'У организации не заполнен GUID'
           END AS BlockReason
    FROM amos.MyDocumentTable AS d
    WHERE d.CreatedDate >= @From AND d.CreatedDate < @To
),
Delivered AS (
    SELECT DISTINCT itemID AS ItemID FROM {{WebTable}}
),
Missing AS (
    SELECT src.*
    FROM SourceRows AS src
    LEFT JOIN Delivered AS w ON w.ItemID = src.ItemID
    WHERE w.ItemID IS NULL
)
SELECT TOP (200)
       WONo,
       ItemID,
       SourceDate,
       COALESCE(BlockReason, N'Условия выполнены — ожидает выгрузки Datagram') AS Reason,
       COUNT_BIG(*) OVER () AS Total
FROM Missing
ORDER BY SourceDate DESC, ItemID DESC;`

const dailySteps = [
  {
    step: 1,
    title: "Проверьте верхнюю полосу инфраструктуры",
    text: "Убедитесь, что «AMSResolver», «База данных» и «Datagram» зелёные, а справа нет оранжевой плашки «Данные устарели». Если Datagram остановлена — обмены не идут, нужно перезапустить службу Datagram на сервере.",
  },
  {
    step: 2,
    title: "Посмотрите блок «Требуют внимания»",
    text: "Если красного блока сверху нет и все включённые каналы зелёные («В норме») — активных сбоев нет, всё работает штатно.",
  },
  {
    step: 3,
    title: "Нажмите «Разобрать» на проблемном канале",
    text: "Откроется журнал ошибок уже с нужным каналом, периодом и включённым фильтром «Скрыть решённые» — вы сразу увидите только открытые проблемы.",
  },
  {
    step: 4,
    title: "Прочитайте причину и выполните действие",
    text: "В колонке «Причина» указана суть (например, «Нет GUID родителя в справочнике „Конструкции“»). Нажмите на кнопку с GUID, чтобы скопировать его в один клик, и передайте в смежную систему (1С / ЗУП / АЛТАН) для дозагрузки.",
  },
  {
    step: 5,
    title: "Проверьте закрытие ошибки",
    text: "Когда запись повторно пройдёт успешно под новым номером пакета, ошибка автоматически станет зелёной («Исправлено повтором»). Если проблема решена вручную или неактуальна — нажмите «Проблема разрешена».",
  },
] as const

const playbooks = [
  {
    title: "Не пришёл конкретный наряд в 1С или АЛТАН",
    href: "#/work-order",
    action: "Открыть «Проверка по наряду»",
    steps: [
      "Откройте раздел «Проверка по наряду» и введите номер наряда из AMOS (например, РЯБ2633721).",
      "Посмотрите статусы по каналам (217 — наряд, 219 — списания ТМЦ, 220 — трудозатраты, 502/503 — АЛТАН).",
      "Если наряд «Не отправлено» — внизу таблицы будет указано, какое условие или заблокированный пакет мешает формированию.",
      "Если пакет сформирован с ошибкой — нажмите на номер пакета, чтобы открыть его JSON и увидеть причину.",
    ],
  },
  {
    title: "В ошибке написано «Нет GUID родителя» или «Нет GUID в справочнике»",
    href: "#/delivery-errors",
    action: "Открыть «Ошибки пакетов»",
    steps: [
      "Эта ошибка значит, что в AMOS ещё не загружена связанная или родительская запись справочника.",
      "Нажмите на плашку с GUID под причиной ошибки — GUID скопируется в буфер обмена.",
      "В колонке «Что делать» указан точный канал (например, «215 · Конструкции» или «210 · Пользователи»), через который нужно выгрузить эту запись из 1С / ЗУП.",
      "После загрузки справочника повторите отправку или дождитесь штатного повтора Datagram.",
    ],
  },
  {
    title: "У канала статус «Очередь (N)»",
    href: "#/analytics",
    action: "Открыть «Аналитика»",
    steps: [
      "Статус «Очередь» означает, что новые пакеты за последние 24 часа ждут обработки дольше 5 минут и не уходят после последнего успешного пакета.",
      "Перейдите в «Аналитика → Задержанные очереди», чтобы увидеть старейший блокирующий пакет и причину остановки.",
      "Устраните причину на блокирующем пакете (или проверьте, запущена ли служба Datagram) — после этого очередь разберётся автоматически.",
    ],
  },
  {
    title: "Проверить, всё ли ушло за месяц (сверка полноты)",
    href: "#/coverage",
    action: "Открыть «Полнота обмена»",
    steps: [
      "Выберите нужный месяц в разделе «Полнота обмена».",
      "На карточках с пропусками (меньше 100%) нажмите «Причины» — откроется список неотправленных нарядов, списаний или трудозатрат с конкретной причиной по каждой записи.",
      "Наряды, переведённые по маршруту «без 1С» (например, «На контроле(без 1С)»), не считаются пропусками автоматически.",
    ],
  },
  {
    title: "Передать проблемный JSON разработчику или в 1С",
    href: "#/delivery-errors",
    action: "Открыть «Ошибки пакетов»",
    steps: [
      "Нажмите на номер пакета (кнопка «№ …») в журнале ошибок или кнопку «JSON» в окне пакетов канала.",
      "Нажмите «Копировать JSON» — содержимое пакета скопируется целиком.",
      "Приложите скопированный JSON, номер пакета (DeliveryID) и текст причины к заявке в поддержку смежной системы.",
    ],
  },
  {
    title: "Работа с инцидентами и регламентными работами",
    href: "#/incidents",
    action: "Открыть «Инциденты»",
    steps: [
      "В разделе «Инциденты» отображаются активные сбои мониторинга (недоступность SQL, остановка Datagram, просрочки маршрутов).",
      "Нажмите «Комментарий», чтобы зафиксировать статус («Подтверждён», «В работе», «Решён вручную») и номер заявки.",
      "Перед плановыми работами в 1С/AMOS задайте «Окно обслуживания» в «Журнал проверок → Уведомления», чтобы не шли ложные оповещения.",
    ],
  },
] as const

const errorCheatSheet = [
  {
    error: "Нет GUID родителя / Нет GUID в справочнике",
    meaning: "В AMOS не загружена родительская или связанная запись справочника (конструкция, оборудование, номенклатура, пользователь и т.д.).",
    action: "Скопировать GUID одной кнопкой и передать в 1С / ЗУП для выгрузки этой записи по указанному каналу.",
    attach: "GUID, номер канала, номер пакета (DeliveryID).",
  },
  {
    error: "Не заполнено обязательное поле (…)",
    meaning: "Система-источник прислала пустое обязательное поле (например, guid_organization, guid_owner, quality).",
    action: "Обратиться к ответственному за исходную систему (1С / АЛТАН), чтобы заполнили поле в документе и перевыгрузили его.",
    attach: "Название поля, JSON пакета, номер наряда/документа.",
  },
  {
    error: "Взаимоблокировка SQL / Тайм-аут SQL",
    meaning: "Временный конфликт блокировок или высокая нагрузка на SQL Server в момент обработки пакета.",
    action: "Проверить, появился ли статус «Исправлено повтором». Если ошибка повторяется подряд — передать администратору БД.",
    attach: "Канал, время ошибки, текст из «Технические подробности».",
  },
  {
    error: "HTTP-тайм-аут",
    meaning: "Принимающая сторона (1С / АЛТАН / АСД) не успела ответить в отведённое время.",
    action: "Уточнить у получателя, дошёл ли документ, прежде чем делать повторную отправку.",
    attach: "Номер пакета (DeliveryID), время отправки, JSON.",
  },
  {
    error: "Дублирующийся ключ",
    meaning: "Запись с таким же ключом уже существует в целевой таблице.",
    action: "Проверить в AMOS / 1С, что документ уже загружен, после чего нажать «Проблема разрешена».",
    attach: "Номер пакета или ID записи DeliveryWeAreGo.",
  },
  {
    error: "Служба Datagram остановлена / Данные устарели",
    meaning: "Фоновая служба обмена Datagram не запущена или AMSResolver потерял связь с SQL Server.",
    action: "Проверить службу Datagram на сервере интеграции и доступность SQL Server; при необходимости перезапустить службу.",
    attach: "Скриншот верхней полосы инфраструктуры и «Журнал проверок → Инциденты».",
  },
] as const

const glossary = [
  { term: "Канал", desc: "Направление обмена конкретного типа данных между системами (например, 217 — наряды из ТОиР в 1С, 216 — движения ТМЦ из 1С в ТОиР)." },
  { term: "Пакет (DeliveryID)", desc: "Конкретная порция данных, сформированная и отправленная службой Datagram. У каждого пакета есть уникальный номер." },
  { term: "Ошибки пакетов", desc: "Сбои при обработке уже созданного пакета (таблица web.Delivery): не хватает справочника/GUID, пустое обязательное поле, таймаут." },
  { term: "Ошибки приёма", desc: "Сбои на этапе первичного приёма или сборки до создания пакета (таблица web.DeliveryWeAreGo): например, дублирующийся ключ или взаимоблокировка SQL." },
  { term: "Исправлено повтором", desc: "Автоматическая отметка: система нашла более новый успешный пакет (DeliveryID) с этим же объектом — ошибка уже неактуальна." },
  { term: "Проблема разрешена", desc: "Ручная отметка оператора в AMSResolver (не меняет боевую базу AMOS). Убирает ошибку из счётчиков на главной странице." },
] as const

export function HelpDialog({ close }: { close: () => void }) {
  const dialog = useRef<HTMLDialogElement>(null)
  const [tab, setTab] = useState<HelpTab>("start")
  const [copiedSql, setCopiedSql] = useState(false)

  useEffect(() => { dialog.current?.showModal() }, [])

  async function copySqlTemplate() {
    try {
      await navigator.clipboard.writeText(coverageSqlTemplate)
    } catch {
      const area = document.createElement("textarea")
      area.value = coverageSqlTemplate
      area.style.position = "fixed"
      area.style.opacity = "0"
      document.body.appendChild(area)
      area.select()
      document.execCommand("copy")
      document.body.removeChild(area)
    }
    setCopiedSql(true)
    window.setTimeout(() => setCopiedSql(false), 1800)
  }

  return <dialog ref={dialog} onClose={close} className="package-body-dialog help-dialog-wide" aria-labelledby="help-dialog-title">
    <CardHeader>
      <div>
        <h2 id="help-dialog-title">Руководство оператора AMSResolver</h2>
        <p>Пошаговая инструкция: как проверять состояние обменов и разбирать ошибки без опыта работы с БД.</p>
      </div>
      <Button variant="ghost" aria-label="Закрыть" onClick={() => dialog.current?.close()}>
        <X size={20} aria-hidden="true" />
      </Button>
    </CardHeader>

    <div className="help-tabs-bar">
      <div className="seg-tabs" role="tablist" aria-label="Разделы справки">
        <button type="button" role="tab" aria-selected={tab === "start"}
          className={tab === "start" ? "seg-tab seg-tab-active" : "seg-tab"}
          onClick={() => setTab("start")}>
          <CheckCircle2 size={14} aria-hidden="true" /> Быстрый старт (5 шагов)
        </button>
        <button type="button" role="tab" aria-selected={tab === "playbooks"}
          className={tab === "playbooks" ? "seg-tab seg-tab-active" : "seg-tab"}
          onClick={() => setTab("playbooks")}>
          <Wrench size={14} aria-hidden="true" /> Типовые ситуации
        </button>
        <button type="button" role="tab" aria-selected={tab === "cheatsheet"}
          className={tab === "cheatsheet" ? "seg-tab seg-tab-active" : "seg-tab"}
          onClick={() => setTab("cheatsheet")}>
          <ClipboardList size={14} aria-hidden="true" /> Шпаргалка по ошибкам
        </button>
        <button type="button" role="tab" aria-selected={tab === "coverage-sql"}
          className={tab === "coverage-sql" ? "seg-tab seg-tab-active" : "seg-tab"}
          onClick={() => setTab("coverage-sql")}>
          <FileCode2 size={14} aria-hidden="true" /> Настройка полноты и SQL
        </button>
        <button type="button" role="tab" aria-selected={tab === "glossary"}
          className={tab === "glossary" ? "seg-tab seg-tab-active" : "seg-tab"}
          onClick={() => setTab("glossary")}>
          <BookOpen size={14} aria-hidden="true" /> Термины и статусы
        </button>
      </div>
    </div>

    <div className="help-body">
      {tab === "start" && <>
        <section>
          <h3 className="section-title">Ежедневный порядок проверки (занимает 2–3 минуты)</h3>
          <ol className="help-steps">
            {dailySteps.map(item => <li key={item.step} className="help-step">
              <span className="step-badge">{item.step}</span>
              <div>
                <strong>{item.title}</strong>
                <p>{item.text}</p>
              </div>
            </li>)}
          </ol>
        </section>

        <section className="help-note">
          <HelpCircle size={15} aria-hidden="true" style={{ display: "inline", marginRight: 6, verticalAlign: "-2px" }} />
          <strong>Важно про границы контроля:</strong> AMSResolver контролирует выгрузку, очереди и обработку на стороне AMOS и службы Datagram.
          Фактическое проведение документа внутри базы 1С находится за пределами AMSResolver — если пакет ушёл без ошибок, дальнейшую проверку нужно делать в 1С.
        </section>
      </>}

      {tab === "playbooks" && <section className="help-playbooks">
        {playbooks.map(pb => <div key={pb.title} className="help-playbook">
          <div className="help-playbook-head">
            <strong>{pb.title}</strong>
            <a className="help-item-link" href={pb.href} onClick={() => dialog.current?.close()}>
              {pb.action} <ArrowRight size={14} aria-hidden="true" />
            </a>
          </div>
          <ol className="help-playbook-list">
            {pb.steps.map((s, idx) => <li key={idx}>{s}</li>)}
          </ol>
        </div>)}
      </section>}

      {tab === "cheatsheet" && <section>
        <h3 className="section-title">Шпаргалка: что делать по каждой типовой ошибке</h3>
        <Table aria-label="Шпаргалка по ошибкам" className="delivery-errors-table data-table-compact">
          <thead>
            <tr>
              <th>Ошибка</th>
              <th>Что означает</th>
              <th>Что делать / кому писать</th>
              <th>Что приложить к заявке</th>
            </tr>
          </thead>
          <tbody>
            {errorCheatSheet.map(row => <tr key={row.error}>
              <td><strong>{row.error}</strong></td>
              <td>{row.meaning}</td>
              <td>{row.action}</td>
              <td>{row.attach}</td>
            </tr>)}
          </tbody>
        </Table>
      </section>}

      {tab === "coverage-sql" && <>
        <section>
          <h3 className="section-title">Чем отличаются режимы раздела «Полнота обмена»</h3>
          <Table aria-label="Сравнение режимов полноты обмена" className="delivery-errors-table data-table-compact stacked">
            <thead>
              <tr>
                <th>Режим</th>
                <th>Что проверяет</th>
                <th>Когда выбирать</th>
              </tr>
            </thead>
            <tbody>
              <tr>
                <td data-label="Режим"><strong>Вьюха БД (<code>view</code>)</strong></td>
                <td data-label="Что проверяет">Всё ли, что уже попало во вьюху <code>web.v*</code>, успешно выгружено в таблицу <code>web.*</code>. Если запись отсеялась <code>WHERE</code>-условием самой вьюхи — здесь она не попадёт в пропуски.</td>
                <td data-label="Когда выбирать">По умолчанию на новом проекте: подключается за 10 секунд через «Настройки → Полнота обмена → Найти каналы и вьюхи в БД» без написания SQL.</td>
              </tr>
              <tr>
                <td data-label="Режим"><strong>Пара каналов (<code>channelPair</code>)</strong></td>
                <td data-label="Что проверяет">По всем ли отправленным документам исходящей таблицы пришёл ответ во входящей таблице по общему ключу (например, <code>id_wo_toir</code>).</td>
                <td data-label="Когда выбирать">Для связок запрос → ответ между системами.</td>
              </tr>
              <tr>
                <td data-label="Режим"><strong>Внешний SQL-файл (<code>sqlFile</code>)</strong></td>
                <td data-label="Что проверяет">Сравнивает исходные таблицы <code>amos.*</code> с таблицей <code>web.*</code> и показывает бизнес-причину, почему запись не прошла условия вьюхи (нет GUID, не пройден контроль, не заполнен критерий и т.д.).</td>
                <td data-label="Когда выбирать">Когда нужен глубокий бизнес-контроль полноты и расшифровка причин отсева до вьюхи.</td>
              </tr>
            </tbody>
          </Table>
        </section>

        <section>
          <h3 className="section-title">Как написать свой SQL-файл (<code>Routes/coverage/*.sql</code>)</h3>
          <p className="cell-note" style={{ marginBottom: 8 }}>
            Сохраните файл в папке <code>Routes/coverage/имя.sql</code> на сервере — он сразу появится в списке в разделе{" "}
            <a href="#/settings?tab=coverage" onClick={() => dialog.current?.close()}>Настройки → Полнота обмена</a> (перезапуск не нужен).
          </p>
          <ul className="help-playbook-list" style={{ marginBottom: 10 }}>
            <li><code>@From</code> и <code>@To</code> (<code>datetime2</code>) — границы выбранного месяца (<code>@To</code> не включается).</li>
            <li><code>@SummaryOnly = 1</code> — вернуть 1 строку с 2 колонками: <code>Eligible</code> (ожидалось) и <code>InWeb</code> (выгружено).</li>
            <li><code>@SummaryOnly = 0</code> — вернуть до 200 строк пропусков с 5 колонками: <code>WONo</code>, <code>ItemID</code>, <code>SourceDate</code>, <code>Reason</code>, <code>Total</code>.</li>
            <li><code>{"{{WebTable}}"}</code> — автоматически заменяется на таблицу выгрузки карточки (<code>[web].[...]</code>).</li>
          </ul>
          <div className="analytics-controls" style={{ marginBottom: 8 }}>
            <Button variant="ghost" onClick={() => void copySqlTemplate()}>
              {copiedSql ? <Check size={14} aria-hidden="true" /> : <Copy size={14} aria-hidden="true" />}
              {copiedSql ? "Шаблон скопирован" : "Копировать шаблон SQL"}
            </Button>
          </div>
          <pre className="package-body" style={{ maxHeight: 300, borderRadius: 8, border: "1px solid var(--border)", fontSize: "0.76rem" }}>{coverageSqlTemplate}</pre>
        </section>
      </>}

      {tab === "glossary" && <>
        <section>
          <h3 className="section-title">Что означают статусы</h3>
          <div className="help-legend">
            <div><Badge tone="good">В норме</Badge><span>Канал включён, открытых ошибок и зависшей очереди нет</span></div>
            <div><Badge tone="bad">Ошибка обработки</Badge><span>Есть неразрешённые ошибки в пакетах — нажмите «Разобрать»</span></div>
            <div><Badge tone="bad">Ошибка приёма</Badge><span>Сбой сборки/приёма до создания пакета (DeliveryWeAreGo)</span></div>
            <div><Badge tone="warn">Очередь (N)</Badge><span>Новые пакеты ждут обработки дольше 5 мин после последнего успешного пакета</span></div>
            <div><Badge tone="warn">Конфликт настроек</Badge><span>В настройках канала AMOS найдены противоречивые фильтры</span></div>
            <div><Badge tone="warn">Данные устарели</Badge><span>Служба давно не обновляла срез из SQL Server — проверьте подключение к БД</span></div>
            <div><Badge tone="neutral">Не контролируется</Badge><span>Канал выключен в AMOS или не содержит пакетов</span></div>
          </div>
        </section>

        <section>
          <h3 className="section-title">Словарь терминов</h3>
          <dl className="help-glossary">
            {glossary.map(item => <div key={item.term} className="help-glossary-row">
              <dt>{item.term}</dt>
              <dd>{item.desc}</dd>
            </div>)}
          </dl>
        </section>
      </>}
    </div>
  </dialog>
}
