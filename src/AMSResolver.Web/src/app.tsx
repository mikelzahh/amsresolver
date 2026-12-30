import { WorkOrderTrace } from "./work-order"
import { Generation, RouteDiagnostics } from "./diagnostics"
import { ChannelSettings, History } from "./operations"
import { useEffect, useRef, useState, type ReactNode } from "react"
import { Activity, Database, History as HistoryIcon, Network, Settings2, TriangleAlert, PackageSearch, RefreshCw, Search, X } from "lucide-react"
import { Badge, Button, Card, CardHeader, Input, Table, type Tone } from "./ui"
import { databaseTime, key, number, read, type Channel, type ChannelResult, type Detail, type PackageResult, type Route, type Snapshot, type Status } from "./api"

function useMonitor() {
  const [status, setStatus] = useState<Status>()
  const [api, setApi] = useState<boolean>()
  const [snapshot, setSnapshot] = useState<Snapshot | null>(null)
  const [sqlError, setSqlError] = useState<string | null>(null)
  const [routes, setRoutes] = useState<Route[]>([])
  const [routeError, setRouteError] = useState<string | null>(null)

  useEffect(() => {
    const controller = new AbortController()
    let timer: ReturnType<typeof setTimeout>
    async function poll() {
      const current = controller.signal
      const [service, catalog, profiles] = await Promise.allSettled([
        read<Status>("/api/status", current),
        read<ChannelResult>("/api/channels", current, true),
        read<{ routes: Route[]; error: string | null }>("/api/routes", current),
      ])
      if (current.aborted) return
      setApi(service.status === "fulfilled")
      setStatus(service.status === "fulfilled" ? service.value : undefined)
      if (catalog.status === "fulfilled") {
        if (catalog.value.snapshot) setSnapshot(catalog.value.snapshot)
        setSqlError(catalog.value.error ?? null)
      } else setSqlError("Каталог каналов недоступен.")
      if (profiles.status === "fulfilled") {
        setRoutes(previous => JSON.stringify(previous) === JSON.stringify(profiles.value.routes) ? previous : profiles.value.routes)
        setRouteError(profiles.value.error)
      } else setRouteError("Каталог профилей недоступен.")
      timer = setTimeout(poll, 5000)
    }
    void poll()
    return () => { controller.abort(); clearTimeout(timer) }
  }, [])

  return { status, api, snapshot, sqlError, routes, routeError }
}

function Infrastructure({ status, api }: { status?: Status; api?: boolean }) {
  const sql: [Tone, string] = !status ? ["neutral", "Нет данных"] : !status.sourcePollingEnabled ? ["neutral", "Опрос отключён"]
    : status.error ? ["bad", "Недоступна"] : status.lastSuccess ? ["good", "Доступна"] : ["neutral", "Ожидает опроса"]
  const service: [Tone, string] = api == null ? ["neutral", "Ожидает проверки"] : api ? ["good", "Работает"] : ["bad", "Недоступен"]
  const datagram: [Tone, string] = status?.datagram.state === "running" ? ["good", "Запущена"]
    : status?.datagram.state === "stopped" ? ["bad", "Остановлена"]
      : status?.datagram.state === "transition" ? ["warn", "Меняет состояние"]
        : status?.datagram.state === "unconfigured" ? ["neutral", "Не настроена"] : ["neutral", "Нет данных"]
  const entries = [
    { name: "AMSResolver", icon: Activity, value: service },
    { name: "База данных", icon: Database, value: sql },
    { name: "Служба обмена", icon: Network, value: datagram },
  ]

  return <section aria-labelledby="infra">
    <h2 className="section-title" id="infra">Инфраструктура</h2>
    <div className="infra-grid">{entries.map(({ name, icon: Icon, value }) =>
      <Card className="infra-card" key={name}>
        <span className="infra-icon"><Icon size={20} aria-hidden="true" /></span>
        <div><h3>{name}</h3><Badge tone={value[0]}>{value[1]}</Badge></div>
      </Card>
    )}</div>
  </section>
}

