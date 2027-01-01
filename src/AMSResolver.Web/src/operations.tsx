import { useEffect, useRef, useState, type FormEvent } from "react"
import { Bell, CalendarClock, MessageSquare, Plus, RefreshCw, Trash2, X } from "lucide-react"
import { ProfileEditor } from "./profile-editor"
import { CoverageEditor } from "./coverage-editor"
import { Badge, Button, Card, CardHeader, Input, Select, Table, type Tone } from "./ui"
import { formatDateTime, key, number, read, write, type Channel, type Route, type TelemetrySnapshot } from "./api"
import { usePersistedState } from "./use-persisted-state"
import { channelTitle, checkKeyLabel, ruleLabel } from "./labels"

type Entry = { id: number; rule: string; checkKey: string; detail: string | null }
type Poll = Entry & { observedAt: string; succeeded: boolean }
type Incident = Entry & { openedAt: string; lastFailureAt: string; resolvedAt: string | null }
type IncidentNote = { incidentId: number; status: string; author: string; comment: string; updatedAtUtc: string }
type MaintenanceWindow = { id: string; name: string; startUtc: string; endUtc: string; enabled: boolean }
type NotificationEventSummary = {
  eventId: string; incidentId: number; rule: string; checkKey: string; transition: string
  occurredAt: string; delivered: boolean; exhausted: boolean; attempts: number
  lastHttpStatus: number | null; lastOutcome: string | null; lastAttemptAt: string | null
}
type NotificationDestinationStatus = {
  destination: string; checkKey: string | null; totalEvents: number; deliveredCount: number
  pendingCount: number; exhaustedCount: number; suppressedCount: number; updatedAt: string
  recentEvents: NotificationEventSummary[]
}
type NotificationsResponse = {
  editable: boolean
  status: {
    configured: boolean; inMaintenanceWindow: boolean; activeWindow: MaintenanceWindow | null
    reminderMinutes: number; maintenanceWindows: MaintenanceWindow[]
    deliveredCount: number; pendingCount: number; failedCount: number; suppressedCount: number
    destinations: NotificationDestinationStatus[]
  }
}
type HistoryTab = "incidents" | "polls" | "telemetry" | "notifications"

const noteStatusLabels: Record<string, [Tone, string]> = {
  acknowledged: ["neutral", "Подтверждён"],
  investigating: ["warn", "В работе"],
  resolved_manually: ["neutral", "Отметка оператора"],
}

const utc = formatDateTime

function humanizeOperation(operation: string) {
  if (operation === "snapshot" || operation === "channels.snapshot") return "Общий опрос каналов"
  if (operation === "analytics/overview") return "Расчёт аналитики"
  if (operation === "analytics/diagnosis" || operation === "analytics.channelDiagnosis") return "Разбор ошибок канала"
  if (operation === "analytics/monthly-coverage" || operation === "analytics.monthlyCoverage") return "Полнота за месяц"
  if (operation === "analytics/monthly-missing") return "Причины пропусков за месяц"
  if (operation.startsWith("pilot/")) return "Сверка маршрута " + operation.slice(6)
  if (operation.startsWith("queue/")) return "Проверка очереди " + operation.slice(6)
  if (operation.startsWith("final-error/")) return "Проверка ошибок " + operation.slice(12)
  if (operation.startsWith("run/")) return "Длительность запуска " + operation.slice(4)
  if (operation.startsWith("schedule/")) return "Расписание маршрута " + operation.slice(9)
  return operation
}

