import { labelOf } from './labelOf'
import type { FieldView, ShownRow } from './server'

/** What people see of a field of a record or a row. */
export const shown = (field: FieldView, { values, references }: Pick<ShownRow, 'values' | 'references'>) =>
  shownValue(field, values[field.name], references[field.name])

/**
 * What people see of a value, with a whole number as the language of the page writes it.
 * @param text What they see of the record that it refers to.
 */
export function shownValue(field: FieldView, value?: string | null, text?: string | null) {
  if (value === null || value === undefined) {
    return null
  }

  return field.type === 'integer'
    ? new Intl.NumberFormat(document.documentElement.lang).format(BigInt(value))
    : (text ?? labelOf(field, value))
}

/** Digits of the same worth stand under each other. */
export const alignOf = ({ type }: FieldView) => (type === 'integer' ? ('end' as const) : undefined)
