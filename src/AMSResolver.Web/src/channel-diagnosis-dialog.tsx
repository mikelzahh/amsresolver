import { useEffect, useRef, useState } from "react"
import { Check, Copy, FileCode2, X } from "lucide-react"
import { number, read, type ChannelDiagnosisResult } from "./api"
import { PackageBodyDialog } from "./package-body-dialog"
import { Badge, Button, CardHeader, Select, Table } from "./ui"

export function ChannelDiagnosisDialog({ channelId, label, direction, initialDays, close }: {
  channelId: string
  label: string
  direction?: "incoming" | "outgoing" | null
  initialDays: number
  close: () => void
}) {
  const isOutgoing = direction === "outgoing"
  const dialog = useRef<HTMLDialogElement>(null)
  const [days, setDays] = useState(initialDays)
  const [result, setResult] = useState<ChannelDiagnosisResult>()
  const [error, setError] = useState("")
  const [loading, setLoading] = useState(true)
  const [copiedGuid, setCopiedGuid] = useState<string>()
  const [inspectDeliveryId, setInspectDeliveryId] = useState<string>()

  useEffect(() => {
    dialog.current?.showModal()
  }, [])

  useEffect(() => {
    const controller = new AbortController()
    setLoading(true)
    setError("")
    setResult(undefined)
    read<ChannelDiagnosisResult>(
      "/api/analytics/channel-diagnosis?" + new URLSearchParams({ channel: channelId, days: String(days) }),
      controller.signal,
    )
      .then(data => { if (!controller.signal.aborted) setResult(data) })
      .catch(reason => { if (!controller.signal.aborted) setError(reason instanceof Error ? reason.message : "Диагностика недоступна.") })
      .finally(() => { if (!controller.signal.aborted) setLoading(false) })
    return () => controller.abort()
  }, [channelId, days])

  async function copyGuid(guid: string) {
    try {
      await navigator.clipboard.writeText(guid)
      setCopiedGuid(guid)
      setTimeout(() => setCopiedGuid(current => current === guid ? undefined : current), 2000)
    } catch {
      // ignore clipboard denial
    }
  }

  return <>
    <dialog ref={dialog} onClose={close} className="package-body-dialog diagnosis-dialog" aria-label={"Разбор ошибок: " + label}>
      <CardHeader>
        <div>
          <h2>{isOutgoing ? "Ошибки отправки" : "Что не встало"} · {label}</h2>
          <p>{channelId}{isOutgoing ? " · Исходящий канал (отправка из ТОиР)" : ""}</p>
        </div>
        <div className="analytics-controls">
          <Select
            ariaLabel="Период разбора"
            value={String(days)}
            onChange={val => setDays(Number(val))}
            options={[
              { value: "7", label: "7 дней" },
              { value: "14", label: "14 дней" },
              { value: "30", label: "30 дней" },
            ]}
          />
          <Button variant="ghost" aria-label="Закрыть" onClick={() => dialog.current?.close()}>
            <X size={20} aria-hidden="true" />
          </Button>
        </div>
      </CardHeader>

      <div className="diagnosis-body">
        {loading && <p className="table-foot" role="status">{isOutgoing ? "Проверяем неразрешённые ошибки отправки…" : "Проверяем ошибочные пакеты и наличие записей в AMOS…"}</p>}
        {error && <p className="panel-notice" role="alert">{error}</p>}

        {result && <>
          <dl className="catalog-metrics overview-metrics">
            <div><dt>Неразрешённых пакетов</dt><dd>{number(result.checkedPackages)}</dd></div>
            <div><dt>Проверено ошибок</dt><dd>{number(result.checkedErrors)}</dd></div>
            {!isOutgoing && <div><dt>Уже есть в AMOS</dt><dd>{number(result.alreadyInAmosCount)}</dd></div>}
            <div><dt>Задач к действию</dt><dd>{number(result.actions.length)}</dd></div>
          </dl>

          {result.notices.map(notice => <p key={notice} className="panel-notice" role="status">{notice}</p>)}

          {result.actions.length ? <Table aria-label="План действий по каналу">
            <thead>
              <tr>
                <th>Что нужно сделать</th>
                <th>{isOutgoing ? "Вид сбоя" : "Проверка в AMOS"}</th>
                <th className="numeric">Записей</th>
                <th className="numeric">Пакетов</th>
                <th>Действия</th>
              </tr>
            </thead>
            <tbody>
              {result.actions.map((item, index) => <tr key={index}>
                <td>
                  <strong>{item.instruction}</strong>
                  {!isOutgoing && item.kind === "missing_reference" && item.targetChannelLabel && <small className="cell-note">
                    Куда загрузить: <strong>{item.targetChannelLabel}</strong>
                  </small>}
                  {item.missingGuid && <small className="cell-note mono-code">{item.missingGuid}</small>}
                  <small className="cell-note">Причина: {item.reason}</small>
                  <details>
                    <summary>Подробности и пакеты ({item.deliveryIds.join(", ")})</summary>
                    <small className="cell-note">{item.sampleDetail}</small>
                  </details>
                </td>
                <td>
                  {item.kind === "transport_error" ? <Badge tone="warn">Сбой отправки</Badge>
                    : !isOutgoing && item.amosStatus === "missing" ? <Badge tone="bad">Нет в AMOS</Badge>
                      : !isOutgoing && item.amosStatus === "unverified" ? <Badge tone="warn">Не проверено</Badge>
                        : <Badge tone="neutral">Ошибка данных</Badge>}
                </td>
                <td className="numeric">{number(item.affectedRows)}</td>
                <td className="numeric">{number(item.affectedPackages)}</td>
                <td>
                  <div className="analytics-controls">
                    {item.missingGuid && <Button variant="ghost" onClick={() => copyGuid(item.missingGuid!)}>
                      {copiedGuid === item.missingGuid ? <><Check size={14} aria-hidden="true" /> Скопировано</> : <><Copy size={14} aria-hidden="true" /> GUID</>}
                    </Button>}
                    <Button variant="ghost" onClick={() => setInspectDeliveryId(item.sampleDeliveryId)}>
                      <FileCode2 size={14} aria-hidden="true" /> JSON (№ {item.sampleDeliveryId})
                    </Button>
                  </div>
                </td>
              </tr>)}
            </tbody>
          </Table> : <p className="table-foot">
            {!isOutgoing && result.alreadyInAmosCount > 0
              ? `Все проверенные записи (${number(result.alreadyInAmosCount)}) уже присутствуют в таблицах AMOS — действий не требуется.`
              : `За последние ${days} дн. неразрешённых ошибок по этому каналу нет.`}
          </p>}
        </>}
      </div>
    </dialog>

    {inspectDeliveryId && <PackageBodyDialog
      channel={channelId}
      deliveryId={inspectDeliveryId}
      close={() => setInspectDeliveryId(undefined)}
    />}
  </>
}