function IncidentNoteDialog({ incident, existing, close, saved }: {
  incident: Incident
  existing?: IncidentNote
  close: () => void
  saved: (note: IncidentNote) => void
}) {
  const dialog = useRef<HTMLDialogElement>(null)
  const [status, setStatus] = useState(existing?.status ?? "acknowledged")
  const [author, setAuthor] = useState(existing?.author ?? "")
  const [comment, setComment] = useState(existing?.comment ?? "")
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState("")

  useEffect(() => { dialog.current?.showModal() }, [])

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setBusy(true)
    setError("")
    try {
      const response = await fetch(`/api/incidents/${incident.id}/note`, {
        method: "PUT",
        headers: { "Content-Type": "application/json", "X-AMSResolver-Edit": "1" },
        body: JSON.stringify({ status, author, comment }),
      })
      if (!response.ok) {
        const body = await response.json().catch(() => null)
        throw new Error(body?.error || `Ошибка сохранения (${response.status}).`)
      }
      const note = await response.json() as IncidentNote
      saved(note)
      dialog.current?.close()
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason))
    } finally {
      setBusy(false)
    }
  }

  return <dialog ref={dialog} onClose={close} className="package-body-dialog" aria-label={`Решение по инциденту #${incident.id}`}>
    <CardHeader>
      <div>
        <h2>Решение оператора · Инцидент #{incident.id}</h2>
        <p>{ruleLabel(incident.rule)} · {checkKeyLabel(incident.checkKey)}</p>
      </div>
      <Button variant="ghost" aria-label="Закрыть" onClick={() => dialog.current?.close()}>
        <X size={20} aria-hidden="true" />
      </Button>
    </CardHeader>
    <form className="profile-form" onSubmit={submit}>
      {error && <p className="panel-notice" role="alert">{error}</p>}
      <div className="profile-grid">
        <label>Статус решения
          <Select
            ariaLabel="Статус решения"
            value={status}
            onChange={setStatus}
            options={[
              { value: "acknowledged", label: "Подтверждён" },
              { value: "investigating", label: "В работе" },
              { value: "resolved_manually", label: "Решён вручную" },
            ]}
          />
        </label>
        <label>Оператор
          <Input required maxLength={80} placeholder="Например: Иванов М." value={author} onChange={e => setAuthor(e.target.value)} />
        </label>
      </div>
      <div className="profile-grid">
        <label>Комментарий
          <Input required maxLength={500} placeholder="Причина, принятые меры или номер заявки" value={comment} onChange={e => setComment(e.target.value)} />
        </label>
      </div>
      <div className="analytics-controls" style={{ marginTop: 12 }}>
        <Button type="submit" variant="default" disabled={busy}>{busy ? "Сохранение…" : "Сохранить решение"}</Button>
        <Button type="button" onClick={() => dialog.current?.close()}>Отмена</Button>
      </div>
    </form>
  </dialog>
}

