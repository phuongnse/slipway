import { useCallback, useEffect, useMemo, useState } from 'react'
import { failed, type Failed } from './api'

/** What is shown once the server has sent it. Of several requests the latest counts, whichever answer comes last. */
export function useLoaded<T>(load: () => Promise<T>) {
  const [times, setTimes] = useState(0)
  const asked = useMemo(() => ({ load, times }), [load, times])
  const [answer, setAnswer] = useState<{ to?: typeof asked; value?: T; problem?: Failed }>({})
  useEffect(() => {
    let latest = true
    asked.load().then(
      (value) => latest && setAnswer({ to: asked, value }),
      (thrown: unknown) => {
        const problem = failed(thrown)
        if (problem.reason === 'signedOut') {
          // The server leads to the sign-in, and from there back to this address.
          location.reload()
        } else if (latest) {
          setAnswer({ to: asked, problem })
        }
      },
    )
    return () => {
      latest = false
    }
  }, [asked])
  const again = useCallback(() => setTimes((last) => last + 1), [])
  return { value: answer.value, problem: answer.problem, loading: answer.to !== asked, again }
}
