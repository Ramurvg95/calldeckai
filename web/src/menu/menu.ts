import type { ChoiceGroup, Menu, MenuItem } from '../api/types.ts'

/** The dietary tags a restaurant can state (restaurant-menu design M1), with how the page shows them. */
export const menuTags: [string, string][] = [
  ['vegetarian', 'Vegetarian'],
  ['vegan', 'Vegan'],
  ['gluten_free', 'Gluten free'],
  ['contains_nuts', 'Contains nuts'],
  ['spicy', 'Spicy'],
  ['halal', 'Halal'],
  ['kosher', 'Kosher'],
  ['house_favourite', 'House favourite'],
]

const alphabet = 'abcdefghijklmnopqrstuvwxyz234567'

/** A new id as the server expects it: a kind and 10 random base32 characters, for example it_k3m9q2x7ab. */
export function newId(kind: 'ct' | 'it' | 'cg' | 'op'): string {
  const bytes = crypto.getRandomValues(new Uint8Array(10))
  return `${kind}_${Array.from(bytes, (b) => alphabet[b % 32]).join('')}`
}

/** 1250 → "12.50". */
export function priceText(cents: number): string {
  return (cents / 100).toFixed(2)
}

/** "$12.50" → 1250 cents; "12" → 1200; null when it is not an amount with at most two decimals. */
export function parsePrice(text: string): number | null {
  const value = text.replaceAll('$', '').trim()
  return /^[+-]?\d{1,7}(\.\d{1,2})?$/.test(value) ? Math.round(Number(value) * 100) : null
}

/** "$12.50", or "+$3.00" for a price change. */
export function money(cents: number, signed = false): string {
  const text = `$${(Math.abs(cents) / 100).toFixed(2)}`
  return cents < 0 ? `−${text}` : signed ? `+${text}` : text
}

/** "Pick exactly 1", "Pick up to 5", "Pick 1 to 2". */
export function groupRule(group: Pick<ChoiceGroup, 'min' | 'max'>): string {
  if (group.min === group.max) {
    return `Pick exactly ${group.min}`
  }
  return group.min === 0 ? `Pick up to ${group.max} (optional)` : `Pick ${group.min} to ${group.max}`
}

export function emptyItem(): MenuItem {
  return { id: newId('it'), name: '', description: null, priceCents: 0, tags: [], available: true, availableHours: null, choiceGroups: [] }
}

export function emptyGroup(): ChoiceGroup {
  return { id: newId('cg'), name: '', min: 1, max: 1, options: [{ id: newId('op'), name: '', priceDeltaCents: 0 }] }
}

/** The usual spice question, required: one click in the editor (category-choices). */
export function spiceGroup(): ChoiceGroup {
  return {
    id: newId('cg'),
    name: 'Spice level',
    min: 1,
    max: 1,
    options: ['Mild', 'Medium', 'Hot', 'Extra hot'].map((name) => ({ id: newId('op'), name, priceDeltaCents: 0 })),
  }
}

export const itemCount = (menu: Menu) => menu.categories.reduce((n, c) => n + c.items.length, 0)

/**
 * The server's errors (paths such as categories[0].items[2].priceCents) by the item they belong to, and the rest
 * (whole-menu limits, category names) by category or menu.
 */
export function placeMenuErrors(errors: Record<string, string[]>, menu: Menu): { byItem: Map<string, string[]>; other: string[] } {
  const byItem = new Map<string, string[]>()
  const other: string[] = []
  for (const [path, messages] of Object.entries(errors)) {
    const match = /^categories\[(\d+)\]\.items\[(\d+)\]/.exec(path)
    const item = match ? menu.categories[Number(match[1])]?.items[Number(match[2])] : undefined
    if (item) {
      byItem.set(item.id, [...(byItem.get(item.id) ?? []), ...messages])
    } else {
      other.push(...messages)
    }
  }
  return { byItem, other }
}

export function sameMenu(a: Menu, b: Menu): boolean {
  return JSON.stringify(a) === JSON.stringify(b)
}

/** Every item with its category's id, in menu order. */
export function itemsOf(menu: Menu): (MenuItem & { categoryId: string })[] {
  return menu.categories.flatMap((c) => c.items.map((i) => ({ ...i, categoryId: c.id })))
}

/** What the chosen file is, from its name and type: only CSV can be read today (menu-photo-import task 1.1). */
export function fileKind(file: { name: string; type: string }): 'csv' | 'excel' | 'photo' | 'other' {
  const name = file.name.toLowerCase()
  if (name.endsWith('.csv') || file.type === 'text/csv') return 'csv'
  if (/\.(xlsx|xls|numbers|ods)$/.test(name)) return 'excel'
  if (file.type.startsWith('image/') || /\.(jpe?g|png|heic|heif|webp|pdf)$/.test(name) || file.type === 'application/pdf') return 'photo'
  return 'other'
}