function channelState(channel: Channel): [Tone, string] {
  if (channel.configurationConflict) return ["warn", "Конфликт настроек"]
  if (channel.isDisabled === true) return ["bad", "Выключен"]
  if (channel.inCatalog || channel.hasFilter) return ["good", "Включен"]
  return ["neutral", "Настройка неизвестна"]
}
const directions = { incoming: "Входящий", outgoing: "Исходящий" }
function Channels({ snapshot, error, open, initiallyOnlyErrors }: { snapshot: Snapshot | null; error: string | null; open: (channel: Channel) => void; initiallyOnlyErrors: boolean }) {
  const [search, setSearch] = useState("")
  const [direction, setDirection] = useState("")
  const [onlyErrors, setOnlyErrors] = useState(initiallyOnlyErrors)
  const [stateFilter, setStateFilter] = useState("")
  const channels = snapshot?.channels ?? []
  const filtered = channels.filter(channel =>
    key(channel.channelId).includes(key(search)) &&
    (!direction || (channel.direction ?? "unknown") === direction) &&
    (!onlyErrors || channel.packageErrors > 0 || channel.intakeErrors > 0) &&
    (!stateFilter || (stateFilter === "disabled" ? channel.isDisabled === true : channel.packages === 0)))
  const total = (f: (channel: Channel) => number) => snapshot ? channels.reduce((sum, channel) => sum + f(channel), 0) : null

  return <Card id="channels">
    <CardHeader><div><h2>Каналы и пакеты</h2>
      {snapshot && <p>Последний опрос {new Date(snapshot.capturedAt).toLocaleString("ru-RU")}</p>}
    </div></CardHeader>
    {error && <p className="panel-notice" role="status">{error}{snapshot ? " Показан последний доступный срез." : ""}</p>}
    <dl className="catalog-metrics">
      <div><dt>Каналы</dt><dd>{number(snapshot ? channels.length : null)}</dd></div>
      <div><dt>Пакеты</dt><dd>{number(total(c => c.packages))}</dd></div>
      <div><dt>Пакеты с ошибкой</dt><dd>{number(total(c => c.packageErrors))}</dd></div>
      <div><dt>Ошибки получения пакета</dt><dd>{number(total(c => c.intakeErrors))}</dd></div>
    </dl>
    <div className="filter-bar">
      <div className="search-field"><Search size={16} aria-hidden="true" /><Input value={search} onChange={event => setSearch(event.target.value)} aria-label="Поиск канала" placeholder="Код или имя канала" /></div>
      <select className="field" aria-label="Направление" value={direction} onChange={event => setDirection(event.target.value)}>
        <option value="">Все направления</option><option value="incoming">Входящие</option><option value="outgoing">Исходящие</option><option value="unknown">Не определено</option>
      </select>
      <select className="field" aria-label="Состояние канала" value={stateFilter} onChange={event => setStateFilter(event.target.value)}>
        <option value="">Все каналы</option><option value="disabled">Выключенные</option><option value="empty">Без пакетов</option>
      </select>
      <label className="check-filter"><input type="checkbox" checked={onlyErrors} onChange={event => setOnlyErrors(event.target.checked)} /> Только с ошибками</label>
    </div>
    <Table aria-label="Каталог каналов">
      <thead><tr><th>Канал</th><th>Направление</th><th>Состояние</th><th className="numeric">Пакеты</th><th className="numeric">Ответ обработан</th><th className="numeric">Ошибки</th><th>Последний пакет</th><th aria-label="Действия" /></tr></thead>
      <tbody>{filtered.length ? filtered.map(channel => {
        const [tone,label] = channelState(channel)
        return <tr key={channel.channelId}><th scope="row">{channel.channelId}</th>
          <td>{channel.direction ? directions[channel.direction] : "Не определено"}</td>
          <td><Badge tone={tone}>{label}</Badge></td>
          <td className="numeric">{number(channel.packages)}</td><td className="numeric">{number(channel.completed)}</td>
          <td className="numeric">{number(channel.packageErrors)}{channel.intakeErrors > 0 && <small className="cell-note">До пакета: {number(channel.intakeErrors)}</small>}</td>
          <td>{databaseTime(channel.lastPackageAt)}</td>
          <td><Button variant="ghost" aria-label={"Пакеты " + channel.channelId} onClick={() => open(channel)}><PackageSearch size={16} aria-hidden="true" /> Пакеты</Button>{channel.direction === "outgoing" && <a className="row-link" href={"#/channels?generation=" + encodeURIComponent(channel.channelId)}>Генерация</a>}</td>
        </tr>
      }) : <tr><td className="empty" colSpan={8}>{snapshot ? "Каналы не найдены." : error ?? "Ожидается первый опрос."}</td></tr>}</tbody>
    </Table>
    {snapshot && <div className="table-foot">{number(filtered.length)} из {number(channels.length)} каналов</div>}
  </Card>
}

