import { labelOf } from './labelOf'
import type { FieldView, ShownRow } from './server'

/** What people see of a field of a record or a row, with a whole number as the language of the page writes it. */
export function shown(field: FieldView, { values, references }: Pick<ShownRow, 'values' | 'references'>) {
  const value = values[field.name] ?? null
  if (value === null) {
    return null
  }

  return field.type === 'integer'
    ? new Intl.NumberFormat(document.documentElement.lang).format(BigInt(value))
    : (references[field.name] ?? labelOf(field, value))
}

/** Digits of the same worth stand under each other. */
export const alignOf = ({ type }: FieldView) => (type === 'integer' ? ('end' as const) : undefined)
