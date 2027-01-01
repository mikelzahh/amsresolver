import { useMemo } from "react"
import { AlertTriangle, ArrowDown, ArrowUp, ArrowUpDown, Download, PackageSearch, Play, Search } from "lucide-react"
import { Badge, Button, Card, CardHeader, Input, Select, Table, type Tone } from "./ui"
import { databaseTime, number, type Channel, type Snapshot } from "./api"
import { downloadCsv } from "./csv-export"
import {
  deliveryErrorsHref,
  evaluateHealth,
  needsAttention,
  periodMetrics,
  type MonitorPeriod,
} from "./channel-logic"
import { channelCode, channelMatchesSearch, channelShortTitle, channelTitle } from "./labels"
import { usePersistedState, usePreference } from "./use-persisted-state"

export type { MonitorPeriod }
type SortKey = "severity" | "code" | "title" | "packages" | "packageErrors" | "intakeErrors" | "lastPackageAt"
type SortDir = "asc" | "desc"

function configState(channel: Channel): [Tone, string] {
  if (channel.configurationConflict) return ["warn", "Конфликт"]
  if (channel.isDisabled === true) return ["neutral", "Выключен"]
  if (channel.inCatalog || channel.hasFilter) return ["good", "Включён"]
  return ["neutral", "Неизвестно"]
}

const directions = { incoming: "Входящий", outgoing: "Исходящий" }
const directionOptions = [
  { value: "", label: "Все направления" },
  { value: "incoming", label: "Входящие" },
  { value: "outgoing", label: "Исходящие" },
  { value: "unknown", label: "Не определено" },
]
const stateOptions = [
  { value: "", label: "Все каналы" },
  { value: "errors", label: "С ошибками" },
  { value: "attention", label: "Требуют внимания" },
  { value: "ok", label: "В норме" },
  { value: "enabled", label: "Включённые" },
  { value: "conflict", label: "Конфликт настроек" },
  { value: "disabled", label: "Выключенные" },
  { value: "empty", label: "Без пакетов" },
]
const periodOptions: { value: MonitorPeriod; label: string }[] = [
  { value: "30d", label: "За последние 30 дней" },
  { value: "month", label: "За текущий месяц" },
  { value: "24h", label: "За последние 24 часа" },
  { value: "all", label: "За всё время" },
]

