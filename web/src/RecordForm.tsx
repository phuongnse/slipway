import { Alert, Flex, Form, Input, Modal } from 'antd'
import { useEffect, useId, useState } from 'react'
import { failed, type Failed, type Records, type Values } from './api'
import type { FieldView, ListedRecord } from './server'
import { useWords } from './words'

/** Asks for the fields of a new record or of one that is there. What is wrong with them the server says. */
export function RecordForm({
  title,
  fields,
  records,
  record,
  close,
  saved,
}: {
  title: string
  fields: FieldView[]
  records: Records
  record?: ListedRecord
  close: () => void
  saved: () => void
}) {
  const words = useWords()
  const id = useId()
  const [form] = Form.useForm<Record<string, string>>()
  // The record as this form knows it, which changes when somebody else saved it meanwhile.
  const [known, setKnown] = useState(record)
  const [problem, setProblem] = useState<Failed>()
  const [busy, setBusy] = useState(false)
  const [firstWrong, setFirstWrong] = useState<string>()
  useEffect(() => {
    // Only now, since nothing can be entered while the form is busy.
    if (!busy && firstWrong) {
      form.focusField(firstWrong)
    }
  }, [form, busy, firstWrong])

  const store = async (entered: Values) => {
    if (!known) {
      await records.create(entered)
      return
    }

    const changed = Object.entries(entered).filter(([name, value]) => value !== (known.values[name] ?? ''))
    if (changed.length > 0) {
      await records.update(known, Object.fromEntries(changed))
    }
  }

  /** Shows what somebody else saved, and beside it what was entered here, so that neither is lost. */
  const takeOver = async (id: string, entered: Values) => {
    const latest = await records.find(id)
    form.setFields(
      fields.map(({ name }) => {
        const value = latest.values[name] ?? ''
        const mine = entered[name] ?? ''
        const lost = mine !== value && mine !== (known?.values[name] ?? '')
        return { name, value, errors: [], warnings: lost ? [words.youEntered(mine)] : [] }
      }),
    )
    setKnown(latest)
  }

  const save = async (entered: Values) => {
    setBusy(true)
    setProblem(undefined)
    setFirstWrong(undefined)
    try {
      await store(entered)
      saved()
      return
    } catch (thrown) {
      let why = failed(thrown)
      if (why.reason === 'changed' && known) {
        try {
          await takeOver(known.id, entered)
        } catch (also) {
          why = failed(also)
        }
      }

      const wrong = fields.flatMap((field) => {
        const errors = why.problems
          .filter((one) => one.field === field.name)
          .map(({ code }) => words.wrong[code](field))
        return errors.length > 0 ? [{ name: field.name, errors }] : []
      })
      form.setFields(wrong)
      setFirstWrong(wrong[0]?.name)
      setProblem(why)
      setBusy(false)
    }
  }

  return (
    <Modal
      open
      // In its place in the page. Outside of it, Ant Design would add a style without the code that the policy asks for.
      getContainer={false}
      title={title}
      okText={words.save}
      cancelText={words.cancel}
      // Not Ant Design's own sign that it is busy: after a fast answer that never goes away, unseen, and is read out.
      // It belongs to the form, though it stands outside of it, so the Enter key does what a click on it does.
      okButtonProps={{ disabled: busy, htmlType: 'submit', form: id }}
      // Neither a click beside it nor a key loses what was entered.
      mask={{ closable: false }}
      keyboard={false}
      onCancel={close}
      afterOpenChange={(open) => open && form.focusField(fields[0]!.name)}
    >
      <Flex vertical gap="middle">
        {problem && <Alert type="error" title={words.failed[problem.reason]} />}
        <Form
          id={id}
          form={form}
          layout="vertical"
          disabled={busy}
          initialValues={Object.fromEntries(fields.map(({ name }) => [name, record?.values[name] ?? '']))}
          onValuesChange={(changed) =>
            form.setFields(Object.keys(changed).map((name) => ({ name, errors: [], warnings: [] })))
          }
          onFinish={(entered) => void save(entered)}
        >
          {fields.map(({ name, label, required }) => (
            <Form.Item key={name} name={name} label={label} required={required}>
              <Input autoComplete="off" aria-required={required} />
            </Form.Item>
          ))}
        </Form>
      </Flex>
    </Modal>
  )
}
