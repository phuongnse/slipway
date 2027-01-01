import { Button, Descriptions, Flex, Form, Spin, Table, Typography } from 'antd'
import { useCallback, useEffect, useId, useMemo, useRef, useState } from 'react'
import { recordsOf, type Records } from './api'
import { NoPage, Problem } from './Problem'
import { focusFirst, RecordForm, type Entry } from './RecordForm'
import { RecordHistory } from './RecordHistory'
import type { PartView, ShownRecord, ShownRow } from './server'
import { alignOf, shown } from './shown'
import { useLoaded } from './useLoaded'
import { useWords } from './words'

/** One record on a page of its own, or the form that changes it or adds one. */
export function RecordPage({
  part,
  application,
  site,
  timeZone,
  address,
  list,
  id,
  change,
}: {
  part: PartView
  application: string
  /** What the site is called. */
  site: string
  /** In which times are shown. */
  timeZone: string
  /** That of this page, without the record. */
  address: string
  /** The address of the page with the table that opens this one. */
  list: string
  /** The record, or nothing for a new one. */
  id?: string
  change: boolean
}) {
  const records = useMemo(() => recordsOf(application, part.entity), [application, part])
  const {
    value: record,
    problem,
    loading,
    again,
  } = useLoaded(useCallback(async () => (id ? await records.find(id) : undefined), [records, id]))
  useEffect(() => {
    if (record) {
      document.title = `${record.title || part.label} · ${site}`
    }
  }, [record, part, site])
  if (!(id ? !change || part.mayUpdate : part.mayCreate)) {
    return <NoPage />
  }

  if (loading) {
    return <Spin />
  }

  if (problem) {
    return <Problem problem={problem} again={again} />
  }

  return record && !change ? (
    <Details part={part} records={records} record={record} timeZone={timeZone} address={address} />
  ) : (
    <Editor
      part={part}
      records={records}
      application={application}
      record={record}
      address={address}
      back={record ? `${address}/${record.id}` : list}
    />
  )
}

function Details({
  part,
  records,
  record,
  timeZone,
  address,
}: {
  part: PartView
  records: Records
  record: ShownRecord
  timeZone: string
  address: string
}) {
  const words = useWords()
  return (
    <>
      <Typography.Title>{record.title || part.label}</Typography.Title>
      <Flex vertical gap="large" align="start">
        {part.mayUpdate && <Button href={`${address}/${record.id}/change`}>{words.update}</Button>}
        <Descriptions
          column={1}
          items={part.fields.map((field) => ({
            key: field.name,
            label: field.label,
            children: shown(field, record),
          }))}
        />
        {part.rows.map(({ name, label, fields }) => (
          <Table<ShownRow>
            key={name}
            aria-label={label}
            title={() => <strong>{label}</strong>}
            style={{ width: '100%' }}
            scroll={{ x: true }}
            dataSource={record.rows[name]}
            rowKey="id"
            pagination={false}
            columns={fields.map((field) => ({
              key: field.name,
              title: field.label,
              align: alignOf(field),
              render: (_, row) => shown(field, row),
            }))}
          />
        ))}
        <RecordHistory part={part} records={records} id={record.id} timeZone={timeZone} />
      </Flex>
    </>
  )
}

function Editor({
  part,
  records,
  application,
  record,
  address,
  back,
}: {
  part: PartView
  records: Records
  application: string
  record?: ShownRecord
  address: string
  /** Where somebody goes who does not save. */
  back: string
}) {
  const words = useWords()
  const id = useId()
  const [form] = Form.useForm<Entry>()
  const [busy, setBusy] = useState(false)
  // Whether something would be lost with this page.
  const unsaved = useRef(false)
  useEffect(() => {
    const ask = (event: BeforeUnloadEvent) => {
      if (unsaved.current) {
        event.preventDefault()
      }
    }
    addEventListener('beforeunload', ask)
    return () => removeEventListener('beforeunload', ask)
  }, [])
  useEffect(() => focusFirst(form, id, part), [form, id, part])
  return (
    <>
      <Typography.Title>
        {record ? `${words.update}: ${record.title || part.label}` : `${words.create}: ${part.label}`}
      </Typography.Title>
      <Flex vertical gap="large">
        <RecordForm
          id={id}
          form={form}
          part={part}
          records={records}
          application={application}
          record={record}
          busy={busy}
          setBusy={setBusy}
          changed={() => {
            unsaved.current = true
          }}
          saved={(saved) => {
            unsaved.current = false
            // In the place of this page. Whoever went back to a form that is saved already could save it once more.
            location.replace(`${address}/${saved}`)
          }}
        />
        <Flex gap="small">
          <Button type="primary" htmlType="submit" form={id} disabled={busy}>
            {words.save}
          </Button>
          <Button href={back}>{words.cancel}</Button>
        </Flex>
      </Flex>
    </>
  )
}
