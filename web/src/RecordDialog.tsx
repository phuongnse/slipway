import { Form, Modal } from 'antd'
import { useId, useState } from 'react'
import type { Records } from './api'
import { focusFirst, RecordForm, type Entry } from './RecordForm'
import type { ListedRecord, PartView } from './server'
import { useWords } from './words'

/** The form for a record in a dialog over the table that has it. */
export function RecordDialog({
  table,
  records,
  application,
  record,
  close,
  saved,
}: {
  table: PartView
  records: Records
  application: string
  record?: ListedRecord
  close: () => void
  saved: () => void
}) {
  const words = useWords()
  const id = useId()
  const [form] = Form.useForm<Entry>()
  const [busy, setBusy] = useState(false)
  return (
    <Modal
      open
      // In its place in the page. Outside of it, Ant Design would add a style without the code that the policy asks for.
      getContainer={false}
      title={`${record ? words.update : words.create}: ${table.label}`}
      okText={words.save}
      cancelText={words.cancel}
      // Not Ant Design's own sign that it is busy: after a fast answer that never goes away, unseen, and is read out.
      // It belongs to the form, though it stands outside of it, so the Enter key does what a click on it does.
      okButtonProps={{ disabled: busy, htmlType: 'submit', form: id }}
      // Neither a click beside it nor a key loses what was entered.
      mask={{ closable: false }}
      keyboard={false}
      onCancel={close}
      afterOpenChange={(open) => {
        if (open) {
          focusFirst(form, id, table)
        }
      }}
    >
      <RecordForm
        id={id}
        form={form}
        part={table}
        records={records}
        application={application}
        record={record}
        busy={busy}
        setBusy={setBusy}
        saved={saved}
      />
    </Modal>
  )
}
