import { Alert, Flex, Form, type FormInstance } from 'antd'
import { useEffect, useMemo, useState } from 'react'
import { failed, type Failed, type Records } from './api'
import { FieldInput, seen, SharedContext, type Path, type Shared } from './FieldInput'
import { Reload } from './Problem'
import { emptyRow, pathOf, RowsInput, type RowEntry } from './RowsInput'
import type { FieldProblem, FieldView, ListedRecord, PartView, RowsView, ShownRecord, ShownRow } from './server'
import { useWords } from './words'

/** What a form holds: a text for every field, and "" where there is nothing. */
export type Entry = { values: Record<string, string>; rows: Record<string, RowEntry[]> }

/** A record as the server gave it. Only one whose entity has rows needs them. */
export type Known = ListedRecord & Partial<Pick<ShownRecord, 'rows'>>

type Note = { name: Path; errors: string[]; warnings: string[] }

/** @param values Those of a record that is there. A new one has what its form begins with. */
const textsIn = (fields: FieldView[], values: ShownRow['values'] | undefined) =>
  Object.fromEntries(fields.map(({ name, begins }) => [name, (values ? values[name] : begins?.id) ?? '']))

/**
 * What the form asks for, which for a new record can be something else than for one that is there. Of one that is there,
 * only what came with it: the rest is hidden from the person, and would stand in the form as if it were empty.
 */
const asked = ({ fields, rows }: PartView, record?: Known) => ({
  fields: fields.filter(({ name, added, changed }) => (record ? changed && name in record.values : added)),
  rows: rows.filter(({ name, added, changed }) => (record ? changed && name in (record.rows ?? {}) : added)),
})

const entryOf = (part: PartView, record?: Known): Entry => ({
  values: textsIn(asked(part, record).fields, record?.values),
  rows: Object.fromEntries(
    asked(part, record).rows.map((kind) => {
      const there = (record?.rows?.[kind.name] ?? []).map(({ id, values }) => ({
        id,
        values: textsIn(kind.fields, values),
      }))
      return [kind.name, there.length === 0 && kind.required ? [emptyRow(kind)] : there]
    }),
  ),
})

/** What people see of the records that this one and its rows refer to, by their id. */
const namesIn = (record: Known): Shared['texts'] =>
  Object.fromEntries(
    [record, ...Object.values(record.rows ?? {}).flat()].flatMap(({ values, references }) =>
      Object.entries(references).map(([field, text]) => [values[field] ?? '', text ?? '']),
    ),
  )

/** What people see of the records with which the form for a new one begins. */
const namesAtFirst = ({ fields }: PartView): Shared['texts'] =>
  Object.fromEntries(fields.flatMap(({ begins }) => (begins ? [[begins.id, begins.text]] : [])))

/** Whether the rows of one kind are still those that the record has. */
const areAsThere = ({ fields }: RowsView, entered: RowEntry[], there: ShownRow[] = []) =>
  entered.length === there.length &&
  entered.every(
    ({ id, values }, index) =>
      id === there[index]!.id && fields.every(({ name }) => values[name] === (there[index]!.values[name] ?? '')),
  )

/** Lets somebody begin with the first field of a form that has just come up. */
export function focusFirst(form: FormInstance<Entry>, id: string, part: PartView, record?: Known) {
  const first = asked(part, record).fields[0]
  // Whoever was faster than the form is in a field already, and what they type has to stay there.
  if (first && !document.getElementById(id)?.contains(document.activeElement)) {
    form.focusField(['values', first.name])
  }
}

