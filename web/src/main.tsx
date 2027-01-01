import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { Site } from './Site'

// The address is /application/site/page, and for one record it goes on with its id, or with "new" for one to be added.
// After the id can stand "change". The server gives this page at no address without a site.
const [application = '', site = '', page, record, change] = location.pathname.split('/').slice(1).filter(Boolean)

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <Site application={application} site={site} page={page} record={record} change={change !== undefined} />
  </StrictMode>,
)
