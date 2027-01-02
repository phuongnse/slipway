import { Flex, Result, Spin, Typography } from 'antd'
import { useCallback, useEffect } from 'react'
import { loadSite } from './api'
import { Frame } from './Frame'
import { Look } from './Look'
import { NoPage, Problem } from './Problem'
import { RecordPage } from './RecordPage'
import { RecordTable } from './RecordTable'
import type { MissingView, PageView } from './server'
import { useLoaded } from './useLoaded'
import { useWords } from './words'

/** Before the server has said how a site looks. */
const plain = {
  release: 0,
  signIn: '',
  label: 'Slipway',
  language: navigator.language.split('-')[0],
  timeZone: 'UTC',
  color: null,
  pages: [],
  recordPages: [],
  missing: null,
}

/** One site as the server says that this person sees it, with one of its pages open. */
export function Site({
  application,
  site,
  page,
  record,
  change,
}: {
  application: string
  site: string
  page?: string
  /** The id of the one record that is open, or "new" for one that is to be added. */
  record?: string
  change: boolean
}) {
  const address = `/apps/${application}/${site}`
  const api = `/api${address}`
  const load = useCallback(() => loadSite(api), [api])
  const { value = plain, problem, loading, again } = useLoaded(load)
  const { label, pages } = value
  const open = page === undefined ? pages[0] : (record ? value.recordPages : pages).find(({ name }) => name === page)
  // Where somebody is in the menu, which has no page of a single record: at the table that opens it. One with all
  // records comes before those with only some, which the record can leave at any time.
  const from = (all: boolean) =>
    pages.find(({ content }) => content.some(({ opens, list }) => opens === page && !(all && list)))
  const at = record ? (from(true) ?? from(false)) : open
  useEffect(() => {
    document.title = open ? `${open.label} · ${label}` : label
  }, [open, label])
  return (
    <Look language={value.language} own={value.color}>
      <Frame
        label={label}
        pages={pages}
        open={at}
        address={address}
        // The one by which the site knew the person when the page was loaded, since a release can change it.
        signOut={`${address}/sign-out?sign-in=${value.signIn}`}
      >
        {loading ? (
          <Spin />
        ) : problem ? (
          <Problem problem={problem} again={again} />
        ) : open && record ? (
          <RecordPage
            part={open.content[0]!}
            api={api}
            site={label}
            timeZone={value.timeZone}
            address={`${address}/${open.name}`}
            list={`${address}/${at?.name}`}
            id={record === 'new' ? undefined : record}
            change={change}
          />
        ) : open ? (
          <Content page={open} api={api} site={address} />
        ) : pages.length > 0 ? (
          <NoPage />
        ) : value.missing ? (
          <NotThereYet {...value.missing} />
        ) : (
          <NothingYet />
        )}
      </Frame>
    </Look>
  )
}

const Content = ({ page, api, site }: { page: PageView; api: string; site: string }) => (
  <>
    <Typography.Title>{page.label}</Typography.Title>
    <Flex vertical gap="large">
      {page.content.map((table, index) => (
        <RecordTable key={`${page.name}/${index}`} table={table} api={api} site={site} />
      ))}
    </Flex>
  </>
)

/** For somebody who belongs to what is not there yet, such as a company that nobody has added. */
function NotThereYet({ label, code }: MissingView) {
  const words = useWords()
  return <Result title={words.notThereYet(label, code)} subTitle={words.askToAdd} />
}

/** For somebody who has no use of any page. */
function NothingYet() {
  const words = useWords()
  return <Result title={words.nothingForYou} />
}
