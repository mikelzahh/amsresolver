import { useLayoutEffect, useRef, type ComponentProps } from "react"
import { cva, type VariantProps } from "class-variance-authority"
import { clsx, type ClassValue } from "clsx"
import { twMerge } from "tailwind-merge"

export const cn = (...values: ClassValue[]) => twMerge(clsx(values))

const button = cva("inline-flex items-center justify-center gap-2 rounded-md text-sm font-medium disabled:opacity-50", {
  variants: { variant: { default: "primary-button", outline: "outline-button", ghost: "ghost-button" } },
  defaultVariants: { variant: "outline" },
})
export function Button({ variant, className, ...props }: ComponentProps<"button"> & VariantProps<typeof button>) {
  return <button className={cn(button({ variant }), className)} type="button" {...props} />
}
const badge = cva("status-badge", {
  variants: { tone: { good: "status-good", bad: "status-bad", warn: "status-warn", neutral: "status-neutral" } },
  defaultVariants: { tone: "neutral" },
})
export type Tone = NonNullable<VariantProps<typeof badge>["tone"]>
export function Badge({ tone, className, children, ...props }: ComponentProps<"span"> & VariantProps<typeof badge>) {
  return <span className={cn(badge({ tone }), className)} {...props}>{children}</span>
}
export function Card({ className, ...props }: ComponentProps<"section">) {
  return <section className={cn("app-card", className)} {...props} />
}
export function CardHeader(props: ComponentProps<"header">) {
  return <header {...props} className={cn("card-header", props.className)} />
}
export function Input({ className, ...props }: ComponentProps<"input">) {
  return <input className={cn("field", className)} {...props} />
}
export function Table({ className, ...props }: ComponentProps<"table">) {
  const table = useRef<HTMLTableElement>(null)
  const stack = !className?.includes("channels-table")
  useLayoutEffect(() => {
    const element = table.current
    if (!element || !stack) return
    const media = matchMedia("(max-width:800px)")
    function labelRows() {
      if (!element || !media.matches) return
      const headers = Array.from(element.tHead?.rows[0]?.cells ?? [], c => c.textContent || "")
      for (const body of element.tBodies) {
        for (const row of body.rows) {
          const offset = body.rows[0]?.cells[0]?.rowSpan > 1 && row.sectionRowIndex > 0 ? 1 : 0
          for (const cell of row.cells)
            cell.dataset.label = cell.colSpan === 1 ? headers[cell.cellIndex + offset] || "" : ""
        }
      }
    }
    labelRows()
    media.addEventListener("change", labelRows)
    return () => media.removeEventListener("change", labelRows)
  })
  return <div className="table-scroll"><table ref={table} className={cn("data-table", stack && "stacked", className)} {...props} /></div>
}

export type SelectOption = { value: string; label: string }
export function Select({
  value,
  onChange,
  options,
  ariaLabel,
  placeholder = "Выберите…",
  disabled = false,
  className,
}: {
  value: string
  onChange: (value: string) => void
  options: SelectOption[]
  ariaLabel?: string
  placeholder?: string
  disabled?: boolean
  className?: string
}) {
  return <select className={cn("field", "native-select", className)} value={value}
    aria-label={ariaLabel} disabled={disabled} onChange={event => onChange(event.target.value)}>
    {!options.some(item => item.value === value) && <option disabled value={value}>{value || placeholder}</option>}
    {options.map(item => <option key={item.value} value={item.value}>{item.label}</option>)}
  </select>
}
