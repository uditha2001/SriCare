import { useCallback, useEffect, useState, type FormEvent } from 'react'
import { Bell, ChevronLeft, CreditCard, Layers, Receipt, Signal, Smartphone } from 'lucide-react'
import { Link, useNavigate, useParams } from 'react-router-dom'
import { all, api, type Bill, type Category, type Dashboard, type Notice, type Operation, type Page, type Payment, type Product, type Profile, type Subscriber, type Subscription, type SubscriptionChange } from './api'
import { isPayable, isPending } from './format'
import { date, description, Dialog, Empty, Feedback, Heading, label, LinkButton, money, Pager, ReadState, Status, useLoad } from './ui'

const limit = 12
const pagePath = (path: string, offset: number) => path + (path.includes('?') ? '&' : '?') + 'limit=' + limit + '&offset=' + offset
const subscribers = (signal: AbortSignal) => all<Subscriber>('/customers/me/subscribers', signal)
const mobile = (rows: Subscriber[], id: string) => rows.find(subscriber => subscriber.subscriberId === id)?.mobileNumber ?? 'Subscriber'
const wait = (ms: number) => new Promise<void>(resolve => window.setTimeout(resolve, ms))

function useBoundedRefresh(enabled: boolean, refresh: () => void) {
  useEffect(() => {
    if (!enabled) return
    let attempts = 0
    const timer = window.setInterval(() => {
      if (++attempts > 12) window.clearInterval(timer)
      else refresh()
    }, 2500)
    return () => window.clearInterval(timer)
  }, [enabled, refresh])
}

export default function Portal({ screen }: { screen: string }) {
  switch (screen) {
    case 'catalog': return <Catalog/>
    case 'subscriptions': return <Subscriptions/>
    case 'bills': return <Bills/>
    case 'bill': return <BillDetail/>
    case 'payments': return <Payments/>
    case 'payment': return <PaymentDetail/>
    case 'notifications': return <Notifications/>
    case 'profile': return <Account/>
    default: return <Overview/>
  }
}

const loadOverview = (signal: AbortSignal) => Promise.all([
  api<Dashboard>('/dashboard', { signal }), api<Page<Bill>>('/bills?payable=true&limit=1', { signal }),
  api<Page<Notice>>('/notifications?limit=3', { signal }), api<Page<Payment>>('/payments?limit=3', { signal }),
])

function Overview() {
  const { data, error, loading, reload } = useLoad(loadOverview)
  const [selected, select] = useState('')
  return <><Heading title={data ? 'Welcome, ' + data[0].profile.firstName : 'Account overview'} detail="Review your balance and manage your Sri Tel services."/>
    <ReadState loading={loading} error={error} retry={reload}>{data && (() => {
      const [summary, bills, notices, payments] = data
      const next = bills.items[0]
      const subscriber = selected || summary.subscribers.items[0]?.subscriberId
      const active = summary.subscriptions.items.filter(item => item.status === 'Active' && item.subscriberId === subscriber)
      return <>
        <div className="dashboard-lead">
          <section className="balance-card"><Receipt size={23}/><p>Total outstanding</p><strong>{money(summary.outstanding.amount)}</strong>
            <span>{next ? 'Earliest due date ' + date(next.dueDate) : 'No payments due'}</span>
            {next && <LinkButton to={'/bills/' + next.id}>View payable bill</LinkButton>}</section>
          <section className="card connection-card"><span className="feature-icon"><Smartphone size={22}/></span><h2>Your connections</h2>
            {summary.subscribers.items.length ? <label>Mobile number<select value={subscriber ?? ''} onChange={event => select(event.target.value)}>
              {summary.subscribers.items.map(item => <option key={item.subscriberId} value={item.subscriberId}>{item.mobileNumber} · {item.accountNumber}</option>)}
            </select></label> : <p>No linked subscriber accounts.</p>}
            <p>{active.length} active {active.length === 1 ? 'service' : 'services'} in this overview</p></section>
        </div>
        <div className="quick-links">{([['/catalog', 'Explore packages', Signal], ['/subscriptions', 'Manage services', Layers],
          ['/bills', 'View billing history', Receipt], ['/notifications', 'View notifications', Bell]] as const).map(([to, title, Icon]) =>
          <Link key={to} to={to}><Icon size={20}/>{title}</Link>)}</div>
        <div className="dashboard-columns">
          <section className="card"><h2>Active services</h2>{active.length === 0 ? <Empty>No active services for this number.</Empty> :
            active.map(item => <div className="list-row" key={item.id}><span>{item.productName}</span><Status value={item.status}/></div>)}</section>
          <section className="card"><h2>Recent payments</h2>{payments.items.length === 0 ? <Empty>No recent payments.</Empty> :
            payments.items.map(item => <Link className="list-row" to={'/payments/' + item.id} key={item.id}><span>{money(item.amount)} · {date(item.createdAt)}</span><Status value={item.status}/></Link>)}</section>
          <section className="card"><h2>Recent notifications</h2>{notices.items.length === 0 ? <Empty>No recent notifications.</Empty> :
            notices.items.map(item => <Link className="list-row" to="/notifications" key={item.id}><span>{item.subject}</span><small>{date(item.createdAt)}</small></Link>)}</section>
        </div>
      </>
    })()}</ReadState></>
}

