import { Button, Divider, Drawer, Flex, Grid, Layout, Menu, Result, Spin, Typography } from 'antd'
import { useCallback, useEffect, useState, type ReactNode } from 'react'
import { loadSite, type Failed } from './api'
import { Look } from './Look'
import { RecordTable } from './RecordTable'
import type { PageView } from './server'
import { useLoaded } from './useLoaded'
import { useWords } from './words'

/** Before the server has said how a site looks, and for somebody who has none. */
const plain = { label: 'Slipway', language: navigator.language.split('-')[0], color: null, pages: [] }

/** One site as the server says that this person sees it, with one of its pages open. */
export function Site({ application = '', site = '', page }: { application?: string; site?: string; page?: string }) {
  const load = useCallback(async () => (site ? await loadSite(application, site) : plain), [application, site])
  const { value = plain, problem, loading, again } = useLoaded(load)
  const { label, pages } = value
  const open = page === undefined ? pages[0] : pages.find(({ name }) => name === page)
  useEffect(() => {
    document.title = open ? `${open.label} · ${label}` : label
  }, [open, label])
  return (
    <Look language={value.language} own={value.color}>
      <Frame label={label} pages={pages} open={open} address={`/${application}/${site}`}>
        {loading ? (
          <Spin />
        ) : problem ? (
          <Problem problem={problem} again={again} />
        ) : open ? (
          <Content page={open} application={application} />
        ) : (
          <Nothing here={pages.length > 0} />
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
          // In its place in the page, for the reason that RecordForm gives, and still over all of the window.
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

const Content = ({ page, application }: { page: PageView; application: string }) => (
  <>
    <Typography.Title>{page.label}</Typography.Title>
    <Flex vertical gap="large">
      {page.content.map((table) => (
        <RecordTable key={table.entity} table={table} application={application} />
      ))}
    </Flex>
  </>
)

function Nothing({ here }: { here: boolean }) {
  const words = useWords()
  return here ? (
    <Result title={words.noPage} extra={<a href="/">{words.toFirstPage}</a>} />
  ) : (
    <Result title={words.nothingForYou} />
  )
}

function Problem({ problem, again }: { problem: Failed; again: () => void }) {
  const words = useWords()
  return (
    <Result
      status="error"
      title={words.failed[problem.reason]}
      extra={<Button onClick={again}>{words.again}</Button>}
    />
  )
}
