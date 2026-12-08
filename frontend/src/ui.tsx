import { useCallback, useEffect, useState, type ReactNode } from 'react'
import { AlertCircle, ArrowRight, LoaderCircle, Radio, X } from 'lucide-react'
import { Link } from 'react-router-dom'

export const description = (error: unknown) => error instanceof Error ? error.message : 'The request could not be completed.'
export const money = (amount: number) => new Intl.NumberFormat('en-LK', { style: 'currency', currency: 'LKR', currencyDisplay: 'code' }).format(amount)
export const date = (value?: string) => value ? new Intl.DateTimeFormat('en-LK', { dateStyle: 'medium', timeZone: 'UTC' }).format(new Date(value)) : '—'
export const label = (value: string) => value.replace(/([a-z])([A-Z])/g, '$1 $2')

export function useLoad<T>(load: (signal: AbortSignal) => Promise<T>) {
  const [version, setVersion] = useState(0)
  const [state, setState] = useState<{ data?: T; error?: string; loading: boolean }>({ loading: true })
  useEffect(() => {
    const cancel = new AbortController()
    setState(previous => ({ data: previous.data, loading: true }))
    load(cancel.signal).then(data => {
      if (!cancel.signal.aborted) setState({ data, loading: false })
    }).catch(error => {
      if (!cancel.signal.aborted) setState({ error: description(error), loading: false })
    })
    return () => cancel.abort()
  }, [load, version])
  const reload = useCallback(() => setVersion(previous => previous + 1), [])
  return { ...state, reload }
}

export function Feedback({ error, retry }: { error?: string; retry?: () => void }) {
  if (!error) return null
  return <div className="feedback" role="alert"><AlertCircle size={18} /><span>{error}</span>{retry && <button className="text-link" onClick={retry}>Retry</button>}</div>
}

export function Loading() {
  return <div className="empty" role="status"><LoaderCircle className="animate-spin" size={21} /> Loading…</div>
}

export function ReadState({ loading, error, retry, children }: { loading: boolean; error?: string; retry?: () => void; children: ReactNode }) {
  if (error) return <Feedback error={error} retry={retry} />
  return loading ? <Loading /> : children
}

export function Empty({ children }: { children: ReactNode }) { return <div className="empty">{children}</div> }

export function Brand({ dark = false }: { dark?: boolean }) {
  return <Link className={'brand ' + (dark ? 'brand-dark' : '')} to="/"><span className="brand-icon"><Radio size={23} /></span><span>Sri-Care<small>Sri Tel Ltd</small></span></Link>
}

export function Heading({ title, detail, action }: { title: string; detail?: string; action?: ReactNode }) {
  return <header className="page-heading"><div><h1>{title}</h1>{detail && <p>{detail}</p>}</div>{action}</header>
}

export function LinkButton({ to, children, quiet = false }: { to: string; children: ReactNode; quiet?: boolean }) {
  return <Link className={quiet ? 'button button-quiet' : 'button'} to={to}>{children}<ArrowRight size={17}/></Link>
}

export function Status({ value }: { value: string }) {
  const tone = ['Active', 'Paid', 'Succeeded', 'Sent'].includes(value) ? 'positive'
    : ['Failed', 'Overdue', 'Cancelled'].includes(value) ? 'negative'
      : ['Pending', 'Processing', 'AwaitingReconciliation', 'PendingActivation', 'PendingDeactivation'].includes(value) ? 'pending' : ''
  return <span className={'status ' + tone}>{label(value)}</span>
}

export function Pager({ offset, length, onChange, limit = 12 }: { offset: number; length: number; limit?: number; onChange: (offset: number) => void }) {
  return <div className="pager"><button className="button button-quiet" disabled={offset === 0} onClick={() => onChange(Math.max(0, offset - limit))}>Previous</button>
    <span>Page {Math.floor(offset / limit) + 1}</span><button className="button button-quiet" disabled={length < limit} onClick={() => onChange(offset + limit)}>Next</button></div>
}

export function Dialog({ title, busy, close, children }: { title: string; busy?: boolean; close: () => void; children: ReactNode }) {
  return <dialog open className="dialog" aria-label={title}><div className="dialog-inner"><h2>{title}</h2>
    <button type="button" className="icon-button" aria-label="Close dialog" disabled={busy} onClick={close}><X size={21}/></button>
    {children}</div></dialog>
}
