import { useEffect, useRef, useState } from "react"
import {
  Activity, AlertOctagon, BarChart3, Database, HelpCircle, History as HistoryIcon,
  PanelLeftClose, PanelLeftOpen, Search, Settings, TriangleAlert,
} from "lucide-react"
import { GlobalSearch } from "./global-search"
import { Analytics } from "./analytics"
import type { Channel } from "./api"
import { Channels } from "./channels"
import { Coverage } from "./coverage"
import { DeliveryErrors } from "./delivery-errors"
import { Generation, RouteDiagnostics } from "./diagnostics"
import { HelpDialog } from "./help-dialog"
import { ChannelSettings, History } from "./operations"
import { Infrastructure } from "./overview"
import { PackageDialog } from "./package-dialog"
import { useMonitor } from "./use-monitor"
import { WorkOrderTrace } from "./work-order"

const navigation = [
  { id: "overview", label: "Состояние обменов", icon: Activity, group: "overview", tone: "blue" },
  { id: "incidents", label: "Инциденты", icon: AlertOctagon, group: "overview", tone: "red" },
  { id: "coverage", label: "Полнота обмена", icon: Database, group: "control", tone: "green" },
  { id: "analytics", label: "Аналитика", icon: BarChart3, group: "control", tone: "indigo" },
  { id: "delivery-errors", label: "Ошибки пакетов", icon: TriangleAlert, group: "diagnostics", tone: "red" },
  { id: "work-order", label: "Проверка по наряду", icon: Search, group: "diagnostics", tone: "blue" },
  { id: "history", label: "Журнал проверок", icon: HistoryIcon, group: "diagnostics", tone: "amber" },
] as const

const sidebarGroups = [
  { key: "overview", title: "Обзор" },
  { key: "control", title: "Мониторинг и аналитика" },
  { key: "diagnostics", title: "Диагностика и журналы" },
] as const

type PageId = (typeof navigation)[number]["id"] | "settings"

