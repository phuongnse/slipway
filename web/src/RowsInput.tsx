import { Button, Flex, Form, Table, Typography } from 'antd'
import { useContext, useEffect, useMemo, useRef, useState } from 'react'
import { FieldInput, SharedContext, type Path } from './FieldInput'
import { markAfter } from './Look'
import type { RowsView } from './server'
import { useWords } from './words'

/** A row as a form holds it. Only one that the server has already has an id. */
export type RowEntry = { id?: string; values: Record<string, string> }

export const emptyRow = ({ fields }: RowsView): RowEntry => ({
  values: Object.fromEntries(fields.map(({ name }) => [name, ''])),
})

export const pathOf = (kind: RowsView, row: number, field: string): Path => ['rows', kind.name, row, 'values', field]

// A row as Form.List gives it: a key for good, and its place among the others, which is all that its cells say of it.
// What is entered in them is drawn by each field itself. So with hundreds of rows, one that is added leaves the others be.
type Place = { key: number; name: number }
const shouldCellUpdate = (now: Place, before: Place) => now.name !== before.name

/** Asks for the rows of one kind. */
export function RowsInput({ kind }: { kind: RowsView }) {
  const words = useWords()
  const { changed } = useContext(SharedContext)
  const form = Form.useFormInstance()
  // The same one each time: with another, Form.List draws every field in it again.
  const list = useMemo(() => ['rows', kind.name], [kind])
  const addButton = useRef<HTMLButtonElement>(null)
  // The row that was added last. It is there only once this is drawn.
  const [added, setAdded] = useState<{ index: number }>()
  useEffect(() => {
    const first = kind.fields[0]
    if (added && first) {
      form.focusField(pathOf(kind, added.index, first.name))
    }
  }, [form, kind, added])
  return (
    <Form.List name={list}>
      {(rows, { add, remove }, { errors }) => (
        <Flex vertical gap="small" align="start">
          <Typography.Text strong>{markAfter(kind.label, kind)}</Typography.Text>
          {rows.length > 0 && (
            <Table<Place>
              aria-label={kind.label}
              style={{ width: '100%' }}
              scroll={{ x: true }}
              dataSource={rows}
              rowKey="key"
              pagination={false}
              columns={[
                ...kind.fields.map((field) => ({
                  key: field.name,
                  title: markAfter(field.label, field),
                  width: `${90 / kind.fields.length}%`,
                  shouldCellUpdate,
                  onCell: () => ({ style: { verticalAlign: 'top' } }),
                  render: (_: unknown, { name }: Place) => (
                    <FieldInput
                      field={field}
                      path={pathOf(kind, name, field.name)}
                      name={[name, 'values', field.name]}
                      row={words.inRow(field.label, name + 1)}
                    />
                  ),
                })),
                {
                  key: ' remove',
                  align: 'end' as const,
                  shouldCellUpdate,
                  onCell: () => ({ style: { verticalAlign: 'top' } }),
                  render: (_: unknown, { name }: Place) => (
                    <Button
                      aria-label={words.inRow(words.removeRow, name + 1)}
                      onClick={() => {
                        remove(name)
                        changed(list)
                        // This button is gone then, and with it the place from where a key goes on.
                        addButton.current?.focus()
                      }}
                    >
                      {words.removeRow}
                    </Button>
                  ),
                },
              ]}
            />
          )}
          <Form.ErrorList errors={errors} />
          <Button
            ref={addButton}
            onClick={() => {
              add(emptyRow(kind))
              changed(list)
              setAdded({ index: rows.length })
            }}
          >
            {words.addRow}
          </Button>
        </Flex>
      )}
    </Form.List>
  )
}
