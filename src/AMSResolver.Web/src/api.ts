export type ChannelCatalogEntry = {
  channelId: string
  title: string
  direction?: "incoming" | "outgoing" | null
  contour?: string | null
  contourDescription?: string | null
  role?: "reference" | "document" | null
  dependsOn?: string[] | null
}
export type ChannelHealthStatus = "ok" | "error" | "warn" | "disabled" | "unknown"
export type Channel = {
  channelId: string
  direction: "incoming" | "outgoing" | null
  isDisabled: boolean | null
  inCatalog: boolean
  hasFilter: boolean
  configurationConflict: boolean
  packages: number
  completed: number
  packageErrors: number
  intakeErrors: number
  lastPackageAt: string | null
  unresolvedIntakeErrors?: number
  pendingIds?: string[]
  needsAttention?: boolean
  severity?: number
  healthRule?: string
  firstOpenErrorAt?: string | null
  retryCheckIncomplete?: boolean
  unresolvedPackageErrors?: number
  pendingPackages?: number
  lastCompletedAt?: string | null
  dayPackages?: number
  dayPackageErrors?: number
  dayIntakeErrors?: number
  monthPackages?: number
  monthPackageErrors?: number
  monthIntakeErrors?: number
  recentPackages?: number
  recentPackageErrors?: number
  recentIntakeErrors?: number
  healthStatus?: ChannelHealthStatus
  healthLabel?: string
}
export type Snapshot = { capturedAt: string; sqlNow?: string; pendingMinutes?: number; channels: Channel[]; unmappedIntakeErrors?: number }
export type ChannelResult = {
  snapshot: Snapshot | null
  error: string | null
  pollSeconds?: number
}
export type Status = {
  version?: string
  commit?: string | null
  startedAtUtc?: string
  timeZone?: string
  historyWriteError?: string
  access?: { canAddNotes: boolean; canEditProfiles: boolean; actor?: string | null }
  lastSuccess: string | null
  error: string | null
  isStale?: boolean
  pollSeconds?: number
  openIncidentsCount?: number | null
  sourcePollingEnabled: boolean
  customCatalog?: boolean
  features?: {
    instanceName?: string | null
    enableCoverage?: boolean
    enableWorkOrderTrace?: boolean
  }
  datagram: { state: string; serviceName: string | null }
}
export type SlaOverview = {
  days: number
  capturedAt: string
  historyAvailable: boolean
  activeChannelsCount: number
  healthyChannelsCount: number
  channelHealthPercent: number | null
  pollAvailabilityPercent: number | null
  incidentsTotal: number | null
  incidentsOpen: number | null
  incidentsResolved: number | null
  mttrMinutes: number | null
  longestOpenMinutes: number | null
  manuallyResolvedCount: number
  topProblemChannels: {
    channelId: string
    unresolvedPackageErrors: number
    unresolvedIntakeErrors: number
    pendingPackages: number
    healthLabel: string
  }[]
}
export type Route = {
  code: string; name: string; channelId: string
  keys?: { package: string | null; order: string; event: string; item: string }
  rules?: { code: string; name: string; enabled: boolean; thresholdMinutes: number | null }[]
}
export type Detail = {
  from: string
  to: string
  sent: number | null
  totals: {
    packages: number; completed: number; channelRows: number; withoutLaunch: number
    launchedWithoutCompletion: number; packagesWithoutRows: number; packageErrors: number; rowErrors: number; earlyErrors: number
  }
  queue?: {
    count: number; thresholdMinutes: number; oldestAgeSeconds: number | null
    keys: { deliveryId: string; entityId: string | null; itemId: string | null; workOrderId: string | null }[]
  } | null
  packages: { delivery: string; created: string; launched: string | null; completed: string | null; rowsInPackage: number; hasError: boolean }[]
  rows: { delivery: string | null; entity: string | null; item: string | null; workOrder: string | null; created: string; hasError: boolean }[]
  early: { observation: string; created: string }[]
  reconciliation: {
    expected: number; matched: number; missing: number
    missingKeys: { documentKey: string; eventKey: string }[]
    prerequisite?: { source: string; errorCode: number | null; missingCount: number | null; missingWorkOrders: string[] } | null
  } | null
}
export type PackageResult = {
  packages: { deliveryId: string; created: string; launched: string | null; completed: string | null; hasError: boolean }[]
  profiles: { code: string; name: string }[]
  lines: {
    rows: { event: string | null; item: string | null; document: string | null; hasError: boolean }[]
    error: string | null; truncated: boolean
  } | null
}
export type QuietChannelEntry = {
  channelId: string
  direction: "incoming" | "outgoing" | null
  last24h: number
  dailyBaseline: number
  silenceMinutes: number
  lastPackageAt: string | null
  status: "silent" | "drop" | "normal"
  reason: string
}
export type ErrorClusterEntry = {
  signature: string
  reason: string
  action: string
  count: number
  unresolvedCount: number
  channels: string[]
  firstSeen: string
  lastSeen: string
  sampleDeliveryId: string
  sampleChannelId: string
  sampleDetail: string
}
export type QueueBlockageEntry = {
  channelId: string
  deliveryId: string
  created: string
  ageMinutes: number
  isLocalException: boolean
  unresolvedErrors: number
  queuedBehind: number
  reason: string
  action: string
  detail: string
}
export type AnalyticsOverview = {
  capturedAt: string
  days: number
  quietChannels: QuietChannelEntry[]
  errorClusters: ErrorClusterEntry[]
  blockages: QueueBlockageEntry[]
  unresolvedByChannel: Record<string, number>
}
export type QueryTelemetryEntry = {
  operation: string
  count: number
  errorCount: number
  lastDurationMs: number
  avgMs: number
  p50Ms: number
  p95Ms: number
  maxMs: number
  lastRunAt: string
  lastError: string | null
  lastErrorAt: string | null
}
export type TelemetrySnapshot = {
  startedAt: string
  operations: QueryTelemetryEntry[]
}
export type DiagnosisActionItem = {
  kind: "missing_reference" | "data_error" | "transport_error"
  instruction: string
  targetChannelId: string | null
  targetChannelLabel: string | null
  missingGuid: string | null
  missingTable: string | null
  amosStatus: "missing" | "unverified" | "not_applicable"
  reason: string
  affectedRows: number
  affectedPackages: number
  sampleDeliveryId: string
  deliveryIds: string[]
  sampleDetail: string
}
export type ChannelDiagnosisResult = {
  channelId: string
  days: number
  checkedPackages: number
  checkedErrors: number
  alreadyInAmosCount: number
  actions: DiagnosisActionItem[]
  notices: string[]
}
export type MonthlyCoverageCard = {
  key: string
  code: string
  title: string
  channelId: string
  eligible: number
  sent: number
  missing: number
  error: string | null
  mode?: string
}
export type MonthlyCoverageResult = {
  month: string
  from: string
  to: string
  cards: MonthlyCoverageCard[]
}
export type MonthlyMissingResult = {
  key: string
  title: string
  month: string
  total: number
  rows: { woNo: string | null; itemId: string; sourceDate: string | null; reason: string }[]
  summary: { reason: string; count: number }[]
}

