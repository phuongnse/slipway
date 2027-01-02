import { Button, Result } from 'antd'
import type { Failed } from './api'
import { OneThing } from './Said'
import { useWords } from './words'

/** Why there is nothing to see. */
export function Problem({ problem, again }: { problem: Failed; again: () => void }) {
  const words = useWords()
  return (
    <Result status="error" title={words.failed[problem.reason]} extra={<Again problem={problem} again={again} />} />
  )
}

/** The way on after a problem. Asking once more does not help when it is the whole page that is out of date. */
export function Again({ problem, again }: { problem: Failed; again: () => void }) {
  const words = useWords()
  return problem.reason === 'newRelease' ? <Reload /> : <Button onClick={again}>{words.again}</Button>
}

export const Reload = () => <Button onClick={() => location.reload()}>{useWords().reload}</Button>

/** There is no such page. */
export function NoPage() {
  const words = useWords()
  return <OneThing sign="info" what={words.noPage} ways={[{ href: '/', text: words.toFirstPage }]} />
}
