import { useEffect, useState, type FormEvent } from "react"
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
    setMessage(`Параметры канала ${pair.channelId} подставлены в форму. Проверьте расчёт и сохраните.`)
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
    return {
      key: source.key.trim(),
      code: source.code.trim(),
      title: source.title.trim(),
      channelId: source.channelId.trim(),
      webSchema: source.webSchema.trim() || "web",
      webTable: source.webTable.trim(),
      viewSchema: source.viewName?.trim() ? (source.viewSchema?.trim() || "web") : null,
      viewName: source.viewName?.trim() || null,
      mode: source.mode,
      sourceSchema: source.mode === "channelPair" ? (source.sourceSchema?.trim() || "web") : null,
      sourceTable: source.mode === "channelPair" ? (source.sourceTable?.trim() || null) : null,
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
          <p>Хранятся в <code>Routes/monthly-coverage.json</code>. Поддерживается сверка напрямую по вьюхам БД (<code>web.v*</code>), парная сверка каналов и внешние SQL-правила.</p>
        </div>
        <div className="analytics-controls">
          <Button variant="ghost" disabled={discoverBusy} onClick={() => void runDiscover()}>
            <Search size={14} aria-hidden="true" /> {discoverBusy ? "Поиск вьюх…" : "Найти вьюхи в БД (web.v*)"}
          </Button>
          {editable && <Button onClick={startNew}><Plus size={14} aria-hidden="true" /> Новая карточка</Button>}
        </div>
      </CardHeader>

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
            <th>Ключ</th>
            <th>Код</th>
            <th>Название</th>
            <th>Режим</th>
            <th>Источник / Таблица</th>
            <th aria-label="Действия" />
          </tr>
        </thead>
        <tbody>
          {settings?.cards.length ? settings.cards.map(card => <tr key={card.key}>
            <td className="mono-code" data-label="Ключ">{card.key}</td>
            <td className="mono-code" data-label="Код">{card.code}</td>
            <th scope="row" data-label="Название">{card.title}</th>
            <td data-label="Режим"><Badge tone={card.mode === "view" ? "good" : "neutral"}>{modeLabels[card.mode] ?? card.mode}</Badge></td>
            <td className="mono-code" data-label="Источник / Таблица">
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
          </tr>) : <tr><td className="empty" colSpan={6}>{settings ? "Карточки полноты обмена не настроены. Нажмите «Найти вьюхи в БД», чтобы добавить каналы." : "Загрузка…"}</td></tr>}
        </tbody>
      </Table>
    </Card>

    {discoverError && <p className="panel-notice" role="alert">{discoverError}</p>}

    {discovered && <Card>
      <CardHeader>
        <div>
          <h2><Database size={16} aria-hidden="true" style={{ verticalAlign: "-2px", marginRight: 6 }} />Найденные таблицы и вьюхи в схеме <code>web</code></h2>
          <p>Автоматически сопоставлены таблицы с колонкой <code>DeliveryID</code> и вьюхи <code>web.v*</code> текущей базы данных.</p>
        </div>
        <Button variant="ghost" onClick={() => setDiscovered(undefined)}>Скрыть</Button>
      </CardHeader>
      <Table aria-label="Найденные вьюхи и таблицы web" className="data-table-compact stacked">
        <thead>
          <tr>
            <th>Таблица <code>web.*</code></th>
            <th>Вьюха <code>web.v*</code></th>
            <th>Ключи</th>
            <th>Даты</th>
            <th>Статус</th>
            <th aria-label="Действие" />
          </tr>
        </thead>
        <tbody>
          {discovered.length ? discovered.map(pair => <tr key={pair.webTable}>
            <th scope="row" className="mono-code" data-label="Таблица">{pair.webTable}</th>
            <td className="mono-code" data-label="Вьюха">{pair.viewName ?? "—"}</td>
            <td className="mono-code" data-label="Ключи">{pair.keyColumns.join(", ") || "—"}</td>
            <td className="mono-code" data-label="Даты">{pair.dateColumns.join(", ") || "—"}</td>
            <td data-label="Статус">
              {pair.alreadyConfigured ? <Badge tone="good">Настроен</Badge> : <Badge>Не добавлен</Badge>}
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

    <Card>
      <CardHeader>
        <div>
          <h2>{editingKey ? `Редактирование карточки «${editingKey}»` : "Добавление карточки полноты обмена"}</h2>
          <p>Для нового проекта AMOS BS + Datagram выберите режим «Вьюха БД» — условия отбора автоматически берутся из реальной вьюхи <code>web.v*</code>.</p>
        </div>
      </CardHeader>
      <form className="profile-form" onSubmit={saveDraft}>
        <div className="profile-grid">
          <label>Ключ карточки (уникальный)
            <Input required disabled={!editable} placeholder="Например: 218 или 105:orders" value={draft.key} onChange={e => setDraft({ ...draft, key: e.target.value })} />
          </label>
          <label>Код маршрута / канала
            <Input required disabled={!editable} placeholder="Например: 218" value={draft.code} onChange={e => setDraft({ ...draft, code: e.target.value })} />
          </label>
          <label>Название карточки
            <Input required disabled={!editable} placeholder="Например: 218 · Заявки на ТМЦ" value={draft.title} onChange={e => setDraft({ ...draft, title: e.target.value })} />
          </label>
        </div>

        <div className="profile-grid">
          <label>Идентификатор канала (ChannelID)
            <Input required disabled={!editable} placeholder="218_ORDERFORM-TOIR-GDP" value={draft.channelId} onChange={e => setDraft({ ...draft, channelId: e.target.value })} />
          </label>
          <label>Режим сверки
            <Select
              ariaLabel="Режим сверки"
              value={draft.mode}
              onChange={val => setDraft({ ...draft, mode: val as CoverageCardSpec["mode"] })}
              options={[
                { value: "view", label: "Вьюха БД (web.v* ↔ web.*) — универсальный" },
                { value: "channelPair", label: "Пара каналов (исходящий → входящий)" },
                { value: "sqlFile", label: "Внешний SQL-файл (Routes/coverage/*.sql)" },
              ]}
            />
          </label>
          <label>Таблица результата (<code>web.*</code>)
            <Input required disabled={!editable} placeholder="218_ORDERFORM-TOIR-GDP" value={draft.webTable} onChange={e => setDraft({ ...draft, webTable: e.target.value })} />
          </label>
        </div>

        {draft.mode === "view" && <div className="profile-grid">
          <label>Вьюха отбора (<code>web.v*</code>)
            <Input required disabled={!editable} placeholder="v218_ORDERFORM-TOIR-GDP" value={draft.viewName ?? ""} onChange={e => setDraft({ ...draft, viewName: e.target.value })} />
          </label>
          <label>Ключевая колонка (общая для вьюхи и таблицы)
            <Input required disabled={!editable} placeholder="itemID" value={draft.keyColumn ?? ""} onChange={e => setDraft({ ...draft, keyColumn: e.target.value })} />
          </label>
          <label>Колонка даты во вьюхе (опционально)
            <Input disabled={!editable} placeholder="IssuedDate / Created (пусто — вся очередь)" value={draft.dateColumn ?? ""} onChange={e => setDraft({ ...draft, dateColumn: e.target.value })} />
          </label>
          <label>Колонка номера документа (опционально)
            <Input disabled={!editable} placeholder="wono / DocNo" value={draft.docColumn ?? ""} onChange={e => setDraft({ ...draft, docColumn: e.target.value })} />
          </label>
        </div>}

        {draft.mode === "channelPair" && <div className="profile-grid">
          <label>Исходящая таблица (<code>web.*</code>)
            <Input required disabled={!editable} placeholder="502_WORKORDER-TOIR-ALTAN" value={draft.sourceTable ?? ""} onChange={e => setDraft({ ...draft, sourceTable: e.target.value })} />
          </label>
          <label>Ключевая колонка связи
            <Input required disabled={!editable} placeholder="id_wo_toir" value={draft.keyColumn ?? ""} onChange={e => setDraft({ ...draft, keyColumn: e.target.value })} />
          </label>
          <label>Колонка номера документа (опционально)
            <Input disabled={!editable} placeholder="wono" value={draft.docColumn ?? ""} onChange={e => setDraft({ ...draft, docColumn: e.target.value })} />
          </label>
        </div>}

        {draft.mode === "sqlFile" && <div className="profile-grid">
          <label>SQL-файл (относительно <code>Routes/</code>)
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
          </label>
          <label>Вьюха отбора (опционально, для проверки очереди)
            <Input disabled={!editable} placeholder="v217_WORKORDER-TOIR-GDP" value={draft.viewName ?? ""} onChange={e => setDraft({ ...draft, viewName: e.target.value })} />
          </label>
        </div>}

        {preview && <p className={preview.ok ? "table-foot" : "panel-notice"} role="status">
          {preview.sqlSkipped
            ? preview.message
            : preview.ok
              ? `Проверка за ${preview.month}: ожидалось ${number(preview.eligible)}, зарегистрировано ${number(preview.sent)}, пропусков ${number(preview.missing)}.`
              : `Ошибка проверки: ${preview.error}`}
        </p>}

        {editable && <div className="analytics-controls" style={{ marginTop: 12 }}>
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
  </>
}
