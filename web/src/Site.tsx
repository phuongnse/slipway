import { Button, Divider, Drawer, Flex, Grid, Layout, Menu, Result, Spin, Typography } from 'antd'
import { useCallback, useEffect, useState, type ReactNode } from 'react'
import { loadSite } from './api'
import { Look } from './Look'
import { NoPage, Problem } from './Problem'
import { RecordPage } from './RecordPage'
import { RecordTable } from './RecordTable'
import type { PageView } from './server'
import { useLoaded } from './useLoaded'
import { useWords } from './words'

/** Before the server has said how a site looks, and for somebody who has none. */
const plain = {
  label: 'Slipway',
  language: navigator.language.split('-')[0],
  timeZone: 'UTC',
  color: null,
  pages: [],
  recordPages: [],
}

/** One site as the server says that this person sees it, with one of its pages open. */
export function Site({
  application = '',
  site = '',
  page,
  record,
  change,
}: {
  application?: string
  site?: string
  page?: string
  /** The id of the one record that is open, or "new" for one that is to be added. */
  record?: string
  change: boolean
}) {
  const load = useCallback(async () => (site ? await loadSite(application, site) : plain), [application, site])
  const { value = plain, problem, loading, again } = useLoaded(load)
  const { label, pages } = value
  const address = `/${application}/${site}`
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
      <Frame label={label} pages={pages} open={at} address={address}>
        {loading ? (
          <Spin />
        ) : problem ? (
          <Problem problem={problem} again={again} />
        ) : open && record ? (
          <RecordPage
            part={open.content[0]!}
            application={application}
            site={label}
            timeZone={value.timeZone}
            address={`${address}/${open.name}`}
            list={`${address}/${at?.name}`}
            id={record === 'new' ? undefined : record}
            change={change}
          />
        ) : open ? (
          <Content page={open} application={application} site={address} />
        ) : pages.length > 0 ? (
          <NoPage />
        ) : (
          <NothingYet />
        )}
      </Frame>
    </Look>
  )
}

/** What stands around every page: which site this is, the way to its pages, and the way out. */
function Frame({
  label,
  pages,
  open,
  address,
  children,
}: {
  label: string
  pages: PageView[]
  open?: PageView
  address: string
  children: ReactNode
}) {
  const words = useWords()
  const wide = Grid.useBreakpoint().md
  const [menuOpen, setMenuOpen] = useState(false)
  const menu = pages.length > 0 && (
    <nav aria-label={words.menu} style={{ height: '100%' }}>
      <Menu
        mode="inline"
        style={{ height: '100%' }}
        selectedKeys={open && [open.name]}
        items={pages.map((page) => ({
          key: page.name,
          label: <a href={`${address}/${page.name}`}>{page.label}</a>,
        }))}
      />
    </nav>
  )
  return (
    <Layout style={{ minHeight: '100vh' }}>
      <Layout.Header>
        <Flex justify="space-between" align="center">
          <Flex gap="middle" align="center">
            {menu && !wide && (
              <Button aria-expanded={menuOpen} onClick={() => setMenuOpen(true)}>
                {words.menu}
              </Button>
            )}
            <strong>{label}</strong>
          </Flex>
          <form method="post" action="/sign-out">
            <Button htmlType="submit">{words.signOut}</Button>
          </form>
        </Flex>
      </Layout.Header>
      <Divider style={{ margin: 0 }} />
      <Layout>
        {menu && wide && (
          <Layout.Sider theme="light" width={220}>
            {menu}
          </Layout.Sider>
        )}
        <Layout.Content style={{ padding: 24 }}>{children}</Layout.Content>
      </Layout>
      {menu && !wide && (
        <Drawer
          open={menuOpen}
          onClose={() => setMenuOpen(false)}
          placement="left"
          size={280}
          title={words.menu}
          // In its place in the page, for the reason that RecordDialog gives, and still over all of the window.
          getContainer={false}
          rootStyle={{ position: 'fixed' }}
          styles={{ body: { padding: 0 } }}
        >
          {menu}
        </Drawer>
      )}
    </Layout>
  )
}

const Content = ({ page, application, site }: { page: PageView; application: string; site: string }) => (
  <>
    <Typography.Title>{page.label}</Typography.Title>
    <Flex vertical gap="large">
      {page.content.map((table, index) => (
        <RecordTable key={`${page.name}/${index}`} table={table} application={application} site={site} />
      ))}
    </Flex>
  </>
)

/** For somebody who has no use of any page. */
function NothingYet() {
  const words = useWords()
  return <Result title={words.nothingForYou} />
}
