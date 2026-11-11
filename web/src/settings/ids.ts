/** The id of a field's input, so the error summary can move focus to it. */
export const fieldId = (name: string) => `settings-${name.replace(/[^a-zA-Z0-9]+/g, '-')}`

const inputClass =
  'block w-full rounded-lg border bg-white px-3 py-2 text-sm text-slate-900 shadow-sm placeholder:text-slate-400 focus:border-brand-600 focus:outline-none focus:ring-2 focus:ring-brand-600/20'

export function inputClasses(invalid: boolean) {
  return `${inputClass} ${invalid ? 'border-safety-border' : 'border-slate-300'}`
}
