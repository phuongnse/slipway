import { App, ConfigProvider, theme, type MappingAlgorithm } from 'antd'
import enUS from 'antd/locale/en_US'
import viVN from 'antd/locale/vi_VN'
import { useEffect, type ReactNode } from 'react'
import { WordsContext, wordsOf } from './words'
import 'antd/dist/reset.css'

// Ant Design makes styles in the browser, which count only with the code that the server gave this page.
const nonce = document.querySelector<HTMLMetaElement>('meta[property=csp-nonce]')!.nonce

/** Ant Design makes a colour paler when the mouse is on it, and white text on it fades. Here it gets darker instead. */
const darkerUnderTheMouse: MappingAlgorithm = (seed, map = theme.defaultAlgorithm(seed)) => ({
  ...map,
  colorPrimaryHover: map.colorPrimaryActive,
  colorPrimaryTextHover: map.colorPrimaryTextActive,
  colorLinkHover: map.colorLinkActive,
})

/**
 * Gives everything in it the language and the looks of a site. This is the only place that says how Slipway looks: the
 * rest uses Ant Design as it is, and no style names a class of it.
 */
export function Look({ language, color, children }: { language: string; color: string; children: ReactNode }) {
  useEffect(() => {
    document.documentElement.lang = language
  }, [language])
  return (
    <ConfigProvider
      csp={{ nonce }}
      locale={language === 'vi' ? viVN : enUS}
      theme={{
        algorithm: [theme.defaultAlgorithm, darkerUnderTheMouse],
        token: {
          colorPrimary: color,
          colorInfo: color,
          colorLink: color,
          // Dark enough to be read on white, which those of Ant Design are not.
          colorError: '#c4262e',
          colorWarning: '#874d00',
          fontSizeHeading1: 24,
        },
        components: { Layout: { headerBg: color, headerColor: '#ffffff', headerPadding: '0 24px', bodyBg: '#ffffff' } },
      }}
    >
      <App>
        <WordsContext value={wordsOf(language)}>{children}</WordsContext>
      </App>
    </ConfigProvider>
  )
}