export function History({ initialTab = "incidents", defaultOnlyOpen = false, routes = [], access }: {
  initialTab?: HistoryTab; defaultOnlyOpen?: boolean; routes?:Route[]; access?:boolean
}) {
  const params = new URLSearchParams(location.hash.split("?")[1])
  const incidentId = params.get("id")
  const channel = params.get("channel")
  const [events,setEvents] = useState<{at:string;action:string;role:string}[] | null>()
  const [notesError, setNotesError] = useState(false)
  const [tab, setTab] = usePersistedState<HistoryTab>("amsr.history.tab", initialTab, initialTab, true)
  const incidents = tab === "incidents"
  const [limit, setLimit] = usePersistedState("amsr.history.limit",50)
  const [revision, refresh] = useState(0)
  const [result, setResult] = useState<{ rows: (Poll | Incident)[]; error?: string }>()
  const [notes, setNotes] = useState<Record<string, IncidentNote>>({})
  const [editingIncident, setEditingIncident] = useState<Incident>()
  const [telemetry, setTelemetry] = useState<{ data?: TelemetrySnapshot; error?: string }>()
  const [notifications, setNotifications] = useState<{ data?: NotificationsResponse; error?: string }>()
  const [onlyOpen, setOnlyOpen] = usePersistedState("amsr.history.open",defaultOnlyOpen && !incidentId,null,true)

  useEffect(() => {
    if (!incidents || !incidentId || !/^\d+$/.test(incidentId)) return
    const controller = new AbortController()
    read<{at:string;action:string;role:string}[]>("/api/incidents/"+incidentId+"/activity",controller.signal)
      .then(items=>{ if (!controller.signal.aborted) setEvents(items) })
      .catch(()=>{ if (!controller.signal.aborted) setEvents(null) })
    return () => controller.abort()
  },[incidents,incidentId,revision])

  const [mwName, setMwName] = useState("")
  const [mwStart, setMwStart] = useState("")
  const [mwEnd, setMwEnd] = useState("")
  const [mwError, setMwError] = useState("")
  const [mwBusy, setMwBusy] = useState(false)


  useEffect(() => {
    if (tab !== "incidents" && tab !== "polls") return
    const controller = new AbortController()
    setNotesError(false)
    const selection = !incidents ? "" : incidentId ? "&id="+encodeURIComponent(incidentId) : onlyOpen ? "&openOnly=true" : ""
    const endpoint = incidents ? "/api/incidents" : "/api/history/polls"
    setResult(undefined)
    Promise.all([
      read<(Poll | Incident)[]>(endpoint + "?limit=" + limit + selection, controller.signal),
      incidents ? read<Record<string, IncidentNote>>("/api/incidents/notes", controller.signal).catch(() => { if (!controller.signal.aborted) setNotesError(true); return {} }) : Promise.resolve({}),
    ])
      .then(([rows, loadedNotes]) => {
        if (!controller.signal.aborted) {
          setResult({ rows })
          if (incidents) setNotes(loadedNotes)
        }
      })
      .catch(error => { if (!controller.signal.aborted) setResult({ rows: [], error: error.message }) })
    return () => controller.abort()
  }, [tab, incidents, limit, revision, onlyOpen, incidentId])

  useEffect(() => {
    if (tab !== "telemetry") return
    const controller = new AbortController()
    setTelemetry(undefined)
    read<TelemetrySnapshot>("/api/analytics/telemetry", controller.signal)
      .then(data => { if (!controller.signal.aborted) setTelemetry({ data }) })
      .catch(error => { if (!controller.signal.aborted) setTelemetry({ error: error instanceof Error ? error.message : "Статистика скорости недоступна." }) })
    return () => controller.abort()
  }, [tab, revision])

  useEffect(() => {
    if (tab !== "notifications") return
    const controller = new AbortController()
    setNotifications(undefined)
    read<NotificationsResponse>("/api/notifications/status", controller.signal)
      .then(data => { if (!controller.signal.aborted) setNotifications({ data }) })
      .catch(error => { if (!controller.signal.aborted) setNotifications({ error: error instanceof Error ? error.message : "Статус уведомлений недоступен." }) })
    return () => controller.abort()
  }, [tab, revision])

  async function addMaintenanceWindow(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!mwName.trim() || !mwStart || !mwEnd) return
    setMwBusy(true)
    setMwError("")
    try {
      await write("/api/maintenance-windows", {
        name: mwName.trim(),
        startUtc: new Date(mwStart).toISOString(),
        endUtc: new Date(mwEnd).toISOString(),
      }, { method: "POST", headers: { "X-AMSResolver-Edit": "1" } })
      setMwName("")
      setMwStart("")
      setMwEnd("")
      refresh(v => v + 1)
    } catch (reason) {
      setMwError(reason instanceof Error ? reason.message : String(reason))
    } finally {
      setMwBusy(false)
    }
  }

  async function deleteMaintenanceWindow(id: string) {
    setMwBusy(true)
    setMwError("")
    try {
      const response = await fetch(`/api/maintenance-windows/${encodeURIComponent(id)}`, {
        method: "DELETE",
        headers: { "X-AMSResolver-Edit": "1" },
      })
      if (!response.ok && response.status !== 204) throw new Error("Не удалось удалить окно обслуживания.")
      refresh(v => v + 1)
    } catch (reason) {
      setMwError(reason instanceof Error ? reason.message : String(reason))
    } finally {
      setMwBusy(false)
    }
  }

  function routeFor(checkKey:string) {
    const code = /^(?:pilot|queue|final-error|run|schedule)\/([^/]+)/.exec(checkKey)?.[1]
    return code ? routes.find(r => r.code === code) : undefined
  }
  const rows = result?.rows.filter(row => !incidents || !channel || key(routeFor(row.checkKey)?.channelId ?? "") === key(channel))
  const notif = notifications?.data?.status

  return <>
    <div className="analytics-toolbar">
      <h1>{incidents ? "Инциденты" : "Журнал проверок"}</h1>
      <div className="seg-tabs" role="tablist" aria-label="Раздел журнала проверок">
        <button type="button" role="tab" aria-selected={tab === "incidents"}
          className={tab === "incidents" ? "seg-tab seg-tab-active" : "seg-tab"}
          onClick={() => setTab("incidents")}>
          Инциденты
        </button>
        <button type="button" role="tab" aria-selected={tab === "polls"}
          className={tab === "polls" ? "seg-tab seg-tab-active" : "seg-tab"}
          onClick={() => setTab("polls")}>
          История опросов
        </button>
        <button type="button" role="tab" aria-selected={tab === "notifications"}
          className={tab === "notifications" ? "seg-tab seg-tab-active" : "seg-tab"}
          onClick={() => setTab("notifications")}>
          Уведомления
        </button>
        <button type="button" role="tab" aria-selected={tab === "telemetry"}
          className={tab === "telemetry" ? "seg-tab seg-tab-active" : "seg-tab"}
          onClick={() => setTab("telemetry")}>
          Скорость проверок
        </button>
      </div>
    </div>

    {(tab === "incidents" || tab === "polls") && <Card>
      <div className="filter-bar">
        {incidents && (incidentId || channel) && <a className="row-link" href="#/incidents">Все открытые</a>}
        {incidents && channel && <strong>{channelTitle(channel)}</strong>}
        {incidents && rows && !result?.error && <span role="status">Найдено · {number(rows.length)}</span>}
        {(!incidents || (!onlyOpen && !incidentId)) && <span className="check-filter">Последние записи
          <Select
            ariaLabel="Последние записи"
            value={String(limit)}
            onChange={val => { setResult(undefined); setLimit(Number(val)) }}
            options={[
              { value: "50", label: "50" },
              { value: "100", label: "100" },
              { value: "200", label: "200" },
            ]}
          />
        </span>}
        {incidents && !incidentId && <label className="check-filter">
          <input type="checkbox" checked={onlyOpen} onChange={event => setOnlyOpen(event.target.checked)} /> Только открытые
        </label>}
        <Button onClick={() => { setResult(undefined); refresh(value => value + 1) }}>
          <RefreshCw size={15} aria-hidden="true" /> Обновить
        </Button>
      </div>
      {notesError && <p role="status" className="panel-notice">Комментарии недоступны.</p>}
      {!result || result.error || !rows?.length
        ? <p className="table-foot" role="status">{!result ? "Загрузка…" : result.error ?? "В выбранной выборке записей нет."}</p>
        : <Table aria-label={incidents ? "Инциденты" : "История опросов"}>
          <thead><tr><th>Правило</th><th>Проверка</th><th>{incidents ? "Открыт" : "Время опроса"}</th>
            {incidents && <><th>Последний сбой</th><th>Закрыт</th></>}<th>Состояние</th><th>Подробности</th>{incidents && <th>Решение оператора</th>}</tr></thead>
          <tbody>{rows.map(row => {
            const route = routeFor(row.checkKey)
            const note = incidents ? notes[String(row.id)] : undefined
            const noteBadge = note ? (noteStatusLabels[note.status] ?? ["neutral", note.status] as const) : null
            return <tr key={row.id}>
              <td>{ruleLabel(row.rule)}{incidents && <small className="cell-note"><a className="row-link" href={"#/incidents?id="+row.id}>Инцидент #{row.id}</a></small>}</td>
              <td>{checkKeyLabel(row.checkKey)}{route && <small className="cell-note"><a className="row-link" href={"#/channels?channel="+encodeURIComponent(route.channelId)}>{channelTitle(route.channelId)}</a></small>}</td>
              {"openedAt" in row ? <>
                <td>{utc(row.openedAt)}<small className="cell-note">{number(Math.max(0, Math.floor(((row.resolvedAt ? Date.parse(row.resolvedAt) : Date.now()) - Date.parse(row.openedAt))/60000)))} мин</small></td><td>{utc(row.lastFailureAt)}</td><td>{row.resolvedAt ? utc(row.resolvedAt) : "—"}</td>
                <td><Badge tone={row.resolvedAt ? "good" : "bad"}>{row.resolvedAt ? "Закрыт" : "Открыт"}</Badge></td>
              </> : <><td>{utc(row.observedAt)}</td><td><Badge tone={row.succeeded ? "good" : "bad"}>{row.succeeded ? "Успешно" : "Ошибка"}</Badge></td></>}
              <td>{row.detail ?? "—"}</td>
              {incidents && "openedAt" in row && <td>
                {note && noteBadge && <div style={{ marginBottom: 4 }}>
                  <Badge tone={noteBadge[0]}>{noteBadge[1]}</Badge>
                  <small className="cell-note"><strong>{note.author}:</strong> {note.comment}</small>
                </div>}
                {note && <small className="cell-note">{utc(note.updatedAtUtc)} · отметка оператора не меняет результат проверки</small>}
                {access && !notesError && <Button variant="ghost" onClick={() => setEditingIncident(row)}>
                  <MessageSquare size={14} aria-hidden="true" /> {note ? "Изменить" : "Комментарий"}
                </Button>}
              </td>}
            </tr>
          })}</tbody>
        </Table>}
    </Card>}

    {incidents && incidentId && <Card>
      <CardHeader><h2>Действия по инциденту № {incidentId}</h2></CardHeader>
      {events?.length ? <Table aria-label="Последние действия">
        <thead><tr><th>Время</th><th>Роль</th><th>Действие</th></tr></thead>
        <tbody>{events.map((event,i)=><tr key={i}>
          <td>{utc(event.at)}</td><td>{event.role==="admin"?"Администратор":"Оператор"}</td>
          <td>{noteStatusLabels[event.action]?.[1] ?? event.action}</td></tr>)}</tbody>
      </Table> : <p className="table-foot" role="status">{events == null ? events === null ? "История действий недоступна." : "Загрузка…" : "Нет сохранённых действий."}</p>}
      <p className="table-foot">До 100 последних действий. Техническое состояние меняется по результату проверки.</p>
    </Card>}

    {tab === "notifications" && <>
      <Card>
        <CardHeader>
          <div>
            <h2>Доставка уведомлений и напоминания</h2>
            <p>Очередь оповещений, повторы доставки (1 / 5 / 15 мин) и напоминания по открытым критичным инцидентам{notif ? ` каждые ${notif.reminderMinutes} мин` : ""}.</p>
          </div>
          <Button onClick={() => { setNotifications(undefined); refresh(v => v + 1) }}>
            <RefreshCw size={15} aria-hidden="true" /> Обновить
          </Button>
        </CardHeader>
        {notifications?.error && <p className="panel-notice" role="alert">{notifications.error}</p>}
        {notif && <>
          <dl className="catalog-metrics overview-metrics">
            <div><dt>Доставлено</dt><dd>{number(notif.deliveredCount)}</dd></div>
            <div><dt>В очереди</dt><dd>{number(notif.pendingCount)}</dd></div>
            <div><dt>Сбой доставки</dt><dd>{notif.failedCount > 0 ? <Badge tone="bad">{number(notif.failedCount)}</Badge> : "0"}</dd></div>
            <div><dt>Окно обслуживания</dt><dd>{notif.inMaintenanceWindow ? <Badge tone="warn">Активно: {notif.activeWindow?.name}</Badge> : <Badge tone="good">Нет</Badge>}</dd></div>
          </dl>
          {notif.failedCount > 0 && <p className="panel-notice" role="alert">
            Есть уведомления ({number(notif.failedCount)}), которые не удалось доставить после всех повторов. Проверьте доступность получателя.
          </p>}
          {!notif.configured ? (
            <p className="table-foot"><Bell size={14} aria-hidden="true" /> Каналы рассылки уведомлений (Notifications) сейчас не настроены в конфигурации службы.</p>
          ) : (
            <Table aria-label="Статус доставки уведомлений">
              <thead><tr><th>Получатель</th><th>Событие</th><th>Правило</th><th>Попыток</th><th>Статус</th><th>Последняя попытка</th></tr></thead>
              <tbody>
                {notif.destinations.flatMap(dest => dest.recentEvents.length ? dest.recentEvents.map(ev => <tr key={dest.destination + "|" + ev.eventId}>
                  <td className="mono-code tech-detail">{dest.destination}</td>
                  <td>
                    <strong>#{ev.incidentId} · {ev.transition === "opened" ? "Открыт" : ev.transition === "resolved" ? "Закрыт" : "Напоминание"}</strong>
                    <small className="cell-note">{checkKeyLabel(ev.checkKey)}</small>
                  </td>
                  <td>{ruleLabel(ev.rule)}</td>
                  <td className="numeric">{ev.attempts}</td>
                  <td>
                    <Badge tone={ev.delivered ? "good" : ev.exhausted ? "bad" : "warn"}>
                      {ev.delivered ? "Доставлено" : ev.exhausted ? "Сбой доставки" : "В очереди"}
                    </Badge>
                    {ev.lastHttpStatus != null && <small className="cell-note">HTTP {ev.lastHttpStatus}</small>}
                  </td>
                  <td>{ev.lastAttemptAt ? utc(ev.lastAttemptAt) : "—"}</td>
                </tr>) : [<tr key={dest.destination}><td className="mono-code tech-detail">{dest.destination}</td><td colSpan={5} className="empty">Событий для доставки пока нет.</td></tr>])}
              </tbody>
            </Table>
          )}
        </>}
      </Card>

      <Card>
        <CardHeader>
          <div>
            <h2>Окна обслуживания</h2>
            <p>Во время активного окна проверки продолжают сохраняться в историю, но рассылка уведомлений приостанавливается до окончания окна.</p>
          </div>
        </CardHeader>
        {mwError && <p className="panel-notice" role="alert">{mwError}</p>}
        {notifications?.data?.editable && <form className="filter-bar" onSubmit={addMaintenanceWindow}>
          <Input required aria-label="Название окна обслуживания" maxLength={120} placeholder="Название (например, Регламент 1С)" value={mwName} onChange={e => setMwName(e.target.value)} />
          <span>Время ввода · {Intl.DateTimeFormat().resolvedOptions().timeZone}</span>
          <label className="check-filter">Начало <Input required type="datetime-local" value={mwStart} onChange={e => setMwStart(e.target.value)} /></label>
          <label className="check-filter">Окончание <Input required type="datetime-local" value={mwEnd} onChange={e => setMwEnd(e.target.value)} /></label>
          <Button type="submit" variant="default" disabled={mwBusy}><Plus size={14} aria-hidden="true" /> Добавить окно</Button>
        </form>}
        <Table aria-label="Окна обслуживания">
          <thead><tr><th>Название</th><th>Начало</th><th>Окончание</th><th>Статус</th><th /></tr></thead>
          <tbody>
            {notif?.maintenanceWindows.length ? notif.maintenanceWindows.map(w => {
              const now = Date.now()
              const start = Date.parse(w.startUtc)
              const end = Date.parse(w.endUtc)
              const active = now >= start && now < end
              const planned = now < start
              return <tr key={w.id}>
                <td><CalendarClock size={14} aria-hidden="true" style={{ display: "inline", marginRight: 6 }} />{w.name}</td>
                <td>{utc(w.startUtc)}</td>
                <td>{utc(w.endUtc)}</td>
                <td><Badge tone={active ? "warn" : planned ? "neutral" : "good"}>{active ? "Активно" : planned ? "Запланировано" : "Завершено"}</Badge></td>
                <td>{notifications?.data?.editable && <Button variant="ghost" disabled={mwBusy} onClick={() => deleteMaintenanceWindow(w.id)}><Trash2 size={14} aria-hidden="true" /> Удалить</Button>}</td>
              </tr>
            }) : <tr><td colSpan={5} className="empty">{notifications?.error ? "Данные недоступны." : !notif ? "Загрузка…" : "Окна обслуживания не заданы."}</td></tr>}
          </tbody>
        </Table>
      </Card>
    </>}

    {tab === "telemetry" && <Card id="telemetry">
      <CardHeader>
        <div>
          <h2>Скорость работы проверок</h2>
          <p>Техническая статистика выполнения запросов к базе данных с момента запуска службы{telemetry?.data ? ` (${utc(telemetry.data.startedAt)})` : ""}.</p>
        </div>
        <Button onClick={() => { setTelemetry(undefined); refresh(value => value + 1) }}>
          <RefreshCw size={15} aria-hidden="true" /> Обновить
        </Button>
      </CardHeader>
      {telemetry?.error && <p className="panel-notice" role="alert">{telemetry.error}</p>}
      <Table aria-label="Скорость работы проверок">
        <thead>
          <tr>
            <th>Проверка</th>
            <th>Состояние</th>
            <th className="numeric">Запусков</th>
            <th className="numeric">Ошибок</th>
            <th className="numeric">Последний, мс</th>
            <th className="numeric">Обычно, мс</th>
            <th className="numeric">95% запросов, мс</th>
            <th className="numeric">Макс, мс</th>
            <th>Обновлено</th>
          </tr>
        </thead>
        <tbody>
          {!telemetry ? <tr><td className="empty" colSpan={9}>Загрузка…</td></tr>
            : telemetry.data?.operations.length ? telemetry.data.operations.map(op => {
              const tone: Tone = op.errorCount > 0 ? "bad" : op.p95Ms >= 3000 ? "warn" : "good"
              const statusLabel = op.errorCount > 0 ? "Есть ошибки" : op.p95Ms >= 3000 ? "Медленно" : "Норма"
              return <tr key={op.operation}>
                <th scope="row">
                  {humanizeOperation(op.operation)}
                  {op.lastError && <small className="cell-note mono-code tech-detail">{op.lastError}</small>}
                </th>
                <td><Badge tone={tone}>{statusLabel}</Badge></td>
                <td className="numeric">{number(op.count)}</td>
                <td className="numeric">{number(op.errorCount)}</td>
                <td className="numeric">{number(op.lastDurationMs)}</td>
                <td className="numeric">{number(op.p50Ms)}</td>
                <td className="numeric">{number(op.p95Ms)}</td>
                <td className="numeric">{number(op.maxMs)}</td>
                <td>{utc(op.lastRunAt)}</td>
              </tr>
            }) : <tr><td className="empty" colSpan={9}>{telemetry.error ? "Данные недоступны." : "Данные появятся после первых проверок."}</td></tr>}
        </tbody>
      </Table>
    </Card>}

    {editingIncident && <IncidentNoteDialog
      incident={editingIncident}
      existing={notes[String(editingIncident.id)]}
      close={() => setEditingIncident(undefined)}
      saved={note => { setNotes(prev => ({ ...prev, [String(note.incidentId)]: note })); refresh(n=>n+1) }}
    />}
  </>
}

