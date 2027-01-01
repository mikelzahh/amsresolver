import { useEffect, useRef, useState, type ReactNode } from "react"
import { FileCode2, X } from "lucide-react"
import { Badge, Button, Input, Select, Table } from "./ui"
import { databaseTime, key, number, read, type Route, type Channel, type PackageResult } from "./api"
import { channelTitle, getChannelCatalog } from "./labels"
import { ChannelDiagnosisDialog } from "./channel-diagnosis-dialog"
import { deliveryErrorsHref, evaluateHealth } from "./channel-logic"
import { PackageBodyDialog } from "./package-body-dialog"

export function PackageDialog({ channel, close, routes=[], initialId="", stale=false, pendingMinutes=5 }: {
  channel: Channel; close: () => void; routes?:Route[]; initialId?:string; stale?:boolean; pendingMinutes?:number
}) {
  const [diagnose,setDiagnose] = useState(false)
  const [copied,setCopied] = useState("")
  const health = evaluateHealth(channel,stale)
  const catalog = getChannelCatalog()
  const current = catalog.find(c=>key(c.channelId)===key(channel.channelId))
  const affected = catalog.filter(c=>c.dependsOn?.some(d=>key(d)===key(channel.channelId)))
  const related = routes.filter(r=>key(r.channelId)===key(channel.channelId))
  async function copy(value:string) {
    try { await navigator.clipboard.writeText(value); setCopied("Скопировано") }
    catch { setCopied("Буфер недоступен. Выделите текст вручную.") }
  }
  const dialog = useRef<HTMLDialogElement>(null)
  const [search, setSearch] = useState(initialId)
  const [request, setRequest] = useState({ id: initialId, profile: "" })
  const [result, setResult] = useState<PackageResult>()
  const [error, setError] = useState<string>()
  const [loading, setLoading] = useState(true)
  const [inspectDeliveryId, setInspectDeliveryId] = useState<string>()
  useEffect(() => { dialog.current?.showModal() }, [])
  useEffect(() => {
    const controller = new AbortController()
    const params = new URLSearchParams({ channel: channel.channelId })
    if (request.id) params.set("deliveryId", request.id)
    if (request.profile) params.set("profileCode", request.profile)
    setLoading(true)
    setError(undefined)
    setResult(undefined)
    void read<PackageResult>("/api/packages?" + params, controller.signal).then(data => {
      if (!controller.signal.aborted) setResult(data)
    }).catch(error => {
      if (!controller.signal.aborted) setError(error instanceof Error ? error.message : "Журнал недоступен.")
    }).finally(() => { if (!controller.signal.aborted) setLoading(false) })
    return () => controller.abort()
  }, [channel.channelId, request])

  const title = channelTitle(channel.channelId)
  let content: ReactNode = null
  if (loading) content = <p role="status">Загрузка пакетов…</p>
  else if (error) content = <p role="alert" className="panel-notice">{error}</p>
  else if (result?.packages.length) content = <>
    <p className="table-foot">Нажмите на любую строку пакета, чтобы посмотреть записи внутри, или кнопку JSON для просмотра содержимого.</p>
    <Table aria-label="Пакеты">
      <thead><tr><th>Номер пакета</th><th>Создан</th><th>Подготовлен</th><th>Ответ обработан</th><th>Ошибка</th><th /></tr></thead>
      <tbody>{result.packages.map(packet => <tr key={packet.deliveryId} className="clickable-row" onClick={() => { setSearch(packet.deliveryId); setRequest({ id: packet.deliveryId, profile: "" }) }}>
        <th scope="row">
          <Button variant="ghost" title="Показать строки внутри пакета" onClick={e => { e.stopPropagation(); setSearch(packet.deliveryId); setRequest({ id: packet.deliveryId, profile: "" }) }}>
            {packet.deliveryId}
          </Button>
        </th>
        <td>{databaseTime(packet.created)}</td><td>{databaseTime(packet.launched)}</td><td>{databaseTime(packet.completed)}</td>
        <td>{packet.hasError ? <Badge tone="bad">Есть</Badge> : "—"}</td>
        <td>
          <Button variant="ghost" onClick={e => { e.stopPropagation(); setInspectDeliveryId(packet.deliveryId) }}>
            <FileCode2 size={14} aria-hidden="true" /> JSON
          </Button>
        </td>
      </tr>)}</tbody>
    </Table>
  </>
  else if (result) content = <p>Пакеты не найдены.</p>

  return <dialog ref={dialog} onClose={close} className="package-dialog" aria-labelledby="package-heading">
    <div className="dialog-heading">
      <div>
        <h2 id="package-heading">Пакеты канала · {title}</h2>
        {title !== channel.channelId && <p className="mono-code">{channel.channelId}</p>}
      </div>
      <Button variant="ghost" aria-label="Закрыть" onClick={() => dialog.current?.close()}><X size={20} aria-hidden="true" /></Button>
    </div>
    <div className="dialog-content">
      <section className="channel-summary">
        <div><Badge tone={health.tone}>{health.label}</Badge> · {channel.direction==="incoming"?"Входящий":channel.direction==="outgoing"?"Исходящий":"Направление неизвестно"} · {channel.configurationConflict?"Конфликт настроек":channel.isDisabled?"Выключен":channel.hasFilter || channel.inCatalog?"Включён":"Нет настройки"}</div>
        <p>Последний пакет · {databaseTime(channel.lastPackageAt)}　Успешная обработка · {databaseTime(channel.lastCompletedAt)} (SQL)</p>
        <p>Пакетов за всю историю · {number(channel.packages)}　Ошибок пакетов · {number(channel.packageErrors)}　Ошибок приёма · {number(channel.intakeErrors)}</p>
        {channel.firstOpenErrorAt && <p>Первая из открытых ошибок · {databaseTime(channel.firstOpenErrorAt)}</p>}
        {channel.configurationConflict && <p>Сверьте направления и признаки отключения в настройках канала.</p>}
        {!!channel.pendingPackages && <div>Очередь · {number(channel.pendingPackages)} за сутки. Ожидание от {pendingMinutes} мин. Проверьте запуск и последнюю успешную обработку.
          <div className="queue-ids">{channel.pendingIds?.map(id=><Button variant="ghost" key={id} onClick={()=>{setSearch(id);setRequest({id,profile:""})}}>{id}</Button>)}</div></div>}
        <div className="channel-links">
          <a href={deliveryErrorsHref("packages","all",channel.channelId)}>Открытые ошибки пакетов ({number(channel.unresolvedPackageErrors)})</a>
          <a href={deliveryErrorsHref("wearego","all",channel.channelId)}>Ошибки приёма ({number(channel.unresolvedIntakeErrors)})</a>
          <a href={deliveryErrorsHref("packages","all",channel.channelId).replace("openOnly=1","openOnly=0")}>История ошибок</a>
          {channel.direction==="outgoing" && <a href={"#/channels?generation="+encodeURIComponent(channel.channelId)}>Генерация</a>}
          {related.map(r=><a key={r.code} href={"#/coverage?route="+encodeURIComponent(r.code)}>Сверка · {r.name}</a>)}
          <a href={"#/incidents?channel="+encodeURIComponent(channel.channelId)}>Инциденты</a>
          <Button variant="ghost" onClick={()=>setDiagnose(true)}>Диагностика</Button>
        </div>
        {current?.dependsOn?.length ? <p>Сначала проверьте · {current.dependsOn.map(channelTitle).join(", ")}</p> : null}
        {affected.length>0 && <p>Возможное влияние · {affected.map(c=>c.title).join(", ")}</p>}
        <div className="channel-links">
          <Button variant="ghost" onClick={()=>copy(channel.channelId)}>Копировать код</Button>
          <Button variant="ghost" onClick={()=>copy(window.location.href.split("#")[0]+"#/channels?"+new URLSearchParams({channel:channel.channelId,...(request.id?{delivery:request.id}:{})}))}>Копировать ссылку</Button>
          <span role="status">{copied}</span>
        </div>
      </section>
      {diagnose && <ChannelDiagnosisDialog channelId={channel.channelId} direction={channel.direction} label={title} initialDays={7} close={()=>setDiagnose(false)} />}
      <form className="filter-bar" onSubmit={event => { event.preventDefault(); setRequest({ id: search.trim(), profile: "" }) }}>
        <Input aria-label="Номер пакета" placeholder="Номер пакета (например, 3386104)" value={search} onChange={event => setSearch(event.target.value)} inputMode="numeric" pattern="[0-9]+" />
        <Button type="submit" variant="default">Найти пакет</Button>
        <Button onClick={() => { setSearch(""); setRequest({ id: "", profile: "" }) }}>Последние пакеты</Button>
      </form>
      {content}
      {request.id && (result?.profiles.length ?? 0) > 1 && <div className="profile-picker"><span>Профиль строк</span>
        <Select
          ariaLabel="Профиль строк"
          value={request.profile}
          onChange={val => setRequest({ id: request.id, profile: val })}
          options={[
            { value: "", label: "Выберите профиль" },
            ...(result?.profiles.map(profile => ({ value: profile.code, label: profile.name })) ?? []),
          ]}
        />
      </div>}
      {result?.lines && <section className="package-lines"><h3>Строки пакета № {request.id}</h3>
        {result.lines.error ? <p>{result.lines.error}</p> : result.lines.rows.length ? <Table aria-label="Строки пакета">
          <thead><tr><th>Событие</th><th>Строка</th><th>Документ или наряд</th><th>Ошибка</th></tr></thead>
          <tbody>{result.lines.rows.map((row, index) => <tr key={index}><td>{row.event ?? "—"}</td><td>{row.item ?? "—"}</td><td>{row.document ?? "—"}</td><td>{row.hasError ? "Есть" : "—"}</td></tr>)}</tbody>
        </Table> : <p>Строки не найдены.</p>}
        {result.lines.truncated && <p>Показана только часть строк пакета.</p>}
      </section>}
    </div>
    {inspectDeliveryId && <PackageBodyDialog
      channel={channel.channelId}
      deliveryId={inspectDeliveryId}
      close={() => setInspectDeliveryId(undefined)}
    />}
  </dialog>
}
