import { useEffect, useMemo, useState } from "react"
import { Check, CheckCircle2, Copy, Download, FileCode2, RefreshCw, RotateCcw } from "lucide-react"
import { formatDateTime, databaseTime, number, read, recentMonths, write, type AnalyticsOverview, type Channel } from "./api"
import { downloadCsv } from "./csv-export"
import { applyPeriod, parseDeliveryErrorsHash, type ErrorTab } from "./channel-logic"
import { channelTitle } from "./labels"
import { PackageBodyDialog } from "./package-body-dialog"
import { Badge, Button, Card, CardHeader, Select, Table } from "./ui"
import { usePersistedState } from "./use-persisted-state"

const GUID_RE = /[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}/g
const ZERO_GUID = "00000000-0000-0000-0000-000000000000"

function extractGuids(...texts: (string | null | undefined)[]): string[] {
  const seen = new Set<string>()
  for (const text of texts) {
    if (!text) continue
    for (const match of text.matchAll(GUID_RE)) {
      const value = match[0].toUpperCase()
      if (value !== ZERO_GUID) seen.add(value)
    }
  }
  return [...seen]
}

async function copyText(value: string) {
  try {
    await navigator.clipboard.writeText(value)
  } catch {
    const area = document.createElement("textarea")
    area.value = value
    area.style.position = "fixed"
    area.style.opacity = "0"
    document.body.appendChild(area)
    area.select()
    document.execCommand("copy")
    document.body.removeChild(area)
  }
}

function CopyGuidChips({ guids }: { guids: string[] }) {
  const [copied, setCopied] = useState<string | null>(null)
  if (!guids.length) return null
  return <div className="guid-chip-list">
    {guids.slice(0, 4).map(guid => {
      const isCopied = copied === guid
      return <button
        key={guid}
        type="button"
        className={isCopied ? "guid-copy-chip guid-copy-chip-done" : "guid-copy-chip"}
        title="Нажмите, чтобы скопировать GUID"
        onClick={() => {
          void copyText(guid)
          setCopied(guid)
          window.setTimeout(() => setCopied(prev => prev === guid ? null : prev), 1500)
        }}
      >
        {isCopied ? <Check size={12} aria-hidden="true" /> : <Copy size={12} aria-hidden="true" />}
        <span className="mono-code">{guid}</span>
        {isCopied && <span className="guid-copy-done-text">Скопировано</span>}
      </button>
    })}
    {guids.length > 4 && <span className="cell-note">и ещё {guids.length - 4} GUID</span>}
  </div>
}

type Cause = { source: string; itemId: string | null; reason: string; action: string; detail: string }
type ErrorPackage = {
  deliveryId: string; channelId: string; created: string; completed: string | null
  resolved: boolean; reason: string; action: string; detail: string; causes?: Cause[]; lineNotice?: string | null
  supersededByDeliveryId?: string | null; manuallyResolved?: boolean
}
type Evidence = { deliveryId: string; itemId: string; targetGuid: string | null; outcome: string; retryDeliveryId: string | null }
type Summary = { total?: number; capturedAt?: string; stale?: boolean; changed?: boolean }
function JournalSummary({ data }: { data: Summary }) {
  return <div className="table-foot" role="status">
    {data.total != null && <>Всего открыто · <strong>{number(data.total)}</strong> · </>}
    {data.capturedAt && <>На {formatDateTime(data.capturedAt)}</>}
    {data.stale && <Badge tone="warn">Данные устарели</Badge>}
    {data.changed && <Badge tone="warn">Состояние изменилось после опроса. Обновите срез.</Badge>}
  </div>
}
type ErrorPage = Summary & { packages: ErrorPackage[]; evidence: Evidence[]; nextBefore: string | null; evidenceError: string | null }
type WeAreGoItem = {
  id: string; channelId: string; senderSystem: string | null; receiverSystem: string | null
  created: string; reason: string; action: string; detail: string
  supersededByDeliveryId?: string | null; manuallyResolved?: boolean
}
type WeAreGoPage = Summary & { items: WeAreGoItem[]; nextBefore: string | null }
function parseHashParams() {
  return parseDeliveryErrorsHash(window.location.hash)
}

