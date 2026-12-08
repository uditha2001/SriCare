import { useState, type FormEvent, type ReactNode } from 'react'
import { ArrowUpRight, BellRing, ChevronLeft, CreditCard, Radio, Signal, Zap } from 'lucide-react'
import { Link, useLocation, useNavigate } from 'react-router-dom'
import { api, login } from './api'
import { normalizeMobile } from './format'
import { Brand, description, Feedback, LinkButton } from './ui'

type Screen = 'landing' | 'login' | 'register' | 'otp' | 'complete' | 'forgot' | 'reset'
const details = {
  login: ['Sign in', 'Use your registered Sri Tel number to access your account.'],
  register: ['Create an account', 'Enter an active Sri Tel mobile number registered to you.'],
  otp: ['Verify your number', 'Enter the six-digit verification code sent to your registered mobile.'],
  complete: ['Set your password', 'Choose a password with at least 12 characters, uppercase and lowercase letters, a number and a symbol.'],
  forgot: ['Recover your account', 'Enter your registered Sri Tel mobile number.'],
  reset: ['Reset your password', 'Enter the recovery token sent to your registered mobile and choose a new password.'],
} as const

export default function Public({ screen }: { screen: Screen }) {
  if (screen === 'landing') return <Landing/>
  return <AuthForm key={screen} screen={screen}/>
}

function Landing() {
  return <div className="landing">
    <header className="landing-nav"><Brand/><div><Link className="header-login" to="/login">Sign in</Link><LinkButton to="/register">Register</LinkButton></div></header>
    <main>
      <section className="hero">
        <div className="hero-inner">
          <div><p className="hero-label"><Radio size={18}/> Sri Tel customer self-care</p>
            <h1>Your Sri Tel account,<br/>in your hands.</h1>
            <p>Manage your mobile connections, explore packages and pay your bills from Sri-Care.</p>
            <div className="hero-actions"><LinkButton to="/login">Sign in to Sri-Care</LinkButton><Link to="/register">Create an account <ArrowUpRight size={16}/></Link></div>
          </div>
          <div className="hero-graphic" aria-hidden="true"><div className="signal-orbit orbit-a"/><div className="signal-orbit orbit-b"/>
            <div className="signal-center"><Signal size={75} strokeWidth={1.5}/></div>
            <div className="signal-point point-one"><Zap size={21}/></div><div className="signal-point point-two"><CreditCard size={21}/></div>
            <div className="signal-point point-three"><BellRing size={21}/></div>
          </div>
        </div>
      </section>
      <section className="landing-features"><h2>Manage your mobile service</h2><div className="tile-grid">
        <Feature icon={<Signal size={24}/>} title="Find a package">Explore data, voice and roaming plans for your mobile number.</Feature>
        <Feature icon={<CreditCard size={24}/>} title="View and pay bills">Check your balance, review past bills and pay online.</Feature>
        <Feature icon={<BellRing size={24}/>} title="Keep up with changes">See updates on service activity, bill reminders and payments.</Feature>
      </div></section>
    </main>
    <footer className="landing-footer"><Brand/><span>Sri Tel Ltd · Customer self-care</span></footer>
  </div>
}

function Feature({ icon, title, children }: { icon: ReactNode; title: string; children: ReactNode }) {
  return <article className="card"><span className="feature-icon">{icon}</span><h3>{title}</h3><p>{children}</p></article>
}

