import { Result, Spin, Typography } from 'antd'
import { useEffect, useMemo } from 'react'
import { studioOf } from './api'
import { Frame } from './Frame'
import { Look } from './Look'
import { Problem } from './Problem'
import { ReleaseList } from './ReleaseList'
import type { StudioView } from './server'
import { useLoaded } from './useLoaded'
import { useWords } from './words'

/** Where people look after an application. It works also while the application itself cannot be used. */
export function Studio({ application }: { application: string }) {
  const studio = useMemo(() => studioOf(application), [application])
  const { value, problem, loading, again } = useLoaded(studio.load)
  const label = `Studio · ${application}`
  useEffect(() => {
    document.title = label
  }, [label])
  const address = `/studio/${application}`
  return (
    <Look language={value?.language ?? navigator.language.split('-')[0]!}>
      <Frame label={label} pages={[]} address={address} signOut={`${address}/sign-out`}>
        {problem ? (
          <Problem problem={problem} again={again} />
        ) : loading || !value ? (
          <Spin />
        ) : value.rights.length === 0 ? (
          <NoRight {...value} />
        ) : (
          <Releases studio={studio} mayRelease={value.rights.includes('release')} />
        )}
      </Frame>
    </Look>
  )
}

function Releases(props: Parameters<typeof ReleaseList>[0]) {
  const words = useWords()
  return (
    <>
      <Typography.Title>{words.releases}</Typography.Title>
      <ReleaseList {...props} />
    </>
  )
}

/** For somebody who has signed in and may do nothing yet. Whoever lets them has to know what they are called. */
function NoRight({ person, application }: StudioView) {
  const words = useWords()
  return <Result title={words.noRight(person, application)} subTitle={words.askForRight} />
}
