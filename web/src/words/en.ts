import type { Reason } from '../api'
import type { FieldProblemCode, FieldView, PartChanged, PartKind, RowWas, StuckView, StuckWhy } from '../server'

/**
 * What Slipway itself says in the browser. The words of the pages on which the server says one thing are in
 * src/Server/Words.cs. What an application says stands in its own files.
 */
export interface Words {
  signOut: string
  menu: string
  nothingForYou: string
  notThereYet: (what: string, code: string) => string
  askToAdd: string
  noPage: string
  toFirstPage: string
  again: string
  reload: string
  copyFirst: string
  create: string
  update: string
  save: string
  cancel: string
  saved: string
  open: string
  addRow: string
  removeRow: string
  /** Says to somebody who cannot see it in which row something is, counted from 1. */
  inRow: (what: string, row: number) => string
  noRow: string
  tooManyRows: (most: number) => string
  youRemoved: string
  theyRemoved: string
  youEntered: (value: string) => string
  typeToSearch: string
  searching: string
  nothingFound: string
  history: string
  when: string
  who: string
  what: string
  recordAdded: string
  /** What happened to a row. */
  rowWas: Record<RowWas, string>
  /** Where there is no value. */
  nothing: string
  /** In place of a record that the person may not see, where another refers to it. */
  hidden: string
  /** In place of whoever it was, where the person may not know that. */
  somebodyElse: string
  range: (from: number, to: number, total: number) => string
  /** Of a field. Rows can be too many, and a field cannot. */
  wrong: Record<Exclude<FieldProblemCode, 'tooMany'>, (field: FieldView) => string>
  failed: Record<Reason, string>
  noRight: (person: string, application: string) => string
  askForRight: string
  releases: string
  release: string
  firstRelease: string
  /** In place of a person, where somebody released with a command. */
  byCommand: string
  inUse: string
  part: Record<PartKind, string>
  partWas: Record<PartChanged, string>
  back: string
  backTo: (release: number) => string
  whatBackDoes: string
  releasing: string
  wentBack: (to: number, release: number) => string
  sameAsBefore: (to: number, release: number) => string
  /** Of the records that stand in the way of a release. */
  stuck: Record<StuckWhy, (stuck: StuckView) => string>
}

const records = ({ entity, rows, count }: StuckView) =>
  rows
    ? `${count} ${count === 1 ? 'row' : 'rows'} in “${rows}” of “${entity}”`
    : `${count} ${count === 1 ? 'record' : 'records'} of “${entity}”`
/** Where the value of a field is not as the release wants it. */
const values = (stuck: StuckView, wrong: string) => `“${stuck.field}” ${wrong} in ${records(stuck)}.`

