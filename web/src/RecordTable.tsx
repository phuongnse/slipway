import { Alert, App, Button, Flex, Table, type TableColumnType } from 'antd'
import { useCallback, useMemo, useState } from 'react'
import { recordsOf, type Order } from './api'
import { RecordDialog } from './RecordDialog'
import type { ListedRecord, PartView } from './server'
import { alignOf, shown } from './shown'
import { useLoaded } from './useLoaded'
import { useWords } from './words'

/** The records of one entity or some of them, a page at a time and in the order that the person chose, and what they may do with them. */
export function RecordTable({
  table,
  application,
  site,
}: {
  table: PartView
  application: string
  /** The address of the site, below which is the page that the table opens. */
  site: string
}) {
  const { entity, list, label, fields, columns, sortedBy, opens, mayCreate, mayUpdate } = table
  const words = useWords()
  const { message } = App.useApp()
  const records = useMemo(() => recordsOf(application, entity, list), [application, entity, list])
  const [order, setOrder] = useState<Order>({ sort: sortedBy[0]!, descending: false })
  const [page, setPage] = useState(0)
  const { value, problem, loading, again } = useLoaded(
    useCallback(() => records.list(order, page), [records, order, page]),
  )
  // The record that is being changed, or that there is to be a new one.
  const [open, setOpen] = useState<ListedRecord | 'new'>()
  return (
    <Flex vertical gap="middle" align="start">
      {mayCreate && (
        <Button type="primary" {...(opens ? { href: `${site}/${opens}/new` } : { onClick: () => setOpen('new') })}>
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
          ...columns
            .flatMap((name) => fields.filter((field) => field.name === name))
            .map((field, index): TableColumnType<ListedRecord> => ({
              key: field.name,
              title: field.label,
              align: alignOf(field),
              render: (_, record) =>
                opens && index === 0 ? (
                  <a href={`${site}/${opens}/${record.id}`}>{shown(field, record, words) ?? words.open}</a>
                ) : (
                  shown(field, record, words)
                ),
              sorter: sortedBy.includes(field.name),
              sortOrder: order.sort === field.name ? (order.descending ? 'descend' : 'ascend') : null,
              // The first one again after the last, so that a click always sorts.
              sortDirections: ['ascend', 'descend', 'ascend'],
            })),
          ...(mayUpdate && !opens
            ? [
                {
                  key: ' update',
                  align: 'end' as const,
                  render: (_: unknown, record: ListedRecord) =>
                    record.mayUpdate && <Button onClick={() => setOpen(record)}>{words.update}</Button>,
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
        <RecordDialog
          part={table}
          records={records}
          application={application}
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