/** Asks for a new record or for one that is there, with its rows, or for what a workflow needs. What is wrong with them the server says. */
export function RecordForm({
  id,
  form,
  part,
  records,
  api,
  record,
  workflow,
  busy,
  setBusy,
  changed,
  saved,
}: {
  /** What a button outside of the form names to save it. */
  id: string
  form: FormInstance<Entry>
  part: PartView
  records: Records
  api: string
  record?: Known
  /** The name of the one that the record is to go through with what is entered. Without one, the record itself is saved. */
  workflow?: string
  /** Nothing can be entered then. After it has saved, the form stays so. */
  busy: boolean
  setBusy: (busy: boolean) => void
  /** Told when somebody has entered something. */
  changed?: () => void
  saved: (id: string) => void
}) {
  const words = useWords()
  // The record as this form knows it, which changes when somebody else saved it meanwhile.
  const [known, setKnown] = useState(record)
  const { fields, rows: kinds } = asked(part, known)
  const [texts, setTexts] = useState(() => (record ? namesIn(record) : namesAtFirst(part)))
  const [problem, setProblem] = useState<Failed>()
  const [firstWrong, setFirstWrong] = useState<Path>()
  useEffect(() => {
    // Only now, since nothing can be entered while the form is busy.
    if (!busy && firstWrong) {
      form.focusField(firstWrong)
    }
  }, [form, busy, firstWrong])
  // What to say in rows, some of which are there only once this is drawn.
  const [notes, setNotes] = useState<Note[]>([])
  useEffect(() => form.setFields(notes as Parameters<typeof form.setFields>[0]), [form, notes])

  const shared = useMemo(
    (): Shared => ({
      api,
      texts,
      chosen: ({ id, text }) => setTexts((before) => ({ ...before, [id]: text })),
      changed: (path) =>
        form.setFields([{ name: path, errors: [], warnings: [] }] as unknown as Parameters<typeof form.setFields>[0]),
    }),
    [api, texts, form],
  )

  const store = async ({ values, rows }: Entry) => {
    const rowsOf = (sent: RowsView[]) =>
      sent.length > 0 ? Object.fromEntries(sent.map(({ name }) => [name, rows[name]!])) : undefined
    if (!known) {
      return (await records.create({ values, rows: rowsOf(kinds) })).id
    }

    if (workflow) {
      return (await records.run(known, workflow, values)).id
    }

    // Only of what the form asks for now. It still holds what it asked for before somebody else saved the record.
    const other = fields
      .map(({ name }) => [name, values[name]!] as const)
      .filter(([name, value]) => value !== (known.values[name] ?? ''))
    // The server asks whether each kind that it gets may be changed, so it gets none that is as it was. Which rows of the
    // others are not, it finds itself.
    const touched = kinds.filter((kind) => !areAsThere(kind, rows[kind.name]!, known.rows?.[kind.name]))
    if (other.length > 0 || touched.length > 0) {
      await records.update(known, { values: Object.fromEntries(other), rows: rowsOf(touched) })
    }

    return known.id
  }

  /** What to say at each field once it shows what somebody else saved: what was entered here, where that is lost. */
  const lost = (
    of: FieldView[],
    pathTo: (field: string) => Path,
    latest: Record<string, string>,
    mine: Record<string, string>,
    before?: ShownRow['values'],
  ): Note[] =>
    of.map((field) => {
      const value = mine[field.name] ?? ''
      const isLost = value !== latest[field.name] && value !== (before?.[field.name] ?? '')
      return {
        name: pathTo(field.name),
        errors: [],
        warnings: isLost ? [words.youEntered(seen(field, value, texts, words))] : [],
      }
    })

  /** Shows what somebody else saved, and beside it what was entered here, so that neither is lost. */
  const takeOver = async (id: string, entered: Entry) => {
    const latest = await records.find(id)
    const theirs = entryOf(part, latest)
    // What the person sees of it can be something else now.
    const now = asked(part, latest)
    const said = lost(now.fields, (field) => ['values', field], theirs.values, entered.values, known?.values)
    for (const kind of now.rows) {
      const mine = entered.rows[kind.name] ?? []
      const before = new Map(known?.rows?.[kind.name]?.map((row) => [row.id, row.values]))
      const rows: RowEntry[] = []
      const keep = (row: RowEntry, own: RowEntry, note?: string) => {
        const index = rows.push(row) - 1
        const notesOfRow = lost(
          kind.fields,
          (field) => pathOf(kind, index, field),
          row.values,
          own.values,
          own.id ? before.get(own.id) : undefined,
        )
        if (note) {
          notesOfRow[0]?.warnings.unshift(note)
        }

        said.push(...notesOfRow)
      }

      const there = latest.rows[kind.name] ?? []
      for (const { id, values } of there) {
        const row = { id, values: textsIn(kind.fields, values) }
        const own = mine.find((one) => one.id === id)
        keep(row, own ?? row, !own && before.has(id) ? words.youRemoved : undefined)
      }

      for (const own of mine.filter((one) => !there.some(({ id }) => id === one.id))) {
        const old = own.id ? before.get(own.id) : undefined
        if (!old) {
          keep(own, own)
        } else if (kind.fields.some(({ name }) => own.values[name] !== (old[name] ?? ''))) {
          // It can only come back as a new one.
          keep({ values: own.values }, own, words.theyRemoved)
        }
      }

      theirs.rows[kind.name] = rows
    }

    form.setFieldsValue(theirs)
    setNotes(said)
    setKnown(latest)
    setTexts((before) => ({ ...before, ...namesIn(latest) }))
    return latest
  }

  /** What is wrong, at each place in the order in which people see them. */
  const wrongIn = (problems: FieldProblem[], { rows }: Entry): Note[] => {
    const at = (name: Path, is: (problem: FieldProblem) => boolean, say: (problem: FieldProblem) => string) => {
      const errors = problems.filter(is).map(say)
      return errors.length > 0 ? [{ name, errors, warnings: [] }] : []
    }
    const ofField = (field: FieldView) => (problem: FieldProblem) =>
      problem.code === 'tooMany' ? '' : words.wrong[problem.code](field)
    return [
      ...fields.flatMap((field) =>
        at(['values', field.name], (one) => !one.row && one.field === field.name, ofField(field)),
      ),
      ...kinds.flatMap((kind) => [
        ...at(
          ['rows', kind.name],
          (one) => !one.row && one.field === kind.name,
          ({ code }) => (code === 'tooMany' ? words.tooManyRows(kind.most) : words.noRow),
        ),
        ...(rows[kind.name] ?? []).flatMap((_, index) => {
          const own = problems.filter(({ row }) => row?.of === kind.name && row.index === index)
          return kind.fields.flatMap((field) =>
            at(pathOf(kind, index, field.name), (one) => own.includes(one) && one.field === field.name, ofField(field)),
          )
        }),
      ]),
    ]
  }

  const save = async () => {
    // All that the form holds. What it gives by itself leaves out the ids of the rows, which have no input.
    const entered = form.getFieldsValue(true) as Entry
    setBusy(true)
    setProblem(undefined)
    setFirstWrong(undefined)
    try {
      saved(await store(entered))
    } catch (thrown) {
      let why = failed(thrown)
      // Whoever runs a workflow has to look at the record again first, and that is not in this form.
      if (why.reason === 'changed' && known && !workflow) {
        try {
          const latest = await takeOver(known.id, entered)
          if (!latest.mayUpdate) {
            // What they saved also ended that it can be changed, so there is no use in saving again.
            why = { ...why, reason: 'notNow' }
          }
        } catch (also) {
          why = failed(also)
        }
      }

      const wrong = wrongIn(why.problems, entered)
      form.setFields(wrong as Parameters<typeof form.setFields>[0])
      setFirstWrong(wrong[0]?.name)
      setProblem(why)
      setBusy(false)
    }
  }

  return (
    <Flex vertical gap="middle">
      {problem && (
        <Alert
          type="error"
          title={words.failed[workflow && problem.reason === 'changed' ? 'notNow' : problem.reason]}
          {...(problem.reason === 'newRelease' && { description: words.copyFirst, action: <Reload /> })}
        />
      )}
      <Form
        id={id}
        form={form}
        layout="vertical"
        disabled={busy}
        initialValues={entryOf(part, record)}
        onValuesChange={changed}
        onFinish={() => void save()}
      >
        <SharedContext value={shared}>
          {fields.map((field) => (
            <FieldInput key={field.name} field={field} path={['values', field.name]} />
          ))}
          {kinds.map((kind) => (
            <RowsInput key={kind.name} kind={kind} />
          ))}
        </SharedContext>
      </Form>
    </Flex>
  )
}
