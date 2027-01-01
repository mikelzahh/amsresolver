import { useEffect, useRef, useState, type FormEvent } from "react"
import { Database, FlaskConical, Plus, Search, Trash2 } from "lucide-react"
import { Badge, Button, Card, CardHeader, Input, Select, Table } from "./ui"
import { number, read } from "./api"
import { channelTitle } from "./labels"

export type CoverageCardSpec = {
  key: string
  code: string
  title: string
  channelId: string
  webSchema: string
  webTable: string
  viewSchema: string | null
  viewName: string | null
  mode: "view" | "channelPair" | "sqlFile"
  sourceSchema?: string | null
  sourceTable?: string | null
  sqlFile?: string | null
  keyColumn?: string | null
  dateColumn?: string | null
  docColumn?: string | null
}

type CoverageSettingsResponse = {
  cards: CoverageCardSpec[]
  revision: string
  availableSqlFiles: string[]
  editable: boolean
}

type DiscoveredPair = {
  code: string
  channelId: string
  webSchema: string
  webTable: string
  viewSchema: string | null
  viewName: string | null
  keyColumns: string[]
  dateColumns: string[]
  docColumns: string[]
  alreadyConfigured: boolean
}

type PreviewResponse = {
  ok: boolean
  sqlSkipped: boolean
  message?: string
  month?: string
  eligible?: number
  sent?: number
  missing?: number
  error?: string | null
}

const modeLabels: Record<CoverageCardSpec["mode"], string> = {
  view: "Вьюха БД (web.v* ↔ web.*)",
  channelPair: "Пара каналов (исх. → вх.)",
  sqlFile: "SQL-файл (Routes/coverage/)",
}

const modeHints: Record<CoverageCardSpec["mode"], string> = {
  view: "Универсальный режим: сравнивает реальную вьюху web.v* этого сервера с таблицей выгрузки web.*. Писать SQL не нужно.",
  channelPair: "Проверяет, по всем ли отправленным документам исходящей таблицы пришёл ответ во входящей таблице.",
  sqlFile: "Глубокая проверка по внешнему SQL-файлу из папки Routes/coverage/ с разбором бизнес-причин.",
}

const emptyDraft: CoverageCardSpec = {
  key: "",
  code: "",
  title: "",
  channelId: "",
  webSchema: "web",
  webTable: "",
  viewSchema: "web",
  viewName: "",
  mode: "view",
  sourceSchema: "web",
  sourceTable: "",
  sqlFile: "",
  keyColumn: "itemID",
  dateColumn: "",
  docColumn: "",
}

