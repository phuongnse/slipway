import { App, Button, Flex, Modal, Table, Typography } from 'antd'
import { useCallback, useMemo, useState } from 'react'
import { failed, type Failed, type StudioApi } from './api'
import { Problem, Reload } from './Problem'
import type { PartChange, ReleaseMark, ShownRelease } from './server'
import { useLoaded } from './useLoaded'
import { useWords } from './words'

/** The releases of an application, the newest first: when each came, from whom, what it changed, and the way back to it. */
export function ReleaseList({ studio, mayRelease }: { studio: StudioApi; mayRelease: boolean }) {
  const words = useWords()
  const [page, setPage] = useState(0)
  const { value, problem, loading, again } = useLoaded(useCallback(() => studio.releases(page), [studio, page]))
  const [backTo, setBackTo] = useState<number>()
  // In the time zone of the browser. That of the application can be one of what is wrong with it.
  const time = useMemo(
    () => new Intl.DateTimeFormat(document.documentElement.lang, { dateStyle: 'medium', timeStyle: 'short' }),
    [],
  )
  if (problem) {
    return <Problem problem={problem} again={again} />
  }

  return (
    <>
      <Table<ShownRelease>
        aria-label={words.releases}
        scroll={{ x: true }}
        loading={loading}
        dataSource={value?.releases}
        rowKey="number"
        onRow={() => ({ style: { verticalAlign: 'top' } })}
        columns={[
          { key: 'number', title: words.release, dataIndex: 'number' },
          {
            key: 'when',
            title: words.when,
            render: (_, { at }) => <span style={{ whiteSpace: 'nowrap' }}>{time.format(new Date(at))}</span>,
          },
          { key: 'who', title: words.who, render: (_, { by }) => by ?? words.byCommand },
          { key: 'what', title: words.what, render: (_, release) => <Changes {...release} /> },
          {
            key: 'back',
            render: (_, { number }) =>
              number === value!.newest.number ? (
                <Typography.Text type="secondary">{words.inUse}</Typography.Text>
              ) : (
                mayRelease && (
                  <Button size="small" aria-label={words.backTo(number)} onClick={() => setBackTo(number)}>
                    {words.back}
                  </Button>
                )
              ),
          },
        ]}
        pagination={{
          current: page + 1,
          pageSize: value?.pageSize,
          total: value?.total,
          showSizeChanger: false,
          hideOnSinglePage: true,
          showTotal: (total, [from, to]) => words.range(from, to, total),
          onChange: (current) => setPage(current - 1),
        }}
      />
      {backTo !== undefined && (
        <GoBack
          studio={studio}
          to={backTo}
          newest={value!.newest}
          close={() => setBackTo(undefined)}
          done={() => {
            setBackTo(undefined)
            setPage(0)
            again()
          }}
        />
      )}
    </>
  )
}

/** What a release changed, one line for what was added, one for what was changed, and one for what was removed. */
function Changes({ first, changes }: ShownRelease) {
  const words = useWords()
  const lines: PartChange['how'][] = ['added', 'changed', 'removed']
  return first ? (
    words.firstRelease
  ) : (
    <Flex vertical>
      {lines.map((how) => {
        const parts = changes.filter((change) => change.how === how)
        return (
          parts.length > 0 && (
            <div key={how}>
              {words.partWas[how]}:{' '}
              {parts.map(({ kind, label }) => (label ? `${words.part[kind]} “${label}”` : words.part[kind])).join(', ')}
            </div>
          )
        )
      })}
    </Flex>
  )
}

/** Asks whether to go back, and says why that is not possible. */
function GoBack({
  studio,
  to,
  newest,
  close,
  done,
}: {
  studio: StudioApi
  to: number
  /** The release that ran when the person decided it. */
  newest: ReleaseMark
  close: () => void
  done: () => void
}) {
  const words = useWords()
  const { message } = App.useApp()
  const [busy, setBusy] = useState(false)
  const [problem, setProblem] = useState<Failed>()
  const go = async () => {
    setBusy(true)
    try {
      const { release, released } = await studio.goBack(to, { newest })
      void message.success(released ? words.wentBack(to, release) : words.sameAsBefore(to, release))
      done()
    } catch (thrown) {
      setProblem(failed(thrown))
      setBusy(false)
    }
  }
  return (
    <Modal
      open
      // For the reason that RecordDialog gives.
      getContainer={false}
      title={words.backTo(to)}
      okText={words.back}
      cancelText={words.cancel}
      okButtonProps={{ disabled: busy }}
      cancelButtonProps={{ disabled: busy }}
      closable={!busy}
      keyboard={!busy}
      mask={{ closable: false }}
      onOk={() => void go()}
      onCancel={close}
    >
      <Flex vertical gap="small">
        <span>{words.whatBackDoes}</span>
        <output>{busy && words.releasing}</output>
        {problem && !busy && <WhyNot problem={problem} />}
      </Flex>
    </Modal>
  )
}

function WhyNot({ problem }: { problem: Failed }) {
  const words = useWords()
  return (
    <Flex vertical gap="small" role="alert" align="start">
      <Typography.Text type="danger">{words.failed[problem.reason]}</Typography.Text>
      {problem.ofRelease.length > 0 && (
        <ul style={{ margin: 0 }}>
          {problem.ofRelease.map(({ stuck, message }) => (
            <li key={message}>{stuck ? words.stuck[stuck.why](stuck) : message}</li>
          ))}
        </ul>
      )}
      {problem.reason === 'newRelease' && <Reload />}
    </Flex>
  )
}
