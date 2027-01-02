import { Button, Flex, Result, Typography } from 'antd'
import { Look } from './Look'

/** One thing that the server says, and the ways on from there. src/Server/Screen.cs puts both into the page. */
export function Said({ said }: { said: HTMLTemplateElement }) {
  const what = said.content.querySelector('h1')!.textContent
  const ways = [...said.content.querySelectorAll('a')].map((way) => ({
    // As it stands there. Nothing in a template knows the address of the page, which would complete it.
    href: way.getAttribute('href')!,
    text: way.textContent,
  }))
  const sign = said.dataset.sign as 'none' | 'info' | 'error'
  return (
    <Look language={said.lang}>
      <Result
        {...(sign === 'none' ? { icon: null } : { status: sign })}
        title={<Typography.Title>{what}</Typography.Title>}
        extra={
          <Flex vertical gap="small" style={{ width: 'fit-content', marginInline: 'auto' }}>
            {ways.map(({ href, text }) => (
              <Button key={href} href={href}>
                {text}
              </Button>
            ))}
          </Flex>
        }
      />
    </Look>
  )
}