export function ChannelSettings({ routes, channels, error }: { routes: Route[]; channels: Channel[]; error: string | null }) {
  const initialTab = (() => {
    const t = new URLSearchParams(window.location.hash.split("?")[1]).get("tab")
    return t === "coverage" || t === "edit" || t === "view" ? t : "view"
  })()
  const [tab, setTab] = useState<"view" | "edit" | "coverage">(initialTab)
  const [selection, select] = useState("")
  const route = routes.find(item => item.code === selection) ?? routes[0]
  const channel = channels.find(item => route && key(item.channelId) === key(route.channelId))

  return <>
    <div className="analytics-toolbar">
      <h1>Настройки каналов и правил</h1>
      <div className="seg-tabs" role="tablist" aria-label="Режим настроек">
        <button type="button" role="tab" aria-selected={tab === "view"}
          className={tab === "view" ? "seg-tab seg-tab-active" : "seg-tab"}
          onClick={() => setTab("view")}>
          Обзор профилей
        </button>
        <button type="button" role="tab" aria-selected={tab === "edit"}
          className={tab === "edit" ? "seg-tab seg-tab-active" : "seg-tab"}
          onClick={() => setTab("edit")}>
          Редактор профилей
        </button>
        <button type="button" role="tab" aria-selected={tab === "coverage"}
          className={tab === "coverage" ? "seg-tab seg-tab-active" : "seg-tab"}
          onClick={() => setTab("coverage")}>
          Полнота обмена
        </button>
      </div>
    </div>

    {tab === "coverage" ? <CoverageEditor /> : tab === "view" ? <Card>
      <CardHeader>
        <div>
          <h2>Параметры профиля маршрута</h2>
          <p>Профили загружаются из каталога Routes на сервере.</p>
        </div>
        {error && <p role="alert">{error}</p>}
        {route ? <span className="check-filter">Профиль
          <Select
            ariaLabel="Профиль"
            value={route.code}
            onChange={select}
            options={routes.map(item => ({ value: item.code, label: `${item.code} · ${item.name}` }))}
          />
        </span> : !error && <p>Нет доступных профилей.</p>}
      </CardHeader>
      {route && <Table aria-label="Настройки профиля">
        <thead><tr><th>Параметр</th><th>Значение</th></tr></thead>
        <tbody>
          <tr><td>Канал</td><td>{channelTitle(route.channelId)}<small className="cell-note mono-code">{route.channelId}</small></td></tr>
          <tr><td>Состояние канала</td><td>{!channel || channel.configurationConflict || !channel.inCatalog ? "Не определено" : channel.isDisabled ? "Выключен" : "Включён"}</td></tr>
          {([["package", "Пакет"], ["order", "Документ"], ["event", "Событие"], ["item", "Строка"]] as const).map(([field, label]) =>
            <tr key={field}><td>Ключ · {label}</td><td>{route.keys?.[field] ?? "—"}</td></tr>)}
          {route.rules?.map(rule => <tr key={rule.code}><td>{rule.code} · {rule.name}</td><td>
            {rule.enabled ? (rule.thresholdMinutes == null ? "Настроено" : rule.thresholdMinutes + " мин") : "Не настроено"}
          </td></tr>)}
        </tbody>
      </Table>}
    </Card> : <ProfileEditor />}
  </>
}
