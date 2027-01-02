import type {
  Added,
  FieldProblem,
  FoundRecord,
  GoBack,
  Listed,
  RecordVersion,
  Refusal,
  Refused,
  ReleaseProblem,
  ShownHistory,
  ShownRecord,
  ShownReleases,
  SiteView,
  StudioRefusal,
  StudioRefused,
  StudioView,
  WentBack,
} from './server'

/** What is entered for a record: all of a new one, and of one that is there what is to change. */
export type Entered = Pick<Added, 'values' | 'rows'>
export type Order = { sort: string; descending: boolean }

/** Why something was not done: what the server said, or why it said nothing. */
export type Reason = Refusal | StudioRefusal | 'signedOut' | 'notUsable' | 'noAnswer' | 'other'

export class Failed extends Error {
  readonly reason: Reason
  /** What is wrong with the values that were entered. */
  readonly problems: FieldProblem[]
  /** What stands in the way of a release. */
  readonly ofRelease: ReleaseProblem[]

  constructor(reason: Reason, problems: FieldProblem[] = [], ofRelease: ReleaseProblem[] = []) {
    super(reason)
    this.reason = reason
    this.problems = problems
    this.ofRelease = ofRelease
  }
}

export const failed = (thrown: unknown) => (thrown instanceof Failed ? thrown : new Failed('other'))

/** Of which release the site on the screen is. With any other, the server does nothing and says so. */
let release: number | undefined

async function ask<T>(method: string, address: string, body?: object): Promise<T> {
  let answer: Response
  try {
    answer = await fetch(address, {
      method,
      headers: {
        ...(release !== undefined && { 'Slipway-Release': `${release}` }),
        ...(body && { 'Content-Type': 'application/json' }),
      },
      body: body && JSON.stringify(body),
    })
  } catch {
    throw new Failed('noAnswer')
  }

  if (answer.status === 401) {
    throw new Failed('signedOut')
  }

  if (answer.status === 503) {
    throw new Failed('notUsable')
  }

  const said = (await answer.json().catch(() => undefined)) as unknown
  if (answer.ok) {
    return said as T
  }

  const refused = said as Refused | StudioRefused | undefined
  throw !refused?.refusal
    ? new Failed('other')
    : refused.refusal === 'notReleased'
      ? new Failed(refused.refusal, [], refused.problems as ReleaseProblem[])
      : new Failed(refused.refusal, refused.problems as FieldProblem[])
}

/** A site as this person sees it. All that it needs lies below the same address. */
export async function loadSite(site: string) {
  const view = await ask<SiteView>('GET', site)
  release = view.release
  return view
}

/** The records of one entity, asked for from a site. With the name of a list, only those of that list are listed. */
export function recordsOf(site: string, entity: string, list?: string | null) {
  const address = `${site}/records/${entity}`
  return {
    list: ({ sort, descending }: Order, page: number) =>
      ask<Listed>(
        'GET',
        `${address}?${new URLSearchParams({ ...(list && { list }), sort, descending: `${descending}`, page: `${page}` })}`,
      ),
    search: (search: string) => ask<FoundRecord[]>('GET', `${address}/choices?${new URLSearchParams({ search })}`),
    history: (id: string, page: number) =>
      ask<ShownHistory>('GET', `${address}/${id}/history?${new URLSearchParams({ page: `${page}` })}`),
    find: (id: string) => ask<ShownRecord>('GET', `${address}/${id}`),
    create: (entered: Entered) => ask<RecordVersion>('POST', address, entered),
    update: ({ id, version }: RecordVersion, entered: Entered) =>
      ask<RecordVersion>('PATCH', `${address}/${id}`, { version, ...entered }),
    run: ({ id, version }: RecordVersion, workflow: string, values: Entered['values']) =>
      ask<RecordVersion>('POST', `${address}/${id}/workflows/${workflow}`, { version, values }),
  }
}

export type Records = ReturnType<typeof recordsOf>

/** Studio for one application. */
export function studioOf(application: string) {
  const address = `/api/studio/${application}`
  return {
    load: () => ask<StudioView>('GET', address),
    releases: (page: number) =>
      ask<ShownReleases>('GET', `${address}/releases?${new URLSearchParams({ page: `${page}` })}`),
    goBack: (release: number, body: GoBack) => ask<WentBack>('POST', `${address}/releases/${release}/back`, body),
  }
}

export type StudioApi = ReturnType<typeof studioOf>
