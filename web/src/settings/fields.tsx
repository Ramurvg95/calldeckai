import type { ReactNode } from 'react'
import { fieldId, inputClasses } from './ids.ts'

/** The server's messages for a field, shown under it and linked by aria-describedby. */
export function FieldErrors({ id, messages }: { id: string; messages: string[] | undefined }) {
  if (!messages || messages.length === 0) {
    return null
  }
  return (
    <ul id={id} className="mt-1.5 space-y-0.5 text-sm text-safety-fg">
      {messages.map((message) => (
        <li key={message}>{message}</li>
      ))}
    </ul>
  )
}

function describedBy(...ids: (string | false | undefined)[]) {
  const value = ids.filter(Boolean).join(' ')
  return value.length > 0 ? value : undefined
}

/** A labelled text input or textarea with an optional hint, character counter and errors. */
export function TextField({
  name,
  label,
  value,
  onChange,
  errors,
  hint,
  maxLength,
  multiline = false,
  rows = 3,
  type = 'text',
  placeholder,
  inputMode,
  suffix,
}: {
  name: string
  label: string
  value: string
  onChange: (value: string) => void
  errors?: string[]
  hint?: ReactNode
  maxLength?: number
  multiline?: boolean
  rows?: number
  type?: 'text' | 'email' | 'tel'
  placeholder?: string
  inputMode?: 'decimal' | 'numeric'
  /** A unit shown after a short input, such as "%" or "minutes". */
  suffix?: string
}) {
  const id = fieldId(name)
  const invalid = (errors?.length ?? 0) > 0
  const props = {
    id,
    value,
    maxLength,
    placeholder,
    inputMode,
    'aria-invalid': invalid || undefined,
    'aria-describedby': describedBy(hint !== undefined && `${id}-hint`, maxLength !== undefined && `${id}-count`, invalid && `${id}-errors`),
    className: inputClasses(invalid),
  }
  return (
    <div>
      <label htmlFor={id} className="block text-sm font-medium text-slate-800">
        {label}
      </label>
      {hint !== undefined && (
        <p id={`${id}-hint`} className="mt-0.5 text-sm text-slate-500">
          {hint}
        </p>
      )}
      <div className="mt-1.5">
        {multiline ? (
          <textarea {...props} rows={rows} onChange={(e) => onChange(e.target.value)} />
        ) : (
          suffix ? (
            <div className="flex items-center gap-2">
              <input {...props} className={`${props.className} max-w-32`} type={type} onChange={(e) => onChange(e.target.value)} />
              <span className="text-sm text-slate-600">{suffix}</span>
            </div>
          ) : (
            <input {...props} type={type} onChange={(e) => onChange(e.target.value)} />
          )
        )}
      </div>
      {maxLength !== undefined && (
        <p id={`${id}-count`} className="mt-1 text-right text-xs text-slate-500 tabular-nums">
          {value.length} of {maxLength} characters
        </p>
      )}
      <FieldErrors id={`${id}-errors`} messages={errors} />
    </div>
  )
}
