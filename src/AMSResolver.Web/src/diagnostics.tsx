import { useEffect, useRef, useState, type FormEvent } from "react"
import { Badge, Button, Card, CardHeader, Input, Table } from "./ui"
import { databaseTime, number, read, type Detail, type Route } from "./api"

function Evidence({ title, columns, rows }: { title: string; columns: string[]; rows: (string | number | null)[][] }) {
  return <section className="evidence">
    <CardHeader><h3>{title}</h3></CardHeader>
    {rows.length ? <Table aria-label={title}>
      <thead><tr>{columns.map(label => <th key={label} scope="col">{label}</th>)}</tr></thead>
      <tbody>{rows.map((row, index) => <tr key={index}>{row.map((value, cell) => <td key={cell}>{value ?? "—"}</td>)}</tr>)}</tbody>
    </Table> : <p className="panel-notice">Записей нет.</p>}
  </section>
}

export function RouteDiagnostics({ code, route }: { code: string; route?: Route }) {
  const [detail, setDetail] = useState<Detail>()
  const [error, setError] = useState("")
  const [revision, refresh] = useState(0)
  useEffect(() => {
    const controller = new AbortController()
    read<Detail>("/api/pilot/" + encodeURIComponent(code) + "?period=latest", controller.signal)
      .then(result => { if (!controller.signal.aborted) setDetail(result) })
      .catch(reason => { if (!controller.signal.aborted) setError(reason.message) })
    return () => controller.abort()
  }, [code, revision])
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
        <CardHeader><div><h2>M07 · Просроченная очередь</h2>
          {queue ? <p>Порог {number(queue.thresholdMinutes)} мин · Просрочено {number(queue.count)} · Возраст старейшей записи {number(queue.oldestAgeSeconds == null ? null : Math.floor(queue.oldestAgeSeconds / 60))} мин. Проверяется вся очередь.</p> : <p>Результат проверки очереди отсутствует.</p>}
        </div></CardHeader>
        {queue && <Evidence title="Старейшие просроченные записи" columns={["DeliveryID", "Событие", "Строка", "Наряд"]}
          rows={queue.keys.map(row => [row.deliveryId, row.entityId, row.itemId, row.workOrderId])} />}
        <CardHeader><div><h2>M08 · Сверка с очередью</h2>
          {reconciliation ? <p>{prerequisite ? "Кандидаты до проверки предпосылки" : "Ожидалось"} {number(reconciliation.expected)} · Найдено {number(reconciliation.matched)} · Пропуски {number(reconciliation.missing)}</p>
            : <p>Сверка не настроена.</p>}
        </div></CardHeader>
        {reconciliation && <Evidence title="Отсутствуют в очереди" columns={["Документ", "Событие"]}
          rows={reconciliation.missingKeys.map(row => [row.documentKey, row.eventKey])} />}
        {prerequisite && <section>
          <CardHeader><div><h3>Предпосылка · {prerequisite.source}</h3>
            <p>{prerequisite.errorCode != null ? "Источник предпосылки не проверен · SQL " + prerequisite.errorCode : "Нарядов без записи " + number(prerequisite.missingCount)}</p>
          </div></CardHeader>
          {prerequisite.errorCode == null && <Evidence title="Наряды без записи в источнике" columns={["Наряд"]}
            rows={(prerequisite.missingWorkOrders ?? []).map(order => [order])} />}
        </section>}
        <CardHeader><div><h2>Пакеты и ошибки за период</h2>
          <p>Без подготовки {number(detail.totals.withoutLaunch)} · Без завершения после запуска {number(detail.totals.launchedWithoutCompletion)} · Без строк {number(detail.totals.packagesWithoutRows)} · Пакеты с ошибкой {number(detail.totals.packageErrors)} · Строки с ошибкой {number(detail.totals.rowErrors)} · Ошибки до пакета {number(detail.totals.earlyErrors)}</p>
        </div></CardHeader>
        <Evidence title="Пакеты маршрута" columns={["DeliveryID", "Создан", "Строки", "Подготовлен", "Ответ обработан", "Ошибка"]}
          rows={detail.packages.map(row => [row.delivery, databaseTime(row.created), number(row.rowsInPackage), databaseTime(row.launched), databaseTime(row.completed), row.hasError ? "Есть" : "—"])} />
        <Evidence title="Строки маршрута" columns={["DeliveryID", "Событие", "Строка", "Наряд", "Пакет создан", "Ошибка"]}
          rows={detail.rows.map(row => [row.delivery, row.entity, row.item, row.workOrder, databaseTime(row.created), row.hasError ? "Есть" : "—"])} />
        <Evidence title="Ошибки до создания пакета" columns={["Запись", "Время"]}
          rows={detail.early.map(row => [row.observation, databaseTime(row.created)])} />
      </>}
    </Card>
  </>
}