type CoverageResult = { detail: Detail } | { error: string }
function Coverage({ routes, snapshot, online, routeError }: { routes: Route[]; snapshot: Snapshot | null; online: boolean; routeError: string | null }) {
  const [results, setResults] = useState<Record<string, CoverageResult>>({})
  const [revision, refresh] = useState(0)
  const [busy, setBusy] = useState(false)
  const cycle = snapshot?.capturedAt
  useEffect(() => {
    if (!cycle || !online || !routes.length) { setBusy(false); return }
    const controller = new AbortController()
    async function load() {
      setBusy(true)
      for (const route of routes) {
        let result: CoverageResult
        try {
          result = { detail: await read<Detail>("/api/pilot/" + encodeURIComponent(route.code) + "?period=latest", controller.signal) }
        } catch (error) {
          if (controller.signal.aborted) return
          result = { error: error instanceof Error ? error.message : "Сверка недоступна." }
        }
        if (controller.signal.aborted) return
        setResults(previous => ({ ...previous, [route.code]: result }))
      }
      setBusy(false)
    }
    void load()
    return () => controller.abort()
  }, [cycle, online, routes, revision])

  return <Card id="coverage">
    <CardHeader><h2>Полнота обмена</h2><Button disabled={busy || !cycle || !online || !routes.length} onClick={() => refresh(value => value + 1)}>
      <RefreshCw size={15} aria-hidden="true" /> {busy ? "Обновление…" : "Обновить сверку"}
    </Button></CardHeader>
    {(routeError || (snapshot && !online)) && <p className="panel-notice" role="status">{routeError ?? "Источник недоступен. Показаны последние результаты сверки."}</p>}
    <Table aria-label="Полнота обмена по маршрутам">
      <thead><tr><th>Маршрут</th><th className="numeric">Ожидалось / кандидаты</th><th className="numeric">В очереди</th><th>Пропуски</th><th className="numeric">Пакеты с ответом</th><th>Отправлено</th></tr></thead>
      <tbody>{routes.length ? routes.map(route => {
        const row = results[route.code]
        const detail = row && "detail" in row ? row.detail : undefined
        const check = detail?.reconciliation
        const dependency = check?.prerequisite
        return <tr key={route.code}>
          <th scope="row"><a className="row-link" href={"#/coverage?route=" + encodeURIComponent(route.code)}>{route.code} · {route.name}</a><small className="cell-note">{detail ? detail.from + " — " + detail.to : ""}</small>
            {dependency && <small className="cell-note">Кандидаты до проверки предпосылки</small>}</th>
          <td className="numeric">{number(check?.expected)}</td><td className="numeric">{number(check?.matched)}</td>
          <td>{check ? number(check.missing) : row && "error" in row ? row.error : detail ? "Сверка не настроена" : "Ожидается сверка"}
            {!!check?.missingKeys.length && <details><summary>Ключи пропусков</summary><ul className="missing-keys">{check.missingKeys.map(item =>
              <li key={JSON.stringify([item.documentKey,item.eventKey])}>{item.documentKey} / {item.eventKey}</li>)}</ul></details>}
            {dependency?.errorCode != null && <small className="cell-note">Предпосылка не проверена</small>}
            {(dependency?.missingCount ?? 0) > 0 && <small className="cell-note">Нет записи в {dependency?.source}: {number(dependency?.missingCount)}</small>}</td>
          <td className="numeric">{number(detail?.totals.completed)}</td><td>{detail?.sent == null ? <Badge>Не проверено</Badge> : number(detail.sent)}</td>
        </tr>
      }) : <tr><td className="empty" colSpan={6}>Профили сверки недоступны.</td></tr>}</tbody>
    </Table>
  </Card>
}

