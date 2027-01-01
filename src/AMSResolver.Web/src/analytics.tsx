import { useEffect, useState } from "react"
import { FileCode2, RefreshCw } from "lucide-react"
import { Badge, Button, Card, CardHeader, Select, Table } from "./ui"
import {
  databaseTime, number, read,
  type AnalyticsOverview, type Channel, type ChannelCatalogEntry, type SlaOverview,
} from "./api"
import { channelTitle } from "./labels"
import { usePersistedState } from "./use-persisted-state"
import { ImpactMap } from "./impact-map"
import { PackageBodyDialog } from "./package-body-dialog"

function formatAge(minutes: number) {
  if (minutes >= 1440) return `${Math.floor(minutes / 1440)} д ${Math.floor((minutes % 1440) / 60)} ч`
  if (minutes >= 60) return `${Math.floor(minutes / 60)} ч ${Math.round(minutes % 60)} м`
  return `${Math.round(minutes)} м`
}

function formatPercent(value: number | null | undefined) {
  if (value == null) return "—"
  return `${value.toLocaleString("ru-RU", { maximumFractionDigits: 1 })} %`
}

export function Analytics({ channels, channelCatalog }: { channels: Channel[]; channelCatalog?: ChannelCatalogEntry[] }) {
  const [days, setDays] = usePersistedState("amsr.analytics.days",7)
  const [revision, refresh] = useState(0)
  const [overview, setOverview] = useState<AnalyticsOverview>()
  const [sla, setSla] = useState<SlaOverview>()
  const [overviewError, setOverviewError] = useState<string>()
  const [busy, setBusy] = useState(false)
  const [inspectPacket, setInspectPacket] = useState<{ channel: string; deliveryId: string }>()

  useEffect(() => {
    const controller = new AbortController()
    setOverview(undefined)
    setSla(undefined)
    setBusy(true)
    setOverviewError(undefined)
    const params = new URLSearchParams({ days: String(days) })
    if (revision > 0) params.set("refresh", "true")

    const loadOverview = read<AnalyticsOverview>("/api/analytics/overview?" + params, controller.signal)
      .then(result => { if (!controller.signal.aborted) setOverview(result) })
    const loadSla = read<SlaOverview>("/api/analytics/sla?days=" + days, controller.signal)
      .then(result => { if (!controller.signal.aborted) setSla(result) })
      .catch(() => { /* SLA is optional when history DB is unavailable */ })

    Promise.all([loadOverview, loadSla])
      .catch(reason => {
        if (!controller.signal.aborted) setOverviewError(reason instanceof Error ? reason.message : "Аналитика недоступна.")
      })
      .finally(() => {
        if (!controller.signal.aborted) setBusy(false)
      })

    return () => controller.abort()
  }, [days, revision])

  const quietCount = overview?.quietChannels.length ?? null
  const blockageCount = overview?.blockages.length ?? null
  const clusterCount = overview?.errorClusters.length ?? null
  const unresolvedChannelsCount = overview?.unresolvedByChannel
    ? Object.values(overview.unresolvedByChannel).filter(v => v > 0).length
    : null

  return <>
    <div className="analytics-toolbar">
      <h1>Аналитика обменов</h1>
      <div className="analytics-controls">
        <span className="check-filter">Период
          <Select
            ariaLabel="Период"
            value={String(days)}
            onChange={val => {setOverview(undefined); setDays(Number(val))}}
            options={[
              { value: "7", label: "7 дней" },
              { value: "14", label: "14 дней" },
              { value: "30", label: "30 дней" },
            ]}
          />
        </span>
        <Button disabled={busy} onClick={() => refresh(value => value + 1)}>
          <RefreshCw size={15} aria-hidden="true" /> {busy ? "Обновление…" : "Обновить"}
        </Button>
      </div>
    </div>

    <Card id="sla-overview">
      <CardHeader>
        <div>
          <h2>SLA и показатели надёжности</h2>
          <p>Доступность опросов, доля исправных каналов и среднее время устранения инцидентов (MTTR) за {days} дн.</p>
        </div>
      </CardHeader>
      <dl className="catalog-metrics overview-metrics overview-metrics-5">
        <div>
          <dt>Исправность каналов</dt>
          <dd className={sla?.channelHealthPercent != null && sla.channelHealthPercent >= 95 ? "metric-good" : undefined}>
            {formatPercent(sla?.channelHealthPercent)}
          </dd>
          {sla && <small className="cell-note">{number(sla.healthyChannelsCount)} из {number(sla.activeChannelsCount)} активных</small>}
        </div>
        <div>
          <dt>Успешность опросов</dt>
          <dd className={sla?.pollAvailabilityPercent != null && sla.pollAvailabilityPercent >= 99 ? "metric-good" : undefined}>
            {formatPercent(sla?.pollAvailabilityPercent)}
          </dd>
          {sla && !sla.historyAvailable && <small className="cell-note">БД истории отключена</small>}
        </div>
        <div>
          <dt>Среднее время решения (MTTR)</dt>
          <dd>{sla?.mttrMinutes != null ? formatAge(sla.mttrMinutes) : "—"}</dd>
          {sla?.longestOpenMinutes != null && <small className="cell-note">Макс. открытый: {formatAge(sla.longestOpenMinutes)}</small>}
        </div>
        <div>
          <dt><a href="#/incidents">Инциденты ({days} дн.)</a></dt>
          <dd>{sla?.incidentsTotal != null ? `${number(sla.incidentsResolved)} / ${number(sla.incidentsTotal)}` : "—"}</dd>
          {sla?.incidentsOpen != null && <small className="cell-note">Открыто сейчас: {number(sla.incidentsOpen)}</small>}
        </div>
        <div>
          <dt>Закрыто оператором</dt>
          <dd>{number(sla?.manuallyResolvedCount ?? null)}</dd>
          <small className="cell-note">За {days} дн.</small>
        </div>
      </dl>
    </Card>

    <Card>
      <dl className="catalog-metrics overview-metrics">
        <div><dt>Задержанные очереди</dt><dd>{number(blockageCount)}</dd></div>
        <div><dt>Остановки и спады</dt><dd>{number(quietCount)}</dd></div>
        <div><dt><a href={"#/delivery-errors?tab=grouped&days="+days}>Повторяющиеся ошибки ({days} дн.)</a></dt><dd>{number(clusterCount)}</dd></div>
        <div><dt><a href="#impact-map" onClick={e=>{ e.preventDefault(); document.getElementById("impact-map")?.scrollIntoView() }}>Каналов с ошибками ({days} дн.)</a></dt><dd>{number(unresolvedChannelsCount)}</dd></div>
      </dl>
    </Card>

    {overviewError && <p className="panel-notice" role="alert">{overviewError}</p>}

    <Card id="blockages">
      <CardHeader>
        <div>
          <h2>Задержанные очереди</h2>
          <p>Старейшие неразрешённые ошибки по каналам за {days} дн. и сколько пакетов ждёт обработки за ними.</p>
        </div>
      </CardHeader>
      <Table aria-label="Задержанные очереди" className="delivery-errors-table data-table-compact stacked">
        <thead>
          <tr>
            <th>Канал</th>
            <th>Пакет</th>
            <th>Вид сбоя</th>
            <th className="numeric">Ждут</th>
            <th className="numeric">Не решено</th>
            <th>Пауза</th>
            <th>Причина и действия</th>
          </tr>
        </thead>
        <tbody>
          {overview?.blockages.length ? overview.blockages.map(item => {
            const title = channelTitle(item.channelId)
            return <tr key={item.channelId}>
              <th scope="row" className="channel-col" data-label="Канал">
                {title}
                {title !== item.channelId && <small className="cell-note mono-code channel-code-sub" title={item.channelId}>{item.channelId}</small>}
              </th>
              <td data-label="Пакет">
                <Button variant="ghost" onClick={() => setInspectPacket({ channel: item.channelId, deliveryId: item.deliveryId })}>
                  <FileCode2 size={14} aria-hidden="true" /> № {item.deliveryId}
                </Button>
                <small className="cell-note">{databaseTime(item.created)}</small>
              </td>
              <td data-label="Вид сбоя"><Badge tone={item.isLocalException ? "bad" : "warn"}>{item.isLocalException ? "Ошибка обработки" : "Ошибка обмена"}</Badge></td>
              <td className="numeric" data-label="Ждут">{number(item.queuedBehind)}</td>
              <td className="numeric" data-label="Не решено">{number(item.unresolvedErrors)}</td>
              <td data-label="Пауза">{formatAge(item.ageMinutes)}</td>
              <td data-label="Причина и действия">
                <strong>{item.reason}</strong>
                <small className="cell-note">{item.action}</small>
                {item.detail && <details><summary>Технические подробности</summary><small className="cell-note mono-code tech-detail">{item.detail}</small></details>}
              </td>
            </tr>
          }) : <tr><td className="empty" colSpan={7}>{overviewError ? "Данные недоступны." : !overview ? "Загрузка…" : "Задержанных очередей за выбранный период не обнаружено."}</td></tr>}
        </tbody>
      </Table>
    </Card>

    <Card id="quiet-channels">
      <CardHeader>
        <div>
          <h2>Остановки и спады потока</h2>
          <p>Сравнение числа пакетов за последние 24 часа со средним объёмом за предыдущие 6 дней (без выключенных каналов).</p>
        </div>
      </CardHeader>
      <Table aria-label="Остановки и спады потока" className="delivery-errors-table data-table-compact stacked">
        <thead>
          <tr>
            <th>Канал</th>
            <th>Статус</th>
            <th className="numeric">За 24 ч</th>
            <th className="numeric">Обычно / сут</th>
            <th>Пауза</th>
            <th>Последний пакет</th>
            <th>Пояснение</th>
          </tr>
        </thead>
        <tbody>
          {overview?.quietChannels.length ? overview.quietChannels.map(item => {
            const title = channelTitle(item.channelId)
            return <tr key={item.channelId}>
              <th scope="row" className="channel-col" data-label="Канал">
                {title}
                {title !== item.channelId && <small className="cell-note mono-code channel-code-sub" title={item.channelId}>{item.channelId}</small>}
              </th>
              <td data-label="Статус"><Badge tone={item.status === "silent" ? "bad" : "warn"}>{item.status === "silent" ? "Нет пакетов" : "Спад потока"}</Badge></td>
              <td className="numeric" data-label="За 24 ч">{number(item.last24h)}</td>
              <td className="numeric" data-label="Обычно / сут">{number(item.dailyBaseline)}</td>
              <td data-label="Пауза">{formatAge(item.silenceMinutes)}</td>
              <td data-label="Последний пакет">{databaseTime(item.lastPackageAt)}</td>
              <td data-label="Пояснение">{item.reason}</td>
            </tr>
          }) : <tr><td className="empty" colSpan={7}>{overviewError ? "Данные недоступны." : !overview ? "Загрузка…" : "Аномальных остановок или резких спадов потока не выявлено."}</td></tr>}
        </tbody>
      </Table>
    </Card>

    <ImpactMap
      channels={channels}
      channelCatalog={channelCatalog}
      blockages={overview?.blockages ?? []}
      unresolvedByChannel={overview?.unresolvedByChannel}
      days={days}
    />

    {inspectPacket && <PackageBodyDialog
      channel={inspectPacket.channel}
      deliveryId={inspectPacket.deliveryId}
      close={() => setInspectPacket(undefined)}
    />}
  </>
}
