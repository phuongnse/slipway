import { Form, Modal } from 'antd'
import { useId, useMemo, useState } from 'react'
import type { Records } from './api'
import { focusFirst, RecordForm, type Entry } from './RecordForm'
import type { ListedRecord, PartView, WorkflowView } from './server'
import { useWords } from './words'

/** The form for a record, or for what a workflow asks about one, in a dialog over the page that shows it. */
export function RecordDialog({
  part,
  records,
  application,
  record,
  workflow,
  close,
  saved,
}: {
  part: PartView
  records: Records
  application: string
  record?: ListedRecord
  /** The one to run on the record, or nothing when the record itself is changed or added. */
  workflow?: WorkflowView
  close: () => void
  saved: () => void
}) {
  const words = useWords()
  const id = useId()
  const [form] = Form.useForm<Entry>()
  const [busy, setBusy] = useState(false)
  const asked = useMemo(() => (workflow ? { ...part, fields: workflow.asks, rows: [] } : part), [part, workflow])
  return (
    <Modal
      open
      // In its place in the page. Outside of it, Ant Design would add a style without the code that the policy asks for.
      getContainer={false}
      title={`${workflow?.label ?? (record ? words.update : words.create)}: ${part.label}`}
      okText={workflow?.label ?? words.save}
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
          focusFirst(form, id, asked, record)
        }
      }}
    >
      <RecordForm
        id={id}
        form={form}
        part={asked}
        records={records}
        application={application}
        record={record}
        workflow={workflow?.name}
        busy={busy}
        setBusy={setBusy}
        saved={saved}
      />
    </Modal>
  )
}
