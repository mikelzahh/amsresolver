import { useEffect, useRef, useState } from "react"
import { Search, X } from "lucide-react"
import { channelMatchesSearch, channelTitle } from "./labels"
import type { Channel, Route } from "./api"
import { Button, Input } from "./ui"

export function GlobalSearch({ channels, routes }: { channels: Channel[]; routes: Route[] }) {
  const dialog = useRef<HTMLDialogElement>(null)
  const input = useRef<HTMLInputElement>(null)
  const [query, setQuery] = useState("")
  const [selected, setSelected] = useState("")
  function show() {
    if (document.querySelector("dialog[open]")) return
    dialog.current?.showModal()
    input.current?.focus()
    input.current?.select()
  }
  useEffect(() => {
    function keyboard(e: KeyboardEvent) {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "k") { e.preventDefault(); show() }
    }
    const close = () => dialog.current?.close()
    window.addEventListener("keydown",keyboard)
    window.addEventListener("hashchange",close)
    return () => {
      window.removeEventListener("keydown",keyboard)
      window.removeEventListener("hashchange",close)
    }
  },[])
  const value = query.trim()
  const numeric = /^\d{1,28}$/.test(value)
  const matches = channels.filter(c => channelMatchesSearch(c.channelId,value))
  const profiles = routes.filter(r => (r.code+" "+r.name).toLowerCase().includes(value.toLowerCase()))
  return <>
    <button className="header-icon-btn" title="Поиск (Ctrl+K)" aria-label="Поиск (Ctrl+K)" onClick={show}><Search size={17}/></button>
    <dialog ref={dialog} className="search-dialog" aria-label="Быстрый переход">
      <div className="dialog-heading">
        <h2>Быстрый переход</h2>
        <Button aria-label="Закрыть поиск" variant="ghost" onClick={()=>dialog.current?.close()}><X size={18}/></Button>
      </div>
      <div className="search-results">
        <Input ref={input} value={query} onChange={e=>setQuery(e.target.value)} maxLength={100}
          aria-label="Поиск по системе" placeholder="Канал, маршрут, наряд, пакет или инцидент"/>
        {matches.length>0 && <><h3>Каналы · {matches.length}</h3>
          {matches.slice(0,8).map(c=><a key={c.channelId} href={"#/channels?channel="+encodeURIComponent(c.channelId)}>{channelTitle(c.channelId)}</a>)}</>}
        {value && <>
          {profiles.length>0 && <><h3>Маршруты</h3>{profiles.slice(0,8).map(r=>
            <a key={r.code} href={"#/coverage?route="+encodeURIComponent(r.code)}>{r.code} · {r.name}</a>)}</>}
          <h3>Проверить по номеру</h3>
          <a href={"#/work-order?wono="+encodeURIComponent(value)}>Наряд {value}</a>
          {numeric && <>
            <a href={"#/incidents?id="+value}>Инцидент № {value}</a>
            <label>Пакет № {value} · выберите канал
              <select className="field" value={selected} onChange={e=>setSelected(e.target.value)}>
                <option value="">Не выбран</option>
                {channels.map(c=><option key={c.channelId} value={c.channelId}>{channelTitle(c.channelId)}</option>)}
              </select>
            </label>
            {selected && <a href={"#/channels?"+new URLSearchParams({channel:selected,delivery:value})}>Открыть пакет № {value}</a>}
          </>}
        </>}
      </div>
    </dialog>
  </>
}