export async function read<T>(path: string, signal: AbortSignal, acceptUnavailable = false): Promise<T> {
  const request = AbortSignal.any([signal, AbortSignal.timeout(30000)])
  const response = await fetch(path, { cache: "no-store", signal: request })
  if (!response.ok && !(acceptUnavailable && response.status === 503)) {
    const body = await response.json().catch(() => null)
    throw new Error(body?.error || `Запрос завершился с кодом ${response.status}.`)
  }
  return response.json()
}

export async function write(
  path: string,
  body: unknown,
  options?: { method?: string; headers?: Record<string, string>; signal?: AbortSignal; timeoutMs?: number },
): Promise<void> {
  const timeout = AbortSignal.timeout(options?.timeoutMs ?? 15000)
  const signal = options?.signal ? AbortSignal.any([options.signal, timeout]) : timeout
  const response = await fetch(path, {
    method: options?.method ?? "PUT",
    headers: { "Content-Type": "application/json", ...options?.headers },
    body: JSON.stringify(body),
    signal,
  })
  if (!response.ok) {
    const payload = await response.json().catch(() => null)
    throw new Error(payload?.error || `Запрос завершился с кодом ${response.status}.`)
  }
}

export const number = (value: number | null | undefined) => value == null ? "—" : value.toLocaleString("ru-RU")