function AuthForm({ screen }: { screen: Exclude<Screen, 'landing'> }) {
  const nav = useNavigate()
  const loc = useLocation()
  const state = loc.state as { challengeId?: string; registrationToken?: string; mobileNumber?: string } | null
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const [sent, setSent] = useState(false)
  const [title, detail] = details[screen]
  const mobile = ['login', 'register', 'forgot', 'reset'].includes(screen)
  const password = ['login', 'complete', 'reset'].includes(screen)
  const validState = (screen !== 'otp' || state?.challengeId) && (screen !== 'complete' || state?.registrationToken)

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    const number = normalizeMobile(String(form.get('mobile') ?? ''))
    const value = String(form.get('password') ?? '')
    setBusy(true)
    setError(undefined)
    try {
      switch (screen) {
        case 'login': {
          const session = await login(number, value)
          nav(session.role === 'Administrator' ? '/admin' : '/dashboard', { replace: true })
          break
        }
        case 'register': {
          const { challengeId } = await api<{ challengeId: string }>('/auth/register/request-otp', {
            method: 'POST', body: { mobileNumber: number }, anonymous: true,
          })
          nav('/register/verify', { state: { challengeId, mobileNumber: number } })
          break
        }
        case 'otp': {
          const result = await api<{ registrationToken: string }>('/auth/register/verify-otp', {
            method: 'POST', body: { challengeId: state?.challengeId, code: form.get('code') }, anonymous: true,
          })
          nav('/register/complete', { replace: true, state: { ...result, mobileNumber: state?.mobileNumber } })
          break
        }
        case 'complete':
          await api('/auth/register/complete', { method: 'POST', body: { registrationToken: state?.registrationToken, password: value }, anonymous: true })
          nav('/login', { replace: true, state: { mobileNumber: state?.mobileNumber } })
          break
        case 'forgot':
          await api('/auth/forgot-password', { method: 'POST', body: { mobileNumber: number }, anonymous: true })
          setSent(true)
          break
        case 'reset':
          await api('/auth/reset-password', { method: 'POST', body: { userName: number, resetToken: form.get('resetToken'), newPassword: value }, anonymous: true })
          nav('/login', { replace: true, state: { mobileNumber: number } })
          break
      }
    } catch (failure) { setError(description(failure)) }
    finally { setBusy(false) }
  }

  return <div className="auth-layout"><div className="auth-brand"><Brand dark/>
    <div><div className="auth-mark"><Radio size={52} strokeWidth={1.4}/></div><h2>Manage your Sri Tel account online.</h2><p>Set up your account once to view bills and manage connected mobile numbers.</p></div>
  </div><main className="auth-main"><div className="auth-card">
    <Link className="back" to={screen === 'login' ? '/' : '/login'}><ChevronLeft size={17}/>{screen === 'login' ? 'Back to home' : 'Back to sign in'}</Link>
    <h1>{title}</h1><p>{detail}</p>
    <Feedback error={error}/>
    {!validState ? <div className="notice">Your registration details have expired. <Link to="/register">Start again</Link>.</div> :
      sent ? <div className="notice">If the number is eligible, a recovery message has been sent. <Link to="/reset-password">Enter recovery token</Link>.</div> :
      <form className="stack" onSubmit={submit}>
        {mobile && <label>{screen === 'login' ? 'Mobile number or administrator username' : 'Mobile number'}
          <input name="mobile" required maxLength={screen === 'login' ? 254 : 32} autoComplete="username"
            inputMode={screen === 'login' ? 'text' : 'tel'} placeholder="+94 70 000 0001" defaultValue={state?.mobileNumber}/></label>}
        {screen === 'otp' && <label>Verification code<input required name="code" inputMode="numeric" pattern="[0-9]{6}" maxLength={6}
          autoComplete="one-time-code" placeholder="000000"/></label>}
        {screen === 'reset' && <label>Recovery token<input name="resetToken" required maxLength={2048} autoComplete="off"/></label>}
        {password && <label>{screen === 'login' ? 'Password' : 'New password'}<input name="password" type="password" required
          minLength={screen === 'login' ? 1 : 12} maxLength={256} autoComplete={screen === 'login' ? 'current-password' : 'new-password'}/></label>}
        <button className="button" disabled={busy}>{busy ? 'Please wait…' : ({ login: 'Sign in', register: 'Send verification code',
          otp: 'Verify code', complete: 'Create account', forgot: 'Send recovery message', reset: 'Reset password' } as const)[screen]}</button>
      </form>}
    {screen === 'login' && <div className="auth-links"><Link to="/forgot-password">Forgot password?</Link><Link to="/register">Create an account</Link></div>}
    {screen === 'otp' && <p className="auth-hint">Delivery is simulated for this prototype. Ask the demonstration operator for the code.</p>}
    {screen === 'otp' && <Link className="text-link" to="/register">Request another code</Link>}
  </div></main></div>
}
