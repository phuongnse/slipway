import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { Said } from './Said'
import { Site } from './Site'
import { Studio } from './Studio'

// The address of a page is /apps/application/site/page, and for one record it goes on with its id, or with "new" for one
// to be added. After the id can stand "change". In Studio it is /studio/application/releases.
const [part, application = '', site = '', page, record, change] = location.pathname.split('/').slice(1).filter(Boolean)

// What the server has to say instead of showing a site, which can be at any address.
const said = document.querySelector('template')

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    {said ? (
      <Said said={said} />
    ) : part === 'studio' ? (
      <Studio application={application} />
    ) : (
      <Site application={application} site={site} page={page} record={record} change={change !== undefined} />
    )}
  </StrictMode>,
)