export function CoverageEditor() {
  const [settings, setSettings] = useState<CoverageSettingsResponse>()
  const [editingKey, setEditingKey] = useState<string | null>(null)
  const [draft, setDraft] = useState<CoverageCardSpec>(emptyDraft)
  const [revisionTick, setRevisionTick] = useState(0)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState("")
  const [message, setMessage] = useState("")

  const [discoverBusy, setDiscoverBusy] = useState(false)
  const [discovered, setDiscovered] = useState<DiscoveredPair[]>()
  const [discoverError, setDiscoverError] = useState("")

  const [previewBusy, setPreviewBusy] = useState(false)
  const [preview, setPreview] = useState<PreviewResponse>()
  const formCardRef = useRef<HTMLDivElement>(null)

  useEffect(() => {
    const controller = new AbortController()
    read<CoverageSettingsResponse>("/api/coverage-settings", controller.signal)
      .then(result => {
        if (!controller.signal.aborted) setSettings(result)
      })
      .catch(reason => {
        if (!controller.signal.aborted) setError(reason instanceof Error ? reason.message : "Не удалось загрузить настройки.")
      })
    return () => controller.abort()
  }, [revisionTick])

  function startNew() {
    setEditingKey(null)
    setDraft(emptyDraft)
    setPreview(undefined)
    setError("")
    setMessage("")
    formCardRef.current?.scrollIntoView({ behavior: "smooth", block: "nearest" })
  }

  function startEdit(card: CoverageCardSpec) {
    setEditingKey(card.key)
    setDraft({
      ...emptyDraft,
      ...card,
      viewSchema: card.viewSchema ?? "web",
      viewName: card.viewName ?? "",
      sourceSchema: card.sourceSchema ?? "web",
      sourceTable: card.sourceTable ?? "",
      sqlFile: card.sqlFile ?? "",
      keyColumn: card.keyColumn ?? (card.mode === "channelPair" ? "id_wo_toir" : "itemID"),
      dateColumn: card.dateColumn ?? "",
      docColumn: card.docColumn ?? "",
    })
    setPreview(undefined)
    setError("")
    setMessage("")
    formCardRef.current?.scrollIntoView({ behavior: "smooth", block: "nearest" })
  }

  function updateChannelId(value: string) {
    const trimmed = value.trim()
    const codeMatch = trimmed.match(/^(\d+)/)
    const autoCode = codeMatch ? codeMatch[1] : trimmed
    setDraft(prev => ({
      ...prev,
      channelId: value,
      code: prev.code || autoCode,
      key: prev.key || autoCode.toLowerCase(),
      webTable: prev.webTable || trimmed,
      viewName: prev.viewName || (trimmed ? `v${trimmed}` : ""),
      title: prev.title || (trimmed ? channelTitle(trimmed) : ""),
    }))
  }

  function applyDiscovered(pair: DiscoveredPair) {
    const human = channelTitle(pair.channelId)
    setEditingKey(null)
    setDraft({
      ...emptyDraft,
      key: pair.code.toLowerCase(),
      code: pair.code,
      title: human !== pair.channelId ? human : `${pair.code} · ${pair.webTable}`,
      channelId: pair.channelId,
      webSchema: pair.webSchema,
      webTable: pair.webTable,
      viewSchema: pair.viewSchema ?? "web",
      viewName: pair.viewName ?? "",
      mode: pair.viewName ? "view" : "channelPair",
      sourceSchema: "web",
      sourceTable: pair.webTable,
      keyColumn: pair.keyColumns[0] ?? "itemID",
      dateColumn: pair.dateColumns[0] ?? "",
      docColumn: pair.docColumns[0] ?? "",
    })
    setPreview(undefined)
    setError("")
    setMessage(`Канал ${pair.channelId} подставлен в форму ниже. Нажмите «Проверить расчёт», затем «Добавить и сохранить».`)
    formCardRef.current?.scrollIntoView({ behavior: "smooth", block: "nearest" })
  }

  async function runDiscover() {
    setDiscoverBusy(true)
    setDiscoverError("")
    try {
      const result = await read<{ pairs: DiscoveredPair[] }>("/api/coverage-settings/discover", AbortSignal.timeout(25000))
      setDiscovered(result.pairs)
    } catch (reason) {
      setDiscoverError(reason instanceof Error ? reason.message : "Не удалось просканировать схему web.")
    } finally {
      setDiscoverBusy(false)
    }
  }

  function buildPayloadCard(source: CoverageCardSpec): CoverageCardSpec {
    const ch = source.channelId.trim()
    const autoCode = (ch.match(/^(\d+)/)?.[1] ?? ch) || "card"
    const code = source.code.trim() || autoCode
    const keyVal = source.key.trim() || code.toLowerCase()
    const titleVal = source.title.trim() || `${code} · ${ch}`
    return {
      key: keyVal,
      code,
      title: titleVal,
      channelId: ch,
      webSchema: source.webSchema.trim() || "web",
      webTable: source.webTable.trim() || ch,
      viewSchema: source.viewName?.trim() ? (source.viewSchema?.trim() || "web") : null,
      viewName: source.viewName?.trim() || null,
      mode: source.mode,
      sourceSchema: source.mode === "channelPair" ? (source.sourceSchema?.trim() || "web") : null,
      sourceTable: source.mode === "channelPair" ? (source.sourceTable?.trim() || ch) : null,
      sqlFile: source.mode === "sqlFile" ? (source.sqlFile?.trim() || null) : null,
      keyColumn: source.mode !== "sqlFile" ? (source.keyColumn?.trim() || null) : null,
      dateColumn: source.mode === "view" ? (source.dateColumn?.trim() || null) : null,
      docColumn: source.mode !== "sqlFile" ? (source.docColumn?.trim() || null) : null,
    }
  }

  async function persistCards(nextCards: CoverageCardSpec[], okMessage: string) {
    if (!settings) return
    setBusy(true)
    setError("")
    setMessage("")
    try {
      const response = await fetch("/api/coverage-settings", {
        method: "PUT",
        headers: { "Content-Type": "application/json", "X-AMSResolver-Edit": "1" },
        body: JSON.stringify({ cards: nextCards, revision: settings.revision }),
      })
      const payload = await response.json().catch(() => null)
      if (!response.ok) {
        throw new Error(payload?.error || `Ошибка сохранения (${response.status}).`)
      }
      setMessage(okMessage)
      setRevisionTick(t => t + 1)
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "Не удалось сохранить карточки.")
    } finally {
      setBusy(false)
    }
  }

  async function saveDraft(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!settings) return
    const cleaned = buildPayloadCard(draft)
    const nextCards = editingKey
      ? settings.cards.map(c => c.key === editingKey ? cleaned : c)
      : [...settings.cards, cleaned]
    await persistCards(nextCards, editingKey ? `Карточка «${cleaned.title}» обновлена.` : `Карточка «${cleaned.title}» добавлена.`)
    setEditingKey(cleaned.key)
  }

  async function removeCard(card: CoverageCardSpec) {
    if (!settings) return
    if (!window.confirm(`Удалить карточку «${card.title}» из раздела «Полнота обмена»?`)) return
    const nextCards = settings.cards.filter(c => c.key !== card.key)
    await persistCards(nextCards, `Карточка «${card.title}» удалена.`)
    if (editingKey === card.key) startNew()
  }

  async function runPreview() {
    setPreviewBusy(true)
    setPreview(undefined)
    setError("")
    try {
      const response = await fetch("/api/coverage-settings/preview", {
        method: "POST",
        headers: { "Content-Type": "application/json", "X-AMSResolver-Edit": "1" },
        body: JSON.stringify({ card: buildPayloadCard(draft) }),
      })
      const payload = await response.json().catch(() => null)
      if (!response.ok) {
        throw new Error(payload?.error || `Проверка завершилась с кодом ${response.status}.`)
      }
      setPreview(payload as PreviewResponse)
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : "Не удалось выполнить проверку расчёта.")
    } finally {
      setPreviewBusy(false)
    }
  }

  const editable = Boolean(settings?.editable)

  return <>
    <Card>
      <CardHeader>
        <div>
          <h2>Карточки раздела «Полнота обмена»</h2>
          <p>Здесь настраивается, какие каналы отображаются на странице «Полнота обмена» и как по ним считается процент выгрузки.</p>
        </div>
        <div className="analytics-controls">
          <Button variant="default" disabled={discoverBusy} onClick={() => void runDiscover()}>
            <Search size={14} aria-hidden="true" /> {discoverBusy ? "Поиск вьюх…" : "Найти каналы и вьюхи в БД"}
          </Button>
          {editable && <Button variant="ghost" onClick={startNew}><Plus size={14} aria-hidden="true" /> Заполнить вручную</Button>}
        </div>
      </CardHeader>

      <div className="coverage-guide">
        <div className="coverage-guide-step">
          <span className="step-badge">1</span>
          <div>
            <strong>Найдите канал в БД</strong>
            Нажмите «Найти каналы и вьюхи в БД» и кликните «Подставить» — таблица, вьюха и ключ заполнятся сами.
          </div>
        </div>
        <div className="coverage-guide-step">
          <span className="step-badge">2</span>
          <div>
            <strong>Проверьте расчёт</strong>
            Кнопка «Проверить расчёт» выполнит тестовый запрос за текущий месяц без сохранения.
          </div>
        </div>
        <div className="coverage-guide-step">
          <span className="step-badge">3</span>
          <div>
            <strong>Сохраните карточку</strong>
            Изменения сразу появятся на странице «Полнота обмена» и сохранятся в <code>Routes/monthly-coverage.json</code>.
          </div>
        </div>
      </div>

      {settings && !settings.editable && (
        <p className="panel-notice" role="status">
          Редактирование отключено в конфигурации (<code>RouteProfiles:EnableEditing = false</code>) или требуется роль администратора.
        </p>
      )}
      {error && <p className="panel-notice" role="alert">{error}</p>}
      {message && <p className="table-foot" role="status">{message}</p>}

      <Table aria-label="Настроенные карточки полноты обмена" className="data-table-compact stacked">
        <thead>
          <tr>
            <th>Код</th>
            <th>Название карточки</th>
            <th>Способ сверки</th>
            <th>Вьюха / Таблица / SQL</th>
            <th aria-label="Действия" />
          </tr>
        </thead>
        <tbody>
          {settings?.cards.length ? settings.cards.map(card => <tr key={card.key}>
            <td className="mono-code" data-label="Код">{card.code}</td>
            <th scope="row" data-label="Название карточки">
              {card.title}
              <small className="cell-note mono-code">{card.key}</small>
            </th>
            <td data-label="Способ сверки"><Badge tone={card.mode === "view" ? "good" : "neutral"}>{modeLabels[card.mode] ?? card.mode}</Badge></td>
            <td className="mono-code" data-label="Источник">
              {card.mode === "sqlFile" ? (card.sqlFile ?? "—")
                : card.mode === "channelPair" ? `${card.sourceTable ?? card.channelId} → ${card.webTable}`
                : `${card.viewName ?? "—"} ↔ ${card.webTable}`}
            </td>
            <td>
              <div className="action-cell">
                <Button variant="ghost" onClick={() => startEdit(card)}>{editable ? "Изменить" : "Параметры"}</Button>
                {editable && <Button variant="ghost" disabled={busy} onClick={() => void removeCard(card)}>
                  <Trash2 size={14} aria-hidden="true" /> Удалить
                </Button>}
              </div>
            </td>
          </tr>) : <tr><td className="empty" colSpan={5}>{settings ? "Карточки полноты обмена не настроены. Нажмите «Найти каналы и вьюхи в БД» выше." : "Загрузка…"}</td></tr>}
        </tbody>
      </Table>
    </Card>

    {discoverError && <p className="panel-notice" role="alert">{discoverError}</p>}

    {discovered && <Card>
      <CardHeader>
        <div>
          <h2><Database size={16} aria-hidden="true" style={{ verticalAlign: "-2px", marginRight: 6 }} />Найденные каналы в схеме <code>web</code></h2>
          <p>Выберите нужный канал и нажмите «Подставить» — все технические поля формы заполнятся автоматически.</p>
        </div>
        <Button variant="ghost" onClick={() => setDiscovered(undefined)}>Скрыть</Button>
      </CardHeader>
      <Table aria-label="Найденные вьюхи и таблицы web" className="data-table-compact stacked">
        <thead>
          <tr>
            <th>Таблица выгрузки</th>
            <th>Вьюха отбора</th>
            <th>Ключи</th>
            <th>Даты</th>
            <th>Статус</th>
            <th aria-label="Действие" />
          </tr>
        </thead>
        <tbody>
          {discovered.length ? discovered.map(pair => <tr key={pair.webTable}>
            <th scope="row" className="mono-code" data-label="Таблица выгрузки">{pair.webTable}</th>
            <td className="mono-code" data-label="Вьюха отбора">{pair.viewName ?? "—"}</td>
            <td className="mono-code" data-label="Ключи">{pair.keyColumns.join(", ") || "—"}</td>
            <td className="mono-code" data-label="Даты">{pair.dateColumns.join(", ") || "—"}</td>
            <td data-label="Статус">
              {pair.alreadyConfigured ? <Badge tone="good">Уже добавлен</Badge> : <Badge>Не добавлен</Badge>}
            </td>
            <td>
              {editable && <Button variant="ghost" onClick={() => applyDiscovered(pair)}>
                <Plus size={14} aria-hidden="true" /> Подставить
              </Button>}
            </td>
          </tr>) : <tr><td className="empty" colSpan={6}>Таблицы обмена с колонкой DeliveryID в схеме web не найдены.</td></tr>}
        </tbody>
      </Table>
    </Card>}

    <div ref={formCardRef}>
      <Card>
        <CardHeader>
          <div>
            <h2>{editingKey ? `Редактирование карточки «${draft.title || editingKey}»` : "Новая карточка полноты обмена"}</h2>
            <p>{modeHints[draft.mode]}</p>
          </div>
          {!discovered && (
            <Button variant="ghost" disabled={discoverBusy} onClick={() => void runDiscover()}>
              <Search size={14} aria-hidden="true" /> {discoverBusy ? "Поиск…" : "Выбрать из БД"}
            </Button>
          )}
        </CardHeader>
        <form className="profile-form" onSubmit={saveDraft}>
          <div className="profile-grid">
            <label>
              <span className="form-label-text">Название карточки</span>
              <Input required disabled={!editable} placeholder="Например: 218 · Заявки на ТМЦ" value={draft.title} onChange={e => setDraft({ ...draft, title: e.target.value })} />
              <small className="form-hint">Подпись, которая отображается на странице «Полнота обмена».</small>
            </label>
            <label>
              <span className="form-label-text">Канал обмена (ChannelID)</span>
              <Input required disabled={!editable} placeholder="Например: 218_ORDERFORM-TOIR-GDP" value={draft.channelId} onChange={e => updateChannelId(e.target.value)} />
              <small className="form-hint">Имя канала из <code>web.Delivery</code>; таблица и вьюха подставятся автоматически.</small>
            </label>
            <label>
              <span className="form-label-text">Способ сверки</span>
              <Select
                ariaLabel="Способ сверки"
                value={draft.mode}
                onChange={val => setDraft({ ...draft, mode: val as CoverageCardSpec["mode"] })}
                options={[
                  { value: "view", label: "Вьюха БД (web.v* ↔ web.*) — универсальный" },
                  { value: "channelPair", label: "Пара каналов (исходящий → входящий)" },
                  { value: "sqlFile", label: "Внешний SQL-файл (Routes/coverage/*.sql)" },
                ]}
              />
              <small className="form-hint">Для нового проекта выбирайте «Вьюха БД».</small>
            </label>
          </div>

          {draft.mode === "view" && <div className="profile-grid">
            <label>
              <span className="form-label-text">Вьюха отбора (<code>web.v*</code>)</span>
              <Input required disabled={!editable} placeholder="v218_ORDERFORM-TOIR-GDP" value={draft.viewName ?? ""} onChange={e => setDraft({ ...draft, viewName: e.target.value })} />
              <small className="form-hint">SQL-вьюха, из которой Datagram берёт записи к отправке.</small>
            </label>
            <label>
              <span className="form-label-text">Таблица выгрузки (<code>web.*</code>)</span>
              <Input required disabled={!editable} placeholder="218_ORDERFORM-TOIR-GDP" value={draft.webTable} onChange={e => setDraft({ ...draft, webTable: e.target.value })} />
              <small className="form-hint">Таблица, куда Datagram записывает отправленные строки.</small>
            </label>
            <label>
              <span className="form-label-text">Ключевая колонка</span>
              <Input required disabled={!editable} placeholder="itemID" value={draft.keyColumn ?? ""} onChange={e => setDraft({ ...draft, keyColumn: e.target.value })} />
              <small className="form-hint">Общее поле для сопоставления вьюхи и таблицы (обычно <code>itemID</code>).</small>
            </label>
            <label>
              <span className="form-label-text">Колонка даты во вьюхе (необязательно)</span>
              <Input disabled={!editable} placeholder="Пусто — проверять всю очередь вьюхи" value={draft.dateColumn ?? ""} onChange={e => setDraft({ ...draft, dateColumn: e.target.value })} />
              <small className="form-hint">Если оставить пустым, покажет все неотправленные записи во вьюхе.</small>
            </label>
          </div>}

          {draft.mode === "channelPair" && <div className="profile-grid">
            <label>
              <span className="form-label-text">Исходящая таблица (<code>web.*</code>)</span>
              <Input required disabled={!editable} placeholder="502_WORKORDER-TOIR-ALTAN" value={draft.sourceTable ?? ""} onChange={e => setDraft({ ...draft, sourceTable: e.target.value })} />
              <small className="form-hint">Таблица, из которой документы ушли во внешнюю систему.</small>
            </label>
            <label>
              <span className="form-label-text">Входящая таблица ответа (<code>web.*</code>)</span>
              <Input required disabled={!editable} placeholder="503_WORKSHIFTREPORT-ALTAN-TOIR" value={draft.webTable} onChange={e => setDraft({ ...draft, webTable: e.target.value })} />
              <small className="form-hint">Таблица, куда должны прийти ответные записи.</small>
            </label>
            <label>
              <span className="form-label-text">Ключевая колонка связи</span>
              <Input required disabled={!editable} placeholder="id_wo_toir" value={draft.keyColumn ?? ""} onChange={e => setDraft({ ...draft, keyColumn: e.target.value })} />
              <small className="form-hint">Поле, общее для исходящей и входящей таблиц.</small>
            </label>
          </div>}

          {draft.mode === "sqlFile" && <div className="profile-grid">
            <label>
              <span className="form-label-text">SQL-файл (в папке <code>Routes/</code>)</span>
              {settings?.availableSqlFiles.length ? (
                <Select
                  ariaLabel="SQL-файл"
                  value={draft.sqlFile ?? ""}
                  onChange={val => setDraft({ ...draft, sqlFile: val })}
                  options={[
                    { value: "", label: "Выберите SQL-файл…" },
                    ...settings.availableSqlFiles.map(f => ({ value: f, label: f })),
                  ]}
                />
              ) : (
                <Input required disabled={!editable} placeholder="coverage/my-channel.sql" value={draft.sqlFile ?? ""} onChange={e => setDraft({ ...draft, sqlFile: e.target.value })} />
              )}
              <small className="form-hint">Скрипт с параметрами <code>@From</code>, <code>@To</code>, <code>@SummaryOnly</code>.</small>
            </label>
            <label>
              <span className="form-label-text">Таблица выгрузки (<code>web.*</code>)</span>
              <Input required disabled={!editable} placeholder="217_WORKORDER-TOIR-GDP" value={draft.webTable} onChange={e => setDraft({ ...draft, webTable: e.target.value })} />
              <small className="form-hint">Подставляется в шаблон как <code>{"{{WebTable}}"}</code>.</small>
            </label>
            <label>
              <span className="form-label-text">Вьюха отбора (необязательно)</span>
              <Input disabled={!editable} placeholder="v217_WORKORDER-TOIR-GDP" value={draft.viewName ?? ""} onChange={e => setDraft({ ...draft, viewName: e.target.value })} />
              <small className="form-hint">Используется для проверки, ожидает ли запись отправки.</small>
            </label>
          </div>}

          <details className="coverage-advanced" open={Boolean(editingKey)}>
            <summary>Дополнительные параметры (заполняются автоматически)</summary>
            <div className="profile-grid">
              <label>
                <span className="form-label-text">Уникальный ключ карточки</span>
                <Input required disabled={!editable} placeholder="Например: 218 или 217:closed" value={draft.key} onChange={e => setDraft({ ...draft, key: e.target.value })} />
                <small className="form-hint">Используется во внутренних ссылках; для одного канала можно завести несколько карточек с разными ключами.</small>
              </label>
              <label>
                <span className="form-label-text">Код маршрута / канала</span>
                <Input required disabled={!editable} placeholder="Например: 218" value={draft.code} onChange={e => setDraft({ ...draft, code: e.target.value })} />
                <small className="form-hint">Связывает карточку со ссылкой «Подробнее» на профиль маршрута.</small>
              </label>
              {draft.mode !== "sqlFile" && (
                <label>
                  <span className="form-label-text">Колонка номера документа (необязательно)</span>
                  <Input disabled={!editable} placeholder="wono или DocNo" value={draft.docColumn ?? ""} onChange={e => setDraft({ ...draft, docColumn: e.target.value })} />
                  <small className="form-hint">Выводится в первом столбце окна «Причины» (например, номер наряда).</small>
                </label>
              )}
            </div>
          </details>

          {preview && <p className={preview.ok ? "table-foot" : "panel-notice"} role="status" style={{ marginTop: 10 }}>
            {preview.sqlSkipped
              ? preview.message
              : preview.ok
                ? `Проверка за ${preview.month}: ожидалось ${number(preview.eligible)}, зарегистрировано ${number(preview.sent)}, пропусков ${number(preview.missing)}.`
                : `Ошибка проверки: ${preview.error}`}
          </p>}

          {editable && <div className="analytics-controls" style={{ marginTop: 14 }}>
            <Button type="button" variant="ghost" disabled={previewBusy || busy} onClick={() => void runPreview()}>
              <FlaskConical size={14} aria-hidden="true" /> {previewBusy ? "Проверка…" : "Проверить расчёт"}
            </Button>
            <Button type="submit" variant="default" disabled={busy}>
              {busy ? "Сохранение…" : editingKey ? "Сохранить изменения" : "Добавить и сохранить"}
            </Button>
            {editingKey && <Button type="button" variant="ghost" onClick={startNew}>Отмена</Button>}
          </div>}
        </form>
      </Card>
    </div>
  </>
}