let zone: string | undefined
let sqlMonth: string | undefined
export function configureClock(id?: string, sqlNow?: string) {
  sqlMonth = sqlNow?.slice(0,7)
  try {
    new Intl.DateTimeFormat("ru", {timeZone:id})
    zone = id
  } catch { zone = undefined }
}
export function displayZone() { return zone || Intl.DateTimeFormat().resolvedOptions().timeZone }
export function monitorMonth() { return sqlMonth }
function pad2(n: number) { return String(n).padStart(2, "0") }

/**
 * Formats an ISO/UTC timestamp (from backend service, e.g. capturedAt, openedAt)
 * in the user's local timezone as DD.MM.YYYY HH:mm:ss.
 */
export function formatDateTime(value?: string | null): string {
  if (!value) return "—"
  const normalized = /(?:Z|[+-]\d\d:\d\d)$/i.test(value) ? value : value + "Z"
  const date = new Date(normalized)
  if (Number.isNaN(date.getTime())) return value
  if (zone) return new Intl.DateTimeFormat("ru-RU", {timeZone:zone, dateStyle:"short", timeStyle:"medium"}).format(date).replace(",", "")
  return `${pad2(date.getDate())}.${pad2(date.getMonth() + 1)}.${date.getFullYear()} ${pad2(date.getHours())}:${pad2(date.getMinutes())}:${pad2(date.getSeconds())}`
}

/**
 * Formats a SQL Server timestamp consistently as DD.MM.YYYY HH:mm:ss.
 * If the string carries an explicit timezone offset (Z or ±HH:mm), converts to local time
 * via formatDateTime so it stays aligned with capturedAt. Otherwise preserves SQL Server local time.
 */
export function databaseTime(value?: string | null): string {
  if (!value) return "—"
  const trimmed = value.trim()
  if (/(?:Z|[+-]\d\d:\d\d)$/i.test(trimmed)) {
    return formatDateTime(trimmed)
  }
  const match = trimmed.match(/^(\d{4})-(\d{2})-(\d{2})[T ](\d{2}):(\d{2})(?::(\d{2}))?/)
  if (match) {
    const [, year, month, day, hours, minutes, seconds = "00"] = match
    return `${day}.${month}.${year} ${hours}:${minutes}:${seconds}`
  }
  return trimmed.replace("T", " ").slice(0, 19)
}

export function formatRelativeTime(value?: string | null, nowMs = Date.now()): string {
  if (!value) return ""
  const normalized = /(?:Z|[+-]\d\d:\d\d)$/i.test(value) ? value : value + "Z"
  const parsed = Date.parse(normalized)
  if (Number.isNaN(parsed)) return ""
  const diffSec = Math.max(0, Math.floor((nowMs - parsed) / 1000))
  if (diffSec < 60) return `${diffSec} сек назад`
  const diffMin = Math.floor(diffSec / 60)
  if (diffMin < 60) return `${diffMin} мин назад`
  const diffHours = Math.floor(diffMin / 60)
  if (diffHours < 24) return `${diffHours} ч ${diffMin % 60} мин назад`
  const diffDays = Math.floor(diffHours / 24)
  return `${diffDays} дн назад`
}

export const key = (value: string) => value.trim().replaceAll("-", "_").toUpperCase()

export function recentMonths(count = 12): { value: string; label: string }[] {
  const now = sqlMonth ? new Date(sqlMonth + "-01T12:00:00") : new Date()
  const months: { value: string; label: string }[] = []
  for (let i = 0; i < count; i++) {
    const date = new Date(now.getFullYear(), now.getMonth() - i, 1)
    const value = `${date.getFullYear()}-${String(date.getMonth() + 1).padStart(2, "0")}`
    const name = date.toLocaleString("ru-RU", { month: "long", year: "numeric" })
    months.push({ value, label: name.charAt(0).toUpperCase() + name.slice(1) })
  }
  return months
}