function PackageDialog({ channel, close }: { channel: Channel; close: () => void }) {
  const dialog = useRef<HTMLDialogElement>(null)
  const [search, setSearch] = useState("")
  const [request, setRequest] = useState({ id: "", profile: "" })
  const [result, setResult] = useState<PackageResult>()
  const [error, setError] = useState<string>()
  const [loading, setLoading] = useState(true)
  useEffect(() => { dialog.current?.showModal() }, [])
  useEffect(() => {
    const controller = new AbortController()
    const params = new URLSearchParams({ channel: channel.channelId })
    if (request.id) params.set("deliveryId", request.id)
    if (request.profile) params.set("profileCode", request.profile)
    setLoading(true)
    setError(undefined)
    setResult(undefined)
    void read<PackageResult>("/api/packages?" + params, controller.signal).then(data => {
      if (!controller.signal.aborted) setResult(data)
    }).catch(error => {
      if (!controller.signal.aborted) setError(error instanceof Error ? error.message : "Журнал недоступен.")
    }).finally(() => { if (!controller.signal.aborted) setLoading(false) })
    return () => controller.abort()
  }, [channel.channelId, request])

  let content: ReactNode = null
  if (loading) content = <p role="status">Загрузка пакетов…</p>
  else if (error) content = <p role="alert" className="panel-notice">{error}</p>
  else if (result?.packages.length) content = <Table aria-label="Пакеты">
    <thead><tr><th>Пакет</th><th>Создан</th><th>Подготовлен</th><th>Ответ обработан</th><th>Ошибка</th></tr></thead>
    <tbody>{result.packages.map(packet => <tr key={packet.deliveryId}>
      <th scope="row"><Button variant="ghost" onClick={() => { setSearch(packet.deliveryId); setRequest({ id: packet.deliveryId, profile: "" }) }}>{packet.deliveryId}</Button></th>
      <td>{databaseTime(packet.created)}</td><td>{databaseTime(packet.launched)}</td><td>{databaseTime(packet.completed)}</td>
      <td>{packet.hasError ? <Badge tone="bad">Есть</Badge> : "—"}</td>
    </tr>)}</tbody></Table>
  else if (result) content = <p>Пакеты не найдены.</p>

  return <dialog ref={dialog} onClose={close} className="package-dialog" aria-labelledby="package-heading">
    <div className="dialog-heading"><div><h2 id="package-heading">Пакеты канала</h2><p>{channel.channelId}</p></div>
      <Button variant="ghost" aria-label="Закрыть" onClick={() => dialog.current?.close()}><X size={20} aria-hidden="true" /></Button></div>
    <div className="dialog-content">
      <form className="filter-bar" onSubmit={event => { event.preventDefault(); setRequest({ id: search.trim(), profile: "" }) }}>
        <Input aria-label="DeliveryID" placeholder="DeliveryID" value={search} onChange={event => setSearch(event.target.value)} inputMode="numeric" pattern="[0-9]+" />
        <Button type="submit" variant="default">Найти пакет</Button>
        <Button onClick={() => { setSearch(""); setRequest({ id: "", profile: "" }) }}>Последние пакеты</Button>
      </form>
      {content}
      {request.id && (result?.profiles.length ?? 0) > 1 && <label className="profile-picker">Профиль строк
        <select className="field" value={request.profile} onChange={event => setRequest({ id: request.id, profile: event.target.value })}>
          <option value="">Выберите профиль</option>{result?.profiles.map(profile => <option key={profile.code} value={profile.code}>{profile.name}</option>)}
        </select></label>}
      {result?.lines && <section className="package-lines"><h3>Строки пакета {request.id}</h3>
        {result.lines.error ? <p>{result.lines.error}</p> : result.lines.rows.length ? <Table aria-label="Строки пакета">
          <thead><tr><th>Событие</th><th>Строка</th><th>Документ или наряд</th><th>Ошибка</th></tr></thead>
          <tbody>{result.lines.rows.map((row,index) => <tr key={index}><td>{row.event ?? "—"}</td><td>{row.item ?? "—"}</td><td>{row.document ?? "—"}</td><td>{row.hasError ? "Есть" : "—"}</td></tr>)}</tbody>
        </Table> : <p>Строки не найдены.</p>}
        {result.lines.truncated && <p>Показана только часть строк пакета.</p>}
      </section>}
    </div>
  </dialog>
}

const navigation = [
  ["overview", "Мониторинг", Activity],
  ["channels", "Каналы", Network],
  ["coverage", "Полнота обмена", Database],
  ["work-order", "Проверка по наряду", Search],
  ["polls", "История опросов", HistoryIcon],
  ["incidents", "Инциденты", TriangleAlert],
  ["settings", "Каналы и правила", Settings2],
] as const

