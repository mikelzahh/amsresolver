import { ResolveNeeded, type GenerationBlock } from "./diagnostics"
import { useEffect, useRef, useState, type FormEvent } from "react"
import { databaseTime, number, read } from "./api"
import { channelTitle } from "./labels"
import { PackageBodyDialog } from "./package-body-dialog"
import { Badge, Button, Card, CardHeader, Input, Table } from "./ui"

type Package = { deliveryId: string; created: string; launched: string | null; completed: string | null; hasError: boolean; totalPackages: number; orderStageMask?: number }
type ChannelTrace = { channelId: string; incoming?: boolean; matchScope?: string; inSelection: boolean | null; selectionError: number | null; packages: Package[]; journalError: number | null; block?: GenerationBlock | null }
type Trace = { workOrderId: string | null; ambiguous: boolean; channels: ChannelTrace[] }

const orderStages = [
  { flag: 1, title: "Наряд выдан", state: "Черновик" },
  { flag: 2, title: "Выполнен в АС ТОиР, ожидает нормализации или контроля", state: "Обновлённый черновик" },
  { flag: 4, title: "Контроль пройден", state: "Закрытие" },
]

function formatChannelLabel(channel: ChannelTrace) {
  return channelTitle(channel.channelId)
}

function channelStatus(channel: ChannelTrace) {
  if (channel.journalError != null || channel.matchScope === "unsupported") return ["warn", "Не удалось проверить"] as const
  if (channel.incoming) return ["neutral", "Не получено"] as const
  if (channel.inSelection == null) return ["warn", "Не удалось проверить"] as const
  return channel.inSelection ? ["warn", "Не отправлено"] as const : ["neutral", "Нечего отправлять"] as const
}