const loadCatalog = (signal: AbortSignal) => Promise.all([
  all<Product>('/catalog/services', signal), all<Category>('/catalog/categories', signal), subscribers(signal),
])

function Catalog() {
  const load = useLoad(loadCatalog)
  const [search, setSearch] = useState('')
  const [category, setCategory] = useState('')
  const [selected, setSelected] = useState('')
  const [target, setTarget] = useState<Product>()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const [result, setResult] = useState<Operation>()
  const [items, categories, accounts] = load.data ?? [[], [], []]
  const eligible = accounts.filter(account => account.eligible)
  const subscriber = selected || eligible[0]?.subscriberId
  const filter = search.trim().toLowerCase()
  const products = items.filter(item => (!category || item.categoryId === category) &&
    (!filter || (item.name + ' ' + item.description).toLowerCase().includes(filter)))

  async function activate() {
    if (!target || !subscriber) return
    setBusy(true)
    try {
      const operation = await api<Operation>('/subscriptions/activate', {
        method: 'POST', body: { subscriberId: subscriber, serviceProductId: target.id },
      })
      setResult(operation)
      setTarget(undefined)
    } catch (failure) { setError(description(failure)) }
    finally { setBusy(false) }
  }

  return <><Heading title="Explore packages" detail="Choose a Sri Tel service for your mobile connection."/>
    <ReadState loading={load.loading} error={load.error} retry={load.reload}>
      {result && <div className="notice" role="status">Request {label(result.status).toLowerCase()}. <Link to="/subscriptions">View my services</Link></div>}
      <div className="filters"><label>Search packages<input type="search" value={search} onChange={event => setSearch(event.target.value)} placeholder="Search by package name"/></label>
        <label>Category<select value={category} onChange={event => setCategory(event.target.value)}><option value="">All categories</option>
          {categories.map(item => <option key={item.id} value={item.id}>{item.name}</option>)}</select></label>
        <label>Activate for<select value={subscriber ?? ''} onChange={event => setSelected(event.target.value)}>
          {!eligible.length && <option value="">No eligible numbers</option>}
          {eligible.map(item => <option key={item.subscriberId} value={item.subscriberId}>{item.mobileNumber}</option>)}</select></label></div>
      {!products.length ? <Empty>No packages match these filters.</Empty> : <div className="tile-grid">{products.map(item =>
        <article className="card product-card" key={item.id}><span className="feature-icon"><Signal size={22}/></span>
          <small>{categories.find(value => value.id === item.categoryId)?.name}</small><h2>{item.name}</h2><p>{item.description}</p>
          <div className="product-price"><strong>{money(item.price)}</strong><span>{item.billingType === 'Recurring' ? 'Monthly' : 'One-time'}{item.validityDays ? ' · ' + item.validityDays + ' days' : ''}</span></div>
          <button className="button" disabled={!subscriber} onClick={() => { setError(undefined); setTarget(item) }}>{item.repeatable ? 'Buy top-up' : 'Activate'}</button>
        </article>)}</div>}
    </ReadState>
    {target && <Dialog title="Confirm activation" busy={busy} close={() => setTarget(undefined)}><p>{target.name} for {subscriber && mobile(accounts, subscriber)} at {money(target.price)}.</p>
      <Feedback error={error}/><button className="button" disabled={busy} onClick={activate}>{busy ? 'Requesting…' : 'Confirm activation'}</button></Dialog>}
  </>
}

