import { lazy, Suspense, useEffect, useSyncExternalStore } from 'react'
import { createRoot } from 'react-dom/client'
import { BrowserRouter, Link, Navigate, NavLink, Outlet, Route, Routes, useNavigate } from 'react-router-dom'
import { Bell, CreditCard, House, Layers, LogOut, Receipt, Settings, Signal, UserRound } from 'lucide-react'
import { getSession, logout, observeSession, refreshSession } from './api'
import { Brand, Loading } from './ui'
import './styles.css'

const Public = lazy(() => import('./public'))
const Portal = lazy(() => import('./portal'))
const Admin = lazy(() => import('./admin'))

const customerLinks = [
  ['/dashboard', 'Overview', House], ['/catalog', 'Packages', Signal], ['/subscriptions', 'My services', Layers],
  ['/bills', 'Bills', Receipt], ['/payments', 'Payments', CreditCard], ['/notifications', 'Notifications', Bell], ['/profile', 'Profile', UserRound],
] as const

function Shell({ admin = false }: { admin?: boolean }) {
  const session = useSyncExternalStore(observeSession, getSession)
  const navigate = useNavigate()
  if (session === undefined) return <Loading />
  if (!session) return <Navigate to="/login" replace />
  if (admin && session.role !== 'Administrator') return <Navigate to="/dashboard" replace />
  if (!admin && session.role === 'Administrator') return <Navigate to="/admin" replace />
  const links = admin ? [['/admin', 'Administration', Settings]] as const : customerLinks
  return <div className="app-frame">
    <aside className="sidebar"><Brand dark/><nav aria-label="Main navigation">{links.map(([path, title, Icon]) =>
      <NavLink key={path} to={path}><Icon size={19}/><span>{title}</span></NavLink>)}</nav>
      <button className="signout" onClick={async () => { try { await logout() } finally { navigate('/login', { replace: true }) } }}>
        <LogOut size={19}/> Sign out
      </button>
    </aside>
    <div className="app-body"><header className="toolbar"><Link to={admin ? '/admin' : '/dashboard'}>Sri-Care <span>/</span> {admin ? 'Administration' : 'Self-service'}</Link>
      <span className="toolbar-tag">Sri Tel Ltd</span></header><main className="workspace"><Outlet/></main></div>
  </div>
}

function App() {
  useEffect(() => { if (getSession() === undefined) void refreshSession() }, [])
  return <BrowserRouter><Suspense fallback={<Loading/>}><Routes>
    <Route path="/" element={<Public screen="landing"/>}/>
    <Route path="/login" element={<Public screen="login"/>}/>
    <Route path="/register" element={<Public screen="register"/>}/>
    <Route path="/register/verify" element={<Public screen="otp"/>}/>
    <Route path="/register/complete" element={<Public screen="complete"/>}/>
    <Route path="/forgot-password" element={<Public screen="forgot"/>}/>
    <Route path="/reset-password" element={<Public screen="reset"/>}/>
    <Route element={<Shell/>}>
      {['dashboard', 'catalog', 'subscriptions', 'bills', 'payments', 'notifications', 'profile'].map(screen =>
        <Route key={screen} path={'/' + screen} element={<Portal screen={screen}/>}/>)}
      <Route path="/bills/:id" element={<Portal screen="bill"/>}/>
      <Route path="/payments/:id" element={<Portal screen="payment"/>}/>
    </Route>
    <Route element={<Shell admin/>}><Route path="/admin" element={<Admin/>}/></Route>
    <Route path="*" element={<Navigate to="/" replace/>}/>
  </Routes></Suspense></BrowserRouter>
}

createRoot(document.getElementById('root')!).render(<App/>)
