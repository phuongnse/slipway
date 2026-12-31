import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <h1>Slipway</h1>
    <form method="post" action="/sign-out">
      <button>Sign out</button>
    </form>
  </StrictMode>,
)
