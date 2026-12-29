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
}
export type Snapshot = { capturedAt: string; channels: Channel[] }
export type ChannelResult = {
  snapshot: Snapshot | null
  error: string | null
}
export type Status = {
  lastSuccess: string | null
  error: string | null
  sourcePollingEnabled: boolean
  datagram: { state: string; serviceName: string | null }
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

export async function read<T>(path: string, signal: AbortSignal, acceptUnavailable = false): Promise<T> {
  const request = AbortSignal.any([signal, AbortSignal.timeout(30000)])
  const response = await fetch(path, { cache: "no-store", signal: request })
  if (!response.ok && !(acceptUnavailable && response.status === 503)) {
    const body = await response.json().catch(() => null)
    throw new Error(body?.error || `Запрос завершился с кодом ${response.status}.`)
  }
  return response.json()
}

export const number = (value: number | null | undefined) => value == null ? "—" : value.toLocaleString("ru-RU")
export const databaseTime = (value?: string | null) => value ? value.replace("T", " ").slice(0, 19) : "—"
export const key = (value: string) => value.trim().replaceAll("-", "_").toUpperCase()