export function DeliveryErrors({ channels, onChanged, canEdit, sqlToday }: { channels: Channel[]; onChanged: () => void; canEdit?:boolean; sqlToday?:string }) {
  const months = useMemo(() => recentMonths(12), [])
  const initial = useMemo(() => parseHashParams(), [])
  const [tab, setTab] = usePersistedState<ErrorTab>("amsr.errors.tab", "grouped", initial.tab)
  const [month, setMonth] = usePersistedState<string>("amsr.errors.period", months[0].value, initial.period)
  const [grouped, setGrouped] = useState<Pick<AnalyticsOverview,"errorClusters"|"capturedAt">>()
  const [custom,setCustom] = useState(false)
  const [from,setFrom] = useState(month.split("/")[0].length === 10 ? month.split("/")[0] : sqlToday ?? "")
  const [to,setTo] = useState(month.split("/")[1] ?? sqlToday ?? "")
  function choosePeriod(value:string) {
    setCustom(value === "custom")
    if (value === "custom") return
    setMonth(value)
    setCursors([])
    setWeAreGoCursors([])
  }
  const periodControl = <span className="analytics-controls">
    <Select ariaLabel="Период" value={custom ? "custom" : month} onChange={choosePeriod}
      options={[
        {value:"24h",label:"Последние 24 часа"},
        ...(sqlToday ? [{value:sqlToday+"/"+sqlToday,label:"Сегодня (SQL)"}] : []),
        ...[7,14,30].map(n=>({value:n+"d",label:"Последние "+n+" дн."})),
        ...months, {value:"",label:"За всё время"},
        ...(month.includes("/") && month !== sqlToday+"/"+sqlToday ? [{value:month,label:month.replace("/"," — ")}] : []),
        {value:"custom",label:"Выбрать даты…"}
      ]}/>
    {custom && <>
      <input className="field" aria-label="С даты" type="date" value={from} onChange={e=>setFrom(e.target.value)}/>
      <input className="field" aria-label="По дату включительно" type="date" value={to} onChange={e=>setTo(e.target.value)}/>
      <Button disabled={!from || !to || from>to} onClick={()=>choosePeriod(from+"/"+to)}>Применить</Button>
      <Button variant="ghost" onClick={()=>setCustom(false)}>Отмена</Button>
      <small>До применения показана прежняя выборка.</small>
    </>}
  </span>
  const [groupedError, setGroupedError] = useState("")
  const [groupedBusy, setGroupedBusy] = useState(false)

  const [channel, select] = usePersistedState("amsr.errors.channel", "", initial.channel)
  const [cursors, setCursors] = usePersistedState<string[]>("amsr.errors.pages", [], null, true)
  const [page, setPage] = useState<ErrorPage>()
  const [error, setError] = useState("")

  const [weAreGoChannel, setWeAreGoChannel] = usePersistedState("amsr.errors.wearegoChannel", "", initial.channel)
  const [weAreGoCursors, setWeAreGoCursors] = usePersistedState<string[]>("amsr.errors.intakePages", [], null, true)
  const [weAreGoPage, setWeAreGoPage] = useState<WeAreGoPage>()
  const [weAreGoError, setWeAreGoError] = useState("")

  const [revision, refresh] = useState(0)
  const [inspectPacket, setInspectPacket] = useState<{ channel: string; deliveryId: string }>()
  const [hideResolved, setHideResolved] = usePersistedState("amsr.errors.hideResolved", true, initial.openOnly)
  const [resolvingKey, setResolvingKey] = useState<string | null>(null)
  const [resolveError, setResolveError] = useState("")
  const before = cursors.at(-1)
  const weAreGoBefore = weAreGoCursors.at(-1)

  async function toggleManualResolve(kind: "package" | "wearego", id: string, channelId: string, currentlyResolved: boolean) {
    const busyKey = `${kind}:${id}`
    setResolvingKey(busyKey)
    setResolveError("")
    try {
      if (currentlyResolved) {
        const resp = await fetch(`/api/delivery-errors/resolve/${kind}/${encodeURIComponent(id)}`, {
          method: "DELETE",
          headers: { "X-AMSResolver-Edit": "1" },
        })
        if (!resp.ok && resp.status !== 204 && resp.status !== 404) {
          throw new Error(`Не удалось вернуть ошибку в открытые (${resp.status}).`)
        }
      } else {
        await write("/api/delivery-errors/resolve", { kind, id, channelId }, {
          method: "POST",
          headers: { "X-AMSResolver-Edit": "1" },
        })
      }
      onChanged()
      refresh(n => n + 1)
    } catch (reason) {
      setResolveError(reason instanceof Error ? reason.message : "Не удалось обновить статус ошибки.")
    } finally {
      setResolvingKey(null)
    }
  }


  useEffect(() => {
    if (tab !== "grouped") return
    const controller = new AbortController()
    setGrouped(undefined)
    setGroupedBusy(true)
    setGroupedError("")
    const params = new URLSearchParams()
    applyPeriod(params, month)
    if (revision > 0) params.set("refresh", "true")
    read<AnalyticsOverview>("/api/analytics/error-clusters?" + params, controller.signal)
      .then(result => { if (!controller.signal.aborted) setGrouped(result) })
      .catch(reason => { if (!controller.signal.aborted) setGroupedError(reason instanceof Error ? reason.message : "Ошибки недоступны.") })
      .finally(() => { if (!controller.signal.aborted) setGroupedBusy(false) })
    return () => controller.abort()
  }, [tab, month, revision])

  useEffect(() => {
    if (tab !== "packages") return
    const controller = new AbortController()
    const params = new URLSearchParams()
    if (channel) params.set("channel", channel)
    if (before) params.set("before", before)
    applyPeriod(params, month)
    if (hideResolved) params.set("openOnly", "true")
    setPage(undefined)
    setError("")
    read<ErrorPage>("/api/delivery-errors?" + params, controller.signal)
      .then(result => { if (!controller.signal.aborted) setPage(result) })
      .catch(reason => { if (!controller.signal.aborted) setError(reason.message) })
    return () => controller.abort()
  }, [tab, channel, before, month, hideResolved, revision])

  useEffect(() => {
    if (tab !== "wearego") return
    const controller = new AbortController()
    const params = new URLSearchParams()
    if (weAreGoChannel) params.set("channel", weAreGoChannel)
    if (weAreGoBefore) params.set("before", weAreGoBefore)
    applyPeriod(params, month)
    if (hideResolved) params.set("openOnly", "true")
    setWeAreGoPage(undefined)
    setWeAreGoError("")
    read<WeAreGoPage>("/api/delivery-errors/wearego?" + params, controller.signal)
      .then(result => { if (!controller.signal.aborted) setWeAreGoPage(result) })
      .catch(reason => { if (!controller.signal.aborted) setWeAreGoError(reason.message) })
    return () => controller.abort()
  }, [tab, weAreGoChannel, weAreGoBefore, month, hideResolved, revision])

  return <>
    <div className="analytics-toolbar">
      <h1>Ошибки пакетов</h1>
      <div className="seg-tabs" role="tablist" aria-label="Режим просмотра ошибок">
        <button type="button" role="tab" aria-selected={tab === "grouped"}
          className={tab === "grouped" ? "seg-tab seg-tab-active" : "seg-tab"}
          onClick={() => setTab("grouped")}>
          По причинам
        </button>
        <button type="button" role="tab" aria-selected={tab === "packages"}
          className={tab === "packages" ? "seg-tab seg-tab-active" : "seg-tab"}
          onClick={() => setTab("packages")}>
          По пакетам
        </button>
        <button type="button" role="tab" aria-selected={tab === "wearego"}
          className={tab === "wearego" ? "seg-tab seg-tab-active" : "seg-tab"}
          onClick={() => setTab("wearego")}>
          Ошибки приёма
        </button>
      </div>
    </div>

    {tab === "grouped" && <Card>
      <CardHeader>
        <div>
          <h2>Повторяющиеся ошибки</h2>
          <p>До 25 причин по 500 последним ошибкам всех каналов. Здесь учитываются только отметки AMOS.</p>
        </div>
        <div className="analytics-controls">
          <span className="check-filter">Период
            {periodControl}
          </span>
          <Button disabled={groupedBusy} onClick={() => refresh(value => value + 1)}>
            <RefreshCw size={15} aria-hidden="true" /> {groupedBusy ? "Обновление…" : "Обновить"}
          </Button>
        </div>
      </CardHeader>
      {grouped?.capturedAt && <p className="table-foot">На {formatDateTime(grouped.capturedAt)}</p>}
      {groupedError && <p className="panel-notice" role="alert">{groupedError}</p>}
      <Table aria-label="Повторяющиеся ошибки" className="delivery-errors-table stacked">
        <thead>
          <tr>
            <th>Причина и действия</th>
            <th className="numeric">Не решено</th>
            <th className="numeric">Всего</th>
            <th>Каналы</th>
            <th>Последний случай</th>
          </tr>
        </thead>
        <tbody>
          {grouped?.errorClusters.length ? grouped.errorClusters.map(cluster => <tr key={cluster.reason + cluster.signature}>
            <td data-label="Причина и действия">
              <strong>{cluster.reason}</strong>
              <small className="cell-note">{cluster.action}</small>
              <CopyGuidChips guids={extractGuids(cluster.action, cluster.sampleDetail)} />
              <div className="analytics-controls" style={{ marginTop: 6 }}>
                <Button variant="ghost" onClick={() => setInspectPacket({ channel: cluster.sampleChannelId, deliveryId: cluster.sampleDeliveryId })}>
                  <FileCode2 size={14} aria-hidden="true" /> Открыть JSON (№ {cluster.sampleDeliveryId})
                </Button>
              </div>
              {cluster.sampleDetail && <details>
                <summary>Технические подробности</summary>
                <small className="cell-note mono-code tech-detail">{cluster.sampleDetail}</small>
              </details>}
            </td>
            <td className="numeric" data-label="Не решено">{cluster.unresolvedCount > 0 ? <Badge tone="bad">{number(cluster.unresolvedCount)}</Badge> : "0"}</td>
            <td className="numeric" data-label="Всего">{number(cluster.count)}</td>
            <td data-label="Каналы">{cluster.channels.map(channelTitle).join(", ")}</td>
            <td data-label="Последний случай">{databaseTime(cluster.lastSeen)}<small className="cell-note">с {databaseTime(cluster.firstSeen)}</small></td>
          </tr>) : <tr><td className="empty" colSpan={5}>{groupedError ? "Данные недоступны." : !grouped ? "Загрузка…" : "Повторяющихся ошибок за выбранный период нет."}</td></tr>}
        </tbody>
      </Table>
    </Card>}

    {tab === "packages" && <Card>
      <CardHeader>
        <div>
          <h2>Журнал ошибок по пакетам</h2>
          <p>Период по времени SQL Server. Открытые ошибки относятся к каналам последнего среза. История включает все записи источника.</p>
        </div>
        <div className="analytics-controls">
          <Button
            variant="ghost"
            disabled={!page?.packages.length}
            onClick={() => {
              const list = hideResolved
                ? (page?.packages ?? []).filter(p => !p.resolved && !p.supersededByDeliveryId && !p.manuallyResolved)
                : (page?.packages ?? [])
              downloadCsv(
                `amsresolver-package-errors-${month || "all"}.csv`,
                ["Канал", "Код канала", "Пакет", "Создан", "Причина", "Что делать", "Состояние", "Детали"],
                list.map(p => [
                  channelTitle(p.channelId),
                  p.channelId,
                  p.deliveryId,
                  databaseTime(p.created),
                  p.reason,
                  p.action,
                  p.supersededByDeliveryId ? `Повтор № ${p.supersededByDeliveryId}` : p.manuallyResolved ? "Закрыто оператором" : p.resolved ? "Разрешена" : "Открыта",
                  p.detail,
                ]),
              )
            }}
          >
            <Download size={15} aria-hidden="true" /> CSV
          </Button>
          <Button onClick={() => refresh(value => value + 1)}><RefreshCw size={15} aria-hidden="true" /> Обновить</Button>
        </div>
      </CardHeader>
      <div className="filter-bar">
        <span className="check-filter">Период
          {periodControl}
        </span>
        <span className="check-filter">Канал
          <Select
            ariaLabel="Канал"
            value={channel}
            onChange={val => { select(val); setCursors([]) }}
            options={[{ value: "", label: "Все каналы" }, ...channels.map(item => ({ value: item.channelId, label: channelTitle(item.channelId) }))]}
          />
        </span>
        <label className="check-filter">
          <input type="checkbox" checked={hideResolved} onChange={e => { setHideResolved(e.target.checked); setCursors([]); setWeAreGoCursors([]) }} />
          Скрыть решённые
        </label>
      </div>
      {error && <p className="panel-notice" role="alert">{error}</p>}
      {resolveError && <p className="panel-notice" role="alert">{resolveError}</p>}
      {!page && !error && <p className="table-foot" role="status">Загружаем журнал…</p>}
      {page && <JournalSummary data={page} />}
      {page?.evidenceError && <p className="panel-notice" role="status">{page.evidenceError}</p>}
      {page && (() => {
        const hasRetry = (id: string) => {
          const rows = page.evidence.filter(item => item.deliveryId === id)
          return rows.length > 0 && rows.every(item => item.retryDeliveryId != null)
        }
        const visiblePackages = hideResolved
          ? page.packages.filter(p => !p.resolved && !p.supersededByDeliveryId && !p.manuallyResolved)
          : page.packages
        return visiblePackages.length ? <Table aria-label="Журнал ошибок пакетов" className="delivery-errors-table stacked">
        <thead><tr><th>Канал</th><th>Пакет</th><th>Причина</th><th>Что делать</th><th>Состояние</th></tr></thead>
        <tbody>{visiblePackages.map(packet => {
          const findings = page.evidence.filter(item => item.deliveryId === packet.deliveryId)
          const absent = findings.some(item => item.outcome === "Запись отсутствует в AMOS")
          const retried = hasRetry(packet.deliveryId)
          const title = channelTitle(packet.channelId)
          const isAutoFixed = Boolean(packet.supersededByDeliveryId)
          const isResolved = packet.resolved || isAutoFixed || Boolean(packet.manuallyResolved)
          const busy = resolvingKey === `package:${packet.deliveryId}`
          return <tr key={packet.deliveryId}>
            <td data-label="Канал">
              <strong>{title}</strong>
              {title !== packet.channelId && <small className="cell-note mono-code tech-detail">{packet.channelId}</small>}
            </td>
            <th scope="row" data-label="Пакет">
              <Button variant="ghost" onClick={() => setInspectPacket({ channel: packet.channelId, deliveryId: packet.deliveryId })}>
                <FileCode2 size={14} aria-hidden="true" /> № {packet.deliveryId}
              </Button>
              <small className="cell-note">{databaseTime(packet.created)}</small>
            </th>
            <td data-label="Причина">
              <strong>{packet.reason}</strong>
              <CopyGuidChips guids={extractGuids(packet.action, packet.detail, ...(packet.causes?.map(c => c.detail) ?? []))} />
              {packet.lineNotice && <small className="cell-note">{packet.lineNotice}</small>}
              {packet.causes?.length ? <details className="cell-note">
                <summary>Технические подробности</summary>
                <ul>
                  {packet.causes.map((cause, index) => <li key={index}>
                    <strong>{cause.reason}</strong> · {cause.source}{cause.itemId ? " · строка " + cause.itemId : ""}
                    <div className="mono-code tech-detail">{cause.detail}</div>
                    <CopyGuidChips guids={extractGuids(cause.detail)} />
                    <div>{cause.action}</div>
                  </li>)}
                </ul>
              </details> : packet.detail && <small className="cell-note mono-code tech-detail">{packet.detail}</small>}
            </td>
            <td data-label="Что делать">{absent ? "Проверить, почему движение отсутствует в AMOS, и восстановить его штатным обменом."
              : retried ? "Сверить повторный пакет перед закрытием старой ошибки." : packet.action}</td>
            <td data-label="Состояние">
              {packet.supersededByDeliveryId ? (
                <div>
                  <Badge tone="good">Найден последующий пакет</Badge>
                  <div className="cell-note">
                    <button
                      type="button"
                      className="row-link"
                      onClick={() => setInspectPacket({ channel: packet.channelId, deliveryId: packet.supersededByDeliveryId! })}
                    >
                      Новый пакет № {packet.supersededByDeliveryId}
                    </button>
                  </div>
                </div>
              ) : packet.manuallyResolved ? (
                <div>
                  <Badge>Закрыто оператором</Badge>
                  <div style={{ marginTop: 4 }}>
                    {canEdit && <Button variant="ghost" disabled={busy} onClick={() => void toggleManualResolve("package", packet.deliveryId, packet.channelId, true)}>
                      <RotateCcw size={13} aria-hidden="true" /> Вернуть
                    </Button>}
                  </div>
                </div>
              ) : (
                <div>
                  <Badge tone={packet.resolved ? "neutral" : "warn"}>{packet.resolved ? "Ошибка разрешена" : "Ошибка открыта"}</Badge>
                  {!isResolved && <div style={{ marginTop: 4 }}>
                    {canEdit && <Button variant="ghost" disabled={busy} onClick={() => void toggleManualResolve("package", packet.deliveryId, packet.channelId, false)}>
                      <CheckCircle2 size={14} aria-hidden="true" /> Отметить решённой
                    </Button>}
                  </div>}
                </div>
              )}
              {findings.length ? findings.map(item => <div className="cell-note" key={item.itemId}>
                <Badge tone={item.retryDeliveryId ? "good" : "warn"}>{item.outcome}</Badge>
                {item.retryDeliveryId && <small className="cell-note">Новый пакет {item.retryDeliveryId}</small>}
              </div>) : null}
            </td>
          </tr>
        })}</tbody>
      </Table> : <p className="table-foot">{page.packages.length ? "Все ошибки на этой странице отмечены как решённые." : "За выбранный период ошибок нет."}</p>
      })()}
      {page && (before || page.nextBefore) && <div className="filter-bar">
        <Button disabled={!before} onClick={() => setCursors(values => values.slice(0, -1))}>Назад</Button>
        <Button disabled={!page.nextBefore} onClick={() => {
          if (page.nextBefore) setCursors(values => [...values, page.nextBefore!])
        }}>Далее</Button>
      </div>}
    </Card>}

    {tab === "wearego" && <Card>
      <CardHeader>
        <div>
          <h2>Ошибки приёма</h2>
          <p>Сбои на этапе сборки или первичного приёма данных, когда пакет ещё не был создан.</p>
        </div>
        <div className="analytics-controls">
          <Button
            variant="ghost"
            disabled={!weAreGoPage?.items.length}
            onClick={() => {
              const list = hideResolved
                ? (weAreGoPage?.items ?? []).filter(i => !i.manuallyResolved)
                : (weAreGoPage?.items ?? [])
              downloadCsv(
                `amsresolver-intake-errors-${month || "all"}.csv`,
                ["Канал", "Код канала", "Запись", "Создано", "Системы", "Причина", "Что делать", "Состояние", "Детали"],
                list.map(i => [
                  channelTitle(i.channelId),
                  i.channelId,
                  i.id,
                  databaseTime(i.created),
                  i.senderSystem || i.receiverSystem ? `${i.senderSystem ?? "—"} → ${i.receiverSystem ?? "—"}` : "—",
                  i.reason,
                  i.action,
                  i.manuallyResolved ? "Закрыто оператором" : "Открыта",
                  i.detail,
                ]),
              )
            }}
          >
            <Download size={15} aria-hidden="true" /> CSV
          </Button>
          <Button onClick={() => refresh(value => value + 1)}><RefreshCw size={15} aria-hidden="true" /> Обновить</Button>
        </div>
      </CardHeader>
      <div className="filter-bar">
        <span className="check-filter">Период
          {periodControl}
        </span>
        <span className="check-filter">Канал
          <Select
            ariaLabel="Канал"
            value={weAreGoChannel}
            onChange={val => { setWeAreGoChannel(val); setWeAreGoCursors([]) }}
            options={[{ value: "", label: "Все каналы" }, ...channels.map(item => ({ value: item.channelId, label: channelTitle(item.channelId) }))]}
          />
        </span>
        <label className="check-filter">
          <input type="checkbox" checked={hideResolved} onChange={e => { setHideResolved(e.target.checked); setCursors([]); setWeAreGoCursors([]) }} />
          Скрыть решённые
        </label>
      </div>
      {weAreGoError && <p className="panel-notice" role="alert">{weAreGoError}</p>}
      {resolveError && <p className="panel-notice" role="alert">{resolveError}</p>}
      {!weAreGoPage && !weAreGoError && <p className="table-foot" role="status">Загружаем журнал ошибок приёма…</p>}
      {weAreGoPage && <JournalSummary data={weAreGoPage} />}
      {weAreGoPage && (() => {
        const visibleItems = hideResolved
          ? weAreGoPage.items.filter(i => !i.manuallyResolved)
          : weAreGoPage.items
        return visibleItems.length ? <Table aria-label="Ошибки приёма" className="delivery-errors-table stacked">
        <thead>
          <tr>
            <th>Канал</th>
            <th>Запись</th>
            <th>Системы</th>
            <th>Причина</th>
            <th>Что делать</th>
            <th>Состояние</th>
          </tr>
        </thead>
        <tbody>
          {visibleItems.map(item => {
            const title = channelTitle(item.channelId)
            const busy = resolvingKey === `wearego:${item.id}`
            return <tr key={item.id}>
              <th scope="row" data-label="Канал">
                {title}
                {title !== item.channelId && <small className="cell-note mono-code tech-detail">{item.channelId}</small>}
              </th>
              <td data-label="Запись">
                <span className="mono-code">{item.id}</span>
                <small className="cell-note">{databaseTime(item.created)}</small>
              </td>
              <td data-label="Системы">{item.senderSystem || item.receiverSystem ? `${item.senderSystem ?? "—"} → ${item.receiverSystem ?? "—"}` : "—"}</td>
              <td data-label="Причина">
                <strong>{item.reason}</strong>
                <CopyGuidChips guids={extractGuids(item.action, item.detail)} />
                {item.detail && <details className="cell-note">
                  <summary>Технические подробности</summary>
                  <div className="mono-code tech-detail">{item.detail}</div>
                </details>}
              </td>
              <td data-label="Что делать">{item.action}</td>
              <td data-label="Состояние">
                {item.supersededByDeliveryId && <div className="cell-note">
                  <button type="button" className="row-link"
                    onClick={() => setInspectPacket({ channel: item.channelId, deliveryId: item.supersededByDeliveryId! })}>
                    Последующее завершение канала № {item.supersededByDeliveryId}
                  </button>
                  <small>Приём этой записи требует отдельной проверки.</small>
                </div>}
                {item.manuallyResolved ? (
                  <div>
                    <Badge>Закрыто оператором</Badge>
                    <div style={{ marginTop: 4 }}>
                      {canEdit && <Button variant="ghost" disabled={busy} onClick={() => void toggleManualResolve("wearego", item.id, item.channelId, true)}>
                        <RotateCcw size={13} aria-hidden="true" /> Вернуть
                      </Button>}
                    </div>
                  </div>
                ) : (
                  <div>
                    <Badge tone="warn">Открыта</Badge>
                    <div style={{ marginTop: 4 }}>
                      {canEdit && <Button variant="ghost" disabled={busy} onClick={() => void toggleManualResolve("wearego", item.id, item.channelId, false)}>
                        <CheckCircle2 size={14} aria-hidden="true" /> Отметить решённой
                      </Button>}
                    </div>
                  </div>
                )}
              </td>
            </tr>
          })}
        </tbody>
      </Table> : <p className="table-foot">{weAreGoPage.items.length ? "Все ошибки на этой странице отмечены как решённые." : "Ошибок каналов за выбранный период не найдено."}</p>
      })()}
      {weAreGoPage && (weAreGoBefore || weAreGoPage.nextBefore) && <div className="filter-bar">
        <Button disabled={!weAreGoBefore} onClick={() => setWeAreGoCursors(values => values.slice(0, -1))}>Назад</Button>
        <Button disabled={!weAreGoPage.nextBefore} onClick={() => {
          if (weAreGoPage.nextBefore) setWeAreGoCursors(values => [...values, weAreGoPage.nextBefore!])
        }}>Далее</Button>
      </div>}
    </Card>}

    {inspectPacket && <PackageBodyDialog
      channel={inspectPacket.channel}
      deliveryId={inspectPacket.deliveryId}
      close={() => setInspectPacket(undefined)}
    />}
  </>
}
