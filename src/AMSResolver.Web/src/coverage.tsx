import { usePersistedState } from "./use-persisted-state"
import { useEffect, useMemo, useRef, useState } from "react"
import { ArrowUpRight, RefreshCw, X } from "lucide-react"
import { Badge, Button, Card, CardHeader, Select, Table } from "./ui"
import {
  databaseTime, number, read, recentMonths,
  type Detail, type MonthlyCoverageCard, type MonthlyCoverageResult, type MonthlyMissingResult,
  type Route, type Snapshot,
} from "./api"

const COVERAGE_CONCURRENCY = 3

function formatPercent(value: number) {
  if (value >= 100) return "100%"
  if (value <= 0) return "0%"
  return value.toLocaleString("ru-RU", { minimumFractionDigits: 2, maximumFractionDigits: 2 }) + "%"
}

function ProgressRing({ percent, color, label }: { percent: number | null; color: string; label: string }) {
  const size = 114
  const stroke = 10
  const radius = (size - stroke) / 2
  const circumference = 2 * Math.PI * radius
  const clamped = percent == null ? 0 : Math.max(0, Math.min(100, percent))
  const offset = circumference - (clamped / 100) * circumference

  return <div className="ring-wrap" aria-label={label}>
    <svg width={size} height={size} viewBox={`0 0 ${size} ${size}`} className="ring-svg" aria-hidden="true">
      <circle cx={size / 2} cy={size / 2} r={radius} fill="none" stroke="#f0f0f0" strokeWidth={stroke} />
      {percent != null && <circle
        cx={size / 2}
        cy={size / 2}
        r={radius}
        fill="none"
        stroke={color}
        strokeWidth={stroke}
        strokeDasharray={circumference}
        strokeDashoffset={offset}
        strokeLinecap="round"
        transform={`rotate(-90 ${size / 2} ${size / 2})`}
      />}
    </svg>
    <span className="ring-value">{percent == null ? "—" : formatPercent(percent)}</span>
  </div>
}

function MonthlyReasonsDialog({ card, month, monthLabel, close }: {
  card: MonthlyCoverageCard
  month: string
  monthLabel: string
  close: () => void
}) {
  const dialog = useRef<HTMLDialogElement>(null)
  const [data, setData] = useState<MonthlyMissingResult>()
  const [error, setError] = useState("")
  const [loading, setLoading] = useState(true)

  useEffect(() => {
    dialog.current?.showModal()
    const controller = new AbortController()
    setLoading(true)
    setError("")
    read<MonthlyMissingResult>(
      "/api/analytics/monthly-missing?" + new URLSearchParams({ key: card.key, month }),
      controller.signal,
    )
      .then(result => { if (!controller.signal.aborted) setData(result) })
      .catch(reason => { if (!controller.signal.aborted) setError(reason instanceof Error ? reason.message : "Не удалось загрузить причины.") })
      .finally(() => { if (!controller.signal.aborted) setLoading(false) })
    return () => controller.abort()
  }, [card.key, month])

  return <dialog ref={dialog} onClose={close} className="package-body-dialog diagnosis-dialog" aria-label={"Причины: " + card.title}>
    <CardHeader>
      <div>
        <h2>Причины · {card.title}</h2>
        <p>{monthLabel}</p>
      </div>
      <div className="analytics-controls">
        <a className="ghost-link-button" href={"#/coverage?route=" + encodeURIComponent(card.code) + "&month=" + encodeURIComponent(month)} onClick={() => dialog.current?.close()}>
          Детализация <ArrowUpRight size={14} aria-hidden="true" />
        </a>
        <Button variant="ghost" aria-label="Закрыть" onClick={() => dialog.current?.close()}>
          <X size={20} aria-hidden="true" />
        </Button>
      </div>
    </CardHeader>

    <div className="diagnosis-body">
      <dl className="catalog-metrics overview-metrics">
        <div><dt>{card.mode === "altanPair" || card.mode === "channelPair" ? "Отправлено" : "Ожидалось"}</dt><dd>{number(card.eligible)}</dd></div>
        <div><dt>{card.mode === "altanPair" || card.mode === "channelPair" ? "Получен ответ" : "Зарегистрировано"}</dt><dd>{number(card.sent)}</dd></div>
        <div><dt>{card.mode === "altanPair" || card.mode === "channelPair" ? "Без ответа" : "Нет регистрации"}</dt><dd>{number(card.missing)}</dd></div>
      </dl>

      {loading && <p className="table-foot" role="status">Анализируем причины пропусков…</p>}
      {error && <p className="panel-notice" role="alert">{error}</p>}

      {data && <>
        {data.summary.length > 0 && <div className="filter-bar">
          {data.summary.map(item => <Badge key={item.reason} tone="warn">{item.reason}: {number(item.count)}</Badge>)}
        </div>}

        {data.rows.length ? <Table aria-label="Пропущенные записи и причины">
          <thead>
            <tr>
              <th>Наряд</th>
              <th>ID записи</th>
              <th>Дата</th>
              <th>Причина</th>
            </tr>
          </thead>
          <tbody>
            {data.rows.map((row, index) => <tr key={row.itemId + "|" + index}>
              <th scope="row">{row.woNo ?? "—"}</th>
              <td className="mono-code">{row.itemId}</td>
              <td>{databaseTime(row.sourceDate)}</td>
              <td>{row.reason}</td>
            </tr>)}
          </tbody>
        </Table> : <p className="table-foot">В выборке нет пропущенных записей.</p>}
        {data.total > data.rows.length && <p className="table-foot">Показаны первые {number(data.rows.length)} из {number(data.total)} записей.</p>}
      </>}
    </div>
  </dialog>
}

