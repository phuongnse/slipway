import { Flex, Table } from 'antd'
import { useCallback, useMemo, useState } from 'react'
import type { Records } from './api'
import { Problem } from './Problem'
import type { Change, FieldView, HistoryEntry, PartView, RowChange, ShownHistory } from './server'
import { shownValue } from './shown'
import { useLoaded } from './useLoaded'
import { useWords } from './words'

/** Who changed a record, when, and what each value was before and after, a page at a time and the newest first. */
export function RecordHistory({
  part,
  records,
  id,
  timeZone,
}: {
  part: PartView
  records: Records
  id: string
  timeZone: string
}) {
  const words = useWords()
  const [page, setPage] = useState(0)
  const { value, problem, loading, again } = useLoaded(
    useCallback(() => records.history(id, page), [records, id, page]),
  )
  const time = useMemo(
    () => new Intl.DateTimeFormat(document.documentElement.lang, { dateStyle: 'medium', timeStyle: 'short', timeZone }),
    [timeZone],
  )
  if (problem) {
    return <Problem problem={problem} again={again} />
  }

  return (
    <Table<HistoryEntry>
      aria-label={words.history}
      title={() => <strong>{words.history}</strong>}
      style={{ width: '100%' }}
      scroll={{ x: true }}
      loading={loading}
      dataSource={value?.entries}
      rowKey="version"
      onRow={() => ({ style: { verticalAlign: 'top' } })}
      columns={[
        {
          key: 'when',
          title: words.when,
          render: (_, { at }) => <span style={{ whiteSpace: 'nowrap' }}>{time.format(new Date(at))}</span>,
        },
        { key: 'who', title: words.who, dataIndex: 'person' },
        {
          key: 'what',
          title: words.what,
          render: (_, entry) => <What part={part} entry={entry} value={value!} />,
        },
      ]}
      pagination={{
        current: page + 1,
        pageSize: value?.pageSize,
        total: value?.total,
        showSizeChanger: false,
        hideOnSinglePage: true,
        showTotal: (total, [from, to]) => words.range(from, to, total),
        onChange: (current) => setPage(current - 1),
      }}
    />
  )
}

type References = ShownHistory['references']

function What({
  part,
  entry,
  value: { references, workflows },
}: {
  part: PartView
  entry: HistoryEntry
  value: ShownHistory
}) {
  const words = useWords()
  return (
    // A text can have several lines.
    <Flex vertical style={{ whiteSpace: 'pre-wrap' }}>
      {entry.added && <strong>{words.recordAdded}</strong>}
      {entry.workflow && workflows[entry.workflow] && <strong>{workflows[entry.workflow]}</strong>}
      {part.fields.map((field) => {
        const change = entry.fields[field.name]
        return (
          change && (
            <div key={field.name}>
              <Value field={field} change={change} whole={entry.added} references={references} />
            </div>
          )
        )
      })}
      {part.rows.map(({ name, label, fields }) =>
        (entry.rows[name] ?? []).map((row) => (
          <div key={row.row}>
            {label}, {words.rowWas[row.was]}:{' '}
            {valuesOf(fields, row).map(({ field, change, whole }, index) => (
              <span key={field.name}>
                {index > 0 && ' · '}
                <Value field={field} change={change} whole={whole} references={references} />
              </span>
            ))}
          </div>
        )),
      )}
    </Flex>
  )
}

/** All that is known of a row, also what did not change, since that is how people know which one it is. */
const valuesOf = (fields: FieldView[], { was, changes, unchanged }: RowChange) =>
  fields.flatMap((field) => {
    const change = changes[field.name]
    const same = unchanged?.[field.name]
    return change
      ? [{ field, change, whole: was !== 'changed' }]
      : same
        ? [{ field, change: { old: same, new: same }, whole: true }]
        : []
  })

/** A field with what it was and what it became, or with its one value where there is no other to compare it with. */
function Value({
  field,
  change,
  whole,
  references,
}: {
  field: FieldView
  change: Change
  whole: boolean
  references: References
}) {
  const words = useWords()
  const seen = (value: string | null) => shownValue(field, value, value && references[value]) ?? words.nothing
  return (
    <>
      {field.label}: {whole ? seen(change.new ?? change.old) : `${seen(change.old)} → ${seen(change.new)}`}
    </>
  )
}
