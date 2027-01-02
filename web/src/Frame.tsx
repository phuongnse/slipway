import { Button, Divider, Drawer, Flex, Grid, Layout, Menu } from 'antd'
import { useState, type ReactNode } from 'react'
import type { PageView } from './server'
import { useWords } from './words'

type Page = Pick<PageView, 'name' | 'label'>

/** What stands around every page: which site this is, the way to its pages, and the way out. */
export function Frame({
  label,
  pages,
  open,
  address,
  signOut,
  children,
}: {
  label: string
  pages: Page[]
  open?: Page
  address: string
  /** The address that signs the person out. */
  signOut: string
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
          <form method="post" action={signOut}>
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
