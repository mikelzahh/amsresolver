import { type ComponentProps } from "react"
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
  return <span className={cn(badge({ tone }), className)} {...props}><i aria-hidden="true" />{children}</span>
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
  return <div className="table-scroll"><table className={cn("data-table", className)} {...props} /></div>
}