export function Coverage({ routes, snapshot, online, routeError }: {
  routes: Route[]
  snapshot: Snapshot | null
  online: boolean
  routeError: string | null
}) {
  const months = useMemo(() => recentMonths(12), [])
  const [appliedMonth, setAppliedMonth] = usePersistedState("amsr.coverage.month",months[0].value)
  const selectedMonth = appliedMonth
  const [monthly, setMonthly] = useState<MonthlyCoverageResult>()
  const [monthlyError, setMonthlyError] = useState<string>()
  const [extraDetails, setExtraDetails] = useState<Record<string, Detail | { error: string }>>({})
  const [revision, refresh] = useState(0)
  const [busy, setBusy] = useState(false)
  const [reasonsCard, setReasonsCard] = useState<MonthlyCoverageCard>()

  const coveredCodes = useMemo(
    () => new Set((monthly?.cards ?? []).map(c => c.code)),
    [monthly],
  )
  const extraRoutes = useMemo(
    () => monthly ? routes.filter(r => !coveredCodes.has(r.code)) : [],
    [routes, monthly, coveredCodes],
  )

  useEffect(() => {
    if (!online) { setBusy(false); return }
    const controller = new AbortController()
    setBusy(true)
    setMonthlyError(undefined)
    setExtraDetails({})

    const params = new URLSearchParams({ month: appliedMonth })
    if (revision > 0) params.set("refresh", "true")
    read<MonthlyCoverageResult>(
      "/api/analytics/monthly-coverage?" + params,
      controller.signal,
    ).then(async result => {
      if (controller.signal.aborted) return
      setMonthly(result)
      const cardCodes = new Set(result.cards.map(c => c.code))
      const remaining = routes.filter(r => !cardCodes.has(r.code))
      let cursor = 0
      async function worker() {
        while (cursor < remaining.length && !controller.signal.aborted) {
          const route = remaining[cursor++]
          try {
            const detail = await read<Detail>(
              "/api/pilot/" + encodeURIComponent(route.code) + "?" + new URLSearchParams({ period: "latest", month: appliedMonth }),
              controller.signal,
            )
            if (!controller.signal.aborted) setExtraDetails(prev => ({ ...prev, [route.code]: detail }))
          } catch (reason) {
            if (!controller.signal.aborted) {
              setExtraDetails(prev => ({ ...prev, [route.code]: { error: reason instanceof Error ? reason.message : "Сверка недоступна." } }))
            }
          }
        }
      }
      await Promise.all(Array.from({ length: Math.min(COVERAGE_CONCURRENCY, remaining.length) }, worker))
    }).catch(reason => {
      if (!controller.signal.aborted) setMonthlyError(reason instanceof Error ? reason.message : "Расчёт полноты недоступен.")
    }).finally(() => {
      if (!controller.signal.aborted) setBusy(false)
    })

    return () => controller.abort()
  }, [online, appliedMonth, routes, revision])

  const activeMonthLabel = months.find(item => item.value === appliedMonth)?.label ?? appliedMonth

  return <>
    <Card id="coverage">
      <div className="filter-bar">
        <span className="check-filter">Месяц
          <Select
            ariaLabel="Месяц сверки"
            value={selectedMonth}
            onChange={val => {
              setMonthly(undefined)
              setAppliedMonth(val)
            }}
            options={months}
          />
        </span>
        <Button
          variant="default"
          disabled={busy || !online}
          onClick={() => {
            setAppliedMonth(selectedMonth)
            refresh(value => value + 1)
          }}
        >
          <RefreshCw size={14} aria-hidden="true" /> {busy ? "Обновление…" : "Обновить"}
        </Button>
        <a className="ghost-link-button" href="#/settings?tab=coverage">Настроить карточки</a>
        <span className="coverage-period-note">Регистрация документов в обмене · приём проверяется отдельно</span>
      </div>

      {(routeError || monthlyError || (snapshot && !online)) && <p className="panel-notice" role="status">
        {monthlyError ?? routeError ?? "Источник недоступен. Показаны последние результаты сверки."}
      </p>}

      {online && !monthly && busy && <p role="status" className="table-foot">Выполняется сверка…</p>}
      <div className="coverage-grid">
        {monthly?.cards.map(card => {
          const percent = card.error ? null : card.eligible > 0 ? (card.sent / card.eligible) * 100 : null
          const ringColor = percent == null ? "#d9d9d9" : percent >= 99.5 ? "#52c41a" : percent >= 95 ? "#faad14" : "#ff4d4f"
          return <article key={card.key} className="coverage-card">
            <div className="coverage-card-head">
              <h3>
                <a className="row-link" href={"#/coverage?route=" + encodeURIComponent(card.code) + "&month=" + encodeURIComponent(appliedMonth)}>
                  {card.title}
                </a>
              </h3>
              <small className="cell-note">{monthly.from} — {monthly.to}</small>
            </div>

            <ProgressRing
              percent={percent}
              color={ringColor}
              label={`${card.title}: ${percent == null ? "нет данных" : formatPercent(percent)}`}
            />

            {card.error ? <p className="coverage-card-error" role="alert">{card.error}</p> : (card.mode === "altanPair" || card.mode === "channelPair") ? <div className="coverage-card-stats">
              <div>Получен ответ: <strong>{number(card.sent)} из {number(card.eligible)}</strong></div>
              <div className={card.missing > 0 ? "stat-bad" : ""}>Без ответа: <strong>{number(card.missing)}</strong></div>
            </div> : <div className="coverage-card-stats">
              <div>Зарегистрировано: <strong>{number(card.sent)} из {number(card.eligible)}</strong></div>
              <div className={card.missing > 0 ? "stat-bad" : ""}>Нет регистрации: <strong>{number(card.missing)}</strong></div>
            </div>}

            <div className="coverage-card-actions">
              {!card.error && card.missing > 0 ? (
                <Button onClick={() => setReasonsCard(card)}>
                  Причины
                </Button>
              ) : (
                <Badge tone={card.error ? "bad" : card.eligible ? "good" : "neutral"}>{card.error ? "Ошибка расчёта" : card.eligible ? "Пропусков нет" : "Нет ожидаемых записей"}</Badge>
              )}
              <a className="ghost-link-button" href={"#/coverage?route=" + encodeURIComponent(card.code) + "&month=" + encodeURIComponent(appliedMonth)}>
                Подробнее <ArrowUpRight size={14} aria-hidden="true" />
              </a>
            </div>
          </article>
        })}

        {extraRoutes.map(route => {
          const entry = extraDetails[route.code]
          const detail = entry && !("error" in entry) ? entry : undefined
          const err = entry && "error" in entry ? entry.error : undefined
          const percent = detail && detail.totals.packages > 0
            ? (detail.totals.completed / detail.totals.packages) * 100
            : null
          const ringColor = percent == null ? "#d9d9d9" : percent >= 99.5 ? "#1677ff" : percent >= 95 ? "#faad14" : "#ff4d4f"
          return <article key={route.code} className="coverage-card">
            <div className="coverage-card-head">
              <h3>
                <a className="row-link" href={"#/coverage?route=" + encodeURIComponent(route.code) + "&month=" + encodeURIComponent(appliedMonth)}>
                  {route.code} · {route.name}
                </a>
              </h3>
              <small className="cell-note">{detail ? `${detail.from} — ${detail.to}` : busy ? "Загрузка…" : activeMonthLabel}</small>
            </div>

            <ProgressRing
              percent={percent}
              color={ringColor}
              label={`${route.code} ${route.name}: ${percent == null ? "нет данных" : formatPercent(percent)}`}
            />

            {err ? <p className="coverage-card-error" role="alert">{err}</p> : detail ? <div className="coverage-card-stats">
              <div>Завершено обработкой: <strong>{number(detail.totals.completed)} из {number(detail.totals.packages)}</strong></div>
              <div className={detail.totals.packageErrors > 0 ? "stat-bad" : ""}>Ошибок пакетов: <strong>{number(detail.totals.packageErrors)}</strong></div>
            </div> : <div className="coverage-card-stats"><small className="cell-note">Ожидается расчёт…</small></div>}

            <div className="coverage-card-actions">
              <Badge tone="neutral">По пакетам</Badge>
              <a className="ghost-link-button" href={"#/coverage?route=" + encodeURIComponent(route.code) + "&month=" + encodeURIComponent(appliedMonth)}>
                Подробнее <ArrowUpRight size={14} aria-hidden="true" />
              </a>
            </div>
          </article>
        })}
      </div>
    </Card>

    {reasonsCard && <MonthlyReasonsDialog
      card={reasonsCard}
      month={appliedMonth}
      monthLabel={activeMonthLabel}
      close={() => setReasonsCard(undefined)}
    />}
  </>
}
