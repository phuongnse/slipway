import { labelOf } from './labelOf'
import type { FieldView, ShownRow } from './server'
import type { Words } from './words/en'

/** What people see of a field of a record or a row. */
export const shown = (
  field: FieldView,
  { values, references }: Pick<ShownRow, 'values' | 'references'>,
  words: Words,
) => shownValue(field, values[field.name], references[field.name], words)

/**
 * What people see of a value, with whole numbers and dates as the language of the page writes them.
 * @param text What they see of the record or the person that it refers to, or nothing when they may not see it.
 */
export function shownValue(
  field: FieldView,
  value: string | null | undefined,
  text: string | null | undefined,
  words: Words,
) {
  if (value === null || value === undefined) {
    return null
  }

  const { lang } = document.documentElement
  switch (field.type) {
    case 'integer':
      return new Intl.NumberFormat(lang).format(BigInt(value))
    case 'date':
      // A date alone is read as its beginning in UTC. Anywhere else it could be another day.
      return new Intl.DateTimeFormat(lang, { dateStyle: 'medium', timeZone: 'UTC' }).format(new Date(value))
    case 'reference':
    case 'person':
      return text ?? words.hidden
    default:
      return labelOf(field, value)
  }
}

/** Digits of the same worth stand under each other. */
export const alignOf = ({ type }: FieldView) => (type === 'integer' ? ('end' as const) : undefined)
