import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { createBrowserRouter } from 'react-router'
import { App } from './App.tsx'
import './index.css'
import { routes } from './routes.tsx'

const root = document.getElementById('root')
if (!root) {
  throw new Error('The #root element is missing from index.html.')
}

createRoot(root).render(
  <StrictMode>
    <App router={createBrowserRouter(routes)} />
  </StrictMode>,
)
