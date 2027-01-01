import { useCallback, useEffect, useRef, useState } from "react"
import { configureClock, read, type ChannelCatalogEntry, type ChannelResult, type Route, type Snapshot, type Status } from "./api"
import { setChannelCatalog, setUseLegacyFallback } from "./labels"

const MIN_POLL_MS = 10000
const MAX_POLL_MS = 30000
const ROUTES_REFRESH_MS = 60000

export function useMonitor() {
  const [status, setStatus] = useState<Status>()
  const [api, setApi] = useState<boolean>()
  const [snapshot, setSnapshot] = useState<Snapshot | null>(null)
  const [sqlError, setSqlError] = useState<string | null>(null)
  const [routes, setRoutes] = useState<Route[]>([])
  const [routeError, setRouteError] = useState<string | null>(null)
  const [channelCatalog, setCatalogState] = useState<ChannelCatalogEntry[]>([])
  const [pollSeconds, setPollSeconds] = useState<number>(120)
  const [refreshTick, setRefreshTick] = useState(0)
  const lastRoutesFetchRef = useRef(0)

  const refreshNow = useCallback(() => {
    lastRoutesFetchRef.current = 0
    setRefreshTick(tick => tick + 1)
  }, [])

  useEffect(() => {
    const controller = new AbortController()
    read<ChannelCatalogEntry[]>("/api/channel-catalog", controller.signal)
      .then(entries => {
        if (!controller.signal.aborted && Array.isArray(entries)) {
          setChannelCatalog(entries)
          setCatalogState(entries)
        }
      })
      .catch(() => { /* fallback labels remain active */ })
    return () => controller.abort()
  }, [])

  useEffect(() => {
    const controller = new AbortController()
    let timer: ReturnType<typeof setTimeout> | undefined
    let activePollMs = 15000

    function scheduleNext() {
      clearTimeout(timer)
      if (controller.signal.aborted || document.hidden) return
      timer = setTimeout(() => { void poll() }, activePollMs)
    }

    let pending = false
    async function poll() {
      if (pending) return
      pending = true
      const current = controller.signal
      const shouldFetchRoutes = Date.now() - lastRoutesFetchRef.current >= ROUTES_REFRESH_MS
      const [service, catalog, profiles] = await Promise.allSettled([
        read<Status>("/api/status", current),
        read<ChannelResult>("/api/channels", current, true),
        shouldFetchRoutes
          ? read<{ routes: Route[]; error: string | null }>("/api/routes", current)
          : Promise.resolve(null),
      ])
      pending = false
      if (current.aborted) return
      if (service.status === "fulfilled" && catalog.status === "fulfilled" && catalog.value.snapshot) {
        configureClock(service.value.timeZone, catalog.value.snapshot.sqlNow)
      }

      setApi(service.status === "fulfilled")
      if (service.status === "fulfilled") {
        setStatus(service.value)
        setUseLegacyFallback(!service.value.customCatalog)
        if (service.value.pollSeconds && service.value.pollSeconds > 0) {
          setPollSeconds(service.value.pollSeconds)
          activePollMs = Math.min(MAX_POLL_MS, Math.max(MIN_POLL_MS, Math.round((service.value.pollSeconds * 1000) / 4)))
        }
      } else {
        setStatus(undefined)
      }

      if (catalog.status === "fulfilled") {
        if (catalog.value.snapshot) setSnapshot(catalog.value.snapshot)
        if (catalog.value.pollSeconds && catalog.value.pollSeconds > 0) {
          setPollSeconds(catalog.value.pollSeconds)
        }
        setSqlError(catalog.value.error ?? null)
      } else {
        setSqlError("Каталог каналов недоступен.")
      }

      if (shouldFetchRoutes) {
        lastRoutesFetchRef.current = Date.now()
        if (profiles.status === "fulfilled" && profiles.value) {
          const nextRoutes = profiles.value.routes
          setRoutes(previous => JSON.stringify(previous) === JSON.stringify(nextRoutes) ? previous : nextRoutes)
          setRouteError(profiles.value.error)
        } else if (profiles.status === "rejected") {
          setRouteError("Каталог профилей недоступен.")
        }
      }

      scheduleNext()
    }

    function onVisibilityChange() {
      if (document.hidden) {
        clearTimeout(timer)
      } else {
        void poll()
      }
    }

    document.addEventListener("visibilitychange", onVisibilityChange)
    void poll()
    return () => {
      document.removeEventListener("visibilitychange", onVisibilityChange)
      controller.abort()
      clearTimeout(timer)
    }
  }, [refreshTick])

  const isStale = Boolean(
    api === false || sqlError || status?.error || status?.isStale
    || (snapshot && (Date.now() - Date.parse(snapshot.capturedAt)) > Math.max(pollSeconds * 2.5, 60) * 1000)
  )

  return { status, api, snapshot, sqlError, routes, routeError, channelCatalog, pollSeconds, isStale, refreshNow }
}

export type MonitorData = ReturnType<typeof useMonitor>
