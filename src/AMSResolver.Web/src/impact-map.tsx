import { useLayoutEffect, useMemo, useRef, useState } from "react"
import { Play, Search } from "lucide-react"
import { Badge, Button, Card, CardHeader, type Tone } from "./ui"
import { key, number, type Channel, type ChannelCatalogEntry, type QueueBlockageEntry } from "./api"
import { evaluateHealth, needsAttention } from "./channel-logic"
import { ChannelDiagnosisDialog } from "./channel-diagnosis-dialog"

type DependencyNode = {
  id: string
  label: string
  role: "reference" | "document"
  dependsOn: string[]
}

type Contour = {
  name: string
  description: string
  nodes: DependencyNode[]
}

type NodeHealth = {
  tone: Tone
  label: string
  problem: boolean
  unresolvedErrors: number
  channel?: Channel
  blockage?: QueueBlockageEntry
}

type GraphEdge = {
  key: string
  fromId: string
  toId: string
  path: string
  isBad: boolean
  isWarn: boolean
}

function buildContours(catalog?: ChannelCatalogEntry[]): Contour[] {
  if (!catalog || catalog.length === 0) return []
  const map = new Map<string, Contour>()
  for (const item of catalog) {
    if (!item.contour) continue
    let contour = map.get(item.contour)
    if (!contour) {
      contour = { name: item.contour, description: item.contourDescription ?? "", nodes: [] }
      map.set(item.contour, contour)
    }
    contour.nodes.push({
      id: item.channelId,
      label: item.title,
      role: item.role === "reference" ? "reference" : "document",
      dependsOn: item.dependsOn ?? [],
    })
  }
  return Array.from(map.values())
}

function computeColumns(nodes: DependencyNode[]): DependencyNode[][] {
  const inContour = new Map(nodes.map(n => [key(n.id), n]))
  const memo = new Map<string, number>()

  function levelOf(id: string, visiting = new Set<string>()): number {
    const k = key(id)
    if (memo.has(k)) return memo.get(k)!
    if (visiting.has(k)) return 0
    visiting.add(k)
    const node = inContour.get(k)
    if (!node) return 0
    let maxDep = -1
    for (const dep of node.dependsOn) {
      const dk = key(dep)
      if (inContour.has(dk)) {
        maxDep = Math.max(maxDep, levelOf(dep, visiting))
      }
    }
    const level = maxDep + 1
    memo.set(k, level)
    return level
  }

  const maxLevel = nodes.reduce((acc, n) => Math.max(acc, levelOf(n.id)), 0)
  const columns: DependencyNode[][] = Array.from({ length: maxLevel + 1 }, () => [])
  for (const n of nodes) {
    columns[levelOf(n.id)].push(n)
  }
  return columns.filter(col => col.length > 0)
}

function columnLabel(index: number, total: number, nodes: DependencyNode[]): string {
  const allRefs = nodes.every(n => n.role === "reference")
  const allDocs = nodes.every(n => n.role === "document")
  if (index === 0) return allRefs ? "Источники (справочники)" : "Уровень 1 · База"
  if (index === total - 1) return allDocs ? "Итоговые документы / ответы" : `Уровень ${index + 1}`
  if (allRefs) return `Уровень ${index + 1} · Справочники`
  if (allDocs) return `Уровень ${index + 1} · Документы`
  return `Уровень ${index + 1}`
}

