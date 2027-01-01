import { useEffect, useRef, useState, type FormEvent } from "react"
import { Clock, FileCode2 } from "lucide-react"
import { Badge, Button, Card, CardHeader, Input, Table } from "./ui"
import { databaseTime, number, read, type Detail, type Route } from "./api"
import { channelTitle } from "./labels"
import { PackageBodyDialog } from "./package-body-dialog"

function Evidence({ title, columns, rows }: { title: string; columns: string[]; rows: (string | number | null)[][] }) {
  return <section className="evidence">
    <CardHeader><h3>{title}</h3></CardHeader>
    {rows.length ? <Table aria-label={title}>
      <thead><tr>{columns.map(label => <th key={label} scope="col">{label}</th>)}</tr></thead>
      <tbody>{rows.map((row, index) => <tr key={index}>{row.map((value, cell) => <td key={cell}>{value ?? "—"}</td>)}</tr>)}</tbody>
    </Table> : <p className="panel-notice">Записей нет.</p>}
  </section>
}

export function RouteDiagnostics({ code, route, month }: { code: string; route?: Route; month?: string | null }) {
  const [detail, setDetail] = useState<Detail>()
  const [error, setError] = useState("")
  const [revision, refresh] = useState(0)
  const [inspectPacket, setInspectPacket] = useState<string>()
  useEffect(() => {
    const controller = new AbortController()
    const params = new URLSearchParams({ period: "latest" })
    if (month) params.set("month", month)
    read<Detail>("/api/pilot/" + encodeURIComponent(code) + "?" + params, controller.signal)
      .then(result => { if (!controller.signal.aborted) setDetail(result) })
      .catch(reason => { if (!controller.signal.aborted) setError(reason.message) })
    return () => controller.abort()
  }, [code, month, revision])
  const queue = detail?.queue
  const reconciliation = detail?.reconciliation
  const prerequisite = reconciliation?.prerequisite
  return <>
    <a href="#/coverage">← Полнота обмена</a>
    <h1>{route ? code + " · " + route.name : "Маршрут " + code}</h1>
    <Card>
      <CardHeader>
        <div><h2>Диагностика маршрута</h2>{detail && <p>Пакеты за {detail.from} — {detail.to} включительно</p>}</div>
        <Button onClick={() => { setError(""); setDetail(undefined); refresh(value => value + 1) }}>Обновить</Button>
      </CardHeader>
      {error && <p role="alert" className="panel-notice">{error}</p>}
      {!detail && !error && <p role="status" className="panel-notice">Загрузка диагностики…</p>}
      {detail && <>
        <dl className="catalog-metrics overview-metrics">
          <div><dt>Пакеты</dt><dd>{number(detail.totals.packages)}</dd></div>
          <div><dt>Ответ обработан</dt><dd>{number(detail.totals.completed)}</dd></div>
          <div><dt>Строки в пакетах</dt><dd>{number(detail.totals.channelRows)}</dd></div>
          <div><dt>Отправлено</dt><dd>{detail.sent == null ? <Badge>Не проверено</Badge> : number(detail.sent)}</dd></div>
        </dl>
        <CardHeader><div><h2>Просроченная очередь (M07)</h2>
          {queue ? <p>Порог {number(queue.thresholdMinutes)} мин · Просрочено {number(queue.count)} · Возраст старейшей записи {number(queue.oldestAgeSeconds == null ? null : Math.floor(queue.oldestAgeSeconds / 60))} мин. Проверяется вся очередь.</p> : <p>Результат проверки очереди отсутствует.</p>}
        </div></CardHeader>
        {queue && <Evidence title="Старейшие просроченные записи" columns={["Номер пакета", "Событие", "Строка", "Наряд"]}
          rows={queue.keys.map(row => [row.deliveryId, row.entityId, row.itemId, row.workOrderId])} />}
        <CardHeader><div><h2>Сверка документов с очередью (M08)</h2>
          {reconciliation ? <p>{prerequisite ? "Кандидаты до проверки предпосылки" : "Ожидалось"} {number(reconciliation.expected)} · Найдено {number(reconciliation.matched)} · Пропуски {number(reconciliation.missing)}</p>
            : <p>Сверка не настроена.</p>}
        </div></CardHeader>
        {reconciliation && <Evidence title="Отсутствуют в очереди" columns={["Документ", "Событие"]}
          rows={reconciliation.missingKeys.map(row => [row.documentKey, row.eventKey])} />}
        {prerequisite && <section>
          <CardHeader><div><h3>Предпосылка · {channelTitle(prerequisite.source)}</h3>
            <p>{prerequisite.errorCode != null ? "Источник предпосылки не проверен · SQL " + prerequisite.errorCode : "Нарядов без записи " + number(prerequisite.missingCount)}</p>
          </div></CardHeader>
          {prerequisite.errorCode == null && <Evidence title="Наряды без записи в источнике" columns={["Наряд"]}
            rows={(prerequisite.missingWorkOrders ?? []).map(order => [order])} />}
        </section>}
        <CardHeader><div><h2>Пакеты и ошибки за период</h2>
          <p>Без подготовки {number(detail.totals.withoutLaunch)} · Без завершения после запуска {number(detail.totals.launchedWithoutCompletion)} · Без строк {number(detail.totals.packagesWithoutRows)} · Пакеты с ошибкой {number(detail.totals.packageErrors)} · Строки с ошибкой {number(detail.totals.rowErrors)} · Ошибки каналов {number(detail.totals.earlyErrors)}</p>
        </div></CardHeader>
        <section className="evidence">
          <CardHeader><h3>Пакеты маршрута</h3></CardHeader>
          {detail.packages.length ? <Table aria-label="Пакеты маршрута">
            <thead><tr><th>Номер пакета</th><th>Создан</th><th>Строки</th><th>Подготовлен</th><th>Ответ обработан</th><th>Ошибка</th></tr></thead>
            <tbody>{detail.packages.map(row => <tr key={row.delivery}>
              <td>{route ? <button type="button" className="row-link" onClick={() => setInspectPacket(row.delivery)}>{row.delivery}</button> : row.delivery}</td>
              <td>{databaseTime(row.created)}</td>
              <td>{number(row.rowsInPackage)}</td>
              <td>{databaseTime(row.launched)}</td>
              <td>{databaseTime(row.completed)}</td>
              <td>{row.hasError ? <Badge tone="bad">Есть</Badge> : "—"}</td>
            </tr>)}</tbody>
          </Table> : <p className="panel-notice">Записей нет.</p>}
        </section>
        <Evidence title="Строки маршрута" columns={["Номер пакета", "Событие", "Строка", "Наряд", "Пакет создан", "Ошибка"]}
          rows={detail.rows.map(row => [row.delivery, row.entity, row.item, row.workOrder, databaseTime(row.created), row.hasError ? "Есть" : "—"])} />
        <Evidence title="Ошибки до создания пакета" columns={["Запись", "Время"]}
          rows={detail.early.map(row => [row.observation, databaseTime(row.created)])} />
      </>}
    </Card>
    {inspectPacket && route && <PackageBodyDialog
      channel={route.channelId}
      deliveryId={inspectPacket}
      close={() => setInspectPacket(undefined)}
    />}
  </>
}

