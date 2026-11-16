import { Navigate, type RouteObject } from 'react-router'
import { ApiProvider } from './api/ApiProvider.tsx'
import { AdminBusinessPage } from './pages/AdminBusinessPage.tsx'
import { AdminPage } from './pages/AdminPage.tsx'
import { AuthCallbackPage } from './pages/AuthCallbackPage.tsx'
import { CalendarPage } from './pages/CalendarPage.tsx'
import { ConversationDetailPage } from './pages/ConversationDetailPage.tsx'
import { ConversationsPage } from './pages/ConversationsPage.tsx'
import { JoinPage } from './pages/JoinPage.tsx'
import { Layout, RequireAdmin, RequireBusiness } from './pages/Layout.tsx'
import { MenuPage } from './pages/MenuPage.tsx'
import { OrdersPage } from './pages/OrdersPage.tsx'
import { OverviewPage } from './pages/OverviewPage.tsx'
import { SettingsPage } from './pages/SettingsPage.tsx'
import { TeamPage } from './pages/TeamPage.tsx'
import { SignInPage } from './pages/SignInPage.tsx'
import { RequireSession } from './session/RequireSession.tsx'

/** The dashboard's pages. Everything except sign-in needs a session. */
export const routes: RouteObject[] = [
  {
    element: <ApiProvider />,
    children: [
      { path: '/sign-in', element: <SignInPage /> },
      { path: '/auth/callback', element: <AuthCallbackPage /> },
      {
        element: <RequireSession />,
        children: [
          { path: 'join', element: <JoinPage /> },
          {
            element: <Layout />,
            children: [
              {
                element: <RequireBusiness />,
                children: [
                  { index: true, element: <OverviewPage /> },
                  { path: 'calls', element: <ConversationsPage /> },
                  { path: 'conversations/:id', element: <ConversationDetailPage /> },
                  { path: 'calendar', element: <CalendarPage /> },
                  { path: 'settings', element: <SettingsPage /> },
                  { path: 'team', element: <TeamPage /> },
                  { path: 'menu', element: <MenuPage /> },
                  { path: 'orders', element: <OrdersPage /> },
                ],
              },
              {
                element: <RequireAdmin />,
                children: [
                  { path: 'admin', element: <AdminPage /> },
                  { path: 'admin/businesses/:id', element: <AdminBusinessPage /> },
                ],
              },
            ],
          },
        ],
      },
      { path: '*', element: <Navigate to="/" replace /> },
    ],
  },
]