export const en: Words = {
  signOut: 'Sign out',
  menu: 'Menu',
  nothingForYou: 'There is nothing for you here yet. Ask whoever looks after Slipway to give you a role.',
  notThereYet: (what, code) => `“${what}” ${code} is not here yet.`,
  askToAdd: 'Ask whoever looks after this application to add it, and load the page again.',
  noPage: 'There is no such page, or it is not for you.',
  toFirstPage: 'Go to the first page',
  again: 'Try again',
  reload: 'Load the page again',
  copyFirst: 'What you have entered here is not kept. Copy what you need first.',
  create: 'Add',
  update: 'Change',
  save: 'Save',
  cancel: 'Cancel',
  saved: 'Saved',
  open: 'Open',
  addRow: 'Add a row',
  removeRow: 'Remove',
  inRow: (what, row) => `${what}, row ${row}`,
  noRow: 'Add at least one row.',
  tooManyRows: (most) => `There can be at most ${most} rows.`,
  youRemoved: 'You removed this row.',
  theyRemoved: 'Somebody else removed this row, which you changed.',
  youEntered: (value) => (value ? `You entered: ${value}` : 'You left this empty.'),
  typeToSearch: 'Type to search',
  searching: 'Searching…',
  nothingFound: 'Nothing found.',
  history: 'History',
  when: 'When',
  who: 'Who',
  what: 'What',
  recordAdded: 'Added',
  rowWas: { added: 'row added', changed: 'row changed', removed: 'row removed' },
  nothing: 'empty',
  hidden: '(not for you to see)',
  somebodyElse: 'Somebody else',
  range: (from, to, total) => `${from}–${to} of ${total}`,
  wrong: {
    unknown: () => 'This is no longer asked for. Load the page again.',
    missing: ({ type }) => (type === 'choice' || type === 'reference' ? 'Choose one.' : 'Enter something here.'),
    notText: () => 'This has characters that cannot be kept.',
    tooManyLines: () => 'Write this on one line.',
    tooLong: ({ maxLength }) => `Enter at most ${maxLength} characters.`,
    notInteger: () => 'Enter a whole number, such as 90.',
    outOfRange: ({ min, max }) => `Enter a number from ${min} to ${max}.`,
    notAChoice: () => 'This can no longer be chosen. Load the page again.',
    notARecord: () => 'This is no longer there. Choose another one.',
    taken: () => 'This is taken already.',
    repeated: () => 'Another row has this already.',
  },
  failed: {
    notAllowed: 'You may not do this.',
    notFound: 'This is no longer there.',
    changed: 'Somebody else changed this in the meantime. You now see what they saved. Look it over and save again.',
    notNow: 'This cannot be done now, since the record has changed. Load the page again to see it.',
    values: 'Something here is not right yet.',
    newRelease: 'The application has changed. Load the page again to go on.',
    notUsable: 'The application cannot be used at the moment. Try again later.',
    signedOut: 'You are signed out. Sign in again in a new tab, then come back here and save again.',
    noAnswer: 'The server does not answer. Check your connection and try again.',
    notReleased: 'Nothing was released, since something stands in the way:',
    other: 'Something went wrong. Try again.',
  },
  noRight: (person, application) => `${person}, you have no right in Studio for ${application} yet.`,
  askForRight: 'Ask whoever looks after this Slipway to give you one, and load the page again.',
  releases: 'Releases',
  release: 'Release',
  firstRelease: 'The first release',
  byCommand: 'With a command',
  inUse: 'In use',
  part: {
    entity: 'Data',
    page: 'Page',
    role: 'Role',
    signIn: 'Sign-in',
    site: 'Site',
    workflow: 'Workflow',
    settings: 'General settings',
    other: 'File',
  },
  partWas: { added: 'Added', changed: 'Changed', removed: 'Removed' },
  back: 'Go back',
  backTo: (release) => `Go back to release ${release}`,
  whatBackDoes:
    'The application becomes what it was in that release, for everybody and at once. This makes a new release, and the later ones stay in the list. Records stay as they are.',
  releasing: 'Checking the records and releasing…',
  wentBack: (to, release) => `Release ${release} is in use now. It is the same as release ${to}.`,
  sameAsBefore: (to, release) => `Release ${release}, which is in use, is the same as release ${to} already.`,
  stuck: {
    gone: (stuck) =>
      stuck.field
        ? `“${stuck.field}” has a value in ${records(stuck)}, and this release does not have that field.`
        : `There are ${records(stuck)}, and this release does not have that.`,
    otherType: ({ field, entity }) => `“${field}” of “${entity}” holds another kind of value in this release.`,
    empty: (stuck) => values(stuck, 'has to have a value, and has none'),
    tooLong: (stuck) => values(stuck, `may have at most ${stuck.limit} characters, and has more`),
    tooManyLines: (stuck) => values(stuck, 'may have one line, and has more'),
    tooSmall: (stuck) => values(stuck, `has to be at least ${stuck.limit}, and is less`),
    tooLarge: (stuck) => values(stuck, `may be at most ${stuck.limit}, and is more`),
    notAChoice: (stuck) => values(stuck, 'is none of the choices'),
    notARecord: (stuck) => values(stuck, `refers to no “${stuck.limit}” that is there`),
    notAPerson: (stuck) => values(stuck, 'is nobody that Slipway knows'),
    notUnique: (stuck) => values(stuck, 'may not be there twice, and is'),
  },
}