export type GenerationBlock = { count: number | null; deliveryIds: string[]; error: string | null }

export function ResolveNeeded({ block, channel, onInspect }: {
  block?: GenerationBlock | null
  channel?: string
  onInspect?: (deliveryId: string) => void
}) {
  if (!block) return null
  return block.error ? <p className="panel-notice" role="status">{block.error}</p> :
    block.count ? <div className="panel-notice" role="status">
      <strong>Выгрузка приостановлена из-за необработанной ошибки в очереди</strong>
      <p>Неразрешённых пакетов с ошибкой: {number(block.count)}. Пакеты:{" "}
        {block.deliveryIds.map((id, idx) => <span key={id}>
          {idx > 0 && ", "}
          {onInspect && channel ? <button type="button" className="row-link" onClick={() => onInspect(id)}>{id}</button> : id}
        </span>)}.
      </p>
      <p>Пока администратор интеграции не разберёт ошибку и не снимет блокировку в службе обмена, новые пакеты по каналу не отправляются.</p>
    </div> : null
}

type Baseline = { capturedAt: string; lastDeliveryId: string | null; candidates: number | null; sample: string[]; candidateError: string | null; block?: GenerationBlock | null }
type Observation = { checkedAt: string; newPackages: number; packages: { deliveryId: string; created: string }[] }

function localDateTimeNow() {
  const now = new Date()
  const pad = (n: number) => String(n).padStart(2, "0")
  return `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}T${pad(now.getHours())}:${pad(now.getMinutes())}:${pad(now.getSeconds())}`
}

