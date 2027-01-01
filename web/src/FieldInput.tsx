import { Form, Input, Select } from 'antd'
import { createContext, useContext, useMemo } from 'react'
import { recordsOf } from './api'
import { labelOf } from './labelOf'
import { ReferenceInput } from './ReferenceInput'
import type { FieldView, FoundRecord } from './server'
import { useWords } from './words'
import type { Words } from './words/en'

/** Where something stands in what a form holds. */
export type Path = (string | number)[]

/** What all fields of a form have in common. */
export type Shared = {
  application: string
  /** What people see of the records that the form knows, by their id. */
  texts: Record<string, string>
  /** Told of a record that is chosen, before the form gets its id. */
  chosen: (record: FoundRecord) => void
  /** Told where something else is entered now. */
  changed: (path: Path) => void
}

/** Set by the form. A field asks here, so that it is drawn again when this changes, also where its row is not. */
export const SharedContext = createContext<Shared>({
  application: '',
  texts: {},
  chosen: () => undefined,
  changed: () => undefined,
})

/** What people see of a value that a form holds. */
export const seen = (field: FieldView, value: string, texts: Shared['texts'], words: Words) =>
  field.to && value ? (texts[value] ?? words.hidden) : labelOf(field, value)

/** Asks for one field, of a record or of a row. */
export function FieldInput({
  field,
  path,
  name = path,
  row,
}: {
  field: FieldView
  path: Path
  /** The path from the list on, for a row. Ant Design wants that there. */
  name?: Path
  /** What a screen reader calls it in a row, where the label stands over all rows. */
  row?: string
}) {
  const words = useWords()
  const { application, texts, chosen, changed } = useContext(SharedContext)
  const { label, type, required, multiline, min, choices, to } = field
  const records = useMemo(() => (to ? recordsOf(application, to) : undefined), [application, to])
  const item = { name, required, ...(row ? { style: { marginBottom: 0 } } : { label }) }
  const control = { 'aria-required': required, 'aria-label': row, onChange: () => changed(path) }
  return type === 'choice' || records ? (
    <Form.Item
      {...item}
      // The form holds a text for every field, and "" is nothing. The list shows nothing only without a value.
      getValueProps={(value: string) => ({
        value: value || undefined,
        ...(records && { text: seen(field, value, texts, words) }),
      })}
      normalize={(value?: string) => value ?? ''}
    >
      {records ? (
        <ReferenceInput {...control} allowClear={!required} records={records} chosen={chosen} />
      ) : (
        <Select
          {...control}
          allowClear={!required}
          options={choices.map((choice) => ({ value: choice.name, label: choice.label }))}
        />
      )}
    </Form.Item>
  ) : (
    <Form.Item {...item}>
      {multiline ? (
        // Not a height that follows the text: Ant Design measures that with a second field, which it hides with a style
        // that the policy of the page blocks, so people would see it.
        <Input.TextArea {...control} rows={5} />
      ) : (
        <Input
          {...control}
          autoComplete="off"
          // Digits are all that a phone offers then, so not where a number can be below zero.
          inputMode={min !== null && min >= 0 ? 'numeric' : undefined}
        />
      )}
    </Form.Item>
  )
}