function Subscriptions() {
  const [offset, setOffset] = useState(0)
  const [target, setTarget] = useState<Subscription>()
  const [history, showHistory] = useState<string>()
  const [operation, setOperation] = useState<Operation>()
  const [error, setError] = useState<string>()
  const [busy, setBusy] = useState(false)
  const load = useLoad(useCallback((signal: AbortSignal) => Promise.all([
    api<Page<Subscription>>(pagePath('/subscriptions', offset), { signal }), subscribers(signal),
  ]), [offset]))
  const changes = useLoad(useCallback((signal: AbortSignal) => history
    ? all<SubscriptionChange>('/subscriptions/' + history + '/history', signal) : Promise.resolve([]), [history]))
  const [page, accounts] = load.data ?? [{ items: [] }, []]
  const operationId = operation?.id
  const refreshOperation = useCallback(() => {
    if (!operationId) return
    api<Operation>('/subscription-operations/' + operationId).then(result => {
      setOperation(result)
      if (!isPending(result.status)) load.reload()
    }).catch(failure => setError(description(failure)))
  }, [operationId, load.reload])
  useBoundedRefresh(!!operation && isPending(operation.status), refreshOperation)

  async function execute(action: () => Promise<Operation>) {
    setBusy(true)
    setError(undefined)
    try { setOperation(await action()); setTarget(undefined); load.reload() }
    catch (failure) { setError(description(failure)) }
    finally { setBusy(false) }
  }

  return <><Heading title="My services" detail="Track activations and manage your current services." action={<LinkButton to="/catalog" quiet>Explore packages</LinkButton>}/>
    <Feedback error={!target ? error : undefined}/>
    {operation && <div className="notice" role="status"><span>Provisioning <Status value={operation.status}/></span>
      {isPending(operation.status) && <button className="button button-quiet" disabled={busy} onClick={() => void execute(() =>
        api('/subscription-operations/' + operation.id + '/reconcile', { method: 'POST' }))}>Reconcile</button>}</div>}
    <ReadState loading={load.loading} error={load.error} retry={load.reload}>
      {!page.items.length ? <Empty>No subscriptions on this page.</Empty> : <div className="card table-card"><table>
        <thead><tr><th>Service</th><th>Mobile</th><th>Price</th><th>Dates</th><th>Status</th><th>Actions</th></tr></thead>
        <tbody>{page.items.map(item => <tr key={item.id}><td>{item.productName}</td><td>{mobile(accounts, item.subscriberId)}</td>
          <td>{money(item.agreedPrice)}</td><td>{date(item.activatedAt)}{item.expiresAt && <small>Ends {date(item.expiresAt)}</small>}</td>
          <td><Status value={item.status}/></td><td><div className="row-actions"><button className="text-link" onClick={() => showHistory(item.id)}>History</button>
            {item.status === 'Active' && <button className="text-link" onClick={() => { setError(undefined); setTarget(item) }}>Deactivate</button>}
            {isPending(item.status) && <button className="text-link" onClick={() => void execute(() => api('/subscriptions/' + item.id + '/operations/latest'))}>View progress</button>}
          </div></td></tr>)}</tbody></table></div>}
      <Pager offset={offset} length={page.items.length} onChange={setOffset}/>
    </ReadState>
    {history && <Dialog title="Service history" close={() => showHistory(undefined)}><ReadState loading={changes.loading} error={changes.error} retry={changes.reload}>
      {changes.data?.length ? changes.data.map(change => <div className="list-row" key={change.id}><div>{change.reason}<small>{date(change.createdAt)}</small></div><Status value={change.newStatus}/></div>) :
        <Empty>No recorded changes.</Empty>}</ReadState></Dialog>}
    {target && <Dialog title="Deactivate service?" close={() => setTarget(undefined)} busy={busy}><p>Deactivate {target.productName} for {mobile(accounts, target.subscriberId)}.</p>
      <Feedback error={error}/><button className="button button-danger" disabled={busy} onClick={() => void execute(() =>
        api('/subscriptions/' + target.id + '/deactivate', { method: 'POST' }))}>{busy ? 'Requesting…' : 'Confirm deactivation'}</button></Dialog>}
  </>
}