function ContourGraph({
  contour,
  ownHealth,
  findImpactedBy,
  onSelectNode,
}: {
  contour: Contour
  ownHealth: (id: string) => NodeHealth
  findImpactedBy: (id: string) => string[]
  onSelectNode: (node: { channelId: string; label: string; direction: Channel["direction"] }) => void
}) {
  const stageRef = useRef<HTMLDivElement>(null)
  const nodeRefs = useRef(new Map<string, HTMLDivElement>())
  const [edges, setEdges] = useState<GraphEdge[]>([])
  const [svgSize, setSvgSize] = useState({ width: 0, height: 0 })
  const [hoveredKey, setHoveredKey] = useState<string | null>(null)

  const columns = useMemo(() => computeColumns(contour.nodes), [contour.nodes])
  const nodeKeys = useMemo(() => new Set(contour.nodes.map(n => key(n.id))), [contour.nodes])
  const markerPrefix = useMemo(() => "arrow-" + contour.name.replace(/[^a-zA-Z0-9]+/g, "-"), [contour.name])

  const relatedKeys = useMemo(() => {
    if (!hoveredKey) return null
    const related = new Set<string>([hoveredKey])
    const inContour = new Map(contour.nodes.map(n => [key(n.id), n]))

    const walkUp = (k: string) => {
      const node = inContour.get(k)
      if (!node) return
      for (const dep of node.dependsOn) {
        const dk = key(dep)
        if (nodeKeys.has(dk) && !related.has(dk)) {
          related.add(dk)
          walkUp(dk)
        }
      }
    }

    const walkDown = (k: string) => {
      for (const node of contour.nodes) {
        const nk = key(node.id)
        if (node.dependsOn.some(dep => key(dep) === k) && !related.has(nk)) {
          related.add(nk)
          walkDown(nk)
        }
      }
    }

    walkUp(hoveredKey)
    walkDown(hoveredKey)
    return related
  }, [hoveredKey, contour.nodes, nodeKeys])

  useLayoutEffect(() => {
    const stage = stageRef.current
    if (!stage) return

    function measure() {
      const container = stageRef.current
      if (!container) return
      const stageRect = container.getBoundingClientRect()
      const width = Math.max(container.scrollWidth, Math.ceil(stageRect.width))
      const height = Math.max(container.scrollHeight, Math.ceil(stageRect.height))
      setSvgSize({ width, height })

      const nextEdges: GraphEdge[] = []
      for (const node of contour.nodes) {
        const targetKey = key(node.id)
        const targetEl = nodeRefs.current.get(targetKey)
        if (!targetEl) continue
        const targetRect = targetEl.getBoundingClientRect()
        const x2 = targetRect.left - stageRect.left + container.scrollLeft
        const y2 = targetRect.top - stageRect.top + container.scrollTop + targetRect.height / 2

        for (const dep of node.dependsOn) {
          const sourceKey = key(dep)
          if (!nodeKeys.has(sourceKey)) continue
          const sourceEl = nodeRefs.current.get(sourceKey)
          if (!sourceEl) continue
          const sourceRect = sourceEl.getBoundingClientRect()
          const x1 = sourceRect.right - stageRect.left + container.scrollLeft
          const y1 = sourceRect.top - stageRect.top + container.scrollTop + sourceRect.height / 2
          const dx = Math.max(24, (x2 - x1) * 0.5)
          const path = x2 >= x1
            ? `M ${x1} ${y1} C ${x1 + dx} ${y1}, ${x2 - dx} ${y2}, ${x2} ${y2}`
            : `M ${x1} ${y1} C ${x1 + 30} ${y1 + 40}, ${x2 - 30} ${y2 + 40}, ${x2} ${y2}`

          const srcHealth = ownHealth(dep)
          const tgtHealth = ownHealth(node.id)
          nextEdges.push({
            key: `${sourceKey}->${targetKey}`,
            fromId: sourceKey,
            toId: targetKey,
            path,
            isBad: srcHealth.tone === "bad" || tgtHealth.tone === "bad",
            isWarn: srcHealth.tone === "warn" || tgtHealth.tone === "warn",
          })
        }
      }
      setEdges(nextEdges)
    }

    measure()
    const observer = new ResizeObserver(measure)
    observer.observe(stage)
    window.addEventListener("resize", measure)
    return () => {
      observer.disconnect()
      window.removeEventListener("resize", measure)
    }
  }, [contour.nodes, nodeKeys, ownHealth])

  return <section className="impact-contour">
    <div className="impact-contour-head">
      <h3>{contour.name}</h3>
      <p>{contour.description}</p>
    </div>

    <div className="graph-stage" ref={stageRef}>
      {svgSize.width > 0 && edges.length > 0 && (
        <svg className="graph-svg" width={svgSize.width} height={svgSize.height} aria-hidden="true">
          <defs>
            <marker id={`${markerPrefix}-default`} viewBox="0 0 10 10" refX="8" refY="5" markerWidth="6" markerHeight="6" orient="auto-start-reverse">
              <path d="M 0 1.5 L 8 5 L 0 8.5 z" fill="#bfbfbf" />
            </marker>
            <marker id={`${markerPrefix}-active`} viewBox="0 0 10 10" refX="8" refY="5" markerWidth="6" markerHeight="6" orient="auto-start-reverse">
              <path d="M 0 1.5 L 8 5 L 0 8.5 z" fill="#1677ff" />
            </marker>
            <marker id={`${markerPrefix}-bad`} viewBox="0 0 10 10" refX="8" refY="5" markerWidth="6" markerHeight="6" orient="auto-start-reverse">
              <path d="M 0 1.5 L 8 5 L 0 8.5 z" fill="#ff4d4f" />
            </marker>
          </defs>
          {edges.map(edge => {
            const active = relatedKeys ? relatedKeys.has(edge.fromId) && relatedKeys.has(edge.toId) : false
            const dimmed = relatedKeys ? !active : false
            const cls = [
              "graph-edge",
              edge.isBad ? "graph-edge-bad" : "",
              active ? (edge.isBad ? "graph-edge-bad-active" : "graph-edge-active") : "",
              dimmed ? "graph-edge-dimmed" : "",
            ].filter(Boolean).join(" ")
            const markerId = edge.isBad ? `${markerPrefix}-bad` : active ? `${markerPrefix}-active` : `${markerPrefix}-default`
            return <path key={edge.key} d={edge.path} className={cls} markerEnd={`url(#${markerId})`} />
          })}
        </svg>
      )}

      <div className="graph-columns">
        {columns.map((col, colIndex) => (
          <div key={colIndex} className="graph-column">
            <div className="impact-layer-title">{columnLabel(colIndex, columns.length, col)}</div>
            {col.map(node => {
              const nk = key(node.id)
              const health = ownHealth(node.id)
              const impactedBy = findImpactedBy(node.id)
              const tone: Tone = health.tone === "bad" ? "bad" : impactedBy.length > 0 && health.tone === "good" ? "warn" : health.tone
              const statusText = health.tone === "bad" ? health.label
                : impactedBy.length > 0 && health.tone === "good" ? `Возможное влияние (${impactedBy.join(", ")})`
                  : health.label
              const isHighlighted = relatedKeys ? relatedKeys.has(nk) : false
              const isDimmed = relatedKeys ? !isHighlighted : false
              const nodeClass = [
                "impact-node",
                "impact-node-" + tone,
                isHighlighted && hoveredKey ? "impact-node-highlight" : "",
                isDimmed ? "impact-node-dimmed" : "",
              ].filter(Boolean).join(" ")

              return <div
                key={node.id}
                ref={el => {
                  if (el) nodeRefs.current.set(nk, el)
                  else nodeRefs.current.delete(nk)
                }}
                className={nodeClass}
                onMouseEnter={() => setHoveredKey(nk)}
                onMouseLeave={() => setHoveredKey(null)}
                onFocus={() => setHoveredKey(nk)}
                onBlur={() => setHoveredKey(null)}
              >
                <div className="impact-node-top">
                  <strong><a className="row-link" href={"#/channels?channel="+encodeURIComponent(node.id)}>{node.label}</a></strong>
                  <Badge tone={tone}>{statusText}</Badge>
                </div>
                {impactedBy.length > 0 && health.tone !== "good" && <small className="cell-note">
                  Проверьте источник · {impactedBy.join(", ")}
                </small>}
                {(health.unresolvedErrors > 0 || health.channel?.direction === "outgoing") && <div className="impact-node-actions">
                  {health.channel && health.unresolvedErrors > 0 && <Button variant="ghost" onClick={() => onSelectNode({
                    channelId: health.channel!.channelId,
                    label: node.label,
                    direction: health.channel!.direction,
                  })}>
                    <Search size={14} aria-hidden="true" /> {health.channel.direction === "outgoing" ? "Ошибки отправки" : "Разобрать приём"}
                  </Button>}
                  {health.channel?.direction === "outgoing" && <a className="ghost-link-button" href={"#/channels?generation=" + encodeURIComponent(health.channel.channelId)}>
                    <Play size={14} aria-hidden="true" /> Генерация
                  </a>}
                </div>}
              </div>
            })}
          </div>
        ))}
      </div>
    </div>
  </section>
}