export function WorkOrderTrace() {
  const [selectedPackage, selectPackage] = useState<{ channel: string; deliveryId: string }>()
  const [input, setInput] = useState(() => new URLSearchParams(window.location.hash.split("?")[1]).get("wono") ?? "")
  const [result, setResult] = useState<{ wono: string; trace: Trace }>()
  const [error, setError] = useState("")
  const [busy, setBusy] = useState(false)
  const request = useRef<AbortController | null>(null)
  useEffect(() => () => request.current?.abort(), [])

  async function runTrace(wono: string) {
    if (!wono) return
    request.current?.abort()
    const controller = new AbortController()
    request.current = controller
    setBusy(true)
    setError("")
    setResult(undefined)
    try {
      const trace = await read<Trace>("/api/work-orders/trace?" + new URLSearchParams({ wono }), controller.signal)
      if (!controller.signal.aborted) setResult({ wono, trace })
    } catch (reason) {
      if (!controller.signal.aborted) setError(reason instanceof Error ? reason.message : String(reason))
    } finally {
      if (!controller.signal.aborted) setBusy(false)
    }
  }

  useEffect(() => {
    const sync = () => {
      const wono = new URLSearchParams(window.location.hash.split("?")[1]).get("wono")?.trim()
      if (wono) {
        setInput(wono)
        void runTrace(wono)
      }
    }
    sync()
    window.addEventListener("hashchange", sync)
    return () => { request.current?.abort(); window.removeEventListener("hashchange", sync) }
  }, [])

  function search(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const wono = input.trim()
    if (!wono || busy) return
    void runTrace(wono)
  }

  const visibleChannels = result?.trace.channels.filter(channel =>
    channel.incoming || channel.packages.length > 0 || channel.inSelection !== false ||
    channel.journalError != null || channel.selectionError != null
  ) ?? []

  return <>
    <h1>Проверка по наряду</h1>
    <Card>
      <form className="filter-bar" onSubmit={search}>
        <label className="check-filter">Номер наряда в AMOS
          <Input
            required
            maxLength={100}
            placeholder="Например: РЯБ2633721 или НЯК/26/34092"
            value={input}
            onChange={event => setInput(event.target.value)}
          />
        </label>
        <Button type="submit" variant="default" disabled={busy || !input.trim()}>Проверить обмен</Button>
      </form>
      {!result && !busy && !error && <p className="table-foot">Введите номер наряда из АС ТОиР (AMOS), чтобы увидеть всю историю его отправки в 1С, АСД и АЛТАН.</p>}
      {busy && <p className="table-foot" role="status">Проверяем обмен…</p>}
      {error && <p className="panel-notice" role="alert">{error}</p>}
      {result && (result.trace.ambiguous || !result.trace.workOrderId) && <p className="table-foot" role="status">
        {result.trace.ambiguous ? "В AMOS несколько нарядов с таким номером." : "Наряд с таким номером не найден."}
      </p>}
      {result?.trace.workOrderId && <>
        <CardHeader><div><h2>Наряд {result.wono}</h2>
          <p>Документ найден · {result.trace.workOrderId}. Получение не подтверждено без отдельного ответа целевой системы.</p></div></CardHeader>
        {visibleChannels.length === 0 && <p className="table-foot">По наряду нет данных к выгрузке и зарегистрированных пакетов.</p>}
        {visibleChannels.length > 0 && <Table className="work-order-table" aria-label="Обмен по наряду">
          <colgroup><col /><col /><col /><col /><col /></colgroup>
          <thead><tr><th>Канал</th><th>Пакет</th><th>Создан</th><th>Этап наряда</th><th>Состояние</th></tr></thead>
          {visibleChannels.map(channel => {
            const [tone, status] = channelStatus(channel)
            const label = formatChannelLabel(channel)
            const total = channel.packages[0]?.totalPackages ?? 0
            return <tbody key={channel.channelId}>
              {channel.packages.length ? channel.packages.map((packet, index) => <tr key={packet.deliveryId}>
                {index === 0 && <th scope="rowgroup" rowSpan={channel.packages.length}>{label}
                  {channel.matchScope === "equipment" && <small className="cell-note">Оборудование по наряду</small>}
                </th>}
                <td><button type="button" className="row-link" onClick={() => selectPackage({ channel: channel.channelId, deliveryId: packet.deliveryId })}>{packet.deliveryId}</button></td>
                <td>{databaseTime(packet.created)}</td>
                <td>{channel.matchScope === "orderStages" ?
                  packet.orderStageMask ? orderStages.filter(stage => (packet.orderStageMask ?? 0) & stage.flag).map(stage =>
                    <div key={stage.flag}>{stage.title}<small className="cell-note">{stage.state}</small></div>) : "Этап не определён" : "—"}</td>
                <td><Badge tone={packet.hasError ? "bad" : channel.incoming || packet.completed ? "good" : "warn"}>
                  {packet.hasError ? "Ошибка обработки" : channel.incoming ? "Зарегистрирован входящий" : packet.completed ? "Обработка завершена" :
                    packet.launched ? "Ожидает завершения обработки" : "Ожидает запуска"}
                </Badge>
                {packet.launched && <small className="cell-note">Запуск · {databaseTime(packet.launched)}</small>}
                {packet.completed && <small className="cell-note">Завершение · {databaseTime(packet.completed)}</small>}
                {packet.hasError && <small className="cell-note"><a className="row-link" href={"#/channels?"+new URLSearchParams({channel:channel.channelId,delivery:packet.deliveryId})}>Проверить строки пакета</a></small>}</td>
              </tr>) : <tr>
                <th scope="row">{label}</th><td>—</td><td>—</td><td>—</td>
                <td><Badge tone={tone}>{status}</Badge>
                  {status === "Не отправлено" && !channel.block?.count &&
                    <small className="cell-note">Данные есть в отборе, но пакет ещё не сформирован.</small>}
                </td>
              </tr>}
              {(Boolean(channel.block?.count || channel.block?.error) || total > channel.packages.length) &&
                <tr className="work-order-note"><td colSpan={5}>
                  <ResolveNeeded block={channel.block} channel={channel.channelId} onInspect={deliveryId => selectPackage({ channel: channel.channelId, deliveryId })} />
                  {total > channel.packages.length && <small>Показано {channel.packages.length} из {number(total)} пакетов.</small>}
                </td></tr>}
            </tbody>
          })}
        </Table>}
      </>}
    </Card>
    {selectedPackage && <PackageBodyDialog {...selectedPackage} close={() => selectPackage(undefined)} />}
  </>
}
