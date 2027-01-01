import { useEffect, useState, type FormEvent } from "react"
import { FlaskConical, History as HistoryIcon, RotateCcw } from "lucide-react"
import { Badge, Button, Card, CardHeader, Input, Select, Table } from "./ui"
import { number, read, write } from "./api"

const fields = [
  ["code", "Код профиля"], ["channelId", "Идентификатор канала"], ["name", "Название"],
  ["queryFile", "Основной SQL-файл"], ["rowsSchema", "Схема строк"], ["rowsTable", "Таблица строк"],
  ["errorElement", "Признак ошибки"],
] as const
const keys = [["package", "Пакет"], ["order", "Документ"], ["event", "Событие"], ["item", "Строка"]] as const
const rules = [
  ["scheduleCheck", "M04 · Старт по расписанию", true],
  ["runCheck", "M05 · Длительность запуска", true],
  ["finalErrorCheck", "M06 · Окончательная ошибка", false],
  ["queueCheck", "M07 · Просрочка в очереди", true],
  ["reconciliationCheck", "M08 · Сверка с очередью", false],
] as const

type Profile = Record<(typeof fields)[number][0], string | null> & {
  keys: Record<(typeof keys)[number][0], string | null>
} & Partial<Record<(typeof rules)[number][0], { queryFile: string; thresholdMinutes?: number } | null>>
type Settings = { profiles: Profile[]; editable: boolean; revision: string }
type PreviewResult = {
  ok: boolean; sqlSkipped: boolean; message?: string; from?: string; to?: string
  packages?: number; completed?: number; channelRows?: number
  queueCount?: number | null; reconciliationExpected?: number | null; reconciliationMissing?: number | null
}
type AuditEntry = {
  versionId: string; savedAtUtc: string; author: string; action: string
  profileCode: string; summary: string; revision: string
}

const blank: Profile = {
  code: "", channelId: "", name: "", queryFile: "", rowsSchema: null, rowsTable: null, errorElement: null,
  keys: { package: null, order: "", event: "", item: "" },
}

