import { useEffect, useMemo, useRef, useState } from "react"
import { Check, Copy, X } from "lucide-react"
import { read } from "./api"
import { Button, CardHeader } from "./ui"

function formatBody(raw: string): { text: string; isJson: boolean } {
  const trimmed = raw.trim()
  if (!trimmed) return { text: "", isJson: false }
  if (trimmed.startsWith("{") || trimmed.startsWith("[")) {
    try {
      return { text: JSON.stringify(JSON.parse(trimmed), null, 2), isJson: true }
    } catch {
      return { text: raw, isJson: false }
    }
  }
  return { text: raw, isJson: false }
}

export function PackageBodyDialog({ channel, deliveryId, close }: {
  channel: string
  deliveryId: string
  close: () => void
}) {
  const dialog = useRef<HTMLDialogElement>(null)
  const [result, setResult] = useState<{ body: string | null }>()
  const [error, setError] = useState("")
  const [copied, setCopied] = useState(false)

  useEffect(() => {
    dialog.current?.showModal()
    const controller = new AbortController()
    setResult(undefined)
    setError("")
    setCopied(false)
    read<{ body: string | null }>("/api/packages/body?" + new URLSearchParams({ channel, deliveryId }), controller.signal)
      .then(value => { if (!controller.signal.aborted) setResult(value) })
      .catch(reason => { if (!controller.signal.aborted) setError(reason.message) })
    return () => controller.abort()
  }, [channel, deliveryId])

  const formatted = useMemo(() => (result?.body ? formatBody(result.body) : null), [result])

  async function copyContent() {
    if (!formatted?.text) return
    try {
      await navigator.clipboard.writeText(formatted.text)
      setCopied(true)
      setTimeout(() => setCopied(false), 2000)
    } catch {
      setCopied(false)
    }
  }

  return <dialog ref={dialog} onClose={close} className="package-body-dialog" aria-label={"Содержимое пакета " + deliveryId}>
    <CardHeader>
      <div>
        <h2>Содержимое пакета № {deliveryId}</h2>
        <p>{channel}</p>
      </div>
      <div className="analytics-controls">
        {formatted?.text && <Button onClick={copyContent}>
          {copied ? <><Check size={15} aria-hidden="true" /> Скопировано</> : <><Copy size={15} aria-hidden="true" /> Скопировать {formatted.isJson ? "JSON" : "текст"}</>}
        </Button>}
        <Button variant="ghost" aria-label="Закрыть" onClick={() => dialog.current?.close()}>
          <X size={20} aria-hidden="true" />
        </Button>
      </div>
    </CardHeader>
    {error ? <p className="panel-notice" role="alert">{error}</p>
      : !result ? <p className="table-foot" role="status">Загружаем содержимое пакета…</p>
      : formatted?.text ? <pre className="package-body mono-code" tabIndex={0}>{formatted.text}</pre>
      : <p className="table-foot">В пакете нет содержимого.</p>}
  </dialog>
}
