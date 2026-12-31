import { Button, Flex, Form, Table, Typography } from 'antd'
import { useEffect, useRef, useState } from 'react'
import { FieldInput, type Path, type Shared } from './FieldInput'
import { markAfter } from './Look'
import type { RowsView } from './server'
import { useWords } from './words'

/** A row as a form holds it. Only one that the server has already has an id. */
export type RowEntry = { id?: string; values: Record<string, string> }

export const emptyRow = ({ fields }: RowsView): RowEntry => ({
  values: Object.fromEntries(fields.map(({ name }) => [name, ''])),
})

export const pathOf = (kind: RowsView, row: number, field: string): Path => ['rows', kind.name, row, 'values', field]

/** Asks for the rows of one kind. */
export function RowsInput({ kind, shared }: { kind: RowsView; shared: Shared }) {
  const words = useWords()
  const form = Form.useFormInstance()
  const list = ['rows', kind.name]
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
            <Table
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
                  onCell: () => ({ style: { verticalAlign: 'top' } }),
                  render: (_: unknown, { name }: { name: number }) => (
                    <FieldInput
                      field={field}
                      path={pathOf(kind, name, field.name)}
                      name={[name, 'values', field.name]}
                      row={words.inRow(field.label, name + 1)}
                      shared={shared}
                    />
                  ),
                })),
                {
                  key: ' remove',
                  align: 'end' as const,
                  onCell: () => ({ style: { verticalAlign: 'top' } }),
                  render: (_: unknown, { name }: { name: number }) => (
                    <Button
                      aria-label={words.inRow(words.removeRow, name + 1)}
                      onClick={() => {
                        remove(name)
                        shared.changed(list)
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
              shared.changed(list)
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
