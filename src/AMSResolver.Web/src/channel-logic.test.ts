import test from "node:test"
import assert from "node:assert/strict"
import { configureClock, recentMonths, databaseTime, formatDateTime, type Channel } from "./api.js"
import {
  deliveryErrorsHref,
  evaluateHealth,
  needsAttention,
  parseDeliveryErrorsHash,
  periodMetrics,
} from "./channel-logic.js"
import { buildCsv, escapeCsvCell } from "./csv-export.js"
import { channelTitle, setChannelCatalog } from "./labels.js"

const baseChannel: Channel = {
  channelId: "220_LOGDISCIPLINE-TOIR-GDP",
  direction: "outgoing",
  isDisabled: false,
  inCatalog: true,
  hasFilter: true,
  configurationConflict: false,
  packages: 100,
  completed: 100,
  packageErrors: 4,
  intakeErrors: 0,
  unresolvedPackageErrors: 0,
  pendingPackages: 0,
  dayPackages: 10,
  dayPackageErrors: 0,
  dayIntakeErrors: 0,
  monthPackages: 50,
  monthPackageErrors: 0,
  monthIntakeErrors: 0,
  lastPackageAt: "2026-12-31T10:09:49",
  healthStatus: "ok",
  healthLabel: "В норме",
}

test("global deliveryErrorsHref explicitly clears channel parameter", () => {
  const href = deliveryErrorsHref("packages", "24h")
  const parsed = parseDeliveryErrorsHash(href)
  assert.equal(parsed.tab, "packages")
  assert.equal(parsed.channel, "")
  assert.equal(parsed.period, "24h")
  assert.equal(parsed.openOnly, true)
})

test("sidebar navigation without channel param preserves null (does not wipe filter)", () => {
  const parsed = parseDeliveryErrorsHash("#/delivery-errors")
  assert.equal(parsed.channel, null)
})

test("all-time periodMetrics uses unresolvedPackageErrors so closed historical errors stay 0", () => {
  const m = periodMetrics(baseChannel, "all")
  assert.equal(m.packageErrors, 0)
  assert.equal(m.packages, 100)
})

test("evaluateHealth uses server healthStatus regardless of period selection", () => {
  const ch: Channel = {
    ...baseChannel,
    unresolvedPackageErrors: 5,
    dayPackageErrors: 0,
    healthStatus: "error",
    healthLabel: "Ошибка обработки",
  }
  const health = evaluateHealth(ch)
  assert.equal(health.status, "error")
  assert.equal(health.label, "Ошибка обработки")
  assert.equal(needsAttention(health), true)
})

test("needsAttention includes both error and warn (queue) consistently", () => {
  const queueCh: Channel = {
    ...baseChannel,
    pendingPackages: 2,
    healthStatus: "warn",
    healthLabel: "Есть очередь",
  }
  const health = evaluateHealth(queueCh)
  assert.equal(health.status, "warn")
  assert.equal(health.label, "Очередь (2)")
  assert.equal(needsAttention(health), true)
})

test("databaseTime aligns UTC Z timestamps with formatDateTime while keeping SQL local timestamps raw", () => {
  const utc = "2026-12-31T10:09:49Z"
  assert.equal(databaseTime(utc), formatDateTime(utc))
  assert.equal(databaseTime("2026-12-31T10:09:49"), "31.12.2026 10:09:49")
})

test("all-time intake count excludes resolved history", () => {
  const ch = { ...baseChannel, intakeErrors: 25, unresolvedIntakeErrors: 2 }
  assert.equal(periodMetrics(ch, "all").intakeErrors, 2)
})
test("a legacy snapshot cannot confirm healthy operation", () => {
  assert.equal(evaluateHealth({ ...baseChannel, healthStatus: undefined }).status, "unknown")
})
test("an explicit journal tab cannot inherit an old channel", () => {
  for (const tab of ["packages","wearego","grouped"]) {
    assert.equal(parseDeliveryErrorsHash("#/delivery-errors?tab=" + tab).channel, "")
  }
})
test("SQL month and contour can differ from browser at New Year", () => {
  configureClock("Europe/Moscow", "2027-01-01T00:01:00+03:00")
  assert.equal(formatDateTime("2026-12-31T21:01:00Z"), "01.01.2027 00:01:00")
  assert.equal(databaseTime("2027-01-01T00:01:00"), "01.01.2027 00:01:00")
  assert.equal(recentMonths(2)[1].value, "2026-12")
  assert.equal(parseDeliveryErrorsHash(deliveryErrorsHref("packages","month")).period, "2027-01")
  configureClock()
})
test("stale service cannot confirm successful operation", () => {
  assert.equal(evaluateHealth(baseChannel,true).status,"unknown")
})
test("analytical drill-down retains explicit rolling interval", () => {
  for (const days of [7,14,30]) assert.equal(parseDeliveryErrorsHash("#/delivery-errors?tab=grouped&days="+days).period, days+"d")
})

test("buildCsv prepends UTF-8 BOM and escapes semicolon, quotes, and multiline cells", () => {
  assert.equal(escapeCsvCell(null), "")
  assert.equal(escapeCsvCell("217;Наряды"), "\"217;Наряды\"")
  assert.equal(escapeCsvCell("текст \"в кавычках\""), "\"текст \"\"в кавычках\"\"\"")
  const csv = buildCsv(["Код", "Причина"], [["217", "Ошибка;\nстрока 2"]])
  assert.equal(csv.startsWith("\uFEFFКод;Причина\r\n"), true)
  assert.equal(csv, "\uFEFFКод;Причина\r\n217;\"Ошибка;\nстрока 2\"")
})

test("30d periodMetrics and deliveryErrorsHref scope attention drill-down to last 30 days", () => {
  const ch: Channel = {
    ...baseChannel,
    unresolvedPackageErrors: 15,
    recentPackages: 42,
    recentPackageErrors: 0,
    recentIntakeErrors: 0,
  }
  const m = periodMetrics(ch, "30d")
  assert.equal(m.packages, 42)
  assert.equal(m.packageErrors, 0)
  const href = deliveryErrorsHref("packages", "30d", "207_COMPONENTEQUIPMENT-GDP-TOIR")
  const parsed = parseDeliveryErrorsHash(href)
  assert.equal(parsed.period, "30d")
  assert.equal(parsed.channel, "207_COMPONENTEQUIPMENT-GDP-TOIR")
  assert.equal(parsed.openOnly, true)
})

test("custom project catalog disables legacy fallback titles for overlapping 3-digit codes", () => {
  setChannelCatalog([{ channelId: "101_CUSTOM_ERP", title: "101 · Контрагенты (ERP → ТОиР)" }], false)
  assert.equal(channelTitle("101_CUSTOM_ERP"), "101 · Контрагенты (ERP → ТОиР)")
  assert.equal(channelTitle("207_OTHER_PROJECT_CHANNEL"), "207_OTHER_PROJECT_CHANNEL")
  setChannelCatalog([], true)
  assert.equal(channelTitle("207_COMPONENTEQUIPMENT-GDP-TOIR"), "207 · Оборудование (1С → ТОиР)")
})