function resolvePage(location: string): { page: PageId; historyTab: "incidents" | "polls" } {
  const raw = location.replace(/^#\/?/, "").split("?")[0]
  if (raw === "channels") return { page: "overview", historyTab: "incidents" }
  if (raw === "polls") return { page: "history", historyTab: "polls" }
  if (raw === "incidents") return { page: "incidents", historyTab: "incidents" }
  if (raw === "settings") return { page: "settings", historyTab: "incidents" }
  const found = navigation.find(item => item.id === raw)?.id
  return { page: found ?? "overview", historyTab: raw === "history" ? "polls" : "incidents" }
}

export function App() {
  const monitor = useMonitor()
  const [location, setLocation] = useState(() => window.location.hash)
  const [collapsed, setCollapsed] = useState(() => {
    try { return window.localStorage.getItem("amsresolver.sidebar.collapsed") === "1" }
    catch { return false }
  })
  const { page, historyTab } = resolvePage(location)
  const enableCoverage = monitor.status?.features?.enableCoverage !== false
  const enableWorkOrder = monitor.status?.features?.enableWorkOrderTrace !== false
  const instanceName = monitor.status?.features?.instanceName?.trim() || null
  const visibleNavigation = navigation.filter(item =>
    (item.id !== "coverage" || enableCoverage) &&
    (item.id !== "work-order" || enableWorkOrder)
  )
  const activeNav = visibleNavigation.find(item => item.id === page) ?? navigation.find(item => item.id === page)
  const currentSectionTitle = page === "settings" ? "Настройки" : (activeNav?.label ?? "Состояние обменов")
  const main = useRef<HTMLElement>(null)
  const [channel, setChannel] = useState<Channel>()
  const [helpOpen, setHelpOpen] = useState(false)

  useEffect(() => {
    document.title = instanceName ? `AMSResolver · ${instanceName}` : "AMSResolver"
  }, [instanceName])

  useEffect(() => {
    const update = () => { setChannel(undefined); setLocation(window.location.hash) }
    window.addEventListener("hashchange", update)
    return () => window.removeEventListener("hashchange", update)
  }, [])

  useEffect(() => {
    const scrollKey = "amsr.scroll." + location.split("?")[0] + (location.includes("?generation=") ? ".generation" : "")
    document.querySelector<HTMLElement>(".sidebar-link-active")?.scrollIntoView({block:"nearest",inline:"nearest"})
    const table = main.current?.querySelector("#channels .table-scroll")
    if (table) table.scrollTop = Number(history.state?.tableScroll ?? 0)
    function saveTable() {
      if (table && location === window.location.hash) history.replaceState({...history.state,tableScroll:table.scrollTop},"")
    }
    table?.addEventListener("scroll",saveTable)
    try {
      const saved = window.sessionStorage.getItem(scrollKey)
      if (saved) {
        const y = Number(saved)
        if (Number.isFinite(y)) {
          requestAnimationFrame(() => window.scrollTo(0, y))
        }
      } else {
        window.scrollTo(0, 0)
      }
    } catch { /* ignore */ }
    main.current?.focus({ preventScroll: true })

    function onScroll() {
      try { window.sessionStorage.setItem(scrollKey, String(window.scrollY)) }
      catch { /* ignore */ }
    }
    window.addEventListener("scroll", onScroll, { passive: true })
    return () => { window.removeEventListener("scroll", onScroll); table?.removeEventListener("scroll",saveTable) }
  }, [location])

  function toggleSidebar() {
    setCollapsed(previous => {
      const next = !previous
      try { window.localStorage.setItem("amsresolver.sidebar.collapsed", next ? "1" : "0") }
      catch { /* ignore storage errors */ }
      return next
    })
  }

  const params = new URLSearchParams(location.split("?")[1])
  const routeCode = params.get("route")
  const routeMonth = params.get("month")
  const generationChannel = params.get("generation")
  const linkedId = params.get("channel")
  const selected = monitor.snapshot?.channels.find(c => c.channelId === (channel?.channelId ?? linkedId))
  const openIncidents = monitor.status?.openIncidentsCount ?? null

  return <div className="app-frame">
    <a className="skip-link" href="#main" onClick={event => { event.preventDefault(); main.current?.focus() }}>К содержанию</a>

    <header className="top-header">
      <div className="top-header-left">
        <a className="brand" href="#/overview">
          <span className="brand-mark" aria-hidden="true">A</span>
          <span>AMSResolver</span>
        </a>
        {instanceName && <span className="mono-code" style={{ fontSize: "0.78rem", opacity: 0.9, padding: "2px 7px", borderRadius: 6, background: "rgba(255,255,255,0.16)" }}>{instanceName}</span>}
        <span className="header-section-sep" aria-hidden="true">/</span>
        <span className="header-section-title">{currentSectionTitle}</span>
      </div>
      <div className="top-header-right">
        <GlobalSearch channels={monitor.snapshot?.channels ?? []} routes={monitor.routes}/>
        {openIncidents != null && openIncidents > 0 && (
          <a className="header-status header-status-alert" href="#/incidents" title={`Открытых инцидентов: ${openIncidents}`}>
            <AlertOctagon size={14} aria-hidden="true" />
            <span>Инциденты: {openIncidents}</span>
          </a>
        )}
        <button
          type="button"
          className="header-icon-btn"
          onClick={() => setHelpOpen(true)}
          aria-label="Справка — с чего начать"
          title="Справка — с чего начать"
        >
          <HelpCircle size={17} aria-hidden="true" />
        </button>
        <a
          className={page === "settings" ? "header-icon-btn header-icon-btn-active" : "header-icon-btn"}
          href="#/settings"
          aria-label="Настройки каналов и правил"
          title="Настройки каналов и правил"
        >
          <Settings size={17} aria-hidden="true" />
        </a>
      </div>
    </header>

    <div className={collapsed ? "app-shell app-shell-collapsed" : "app-shell"}>
      <aside className={collapsed ? "sidebar sidebar-collapsed" : "sidebar"}>
        <nav className="sidebar-nav" aria-label="Навигация">
          {sidebarGroups.map(group => {
            const items = visibleNavigation.filter(item => item.group === group.key)
            if (!items.length) return null
            return <div key={group.key} className="sidebar-group">
              {!collapsed && <div className="sidebar-group-title">{group.title}</div>}
              {items.map(item => {
                const Icon = item.icon
                const active = page === item.id
                const badgeCount = item.id === "incidents" && openIncidents != null && openIncidents > 0 ? openIncidents : null
                return <a
                  key={item.id}
                  href={"#/" + item.id}
                  className={active ? "sidebar-link sidebar-link-active" : "sidebar-link"}
                  aria-current={active ? "page" : undefined}
                  aria-label={collapsed ? item.label : undefined}
                  data-tooltip={collapsed ? item.label : undefined}
                >
                  <span className={`nav-icon-tile nav-icon-${item.tone}`}>
                    <Icon size={15} aria-hidden="true" />
                  </span>
                  {!collapsed && <span className="sidebar-link-text">{item.label}</span>}
                  {!collapsed && badgeCount != null && <span className="sidebar-badge">{badgeCount}</span>}
                </a>
              })}
            </div>
          })}
        </nav>

        <div className="sidebar-footer">
          {!collapsed && monitor.status?.version && (
            <small className="cell-note" style={{ display: "block", padding: "0 10px 6px" }}>
              v{monitor.status.version}{monitor.status.commit ? ` (${monitor.status.commit})` : ""}
            </small>
          )}
          <button
            type="button"
            className="sidebar-footer-btn"
            onClick={toggleSidebar}
            aria-label={collapsed ? "Развернуть меню" : "Свернуть меню"}
            title={collapsed ? "Развернуть меню" : "Свернуть меню"}
          >
            {collapsed ? <PanelLeftOpen size={16} aria-hidden="true" /> : <PanelLeftClose size={16} aria-hidden="true" />}
            {!collapsed && <span>Свернуть</span>}
          </button>
        </div>
      </aside>

      <main id="main" ref={main} tabIndex={-1}>
        {page === "analytics" ? <Analytics channels={monitor.isStale ? [] : monitor.snapshot?.channels ?? []} channelCatalog={monitor.channelCatalog} /> :
          page === "work-order" ? <WorkOrderTrace /> :
          page === "delivery-errors" ? <DeliveryErrors key={location} sqlToday={monitor.snapshot?.sqlNow?.slice(0,10)} canEdit={monitor.status?.access?.canAddNotes} onChanged={monitor.refreshNow} channels={monitor.snapshot?.channels ?? []} /> :
          page === "coverage" && routeCode ? <RouteDiagnostics key={routeCode + "|" + (routeMonth ?? "")} code={routeCode} month={routeMonth} route={monitor.routes.find(route => route.code === routeCode)} /> :
          page === "overview" && generationChannel ? <Generation key={generationChannel} channel={generationChannel} /> :
          page === "incidents" ? <History key={location} initialTab="incidents" defaultOnlyOpen routes={monitor.routes} access={monitor.status?.access?.canAddNotes} /> :
          page === "history" ? <History key={location} initialTab={historyTab} routes={monitor.routes} access={monitor.status?.access?.canAddNotes} /> :
          page === "settings" ? <ChannelSettings routes={monitor.routes} channels={monitor.snapshot?.channels ?? []} error={monitor.routeError} /> : <>
            {page === "overview" && <>
              <Infrastructure
                status={monitor.status}
                api={monitor.api}
                snapshot={monitor.snapshot}
                isStale={monitor.isStale}
                onRefresh={monitor.refreshNow}
              />
              <Channels
                snapshot={monitor.snapshot}
                error={monitor.sqlError}
                isStale={monitor.isStale}
                open={setChannel}
              />
            </>}
            {page === "coverage" && <>
              <h1>{activeNav?.label}</h1>
              <Coverage routes={monitor.routes} snapshot={monitor.snapshot} online={monitor.api === true && !monitor.sqlError} routeError={monitor.routeError} />
            </>}
          </>}
      </main>
    </div>

    {page === "overview" && selected && <PackageDialog key={selected.channelId+location}
      channel={selected} routes={monitor.routes} stale={monitor.isStale} pendingMinutes={monitor.snapshot?.pendingMinutes}
      initialId={params.get("delivery") || ""} close={() => {
        setChannel(undefined)
        if (linkedId) window.location.hash = "/overview"
      }} />}
    {helpOpen && <HelpDialog close={() => setHelpOpen(false)} />}
  </div>
}
