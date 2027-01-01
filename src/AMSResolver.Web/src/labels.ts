import { key, type ChannelCatalogEntry } from "./api.js"

let serverCatalog: ChannelCatalogEntry[] = []
let catalogByKey = new Map<string, ChannelCatalogEntry>()
let catalogByCode = new Map<string, string>()
let useLegacyFallback = true

const fallbackByCode: Record<string, string> = {
  "101": "Сотрудники (ЗУП → ТОиР)",
  "102": "Должности (ЗУП → ТОиР)",
  "103": "Подразделения ЗУП (ЗУП → ТОиР)",
  "201": "Организации (1С → ТОиР)",
  "202": "Виды номенклатуры (1С → ТОиР)",
  "203": "Группы номенклатуры (1С → ТОиР)",
  "204": "Подразделения (1С → ТОиР)",
  "205": "Единицы измерения (1С → ТОиР)",
  "206": "Основные средства (1С → ТОиР)",
  "207": "Оборудование (1С → ТОиР)",
  "208": "Номенклатура (1С → ТОиР)",
  "209": "Склады и локации (1С → ТОиР)",
  "210": "Пользователи (1С → ТОиР)",
  "211": "Рабочие смены (1С → ТОиР)",
  "212": "Справочные списки (1С → ТОиР)",
  "213": "Подразделения организаций (1С → ТОиР)",
  "214": "Места хранения ТМЦ (1С → ТОиР)",
  "215": "Конструкции (1С → ТОиР)",
  "216": "Движения ТМЦ (1С → ТОиР)",
  "217": "Наряды (ТОиР → 1С)",
  "218": "Заявки на ТМЦ (ТОиР → 1С)",
  "219": "Списания ТМЦ (ТОиР → 1С)",
  "220": "Трудозатраты (ТОиР → 1С)",
  "221": "Статусы заявок (1С → ТОиР)",
  "222": "Характеристики ТМЦ (1С → ТОиР)",
  "223": "Качество ТМЦ (1С → ТОиР)",
  "301": "Наработка (MES → ТОиР)",
  "401": "Планы ТОиР (ТОиР → АСД)",
  "501": "Оборудование (ТОиР → АЛТАН)",
  "502": "Наряды (ТОиР → АЛТАН)",
  "503": "Сменные отчёты (АЛТАН → ТОиР)",
  "504": "Статусы сменных отчётов (АЛТАН → ТОиР)",
}

export function setChannelCatalog(entries: ChannelCatalogEntry[], allowLegacyFallback?: boolean) {
  serverCatalog = entries
  catalogByKey = new Map(entries.map(item => [key(item.channelId), item]))
  catalogByCode = new Map()
  for (const item of entries) {
    const code = channelCode(item.channelId)
    if (code && item.title && !catalogByCode.has(code)) {
      catalogByCode.set(code, item.title.startsWith(code + " · ") ? item.title.slice(code.length + 3) : item.title)
    }
  }
  if (allowLegacyFallback !== undefined) useLegacyFallback = allowLegacyFallback
}

export function setUseLegacyFallback(allow: boolean) {
  useLegacyFallback = allow
}

export function getChannelCatalog(): ChannelCatalogEntry[] {
  return serverCatalog
}

export function channelCode(channelId: string): string {
  const match = channelId.trim().match(/^(\d+)/)
  return match ? match[1] : ""
}

export function channelTitle(channelId: string): string {
  const fromCatalog = catalogByKey.get(key(channelId))
  if (fromCatalog?.title) return fromCatalog.title
  const code = channelCode(channelId)
  if (useLegacyFallback && code && fallbackByCode[code]) {
    return `${code} · ${fallbackByCode[code]}`
  }
  return channelId
}

export function channelShortTitle(channelId: string): string {
  const full = channelTitle(channelId)
  const code = channelCode(channelId)
  if (code && full.startsWith(code + " · ")) {
    return full.slice(code.length + 3)
  }
  return full
}

export function channelMatchesSearch(channelId: string, query: string): boolean {
  const q = query.trim().toLowerCase()
  if (!q) return true
  return key(channelId).includes(key(q)) || channelTitle(channelId).toLowerCase().includes(q)
}

const ruleNames: Record<string, string> = {
  M01: "Доступность базы данных",
  M02: "Состояние службы Datagram",
  M03: "Задержка опроса каналов",
  M04: "Старт по расписанию",
  M05: "Длительность запуска",
  M06: "Окончательная ошибка пакета",
  M07: "Просрочка в очереди",
  M08: "Сверка документов с очередью",
  M09: "Конфликт настроек канала",
}

export function ruleLabel(code: string): string {
  const clean = code.trim().toUpperCase()
  return ruleNames[clean] ? `${ruleNames[clean]} (${clean})` : code
}

export function checkKeyLabel(checkKey: string): string {
  if (checkKey === "sql-source") return "Подключение к SQL Server"
  if (checkKey === "catalog-conflict") return "Проверка каталога каналов"
  if (checkKey === "datagram-service") return "Служба обмена Datagram"
  const route = /^(queue|final-error|run|schedule)\/([^/]+)/.exec(checkKey)
  if (route) return checkKeyLabel(`pilot/${route[2]}/${route[1]}`) + (checkKey.split("/")[2] ? " № " + checkKey.split("/")[2] : "")
  const pilotMatch = checkKey.match(/^pilot\/([^/]+)\/(.+)$/)
  if (pilotMatch) {
    const [, code, kind] = pilotMatch
    const kindLabels: Record<string, string> = {
      queue: "Очередь маршрута",
      "final-error": "Ошибки пакетов маршрута",
      reconciliation: "Сверка маршрута",
      schedule: "Расписание маршрута",
      run: "Длительность запуска маршрута",
    }
    const catalogTitle = catalogByCode.get(code)
    const fallbackTitle = useLegacyFallback ? fallbackByCode[code] : undefined
    const shortName = catalogTitle ?? fallbackTitle
    const routeName = shortName ? `${code} (${shortName.split(" (")[0]})` : code
    return `${kindLabels[kind] ?? kind} ${routeName}`
  }
  return checkKey
}