export function Generation({ channel }: { channel: string }) {
  const [baseline, setBaseline] = useState<Baseline>()
  const [observation, setObservation] = useState<Observation>()
  const [launch, setLaunch] = useState("")
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState("")
  const [inspectPacket, setInspectPacket] = useState<string>()
  const request = useRef<AbortController | null>(null)
  useEffect(() => () => request.current?.abort(), [])
  const endpoint = "/api/generation/" + encodeURIComponent(channel)
  async function run<T>(path: string, done: (value: T) => void) {
    const controller = new AbortController()
    request.current?.abort()
    request.current = controller
    setBusy(true)
    setError("")
    try {
      const result = await read<T>(path, controller.signal)
      if (!controller.signal.aborted) done(result)
    } catch (reason) {
      if (!controller.signal.aborted) setError(reason instanceof Error ? reason.message : String(reason))
    } finally {
      if (!controller.signal.aborted) setBusy(false)
    }
  }
  function capture() {
    setBaseline(undefined)
    setObservation(undefined)
    setLaunch("")
    void run<Baseline>(endpoint, result => {
      setBaseline(result)
      setLaunch(localDateTimeNow())
    })
  }
  function observe(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!baseline || busy) return
    const params = new URLSearchParams({ capturedAt: baseline.capturedAt, launchAt: launch })
    if (baseline.lastDeliveryId != null) params.set("afterId", baseline.lastDeliveryId)
    setObservation(undefined)
    void run<Observation>(endpoint + "/deliveries?" + params, setObservation)
  }
  const title = channelTitle(channel)
  const isBlocked = Boolean(baseline?.block?.count)
  return <>
    <a href="#/channels">← Каналы</a>
    <h1>Проверка выгрузки канала</h1>
    <Card>
      <CardHeader>
        <div>
          <h2><span className="step-badge">1</span> Зафиксировать состояние до запуска</h2>
          <p>{title}</p>
        </div>
        <Button variant="default" disabled={busy} onClick={capture}>Зафиксировать до запуска</Button>
      </CardHeader>
      {busy && <p className="panel-notice" role="status">Чтение данных из базы…</p>}
      {error && <p className="panel-notice" role="alert">{error}</p>}
      {baseline && <>
        <dl className="catalog-metrics overview-metrics">
          <div><dt>Документов к выгрузке</dt><dd>{baseline.candidates == null ? "—" : number(baseline.candidates)}</dd></div>
          <div><dt>Последний пакет</dt><dd>{baseline.lastDeliveryId ?? "Нет"}</dd></div>
          <div>
            <dt>Статус очереди</dt>
            <dd>{!baseline.block || baseline.block.error ? <Badge>Нет оценки</Badge> : <Badge tone={isBlocked ? "bad" : "good"}>{isBlocked ? "Заблокирована" : "Свободна"}</Badge>}</dd>
          </div>
          <div><dt>Снято</dt><dd style={{ fontSize: "1rem" }}>{databaseTime(baseline.capturedAt)}</dd></div>
        </dl>
        <ResolveNeeded block={baseline.block} channel={channel} onInspect={setInspectPacket} />
        {(baseline.candidateError || baseline.sample.length > 0) && <div className="table-foot">
          {baseline.candidateError && <p role="status">{baseline.candidateError}</p>}
          {baseline.sample.length > 0 && <p>Примеры документов: {baseline.sample.join(", ")}</p>}
        </div>}
      </>}
    </Card>

    {baseline && <Card>
      <CardHeader>
        <div>
          <h2><span className="step-badge">2</span> Проверить появление новых пакетов</h2>
          <p>Запустите обмен (или дождитесь расписания) и нажмите кнопку проверки. Время подставлено автоматически.</p>
        </div>
      </CardHeader>
      <form className="filter-bar" onSubmit={observe}>
        <Button type="submit" variant="default" disabled={busy}>Проверить новые пакеты</Button>
        <label className="check-filter">Время запуска
          <Input required type="datetime-local" step={1} value={launch}
            onChange={event => { setLaunch(event.target.value); setObservation(undefined) }} />
        </label>
        <Button type="button" onClick={() => { setLaunch(localDateTimeNow()); setObservation(undefined) }}>
          <Clock size={14} aria-hidden="true" /> Подставить сейчас
        </Button>
      </form>
      {observation && <>
        <CardHeader>
          <div>
            <Badge tone={observation.newPackages > 0 ? "good" : isBlocked ? "bad" : "warn"}>
              {observation.newPackages > 0
                ? `Выгрузка сработала · новых пакетов: ${number(observation.newPackages)}`
                : isBlocked
                  ? "Новых пакетов нет · очередь заблокирована"
                  : "Новых пакетов пока не появилось"}
            </Badge>
            <p>Проверено на {databaseTime(observation.checkedAt)} по времени сервера базы данных.</p>
          </div>
        </CardHeader>
        {observation.packages.length > 0 && <section className="evidence">
          <CardHeader><h3>Новые пакеты</h3></CardHeader>
          <Table aria-label="Новые пакеты">
            <thead><tr><th>Номер пакета</th><th>Создан</th><th /></tr></thead>
            <tbody>{observation.packages.map(row => <tr key={row.deliveryId}>
              <td><button type="button" className="row-link" onClick={() => setInspectPacket(row.deliveryId)}>{row.deliveryId}</button></td>
              <td>{databaseTime(row.created)}</td>
              <td><Button variant="ghost" onClick={() => setInspectPacket(row.deliveryId)}><FileCode2 size={14} aria-hidden="true" /> JSON</Button></td>
            </tr>)}</tbody>
          </Table>
        </section>}
      </>}
    </Card>}
    {inspectPacket && <PackageBodyDialog
      channel={channel}
      deliveryId={inspectPacket}
      close={() => setInspectPacket(undefined)}
    />}
  </>
}