function Bills() {
  const [range, setRange] = useState('current')
  const [offset, setOffset] = useState(0)
  const load = useLoad(useCallback(async (signal: AbortSignal) => {
    const path = '/bills' + (range === 'current' || range === 'history' ? '/' + range : '')
    const result = api<Page<Bill>>(pagePath(path + (range === 'outstanding' ? '?payable=true' : ''), offset), { signal })
    return Promise.all([result, subscribers(signal)])
  }, [range, offset]))
  return <><Heading title="Bills" detail="Review current bills, past payments and outstanding balances."/>
    <div className="tabs">{[['current', 'Current'], ['history', 'History'], ['outstanding', 'Outstanding']].map(([key, title]) =>
      <button key={key} className={range === key ? 'selected' : ''} onClick={() => { setRange(key); setOffset(0) }}>{title}</button>)}</div>
    <ReadState loading={load.loading} error={load.error} retry={load.reload}>
      {load.data && <><div className="card table-card">{!load.data[0].items.length ? <Empty>No bills in this view.</Empty> : <table>
        <thead><tr><th>Bill</th><th>Mobile</th><th>Period</th><th>Due date</th><th>Outstanding</th><th>Status</th></tr></thead>
        <tbody>{load.data[0].items.map(item => <tr key={item.id}><td><Link to={'/bills/' + item.id}>{item.billNumber}</Link></td>
          <td>{mobile(load.data![1], item.subscriberId)}</td><td>{date(item.billingPeriodStart)}</td><td>{date(item.dueDate)}</td>
          <td>{money(item.outstandingAmount)}</td><td><Status value={item.status}/></td></tr>)}</tbody></table>}</div>
        <Pager offset={offset} length={load.data[0].items.length} onChange={setOffset}/></>}
    </ReadState></>
}

function BillDetail() {
  const { id } = useParams()
  const nav = useNavigate()
  const load = useLoad(useCallback((signal: AbortSignal) => Promise.all([
    api<Bill>('/bills/' + id, { signal }), subscribers(signal),
  ]), [id]))
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const keyName = 'sricare.payment.' + id

  async function pay() {
    setBusy(true)
    setError(undefined)
    const key = sessionStorage.getItem(keyName) ?? crypto.randomUUID()
    sessionStorage.setItem(keyName, key)
    try {
      const payment = await api<Payment>('/payments', { method: 'POST', key, body: { billId: id } })
      if (payment.checkoutUrl && isPending(payment.status)) window.location.assign(payment.checkoutUrl)
      else nav('/payments/' + payment.id)
    } catch (failure) { setError(description(failure)) }
    finally { setBusy(false) }
  }

  return <><Link className="back" to="/bills"><ChevronLeft size={17}/>All bills</Link><Heading title="Bill details"/>
    <Feedback error={error}/>
    <ReadState loading={load.loading} error={load.error} retry={load.reload}>{load.data && (() => {
      const [bill, accounts] = load.data
      return <div className="detail-grid"><section className="card"><h2>{bill.billNumber}</h2>
        <dl className="key-values"><dt>Mobile number</dt><dd>{mobile(accounts, bill.subscriberId)}</dd>
          <dt>Billing period</dt><dd>{date(bill.billingPeriodStart)} – {date(bill.billingPeriodEnd)}</dd>
          <dt>Issue date</dt><dd>{date(bill.issueDate)}</dd><dt>Due date</dt><dd>{date(bill.dueDate)}</dd></dl>
        <h3>Bill items</h3><div className="table-card"><table><thead><tr><th>Item</th><th>Qty</th><th>Unit price</th><th>Amount</th></tr></thead>
          <tbody>{bill.items?.map(item => <tr key={item.id}><td>{item.description}</td><td>{item.quantity}</td><td>{money(item.unitPrice)}</td><td>{money(item.totalAmount)}</td></tr>)}</tbody></table></div>
      </section><section className="card balance-summary"><Status value={bill.status}/><h2>Balance due</h2><strong>{money(bill.outstandingAmount)}</strong>
        <dl className="key-values"><dt>Total</dt><dd>{money(bill.totalAmount)}</dd><dt>Paid</dt><dd>{money(bill.paidAmount)}</dd></dl>
        {isPayable(bill) && <button className="button" disabled={busy} onClick={pay}><CreditCard size={18}/>{busy ? 'Opening checkout…' : 'Pay now'}</button>}
      </section></div>
    })()}</ReadState></>
}

