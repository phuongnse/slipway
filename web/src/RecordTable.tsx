import { Alert, App, Button, Flex, Table, type TableColumnType } from 'antd'
import { useCallback, useMemo, useState } from 'react'
import { recordsOf, type Order } from './api'
import { labelOf } from './labelOf'
import { RecordForm } from './RecordForm'
import type { FieldView, ListedRecord, TableView } from './server'
import { useLoaded } from './useLoaded'
import { useWords } from './words'

/** A value as a table shows it, with a number as the language of the page writes it. */
const shown = (field: FieldView, value: string) =>
  field.type === 'integer'
    ? new Intl.NumberFormat(document.documentElement.lang).format(BigInt(value))
    : labelOf(field, value)

/** The records of one entity, a page at a time and in the order that the person chose, and what they may do with them. */
export function RecordTable({ table, application }: { table: TableView; application: string }) {
  const { entity, label, fields, mayCreate, mayUpdate } = table
  const words = useWords()
  const { message } = App.useApp()
  const records = useMemo(() => recordsOf(application, entity), [application, entity])
  const [order, setOrder] = useState<Order>({ sort: fields[0]!.name, descending: false })
  const [page, setPage] = useState(0)
  const { value, problem, loading, again } = useLoaded(
    useCallback(() => records.list(order, page), [records, order, page]),
  )
  // The record that is being changed, or that there is to be a new one.
  const [open, setOpen] = useState<ListedRecord | 'new'>()
  return (
    <Flex vertical gap="middle" align="start">
      {mayCreate && (
        <Button type="primary" onClick={() => setOpen('new')}>
          {words.create}
        </Button>
      )}
      {problem && (
        <Alert
          type="error"
          title={words.failed[problem.reason]}
          action={<Button onClick={again}>{words.again}</Button>}
        />
      )}
      <Table<ListedRecord>
        aria-label={label}
        style={{ width: '100%' }}
        scroll={{ x: true }}
        rowKey="id"
        loading={loading}
        dataSource={value?.records}
        columns={[
          ...fields.map((field): TableColumnType<ListedRecord> => ({
            key: field.name,
            title: field.label,
            dataIndex: ['values', field.name],
            // Digits of the same worth stand under each other.
            align: field.type === 'integer' ? 'end' : undefined,
            render: (value: string | null) => value !== null && shown(field, value),
            sorter: true,
            sortOrder: order.sort === field.name ? (order.descending ? 'descend' : 'ascend') : null,
            // The first one again after the last, so that a click always sorts.
            sortDirections: ['ascend', 'descend', 'ascend'],
          })),
          ...(mayUpdate
            ? [
                {
                  key: ' update',
                  align: 'end' as const,
                  render: (_: unknown, record: ListedRecord) => (
                    <Button onClick={() => setOpen(record)}>{words.update}</Button>
                  ),
                },
              ]
            : []),
        ]}
        pagination={{
          current: page + 1,
          pageSize: value?.pageSize,
          total: value?.total,
          showSizeChanger: false,
          hideOnSinglePage: true,
          showTotal: (total, [from, to]) => words.range(from, to, total),
        }}
        onChange={({ current = 1 }, _, sorted, { action }) => {
          if (action === 'paginate') {
            setPage(current - 1)
          } else if (!Array.isArray(sorted)) {
            setOrder({ sort: String(sorted.columnKey), descending: sorted.order === 'descend' })
            setPage(0)
          }
        }}
      />
      {open && (
        <RecordForm
          title={`${open === 'new' ? words.create : words.update}: ${label}`}
          fields={fields}
          records={records}
          record={open === 'new' ? undefined : open}
          close={() => setOpen(undefined)}
          saved={() => {
            setOpen(undefined)
            void message.success(words.saved)
            again()
          }}
        />
      )}
    </Flex>
  )
}