function currentPage(location: string) {
  const page = location.replace(/^#\/?/, "").split("?")[0]
  return navigation.find(([id]) => id === page)?.[0] ?? "overview"
}

function Overview({ monitor }: { monitor: ReturnType<typeof useMonitor> }) {
  const { snapshot, sqlError, routes, status, api } = monitor
  const channels = snapshot?.channels
  const metrics = [
    { label: "Каналы", value: channels?.length, href: "#/channels" },
    { label: "Каналы с ошибками", value: channels?.filter(channel => channel.packageErrors > 0 || channel.intakeErrors > 0).length, href: "#/channels?errors=1" },
    { label: "Маршруты с профилями", value: monitor.routeError ? null : routes.length, href: "#/coverage" },
  ]
  return <>
    <Infrastructure status={status} api={api} />
    <Card>
      <CardHeader><div><h2>Сводка обменов</h2>
        {snapshot && <p>Последний успешный опрос {new Date(snapshot.capturedAt).toLocaleString("ru-RU")}</p>}
      </div></CardHeader>
      {sqlError && <p className="panel-notice" role="status">{sqlError}{snapshot ? " Показан последний доступный срез." : ""}</p>}
      <dl className="catalog-metrics overview-metrics">
        {metrics.map(metric => <div key={metric.label}>
          <dt><a href={metric.href}>{metric.label}</a></dt><dd>{number(metric.value)}</dd>
        </div>)}
      </dl>
    </Card>
  </>
}

export function App() {
  const monitor = useMonitor()
  const [location, setLocation] = useState(() => window.location.hash)
  const page = currentPage(location)
  const main = useRef<HTMLElement>(null)
  const [channel, setChannel] = useState<Channel>()
  useEffect(() => {
    const update = () => { setChannel(undefined); setLocation(window.location.hash) }
    window.addEventListener("hashchange", update)
    return () => window.removeEventListener("hashchange", update)
  }, [])
  useEffect(() => {
    window.scrollTo(0, 0)
    main.current?.focus({ preventScroll: true })
  }, [location])
  const params = new URLSearchParams(location.split("?")[1])
  const routeCode = params.get("route")
  const generationChannel = params.get("generation")
  const title = navigation.find(([id]) => id === page)?.[1]
  return <div className="app-shell">
    <a className="skip-link" href="#main" onClick={event => { event.preventDefault(); main.current?.focus() }}>К содержанию</a>
    <aside className="sidebar">
      <a className="brand" href="#/overview"><span>AMS</span> AMSResolver</a>
      <nav aria-label="Навигация">
        {navigation.map(([id, label, Icon]) => <a key={id} href={"#/" + id} aria-current={page === id ? "page" : undefined}>
          <Icon size={18} aria-hidden="true" /> {label}
        </a>)}
      </nav>
    </aside>
    <main id="main" ref={main} tabIndex={-1}>
      {page === "work-order" ? <WorkOrderTrace /> :
        page === "coverage" && routeCode ? <RouteDiagnostics key={routeCode} code={routeCode} route={monitor.routes.find(route => route.code === routeCode)} /> :
        page === "channels" && generationChannel ? <Generation key={generationChannel} channel={generationChannel} /> :
        page === "polls" || page === "incidents" ? <History key={page} incidents={page === "incidents"} /> :
        page === "settings" ? <ChannelSettings routes={monitor.routes} channels={monitor.snapshot?.channels ?? []} error={monitor.routeError} /> : <>
          <h1>{page === "overview" ? "Мониторинг обменов" : title}</h1>
          {page === "overview" && <Overview monitor={monitor} />}
          {page === "channels" && <Channels key={location} snapshot={monitor.snapshot} error={monitor.sqlError} open={setChannel}
            initiallyOnlyErrors={new URLSearchParams(location.split("?")[1]).get("errors") === "1"} />}
          {page === "coverage" && <Coverage routes={monitor.routes} snapshot={monitor.snapshot} online={monitor.api===true && !monitor.sqlError} routeError={monitor.routeError} />}
        </>}
    </main>
    {page === "channels" && channel && <PackageDialog channel={channel} close={() => setChannel(undefined)} />}
  </div>
}