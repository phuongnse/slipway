import type { FieldView } from './server'

/** What people see for a value: of a choice its label, and else the value itself. */
export const labelOf = ({ choices }: FieldView, value: string) =>
  choices.find(({ name }) => name === value)?.label ?? value
