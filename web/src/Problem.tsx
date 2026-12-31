import { Button, Result } from 'antd'
import type { Failed } from './api'
import { useWords } from './words'

/** Why there is nothing to see. */
export function Problem({ problem, again }: { problem: Failed; again: () => void }) {
  const words = useWords()
  return (
    <Result
      status="error"
      title={words.failed[problem.reason]}
      extra={<Button onClick={again}>{words.again}</Button>}
    />
  )
}

/** There is no such page. */
export function NoPage() {
  const words = useWords()
  return <Result title={words.noPage} extra={<a href="/">{words.toFirstPage}</a>} />
}