function Payments() {
  const [offset, setOffset] = useState(0)
  const load = useLoad(useCallback((signal: AbortSignal) => api<Page<Payment>>(pagePath('/payments', offset), { signal }), [offset]))
  return <><Heading title="Payment history" detail="Track the status of each payment."/><ReadState loading={load.loading} error={load.error} retry={load.reload}>
    {!load.data?.items.length ? <Empty>No payments on this page.</Empty> : <div className="card">{load.data.items.map(item =>
      <Link className="list-row" key={item.id} to={'/payments/' + item.id}><span>{money(item.amount)} <small>{date(item.createdAt)}</small></span><Status value={item.status}/></Link>)}</div>}
    <Pager offset={offset} length={load.data?.items.length ?? 0} onChange={setOffset}/></ReadState></>
}

function PaymentDetail() {
  const { id } = useParams()
  const load = useLoad(useCallback(async (signal: AbortSignal) => {
    const payment = await api<Payment>('/payments/' + id, { signal })
    const bill = await api<Bill>('/bills/' + payment.billId, { signal })
    if (!isPending(payment.status)) sessionStorage.removeItem('sricare.payment.' + payment.billId)
    return { payment, bill }
  }, [id]))
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string>()
  const payment = load.data?.payment
  const bill = load.data?.bill
  const settling = payment?.status === 'Succeeded' && bill?.status !== 'Paid'
  useBoundedRefresh(!!payment && (isPending(payment.status) || settling), load.reload)

  async function reconcile() {
    if (!payment) return
    setBusy(true)
    setError(undefined)
    try {
      await api('/payments/' + payment.id + '/reconcile', { method: 'POST' })
      load.reload()
    } catch (failure) { setError(description(failure)) }
    finally { setBusy(false) }
  }

  return <><Link className="back" to="/payments"><ChevronLeft size={17}/>Payment history</Link><Heading title="Payment details"/>
    <Feedback error={error}/><ReadState loading={load.loading && !load.data} error={load.error} retry={load.reload}>
      {payment && bill && <section className="card payment-card"><Status value={payment.status}/><h2>{money(payment.amount)}</h2>
        <dl className="key-values"><dt>Bill</dt><dd>{bill.billNumber}</dd><dt>Payment created</dt><dd>{date(payment.createdAt)}</dd>
          <dt>Bill balance</dt><dd>{money(bill.outstandingAmount)}</dd></dl>
        {settling && <p className="notice">Payment succeeded. The billing balance update is still pending.</p>}
        {isPending(payment.status) && <p>Payment is pending confirmation. Continue checkout or check for an update.</p>}
        <div className="row-actions">{payment.checkoutUrl && isPending(payment.status) && <a className="button" href={payment.checkoutUrl}>Continue checkout</a>}
          <LinkButton quiet to={'/bills/' + bill.id}>View bill</LinkButton>
          <button className="button button-quiet" disabled={busy} onClick={isPending(payment.status) ? reconcile : load.reload}>Check status</button></div>
      </section>}
    </ReadState></>
}

