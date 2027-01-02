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
  const sign = said.dataset.sign as Sign
  return (
    <Look language={said.lang}>
      <OneThing sign={sign} what={what} ways={ways} />
    </Look>
  )
}

/** What stands over it. A page that only asks or tells something has none. */
type Sign = 'none' | 'info' | 'error'

/** One thing said in the middle, with a button for each way on from there. */
export function OneThing({ sign, what, ways }: { sign: Sign; what: string; ways: { href: string; text: string }[] }) {
  return (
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
  )
}