export function ImpactMap({ channels, channelCatalog, blockages, unresolvedByChannel, days }: {
  channels: Channel[]
  channelCatalog?: ChannelCatalogEntry[]
  blockages: QueueBlockageEntry[]
  unresolvedByChannel?: Record<string, number>
  days: number
}) {
  const [selectedNode, setSelectedNode] = useState<{ channelId: string; label: string; direction: Channel["direction"] }>()
  const contours = useMemo(() => buildContours(channelCatalog), [channelCatalog])
  const byKey = useMemo(() => new Map(channels.map(channel => [key(channel.channelId), channel])), [channels])
  const blockageByKey = useMemo(() => new Map(blockages.map(item => [key(item.channelId), item])), [blockages])
  const allNodes = useMemo(
    () => new Map(contours.flatMap(contour => contour.nodes).map(node => [key(node.id), node])),
    [contours],
  )

  const ownHealth = useMemo(() => (id: string): NodeHealth => {
    const normalized = key(id)
    const channel = byKey.get(normalized)
    const blockage = blockageByKey.get(normalized)
    const unresolved = unresolvedByChannel ? (unresolvedByChannel[normalized] ?? 0) : 0
    if (blockage) {
      return {
        tone: "bad",
        label: blockage.queuedBehind > 0 ? `Задержан · ждут ${number(blockage.queuedBehind)}` : "Есть ошибка",
        problem: true,
        unresolvedErrors: Math.max(unresolved, blockage.unresolvedErrors),
        channel,
        blockage,
      }
    }
    if (!channel) return { tone: "neutral", label: "Нет данных", problem: false, unresolvedErrors: 0 }
    const current = evaluateHealth(channel)
    if (unresolvedByChannel == null) return { tone:"neutral", label:"Нет среза аналитики", problem:false, unresolvedErrors:0, channel }
    return {
      tone: unresolved && current.tone === "good" ? "warn" : current.tone,
      label: unresolved ? current.label+" · за период "+number(unresolved) : current.label,
      problem: needsAttention(current) || unresolved>0,
      unresolvedErrors: unresolved,
      channel
    }
  }, [byKey, blockageByKey, unresolvedByChannel])

  function findImpactedBy(id: string, visited = new Set<string>()): string[] {
    const normalized = key(id)
    if (visited.has(normalized)) return []
    visited.add(normalized)
    const node = allNodes.get(normalized)
    if (!node) return []
    const causes: string[] = []
    for (const depId of node.dependsOn) {
      const depHealth = ownHealth(depId)
      if (depHealth.problem) {
        causes.push(allNodes.get(key(depId))?.label.split(" · ")[0] ?? depId)
      } else {
        causes.push(...findImpactedBy(depId, visited))
      }
    }
    return [...new Set(causes)]
  }

  return <Card id="impact-map">
    <CardHeader>
      <div>
        <h2>Карта зависимостей маршрутов</h2>
        <p>Выберите канал мышью или клавишей Tab. Связи показывают возможное влияние. Ошибки за {days} дн. рассчитаны по журналу AMOS.</p>
      </div>
    </CardHeader>
    {contours.length === 0 ? (
      <p className="table-foot">В каталоге пока нет настроенных связей.</p>
    ) : (
      <div className="impact-contours">
        {contours.map(contour => (
          <ContourGraph
            key={contour.name}
            contour={contour}
            ownHealth={ownHealth}
            findImpactedBy={findImpactedBy}
            onSelectNode={setSelectedNode}
          />
        ))}
      </div>
    )}
    {selectedNode && <ChannelDiagnosisDialog
      channelId={selectedNode.channelId}
      label={selectedNode.label}
      direction={selectedNode.direction}
      initialDays={days}
      close={() => setSelectedNode(undefined)}
    />}
  </Card>
}
