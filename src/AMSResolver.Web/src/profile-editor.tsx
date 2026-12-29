import { useEffect, useState, type FormEvent } from "react"
import { Button, Card, CardHeader, Input } from "./ui"
import { read } from "./api"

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
const blank: Profile = {
  code: "", channelId: "", name: "", queryFile: "", rowsSchema: null, rowsTable: null, errorElement: null,
  keys: { package: null, order: "", event: "", item: "" },
}

export function ProfileEditor() {
  const [settings, setSettings] = useState<Settings>()
  const [selection, select] = useState("")
  const [draft, setDraft] = useState<Profile>()
  const [revision, setRevision] = useState(0)
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState("")
  const [error, setError] = useState("")
  const creating = selection === ""

  useEffect(() => {
    const controller = new AbortController()
    read<Settings>("/api/route-settings", controller.signal)
      .then(result => { if (!controller.signal.aborted) setSettings(result) })
      .catch(reason => { if (!controller.signal.aborted) setError(reason.message) })
    return () => controller.abort()
  }, [revision])

  function choose(code: string) {
    select(code)
    setDraft(settings?.profiles.find(profile => profile.code === code) ?? blank)
    setError("")
    setMessage("")
  }

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!settings?.editable || !draft || busy) return
    setBusy(true)
    setMessage("")
    setError("")
    try {
      const response = await fetch("/api/route-settings", {
        method: "PUT", headers: { "Content-Type": "application/json", "X-AMSResolver-Edit": "1" },
        body: JSON.stringify({ profile: draft, create: creating, revision: settings.revision }),
        signal: AbortSignal.timeout(15000),
      })
      if (!response.ok) {
        const body = await response.json().catch(() => null)
        throw new Error(body?.error || "Не удалось сохранить профиль (" + response.status + ").")
      }
      select(draft.code ?? "")
      setSettings(undefined)
      setRevision(value => value + 1)
      setMessage("Профиль сохранён.")
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason))
    } finally {
      setBusy(false)
    }
  }

  return <Card className="profile-editor">
    <CardHeader>
      <h2>Редактор профилей</h2>
      {settings && !settings.editable && <p>Редактирование выключено в настройках сервиса или доступно только с этого узла.</p>}
      {error && <p role="alert">{error}</p>}
      {message && <p role="status">{message}</p>}
      <Button disabled={busy} onClick={() => { setError(""); setMessage(""); setSettings(undefined); setDraft(undefined); setRevision(value => value + 1) }}>Загрузить настройки заново</Button>
    </CardHeader>
    {settings?.editable && <form onSubmit={save} className="profile-form">
      <fieldset disabled={busy}>
        <label>Профиль <select className="field" value={selection} onChange={event => choose(event.target.value)} onFocus={() => { if (!draft) choose(selection) }}>
          <option value="">Новый профиль</option>
          {settings.profiles.map(profile => <option key={profile.code} value={profile.code ?? ""}>{profile.code} · {profile.name}</option>)}
        </select></label>
        {!draft && <Button onClick={() => choose(selection)}>Открыть профиль</Button>}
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
                {timed && <label>Порог {label.slice(0, 3)}, мин<Input required type="number" min={1} max={525600} value={rule.thresholdMinutes || ""}
                  onChange={event => setDraft({ ...draft, [name]: { ...rule, thresholdMinutes: Number(event.target.value) } })} /></label>}
              </div>}
            </div>
          })}
          <Button type="submit" variant="default">{busy ? "Сохранение…" : "Сохранить профиль"}</Button>
        </>}
      </fieldset>
    </form>}
  </Card>
}