export function Channels({ snapshot, error, isStale, open }: {
  snapshot: Snapshot | null
  error: string | null
  isStale?: boolean
  open: (channel: Channel) => void
}) {
  const [search, setSearch] = usePersistedState("amsr.channels.search", "")
  const [direction, setDirection] = usePersistedState("amsr.channels.direction", "")
  const [stateFilter, setStateFilter] = usePersistedState("amsr.channels.state", "")
  const [period, setPeriod] = usePersistedState<MonitorPeriod>("amsr.channels.period.v2", "30d")
  const [sortKey, setSortKey] = usePersistedState<SortKey>("amsr.channels.sortKey", "severity")
  const [sortDir, setSortDir] = usePersistedState<SortDir>("amsr.channels.sortDir", "desc")

  const [expanded, setExpanded] = usePreference("amsr.attention.expanded", false)
  const [compact, setCompact] = usePreference("amsr.channels.compact", true)
  const channels = snapshot?.channels ?? []

  const enriched = useMemo(() => channels.map(channel => {
    const metrics = periodMetrics(channel, period)
    const health = evaluateHealth(channel, isStale)
    const code = channelCode(channel.channelId) || channel.channelId
    const shortTitle = channelShortTitle(channel.channelId)
    return { channel, metrics, health, code, shortTitle }
  }), [channels, period, isStale])

  const attentionList = useMemo(() =>
    enriched
      .filter(item => needsAttention(item.health))
      .sort((a, b) =>
        (b.health.severity - a.health.severity)
        || ((b.metrics.packageErrors + b.metrics.intakeErrors) - (a.metrics.packageErrors + a.metrics.intakeErrors))
        || a.code.localeCompare(b.code, "ru")
      ),
  [enriched])

  const filtered = useMemo(() => {
    const list = enriched.filter(({ channel, metrics, health }) => {
      if (!channelMatchesSearch(channel.channelId, search)) return false
      if (direction && (channel.direction ?? "unknown") !== direction) return false
      if (stateFilter === "enabled") return !channel.configurationConflict && channel.isDisabled !== true && (channel.inCatalog || channel.hasFilter)
      if (stateFilter === "errors") return metrics.packageErrors > 0 || metrics.intakeErrors > 0
      if (stateFilter === "attention") return needsAttention(health)
      if (stateFilter === "ok") return health.status === "ok"
      if (stateFilter === "conflict") return channel.configurationConflict
      if (stateFilter === "disabled") return channel.isDisabled === true
      if (stateFilter === "empty") return metrics.packages === 0
      return true
    })

    const factor = sortDir === "asc" ? 1 : -1
    return [...list].sort((a, b) => {
      let cmp = 0
      switch (sortKey) {
        case "severity":
          cmp = a.health.severity - b.health.severity
          if (cmp === 0) cmp = (a.metrics.packageErrors + a.metrics.intakeErrors) - (b.metrics.packageErrors + b.metrics.intakeErrors)
          if (cmp === 0) return a.code.localeCompare(b.code, "ru")
          break
        case "code":
          cmp = a.code.localeCompare(b.code, "ru", { numeric: true })
          break
        case "title":
          cmp = a.shortTitle.localeCompare(b.shortTitle, "ru")
          break
        case "packages":
          cmp = a.metrics.packages - b.metrics.packages
          break
        case "packageErrors":
          cmp = a.metrics.packageErrors - b.metrics.packageErrors
          break
        case "intakeErrors":
          cmp = a.metrics.intakeErrors - b.metrics.intakeErrors
          break
        case "lastPackageAt":
          cmp = (a.channel.lastPackageAt ?? "").localeCompare(b.channel.lastPackageAt ?? "")
          break
      }
      if (cmp !== 0) return cmp * factor
      return a.code.localeCompare(b.code, "ru", { numeric: true })
    })
  }, [enriched, search, direction, stateFilter, sortKey, sortDir])

  function showAll(filter: string) {
    setSearch("")
    setDirection("")
    setStateFilter(filter)
  }

  function toggleSort(key: SortKey) {
    if (sortKey === key) {
      setSortDir(prev => prev === "asc" ? "desc" : "asc")
    } else {
      setSortKey(key)
      setSortDir(key === "code" || key === "title" ? "asc" : "desc")
    }
  }

  function sortIcon(key: SortKey) {
    if (sortKey !== key) return <ArrowUpDown size={12} className="sort-icon-idle" aria-hidden="true" />
    return sortDir === "asc" ? <ArrowUp size={12} aria-hidden="true" /> : <ArrowDown size={12} aria-hidden="true" />
  }

  const totalPackages = snapshot ? enriched.reduce((sum, item) => sum + item.metrics.packages, 0) : null
  const totalPackageErrors = snapshot ? enriched.reduce((sum, item) => sum + item.metrics.packageErrors, 0) : null
  const totalIntakeErrors = snapshot ? enriched.reduce((sum, item) => sum + item.metrics.intakeErrors, 0) : null
  const okCount = snapshot && !isStale ? enriched.filter(item => item.health.status === "ok").length : null
  const errorChannelsCount = snapshot ? enriched.filter(item => item.metrics.packageErrors > 0 || item.metrics.intakeErrors > 0).length : null
  const failures = attentionList.filter(item => item.health.status === "error").length
  const warnings = attentionList.length - failures
  const periodLabel = periodOptions.find(p => p.value === period)?.label ?? ""

  function exportChannelsCsv() {
    const stamp = (snapshot?.sqlNow ?? snapshot?.capturedAt ?? new Date().toISOString()).slice(0, 10)
    downloadCsv(
      `amsresolver-channels-${period}-${stamp}.csv`,
      ["Код", "Канал", "Наименование", "Направление", "Настройка", "Работа обмена", "Пакеты", "Ош. пакетов", "Ош. приёма", "Последний пакет"],
      filtered.map(({ channel, metrics, health, code, shortTitle }) => {
        const [, cfgLabel] = configState(channel)
        return [
          code,
          channel.channelId,
          shortTitle,
          channel.direction ? directions[channel.direction] : "Не определено",
          cfgLabel,
          health.label,
          metrics.packages,
          metrics.packageErrors,
          metrics.intakeErrors,
          databaseTime(channel.lastPackageAt),
        ]
      }),
    )
  }

  return <>
    {attentionList.length > 0 && <Card className={failures ? "attention-card" : "attention-card warning-only"} aria-label="Каналы, требующие внимания">
      <div className="attention-header">
        <div className="attention-title">
          <AlertTriangle size={16} aria-hidden="true" />
          <h2>Требуют внимания ({number(attentionList.length)})</h2>
          <span className="attention-period">За последние 30 дн. · С ошибками · {failures}　Предупреждения · {warnings}</span>
        </div>
        <div className="analytics-controls">
        <Button variant="ghost" aria-expanded={expanded} onClick={() => setExpanded(!expanded)}>{expanded ? "Свернуть" : "Список каналов"}</Button>
        {(stateFilter !== "attention" || search || direction) && <Button variant="ghost" onClick={() => showAll("attention")}>Показать в таблице</Button>}
      </div>
      </div>
      {expanded && <div className="attention-list">
        {attentionList.map(({ channel, health, code, shortTitle }) => {
          const recentPkgErr = channel.recentPackageErrors ?? channel.monthPackageErrors ?? 0
          const targetTab = recentPkgErr > 0 ? "packages" : "wearego"
          return <div className="attention-row" key={channel.channelId}>
            <div className="attention-row-main">
              <span className="mono-code attention-code">{code}</span>
              <strong className="attention-name" title={channel.channelId}>{shortTitle}</strong>
              <Badge tone={health.tone}>{health.label}</Badge>
            </div>
            <div className="attention-row-stats">
              {health.status === "error" ?
                <a className="ghost-link-button" href={deliveryErrorsHref(targetTab, "30d", channel.channelId)}>Разобрать</a> :
                <Button variant="ghost" onClick={() => open(channel)}>Подробнее</Button>}
            </div>
          </div>
        })}
      </div>}
    </Card>}

    <Card id="channels" className={compact ? "compact" : "standard"}>
      <CardHeader>
        <div>
          <h2>Каналы обмена</h2>
          <p>Открытые ошибки и пакеты {periodLabel.toLowerCase()} · состояние по последнему опросу{isStale ? " · данные могут быть неактуальны" : ""}.</p>
        </div>
        <div className="analytics-controls">
          <span className="check-filter">Период
            <Select
              ariaLabel="Период показателей"
              value={period}
              onChange={val => setPeriod(val as MonitorPeriod)}
              options={periodOptions}
            />
          </span>
          <Button variant="ghost" disabled={!filtered.length} onClick={exportChannelsCsv}>
            <Download size={15} aria-hidden="true" /> CSV
          </Button>
        </div>
      </CardHeader>
      {snapshot?.channels.some(c => c.retryCheckIncomplete) && <p className="panel-notice" role="status">Не все повторы удалось проверить. Открытых ошибок может быть больше фактического числа.</p>}
      {!!snapshot?.unmappedIntakeErrors && <p className="panel-notice">За всю историю без привязки к каналу · {number(snapshot.unmappedIntakeErrors)}. Они исключены из сводки. <a href="#/delivery-errors?tab=wearego&month=all&openOnly=0">Смотреть историю</a></p>}
      {error && <p className="panel-notice" role="status">{error}{snapshot ? " Показан последний доступный срез." : ""}</p>}
      <dl className="catalog-metrics overview-metrics overview-metrics-5">
        <div>
          <dt><button type="button" className="metric-filter-btn" onClick={() => showAll("")}>Каналы</button></dt>
          <dd>{number(snapshot ? channels.length : null)}</dd>
        </div>
        <div>
          <dt><button type="button" className="metric-filter-btn" onClick={() => showAll("ok")}>В норме</button></dt>
          <dd className="metric-good">{number(okCount)}</dd>
        </div>
        <div>
          <dt><button type="button" className="metric-filter-btn" onClick={() => showAll("errors")}>С ошибками</button></dt>
          <dd className={errorChannelsCount ? "metric-bad" : undefined}>{number(errorChannelsCount)}</dd>
        </div>
        <div>
          <dt><a href={deliveryErrorsHref("packages", period)}>Ошибки пакетов</a></dt>
          <dd className={totalPackageErrors ? "metric-bad" : undefined}>{number(totalPackageErrors)}</dd>
        </div>
        <div>
          <dt><a href={deliveryErrorsHref("wearego", period)}>Ошибки приёма</a></dt>
          <dd className={totalIntakeErrors ? "metric-bad" : undefined}>{number(totalIntakeErrors)}</dd>
        </div>
      </dl>
      <div className="filter-bar">
        <div className="search-field">
          <Search size={16} aria-hidden="true" />
          <Input value={search} onChange={event => setSearch(event.target.value)} aria-label="Поиск канала" placeholder="Название или код канала" />
        </div>
        <Select ariaLabel="Направление" value={direction} onChange={setDirection} options={directionOptions} />
        <Select ariaLabel="Состояние канала" value={stateFilter} onChange={setStateFilter} options={stateOptions} />
        <Button variant="ghost" aria-pressed={compact} onClick={() => setCompact(!compact)}>{compact ? "Свободнее" : "Компактнее"}</Button>
        {(sortKey !== "severity" || sortDir !== "desc") && <Button variant="ghost" onClick={() => {setSortKey("severity");setSortDir("desc")}}>Сбросить сортировку</Button>}
        <span className="result-count" role="status">{number(filtered.length)} из {number(channels.length)}</span>
        {(search || direction || stateFilter) && (
          <Button variant="ghost" onClick={() => { setSearch(""); setDirection(""); setStateFilter("") }}>Сбросить</Button>
        )}
      </div>
      <Table aria-label="Каталог каналов" className="data-table-compact channels-table">
        <thead>
          <tr>
            <th className="col-code" aria-sort={sortKey === "code" ? sortDir === "asc" ? "ascending" : "descending" : undefined}>
              <button type="button" className="sort-btn" onClick={() => toggleSort("code")}>Код {sortIcon("code")}</button>
            </th>
            <th aria-sort={sortKey === "title" ? sortDir === "asc" ? "ascending" : "descending" : undefined}>
              <button type="button" className="sort-btn" onClick={() => toggleSort("title")}>Наименование {sortIcon("title")}</button>
            </th>
            <th className="col-hide-lg">Направление</th>
            <th className="col-hide-md">Настройка</th>
            <th aria-sort={sortKey === "severity" ? sortDir === "asc" ? "ascending" : "descending" : undefined}>
              <button type="button" className="sort-btn" onClick={() => toggleSort("severity")}>Работа обмена {sortIcon("severity")}</button>
            </th>
            <th className="numeric col-hide-sm" aria-sort={sortKey === "packages" ? sortDir === "asc" ? "ascending" : "descending" : undefined}>
              <button type="button" className="sort-btn sort-btn-right" onClick={() => toggleSort("packages")}>Пакеты {sortIcon("packages")}</button>
            </th>
            <th className="numeric" aria-sort={sortKey === "packageErrors" ? sortDir === "asc" ? "ascending" : "descending" : undefined}>
              <button type="button" className="sort-btn sort-btn-right" onClick={() => toggleSort("packageErrors")}>Ош. пакетов {sortIcon("packageErrors")}</button>
            </th>
            <th className="numeric" aria-sort={sortKey === "intakeErrors" ? sortDir === "asc" ? "ascending" : "descending" : undefined}>
              <button type="button" className="sort-btn sort-btn-right" onClick={() => toggleSort("intakeErrors")}>Ош. приёма {sortIcon("intakeErrors")}</button>
            </th>
            <th className="col-hide-md" aria-sort={sortKey === "lastPackageAt" ? sortDir === "asc" ? "ascending" : "descending" : undefined}>
              <button type="button" className="sort-btn" onClick={() => toggleSort("lastPackageAt")}>Последний пакет {sortIcon("lastPackageAt")}</button>
            </th>
            <th aria-label="Действия" />
          </tr>
        </thead>
        <tbody>
          {filtered.length ? filtered.map(({ channel, metrics, health, code, shortTitle }) => {
            const [cfgTone, cfgLabel] = configState(channel)
            const fullTitle = channelTitle(channel.channelId)
            return <tr key={channel.channelId} className={health.status === "error" ? "row-has-error" : undefined}>
              <td className="mono-code col-code" title={channel.channelId}>{code}</td>
              <th scope="row" className="channel-col" title={channel.channelId}>
                <button className="row-link" type="button" onClick={() => open(channel)}>{shortTitle}</button>
              </th>
              <td className="col-hide-lg">{channel.direction ? directions[channel.direction] : "Не определено"}</td>
              <td className="col-hide-md"><Badge tone={cfgTone} className="cfg-badge">{cfgLabel}</Badge></td>
              <td><Badge tone={health.tone} className="health-badge">{health.label}</Badge></td>
              <td className="numeric col-hide-sm">{number(metrics.packages)}</td>
              <td className="numeric">
                {metrics.packageErrors > 0 ? (
                  <a
                    className="error-count-pill"
                    href={deliveryErrorsHref("packages", period, channel.channelId)}
                    title={`Открыть ошибки пакетов канала ${fullTitle}`}
                  >
                    {number(metrics.packageErrors)}
                  </a>
                ) : <span className="muted-zero">0</span>}
              </td>
              <td className="numeric">
                {metrics.intakeErrors > 0 ? (
                  <a
                    className="error-count-pill"
                    href={deliveryErrorsHref("wearego", period, channel.channelId)}
                    title={`Открыть ошибки приёма канала ${fullTitle}`}
                  >
                    {number(metrics.intakeErrors)}
                  </a>
                ) : <span className="muted-zero">0</span>}
              </td>
              <td className="date-compact col-hide-md" title="Время SQL Server">{databaseTime(channel.lastPackageAt)}</td>
              <td>
                <div className="action-cell">
                  <Button variant="ghost" aria-label={"Пакеты " + fullTitle} onClick={() => open(channel)}>
                    <PackageSearch size={15} aria-hidden="true" /> Пакеты
                  </Button>
                  {channel.direction === "outgoing" && <a className="ghost-link-button generation-link" href={"#/channels?generation=" + encodeURIComponent(channel.channelId)}>
                    <Play size={14} aria-hidden="true" /> Генерация
                  </a>}
                </div>
              </td>
            </tr>
          }) : <tr><td className="empty" colSpan={10}>{snapshot ? "Каналы не найдены." : error ?? "Ожидается первый опрос."}</td></tr>}
        </tbody>
      </Table>
      {snapshot && <div className="table-foot">
        {number(filtered.length)} из {number(channels.length)} каналов · всего пакетов за период: {number(totalPackages)}
      </div>}
    </Card>
  </>
}
