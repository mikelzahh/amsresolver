import { useEffect, useState } from "react"

export function usePersistedState<T>(storageKey: string, initialValue: T, explicit?: T | null, entryOnly = false): [T, (value: T | ((prev: T) => T)) => void] {
  const [state, setState] = useState<T>(() => {
    try {
      const view = window.history.state?.amsr
      if (view && Object.hasOwn(view, storageKey)) return view[storageKey] as T
      if (explicit != null) return explicit
      if (entryOnly) return initialValue
      const raw = window.sessionStorage.getItem(storageKey)
      if (raw !== null) return JSON.parse(raw) as T
    } catch { /* ignore storage errors */ }
    return explicit ?? initialValue
  })

  useEffect(() => {
    try {
      const prev = window.history.state
      window.history.replaceState({ ...prev, amsr: { ...prev?.amsr, [storageKey]:state } }, "")
      if (!entryOnly) window.sessionStorage.setItem(storageKey, JSON.stringify(state))
    } catch { /* ignore storage errors */ }
  }, [storageKey, state, entryOnly])

  return [state, setState]
}

export function usePreference(key: string, initial: boolean) {
  const [value,set] = useState(() => {
    try { return (localStorage.getItem(key) ?? String(initial)) === "true" }
    catch { return initial }
  })
  useEffect(() => {
    try { localStorage.setItem(key,String(value)) } catch { /* browser storage disabled */ }
  },[key,value])
  return [value,set] as const
}