function formatUtc(value: string) {
  const date = new Date(value)
  if (Number.isNaN(date.getTime())) return value
  const pad = (n: number) => String(n).padStart(2, "0")
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())} ${pad(date.getHours())}:${pad(date.getMinutes())}:${pad(date.getSeconds())}`
}

export function ProfileEditor() {
  const [settings, setSettings] = useState<Settings>()
  const [history, setHistory] = useState<AuditEntry[]>([])
  const [selection, select] = useState("")
  const [draft, setDraft] = useState<Profile>()
  const [revision, setRevision] = useState(0)
  const [busy, setBusy] = useState(false)
  const [previewBusy, setPreviewBusy] = useState(false)
  const [preview, setPreview] = useState<PreviewResult>()
  const [message, setMessage] = useState("")
  const [error, setError] = useState("")
  const creating = selection === ""

  useEffect(() => {
    const controller = new AbortController()
    Promise.all([
      read<Settings>("/api/route-settings", controller.signal),
      read<{ items: AuditEntry[] }>("/api/route-settings/history", controller.signal).catch(() => ({ items: [] })),
    ])
      .then(([result, hist]) => {
        if (!controller.signal.aborted) {
          setSettings(result)
          setHistory(hist.items)
          if (result.profiles.length && !selection) {
            select(result.profiles[0].code ?? "")
            setDraft(result.profiles[0])
          }
        }
      })
      .catch(reason => { if (!controller.signal.aborted) setError(reason.message) })
    return () => controller.abort()
  }, [revision])

  function choose(code: string) {
    select(code)
    setDraft(settings?.profiles.find(profile => profile.code === code) ?? blank)
    setPreview(undefined)
    setError("")
    setMessage("")
  }

  async function runPreview() {
    if (!draft || previewBusy || busy) return
    setPreviewBusy(true)
    setPreview(undefined)
    setError("")
    setMessage("")
    try {
      const response = await fetch("/api/route-settings/preview", {
        method: "POST",
        headers: { "Content-Type": "application/json", "X-AMSResolver-Edit": "1" },
        body: JSON.stringify({ profile: draft }),
      })
      const payload = await response.json().catch(() => null)
      if (!response.ok) throw new Error(payload?.error || `Ошибка проверки (${response.status}).`)
      setPreview(payload as PreviewResult)
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason))
    } finally {
      setPreviewBusy(false)
    }
  }

  async function rollback(versionId: string) {
    if (busy) return
    setBusy(true)
    setError("")
    setMessage("")
    try {
      await write(
        "/api/route-settings/rollback",
        { versionId, author: "Локальный администратор" },
        { method: "POST", headers: { "X-AMSResolver-Edit": "1" } },
      )
      setPreview(undefined)
      select("")
      setDraft(undefined)
      setRevision(v => v + 1)
      setMessage(`Выполнен откат к версии ${versionId}.`)
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason))
    } finally {
      setBusy(false)
    }
  }

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!settings?.editable || !draft || busy) return
    setBusy(true)
    setMessage("")
    setError("")
    try {
      await write(
        "/api/route-settings",
        { profile: draft, create: creating, revision: settings.revision },
        { method: "PUT", headers: { "X-AMSResolver-Edit": "1" } },
      )
      select(draft.code ?? "")
      setSettings(undefined)
      setRevision(value => value + 1)
      setMessage("Профиль сохранён. Предыдущая версия сохранена в истории для отката.")
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason))
    } finally {
      setBusy(false)
    }
  }

  return <>
    <Card className="profile-editor">
      <CardHeader>
        <div>
          <h2>Редактор профилей</h2>
          <p>Раздел предназначен для администраторов интеграции: здесь задаются SQL-запросы и ключи сверки маршрутов.</p>
        </div>
        {settings && !settings.editable && <p>Редактирование выключено в настройках сервиса или доступно только с этого узла.</p>}
        <Button disabled={busy} onClick={() => { setError(""); setMessage(""); setPreview(undefined); setSettings(undefined); setDraft(undefined); select(""); setRevision(value => value + 1) }}>Загрузить заново</Button>
      </CardHeader>
      {error && <p className="panel-notice" role="alert">{error}</p>}
      {message && <p className="panel-notice" role="status">{message}</p>}
      {preview && <div className="panel-notice" role="status">
        <strong>Предпросмотр выполнен успешно (без сохранения и без создания инцидентов)</strong>
        {preview.sqlSkipped ? <p>{preview.message}</p> : <p>
          Период {preview.from} — {preview.to} · Пакетов: <strong>{number(preview.packages)}</strong> ·
          С ответом: <strong>{number(preview.completed)}</strong> ·
          Строк: <strong>{number(preview.channelRows)}</strong>
          {preview.queueCount != null && <> · Просрочено в очереди: <strong>{number(preview.queueCount)}</strong></>}
          {preview.reconciliationExpected != null && <> · Сверка: {number(preview.reconciliationExpected)} (пропусков {number(preview.reconciliationMissing)})</>}
        </p>}
      </div>}
      {settings?.editable && <form onSubmit={save} className="profile-form">
        <fieldset disabled={busy}>
          <span className="check-filter">Профиль
            <Select
              ariaLabel="Профиль"
              value={selection}
              onChange={choose}
              options={[
                { value: "", label: "Создать новый профиль" },
                ...settings.profiles.map(profile => ({ value: profile.code ?? "", label: `${profile.code} · ${profile.name}` })),
              ]}
            />
          </span>
          {draft && <>
            <div className="profile-grid">
              {fields.map(([name, label], index) => <label key={name}>{label}
                <Input value={draft[name] ?? ""} readOnly={name === "code" && !creating} required={index < 4}
                  onChange={event => setDraft({ ...draft, [name]: event.target.value || null })} />
              </label>)}
            </div>
            <h3>Ключи сверки</h3>
            <div className="profile-grid">
              {keys.map(([name, label]) => <label key={name}>{label}
                <Input value={draft.keys[name] ?? ""} required={name !== "package"}
                  onChange={event => setDraft({ ...draft, keys: { ...draft.keys, [name]: event.target.value || null } })} />
              </label>)}
            </div>
            <h3>Правила</h3>
            <p>Укажите имена SQL-файлов, уже размещённых в каталоге Routes.</p>
            {rules.map(([name, label, timed]) => {
              const rule = draft[name]
              return <div key={name} className="profile-rule">
                <label className="check-filter"><input type="checkbox" checked={!!rule}
                  onChange={event => setDraft({ ...draft, [name]: event.target.checked ? { queryFile: "", ...(timed ? { thresholdMinutes: 60 } : {}) } : null })} />{label}</label>
                {rule && <div className="profile-grid">
                  <label>SQL-файл {label.slice(0, 3)}<Input required value={rule.queryFile}
                    onChange={event => setDraft({ ...draft, [name]: { ...rule, queryFile: event.target.value } })} /></label>
                  {timed && <label>Порог (мин)<Input required type="number" min={1} max={525600} value={rule.thresholdMinutes ?? 60}
                    onChange={event => setDraft({ ...draft, [name]: { ...rule, thresholdMinutes: Number(event.target.value) } })} /></label>}
                </div>}
              </div>
            })}
            <div className="analytics-controls" style={{ marginTop: 16 }}>
              <Button type="button" disabled={previewBusy || busy} onClick={runPreview}>
                <FlaskConical size={15} aria-hidden="true" /> {previewBusy ? "Проверка…" : "Проверить до сохранения"}
              </Button>
              <Button type="submit" variant="default" disabled={busy || previewBusy}>Сохранить профиль</Button>
            </div>
          </>}
        </fieldset>
      </form>}
    </Card>

    <Card>
      <CardHeader>
        <div>
          <h2><HistoryIcon size={16} aria-hidden="true" style={{ display: "inline", marginRight: 6 }} />История версий профилей</h2>
          <p>Автоматические резервные снимки перед каждым изменением. Можно откатить конфигурацию к любой предыдущей версии.</p>
        </div>
      </CardHeader>
      <Table aria-label="История версий профилей">
        <thead><tr><th>Дата и время</th><th>Автор</th><th>Действие</th><th>Описание</th><th>Версия</th><th /></tr></thead>
        <tbody>
          {history.length ? history.map(item => <tr key={item.versionId}>
            <td>{formatUtc(item.savedAtUtc)}</td>
            <td>{item.author}</td>
            <td><Badge tone={item.action === "rollback" ? "warn" : "neutral"}>
              {item.action === "create" ? "Создание" : item.action === "rollback" ? "Откат" : "Изменение"}
            </Badge></td>
            <td>{item.summary}</td>
            <td className="mono-code">{item.revision}</td>
            <td>{settings?.editable && <Button variant="ghost" disabled={busy} onClick={() => rollback(item.versionId)}>
              <RotateCcw size={14} aria-hidden="true" /> Откатить
            </Button>}</td>
          </tr>) : <tr><td colSpan={6} className="empty">История изменений пока пуста — первая запись появится после сохранения профиля.</td></tr>}
        </tbody>
      </Table>
    </Card>
  </>
}
