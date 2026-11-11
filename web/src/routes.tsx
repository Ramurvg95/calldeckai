import { Navigate, type RouteObject } from 'react-router'
import { ApiProvider } from './api/ApiProvider.tsx'
import { CalendarPage } from './pages/CalendarPage.tsx'
import { ConversationDetailPage } from './pages/ConversationDetailPage.tsx'
import { ConversationsPage } from './pages/ConversationsPage.tsx'
import { Layout } from './pages/Layout.tsx'
import { OverviewPage } from './pages/OverviewPage.tsx'
import { SettingsPage } from './pages/SettingsPage.tsx'
import { SignInPage } from './pages/SignInPage.tsx'
import { RequireSession } from './session/RequireSession.tsx'

/** The dashboard's pages. Everything except sign-in needs a session. */
export const routes: RouteObject[] = [
  {
    element: <ApiProvider />,
    children: [
      { path: '/sign-in', element: <SignInPage /> },
      {
        element: <RequireSession />,
        children: [
          {
            element: <Layout />,
            children: [
              { index: true, element: <OverviewPage /> },
              { path: 'calls', element: <ConversationsPage /> },
              { path: 'conversations/:id', element: <ConversationDetailPage /> },
              { path: 'calendar', element: <CalendarPage /> },
              { path: 'settings', element: <SettingsPage /> },
            ],
          },
        ],
      },
      { path: '*', element: <Navigate to="/" replace /> },
    ],
  },
]
