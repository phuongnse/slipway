import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { Site } from './Site'

// The address is /application/site/page. Somebody who has no site stays at /.
const [application, site, page] = location.pathname.split('/').slice(1).filter(Boolean)

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <Site application={application} site={site} page={page} />
  </StrictMode>,
)
