import { monitorMonth, number, type Channel, type ChannelHealthStatus } from "./api.js"

export type MonitorPeriod = "24h" | "30d" | "month" | "all"
export type ErrorTab = "grouped" | "packages" | "wearego"
export type HealthTone = "good" | "bad" | "warn" | "neutral"

export function periodMetrics(channel: Channel, period: MonitorPeriod) {
  if (period === "24h" && channel.dayPackages !== undefined) {
    return {
      packages: channel.dayPackages,
      packageErrors: channel.dayPackageErrors ?? 0,
      intakeErrors: channel.dayIntakeErrors ?? 0,
    }
  }
  if (period === "30d" && channel.recentPackages !== undefined) {
    return {
      packages: channel.recentPackages,
      packageErrors: channel.recentPackageErrors ?? 0,
      intakeErrors: channel.recentIntakeErrors ?? 0,
    }
  }
  if (period === "month" && channel.monthPackages !== undefined) {
    return {
      packages: channel.monthPackages,
      packageErrors: channel.monthPackageErrors ?? 0,
      intakeErrors: channel.monthIntakeErrors ?? 0,
    }
  }
  return {
    packages: channel.packages,
    packageErrors: channel.unresolvedPackageErrors ?? channel.packageErrors,
    intakeErrors: channel.unresolvedIntakeErrors ?? 0,
  }
}

const severityByStatus: Record<ChannelHealthStatus, number> = {
  error: 4,
  warn: 2,
  ok: 1,
  unknown: 1,
  disabled: 0,
}

const toneByStatus: Record<ChannelHealthStatus, HealthTone> = {
  error: "bad",
  warn: "warn",
  ok: "good",
  unknown: "neutral",
  disabled: "neutral",
}

export function evaluateHealth(channel: Channel, stale = false): { status: ChannelHealthStatus; tone: HealthTone; label: string; severity: number; attention?: boolean } {
  if (stale) return { status:"unknown", tone:"neutral", label:"Данные устарели", severity:1 }
  if (channel.healthStatus && channel.healthLabel) {
    const status = channel.healthStatus
    const label = status === "warn" && !channel.configurationConflict && (channel.pendingPackages ?? 0) > 0
      ? `Очередь (${number(channel.pendingPackages)})`
      : channel.healthLabel
    return { status, tone: toneByStatus[status], label, severity: channel.severity ?? severityByStatus[status], attention: channel.needsAttention }
  }
  return { status: "unknown", tone: "neutral", label: "Нет оценки", severity: 1 }
}

export function needsAttention(health: { status: ChannelHealthStatus; attention?: boolean }): boolean {
  return health.attention ?? (health.status === "error" || health.status === "warn")
}

export function currentMonthValue(now = new Date()): string {
  return `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, "0")}`
}

export function deliveryErrorsHref(
  tab: "packages" | "wearego",
  period: MonitorPeriod,
  channelId?: string,
  now = new Date(),
): string {
  const params = new URLSearchParams({ tab, openOnly: "1", channel: channelId ?? "" })
  if (period === "24h") params.set("days", "1")
  else if (period === "30d") params.set("days", "30")
  else if (period === "month") params.set("month", monitorMonth() ?? currentMonthValue(now))
  else params.set("month", "all")
  return "#/delivery-errors?" + params.toString()
}

export function parseDeliveryErrorsHash(hash: string) {
  const params = new URLSearchParams(hash.split("?")[1])
  const tabParam = params.get("tab")
  const tab: ErrorTab | null = tabParam === "packages" || tabParam === "wearego" || tabParam === "grouped" ? tabParam : null
  const hasChannel = params.has("channel")
  const channel = hasChannel ? (params.get("channel") ?? "") : tab ? "" : null
  const monthParam = params.get("month")
  const daysParam = params.get("days")
  const openOnlyParam = params.get("openOnly")
  let period: string | null = null
  if (daysParam === "1") period = "24h"
  else if (daysParam && ["7","14","30"].includes(daysParam)) period = daysParam+"d"
  else if (monthParam === "all") period = ""
  else if (monthParam && /^\d{4}-(0[1-9]|1[0-2])$/.test(monthParam)) period = monthParam
  const openOnly = openOnlyParam === "1" ? true : openOnlyParam === "0" ? false : null
  return { tab, channel, period, openOnly }
}

export function applyPeriod(params:URLSearchParams, period:string) {
  if (period === "24h") params.set("days","1")
  else if (/^(7|14|30)d$/.test(period)) params.set("days",period.slice(0,-1))
  else if (period.includes("/")) {
    const [from,to] = period.split("/")
    params.set("from",from)
    params.set("to",to)
  } else if (period) params.set("month",period)
}
