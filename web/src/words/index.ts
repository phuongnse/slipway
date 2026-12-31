import { createContext, useContext } from 'react'
import { en } from './en'
import { vi } from './vi'

/** The words of a language, or the English ones where Slipway does not speak it. */
export const wordsOf = (language: string) => (language === 'vi' ? vi : en)

export const WordsContext = createContext(en)
export const useWords = () => useContext(WordsContext)
