import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { createBrowserRouter } from 'react-router'
import { App } from './App.tsx'
import { loadAuthConfig } from './auth/hostedSignIn.ts'
import './index.css'
import { routes } from './routes.tsx'

const root = document.getElementById('root')
if (!root) {
  throw new Error('The #root element is missing from index.html.')
}

// A hosted build reads its sign-in settings from /config.json (deploy-aws-pilot H4); development has none.
const config = import.meta.env.DEV ? null : await loadAuthConfig()

createRoot(root).render(
  <StrictMode>
    <App router={createBrowserRouter(routes)} auth={{ config, redirect: (url) => window.location.assign(url) }} />
  </StrictMode>,
)
