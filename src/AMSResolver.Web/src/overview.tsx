import { Activity, Clock, Database, Network, RefreshCw } from "lucide-react"
import { Badge, Button, type Tone } from "./ui"
import { displayZone, formatDateTime, formatRelativeTime, type Snapshot, type Status } from "./api"

export function Infrastructure({
  status,
  api,
  snapshot,
  isStale,
  onRefresh,
}: {
  status?: Status
  api?: boolean
  snapshot?: Snapshot | null
  isStale?: boolean
  onRefresh?: () => void
}) {
  const sql: [Tone, string] = !status ? ["neutral", "Нет данных"] : !status.sourcePollingEnabled ? ["neutral", "Опрос отключён"]
    : status.error ? ["bad", "Недоступна"] : isStale ? ["neutral", "Нет свежих данных"] : status.lastSuccess ? ["good", "Доступна"] : ["neutral", "Ожидает опроса"]
  const service: [Tone, string] = api == null ? ["neutral", "Ожидает проверки"] : api ? ["good", "Работает"] : ["bad", "Недоступен"]
  const datagram: [Tone, string] = status?.datagram.state === "running" ? ["good", "Запущена"]
    : status?.datagram.state === "stopped" ? ["bad", "Остановлена"]
      : status?.datagram.state === "transition" ? ["warn", "Меняет состояние"]
        : status?.datagram.state === "unconfigured" ? ["neutral", "Не настроена"] : ["neutral", "Нет данных"]

  const entries = [
    { name: "AMSResolver", icon: Activity, value: service },
    { name: "База данных", icon: Database, value: sql },
    { name: "Datagram", icon: Network, value: datagram },
  ]

  const capturedAt = snapshot?.capturedAt ?? status?.lastSuccess
  const relative = formatRelativeTime(capturedAt)

  return <section className="infra-strip" aria-label="Состояние инфраструктуры">
    <div className="infra-strip-items">
      {entries.map(({ name, icon: Icon, value }) =>
        <div className="infra-pill" key={name}>
          <Icon size={15} className="infra-pill-icon" aria-hidden="true" />
          <span className="infra-pill-name">{name}</span>
          <Badge tone={value[0]}>{value[1]}</Badge>
        </div>
      )}
    </div>
    <div className="infra-strip-meta">
      {capturedAt && <span className="infra-poll-time" title={`Последний опрос: ${formatDateTime(capturedAt)}`}>
        <Clock size={14} aria-hidden="true" />
        <span>{formatDateTime(capturedAt)} · {displayZone()}</span>
        {relative && <span className="infra-poll-rel">({relative})</span>}
      </span>}
      {status?.historyWriteError && <Badge tone="warn">История не сохранена</Badge>}
      {isStale && <Badge tone="warn">Данные устарели</Badge>}
      {onRefresh && <Button variant="ghost" onClick={onRefresh} aria-label="Обновить данные" title="Обновить данные">
        <RefreshCw size={14} aria-hidden="true" />
      </Button>}
    </div>
  </section>
}