function Notifications() {
  const [offset, setOffset] = useState(0)
  const [type, setType] = useState('')
  const [error, setError] = useState<string>()
  const [busy, setBusy] = useState<string>()
  const load = useLoad(useCallback((signal: AbortSignal) => Promise.all([
    api<Page<Notice>>(pagePath('/notifications?type=' + type, offset), { signal }),
    api<{ count: number }>('/notifications/unread-count', { signal }),
  ]), [offset, type]))
  async function mark(id: string) {
    setBusy(id)
    setError(undefined)
    try { await api('/notifications/' + id + '/read', { method: 'PATCH' }); load.reload() }
    catch (failure) { setError(description(failure)) }
    finally { setBusy(undefined) }
  }
  return <><Heading title="Notifications" detail="Messages from Sri Tel. Email, SMS and push delivery are simulated."/>
    <div className="filters"><label>Category<select value={type} onChange={event => { setType(event.target.value); setOffset(0) }}>
      <option value="">All categories</option><option value="Bill">Billing</option><option value="Payment">Payments</option>
      <option value="Subscription">Subscription activity</option><option value="Service">Service alerts</option><option value="Customer">Account</option></select></label>
      {load.data && <span className="status positive">{load.data[1].count} unread</span>}</div>
    <Feedback error={error}/><ReadState loading={load.loading} error={load.error} retry={load.reload}>
      {load.data && <>{!load.data[0].items.length ? <Empty>No notifications in this view.</Empty> : <section className="card notice-list">
        {load.data[0].items.map(item => <article className={'list-row ' + (item.isRead ? '' : 'unread')} key={item.id}>
          <span className="feature-icon">{item.type.startsWith('Payment') ? <CreditCard size={20}/> : item.type.startsWith('Bill') ? <Receipt size={20}/> : <Bell size={20}/>}</span>
          <div><h2>{item.subject}</h2><p>{item.content}</p><small>{date(item.createdAt)} · {item.channel === 'Sms' ? 'SMS' : item.channel}</small></div>
          {!item.isRead && <button className="text-link" disabled={busy === item.id} onClick={() => void mark(item.id)}>Mark as read</button>}</article>)}
      </section>}<Pager offset={offset} length={load.data[0].items.length} onChange={setOffset}/></>}
    </ReadState></>
}

const loadAccount = (signal: AbortSignal) => Promise.all([api<Profile>('/customers/me', { signal }), subscribers(signal)])
function Account() {
  const load = useLoad(loadAccount)
  const [feedback, setFeedback] = useState('')
  const [error, setError] = useState<string>()
  const [busy, setBusy] = useState(false)
  const nav = useNavigate()

  async function update(event: FormEvent<HTMLFormElement>, password: boolean) {
    event.preventDefault()
    const values = Object.fromEntries(new FormData(event.currentTarget))
    setBusy(true)
    setError(undefined)
    setFeedback('')
    try {
      if (password) {
        await api('/auth/change-password', { method: 'POST', body: values })
        setFeedback('Password changed. Sign in again to renew your session.')
        await wait(800)
        const { logout } = await import('./api')
        try { await logout() } finally { nav('/login', { replace: true }) }
      } else {
        await api('/customers/me', { method: 'PUT', body: values })
        setFeedback('Profile saved.')
        load.reload()
      }
    } catch (failure) { setError(description(failure)) }
    finally { setBusy(false) }
  }

  return <><Heading title="My profile" detail="Manage contact details, linked numbers and account security."/>
    <Feedback error={error}/>{feedback && <div className="notice" role="status">{feedback}</div>}
    <ReadState loading={load.loading} error={load.error} retry={load.reload}>{load.data && <div className="detail-grid">
      <section className="card"><h2>Contact details</h2><form className="stack" onSubmit={event => void update(event, false)}>
        <label>First name<input name="firstName" required maxLength={80} defaultValue={load.data[0].firstName}/></label>
        <label>Last name<input name="lastName" required maxLength={80} defaultValue={load.data[0].lastName}/></label>
        <label>Email<input name="email" type="email" required maxLength={254} defaultValue={load.data[0].email}/></label>
        <button className="button" disabled={busy}>Save profile</button></form>
        <h2 className="mt-7">Linked numbers</h2>{load.data[1].map(item => <div className="list-row" key={item.subscriberId}>
          <div>{item.mobileNumber}<small>{item.accountNumber}</small></div><Status value={item.eligible ? 'Active' : 'Inactive'}/></div>)}</section>
      <section className="card"><h2>Account security</h2><p>Change your password using your current credentials.</p>
        <form className="stack" onSubmit={event => void update(event, true)}>
          <label>Current password<input name="currentPassword" type="password" required autoComplete="current-password"/></label>
          <label>New password<input name="newPassword" type="password" required minLength={12} autoComplete="new-password"/></label>
          <button className="button" disabled={busy}>Change password</button></form></section>
    </div>}</ReadState></>
}