export type GenerationBlock = { count: number | null; deliveryIds: string[]; error: string | null }

export function ResolveNeeded({ block }: { block?: GenerationBlock | null }) {
  if (!block) return null
  return block.error ? <p className="panel-notice" role="status">{block.error}</p> :
    block.count ? <div className="panel-notice" role="status">
      <strong>Выгрузка заблокирована · требуется Resolve</strong>
      <p>Неразрешённых пакетов с ошибкой: {number(block.count)}. Пакеты: {block.deliveryIds.join(", ")}.</p>
      <p>Проверьте ошибку в Datagram Resolver. После Resolve и Save All повторите проверку.</p>
    </div> : null
}

type Baseline = { capturedAt: string; lastDeliveryId: string | null; candidates: number | null; sample: string[]; candidateError: string | null; block?: GenerationBlock | null }
type Observation = { checkedAt: string; newPackages: number; packages: { deliveryId: string; created: string }[] }

export function Generation({ channel }: { channel: string }) {
  const [baseline, setBaseline] = useState<Baseline>()
  const [observation, setObservation] = useState<Observation>()
  const [launch, setLaunch] = useState("")
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState("")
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
    void run<Baseline>(endpoint, setBaseline)
  }
  function observe(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!baseline || busy) return
    const params = new URLSearchParams({ capturedAt: baseline.capturedAt, launchAt: launch })
    if (baseline.lastDeliveryId != null) params.set("afterId", baseline.lastDeliveryId)
    setObservation(undefined)
    void run<Observation>(endpoint + "/deliveries?" + params, setObservation)
  }
  return <>
    <a href="#/channels">← Каналы</a>
    <h1>Проверка генерации</h1>
    <Card>
      <CardHeader><div><h2>{channel}</h2><p>Проверка читает кандидатов и журнал пакетов.</p></div>
        <Button disabled={busy} onClick={capture}>Снять показания до запуска</Button></CardHeader>
      {busy && <p className="panel-notice" role="status">Чтение SQL…</p>}
      {error && <p className="panel-notice" role="alert">{error}</p>}
      {baseline && <>
        <ResolveNeeded block={baseline.block} />
        <CardHeader><div>
          <p>Кандидатов на выгрузку · {baseline.candidates == null ? "Не проверено" : number(baseline.candidates)}</p>
          <p>Исходный DeliveryID · {baseline.lastDeliveryId ?? "Пакетов ещё не было"} · Снято {databaseTime(baseline.capturedAt)}</p>
          {baseline.candidateError && <p role="status">{baseline.candidateError}</p>}
          {baseline.sample.length > 0 && <p>Примеры ключей · {baseline.sample.join(", ")}</p>}
        </div></CardHeader>
        <form className="filter-bar" onSubmit={observe}>
          <label>Время наблюдаемого запуска по SQL Server <Input required type="datetime-local" step={1} value={launch}
            onChange={event => { setLaunch(event.target.value); setObservation(undefined) }} /></label>
          <Button type="submit" disabled={busy}>Проверить новые DeliveryID</Button>
        </form>
      </>}
      {observation && <>
        <CardHeader><div><h3>{observation.newPackages ? "Новых пакетов · " + number(observation.newPackages) : "Новые пакеты пока не появились"}</h3>
          <p>Проверено до {databaseTime(observation.checkedAt)} по времени SQL Server. Появление пакета после указанного времени само по себе не подтверждает связь с конкретным запуском.</p></div></CardHeader>
        {observation.packages.length > 0 && <Evidence title="Новые пакеты" columns={["DeliveryID", "Создан"]}
          rows={observation.packages.map(row => [row.deliveryId, databaseTime(row.created)])} />}
      </>}
    </Card>
  </>
}
