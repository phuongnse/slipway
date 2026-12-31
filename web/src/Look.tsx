import { App, ConfigProvider, theme, Typography, type MappingAlgorithm } from 'antd'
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

/** After the label, so that all labels begin at the same edge. A screen reader hears it from the field itself. */
export const markAfter = (label: ReactNode, { required }: { required: boolean }) => (
  <>
    {label}
    {required && (
      <Typography.Text type="danger" aria-hidden style={{ marginInlineStart: 4 }}>
        *
      </Typography.Text>
    )}
  </>
)

/**
 * Gives everything in it the language and the looks of a site. AGENTS.md says why looks are told only here.
 * @param own The main colour of the site, when it has one. All else is the same for every site.
 */
export function Look({ language, own, children }: { language: string; own?: string | null; children: ReactNode }) {
  // Like that of a site, it can be read on white, and white on it.
  const color = own ?? '#1a62d6'
  useEffect(() => {
    document.documentElement.lang = language
  }, [language])
  return (
    <ConfigProvider
      csp={{ nonce }}
      locale={language === 'vi' ? viVN : enUS}
      form={{ requiredMark: markAfter }}
      theme={{
        algorithm: [theme.defaultAlgorithm, darkerUnderTheMouse],
        token: {
          // One main colour. Ant Design would put its own blue beside it.
          colorPrimary: color,
          colorInfo: color,
          colorLink: color,
          // Dark enough to be read on white, which those of Ant Design are not.
          colorError: '#c4262e',
          colorWarning: '#874d00',
          // A page is for its records, and its title only says where one is.
          fontSizeHeading1: 20,
        },
        components: {
          Layout: {
            // White, so that the main colour is left for what can be clicked and for where one is.
            headerBg: '#ffffff',
            // As white as the tables on it, which would lie on gray like patches.
            bodyBg: '#ffffff',
            // Lower, which leaves more room for records.
            headerHeight: 52,
            // As much space at the sides as the page below has: the button at the right ends where the tables end,
            // and on a narrow screen the bar and the page begin at the same edge.
            headerPadding: '0 24px',
          },
          Descriptions: {
            // As dark as other text that is not the main one. That of Ant Design is too pale to be read on white.
            labelColor: 'rgba(0, 0, 0, 0.65)',
          },
          Table: {
            // More records at once.
            cellPaddingBlock: 7,
            // The arrow says by which column a table is sorted. A colour behind it looks as if the column were selected.
            headerSortActiveBg: '#fafafa',
            bodySortBg: '#ffffff',
          },
        },
      }}
    >
      <App>
        <WordsContext value={wordsOf(language)}>{children}</WordsContext>
      </App>
    </ConfigProvider>
  )
}
