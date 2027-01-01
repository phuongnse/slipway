import { Select } from 'antd'
import { useCallback, useEffect, useState } from 'react'
import { failed, type Records } from './api'
import type { FoundRecord } from './server'
import { useLoaded } from './useLoaded'
import { useWords } from './words'

/** How long nobody types before the server is asked, in milliseconds. */
const pause = 250

/** Chooses another record. There can be very many, so the server searches for what is typed. */
export function ReferenceInput({
  value,
  text,
  records,
  onChange,
  chosen,
  ...control
}: {
  /** The id of the record, or nothing. The form gives this, and what is left in `control`. */
  value?: string
  onChange?: (value?: string) => void
  /** What people see of that record. */
  text?: string
  /** Those that can be chosen. */
  records: Records
  /** Told of a record before the form gets its id. */
  chosen: (record: FoundRecord) => void
  id?: string
  allowClear: boolean
  'aria-required': boolean
  'aria-label'?: string
}) {
  const words = useWords()
  const [open, setOpen] = useState(false)
  const [typed, setTyped] = useState('')
  const [search, setSearch] = useState('')
  useEffect(() => {
    const timer = setTimeout(() => setSearch(typed), pause)
    return () => clearTimeout(timer)
  }, [typed])
  const { value: answer, loading } = useLoaded(
    useCallback(async () => {
      try {
        return { found: open ? await records.search(search) : [] }
      } catch (thrown) {
        // Told here, where it takes nothing away that was entered in the rest of the form.
        return { found: [], problem: failed(thrown) }
      }
    }, [records, open, search]),
  )
  const waiting = loading || typed !== search
  // What answered other letters is not offered, or Enter would choose the first of it.
  const found = waiting ? [] : (answer?.found ?? [])
  return (
    <Select
      {...control}
      value={value}
      placeholder={words.typeToSearch}
      showSearch={{ filterOption: false, onSearch: setTyped }}
      onOpenChange={setOpen}
      loading={open && waiting}
      options={found.map((record) => ({ value: record.id, label: record.text }))}
      // A text alone, which the library also shows to whoever points at it. An element would need that added, and then it
      // would be there twice while the record is among those that can be chosen.
      labelRender={() => text ?? ''}
      notFoundContent={
        waiting ? words.searching : answer?.problem ? words.failed[answer.problem.reason] : words.nothingFound
      }
      onChange={(id?: string) => {
        const record = found.find((one) => one.id === id)
        if (record) {
          chosen(record)
        }
        onChange?.(id)
      }}
    />
  )
}
