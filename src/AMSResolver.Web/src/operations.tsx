import { ProfileEditor } from "./profile-editor"
import { useEffect, useState } from "react"
import { Badge, Button, Card, CardHeader, Table } from "./ui"
import { key, read, type Channel, type Route } from "./api"

type Entry = { id: number; rule: string; checkKey: string; detail: string | null }
type Poll = Entry & { observedAt: string; succeeded: boolean }
type Incident = Entry & { openedAt: string; lastFailureAt: string; resolvedAt: string | null }

function utc(value: string) {
  return new Date(/(?:Z|[+-]\d\d:\d\d)$/i.test(value) ? value : value + "Z").toLocaleString("ru-RU")
}

export function History({ incidents }: { incidents: boolean }) {
  const title = incidents ? "Инциденты" : "История опросов"
  const [limit, setLimit] = useState(50)
  const [revision, refresh] = useState(0)
  const [result, setResult] = useState<{ rows: (Poll | Incident)[]; error?: string }>()
  const [onlyOpen, setOnlyOpen] = useState(false)
  useEffect(() => {
    const controller = new AbortController()
    const endpoint = incidents ? "/api/incidents" : "/api/history/polls"
    read<(Poll | Incident)[]>(endpoint + "?limit=" + limit, controller.signal)
      .then(rows => { if (!controller.signal.aborted) setResult({ rows }) })
      .catch(error => { if (!controller.signal.aborted) setResult({ rows: [], error: error.message }) })
    return () => controller.abort()
  }, [incidents, limit, revision])
  const rows = result?.rows.filter(row => !incidents || !onlyOpen || ("resolvedAt" in row && !row.resolvedAt))
  return <>
    <h1>{title}</h1>
    <Card>
      <CardHeader><div className="filter-bar">
        <label>Последние записи <select className="field" value={limit} onChange={event => { setResult(undefined); setLimit(Number(event.target.value)) }}>
          {[50, 100, 200].map(value => <option key={value}>{value}</option>)}
        </select></label>
        {incidents && <label><input type="checkbox" checked={onlyOpen} onChange={event => setOnlyOpen(event.target.checked)} /> Только открытые</label>}
        <Button onClick={() => { setResult(undefined); refresh(value => value + 1) }}>Обновить</Button>
      </div></CardHeader>
      {!result || result.error || !rows?.length ? <CardHeader><p role="status">{!result ? "Загрузка…" : result.error ?? "В выбранной выборке записей нет."}</p></CardHeader> :
        <Table aria-label={title}>
          <thead><tr><th>Правило</th><th>Проверка</th><th>{incidents ? "Открыт" : "Время опроса"}</th>
            {incidents && <><th>Последний сбой</th><th>Закрыт</th></>}<th>Состояние</th><th>Подробности</th></tr></thead>
          <tbody>{rows.map(row => <tr key={row.id}><td>{row.rule}{incidents && <small> · #{row.id}</small>}</td><td>{row.checkKey}</td>
            {"openedAt" in row ? <>
              <td>{utc(row.openedAt)}</td><td>{utc(row.lastFailureAt)}</td><td>{row.resolvedAt ? utc(row.resolvedAt) : "—"}</td>
              <td><Badge tone={row.resolvedAt ? "good" : "bad"}>{row.resolvedAt ? "Закрыт" : "Открыт"}</Badge></td>
            </> : <><td>{utc(row.observedAt)}</td><td><Badge tone={row.succeeded ? "good" : "bad"}>{row.succeeded ? "Успешно" : "Ошибка"}</Badge></td></>}
            <td>{row.detail ?? "—"}</td></tr>)}</tbody>
        </Table>}
    </Card>
  </>
}

export function ChannelSettings({ routes, channels, error }: { routes: Route[]; channels: Channel[]; error: string | null }) {
  const [selection, select] = useState("")
  const route = routes.find(item => item.code === selection) ?? routes[0]
  const channel = channels.find(item => route && key(item.channelId) === key(route.channelId))
  return <>
    <h1>Каналы и правила</h1>
    <Card>
      <CardHeader>
        <p>Профили загружаются из каталога Routes на сервере.</p>
        {error && <p role="alert">{error}</p>}
        {route ? <label>Профиль <select className="field" value={route.code} onChange={event => select(event.target.value)}>
          {routes.map(item => <option key={item.code} value={item.code}>{item.code} · {item.name}</option>)}
        </select></label> : !error && <p>Нет доступных профилей.</p>}
      </CardHeader>
      {route && <Table aria-label="Настройки профиля">
        <thead><tr><th>Параметр</th><th>Значение</th></tr></thead>
        <tbody>
          <tr><td>Канал</td><td>{route.channelId}</td></tr>
          <tr><td>Состояние канала</td><td>{!channel || channel.configurationConflict || !channel.inCatalog ? "Не определено" : channel.isDisabled ? "Выключен" : "Включён"}</td></tr>
          {([["package", "Пакет"], ["order", "Документ"], ["event", "Событие"], ["item", "Строка"]] as const).map(([field, label]) =>
            <tr key={field}><td>Ключ · {label}</td><td>{route.keys?.[field] ?? "—"}</td></tr>)}
          {route.rules?.map(rule => <tr key={rule.code}><td>{rule.code} · {rule.name}</td><td>
            {rule.enabled ? (rule.thresholdMinutes == null ? "Настроено" : rule.thresholdMinutes + " мин") : "Не настроено"}
          </td></tr>)}
        </tbody>
      </Table>}
    </Card>
    <ProfileEditor />
  </>
}
