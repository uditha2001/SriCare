const origin = (import.meta.env.VITE_API_BASE_URL ?? '').replace(/\/$/, '')
const prefix = origin + '/api/v1'

export interface Session { accessToken: string; expiresAt: string; role: string }
export interface Page<T> { items: T[]; offset: number; limit: number }
export interface Profile { id: string; firstName: string; lastName: string; email: string; status: string }
export interface Subscriber { subscriberId: string; mobileNumber: string; accountNumber: string; eligible: boolean }
export interface Category { id: string; name: string; description: string; isActive: boolean }
export interface Product {
  id: string; categoryId: string; name: string; description: string; price: number; currency: string
  billingType: 'OneTime' | 'Recurring'; validityDays?: number; isActive: boolean; repeatable: boolean
}
export interface Subscription {
  id: string; subscriberId: string; serviceProductId: string; productName: string; status: string
  agreedPrice: number; currency: string; activatedAt?: string; deactivatedAt?: string; expiresAt?: string
}
export interface Operation { id: string; subscriptionId: string; status: string; failureReason?: string }
export interface SubscriptionChange { id: string; previousStatus?: string; newStatus: string; reason: string; createdAt: string }
export interface BillItem { id: string; description: string; quantity: number; unitPrice: number; totalAmount: number }
export interface Bill {
  id: string; subscriberId: string; billNumber: string; billingPeriodStart: string; billingPeriodEnd: string
  issueDate: string; dueDate: string; totalAmount: number; paidAmount: number; outstandingAmount: number; currency: string
  status: string; items?: BillItem[]
}
export interface Payment { id: string; billId: string; amount: number; currency: string; status: string; checkoutUrl?: string; createdAt: string }
export interface Notice { id: string; type: string; channel: string; subject: string; content: string; isRead: boolean; createdAt: string }
export interface Dashboard { profile: Profile; subscribers: Page<Subscriber>; subscriptions: Page<Subscription>; outstanding: { amount: number; currency: string } }

export class ApiError extends Error {
  constructor(public readonly status: number, message: string) { super(message) }
}

let session: Session | null | undefined
let refreshWork: Promise<boolean> | undefined
const subscribers = new Set<() => void>()
export const observeSession = (listener: () => void) => {
  subscribers.add(listener)
  return () => { subscribers.delete(listener) }
}
export const getSession = () => session

function update(next: Session | null) {
  session = next
  subscribers.forEach(listener => listener())
}

function parsedSession(payload: { accessToken: string; expiresAt: string }): Session {
  const encoded = payload.accessToken.split('.')[1].replace(/-/g, '+').replace(/_/g, '/')
  const { role } = JSON.parse(atob(encoded)) as { role?: string | string[] }
  return { ...payload, role: Array.isArray(role) ? role.includes('Administrator') ? 'Administrator' : role[0] : role ?? '' }
}

type Options = { method?: 'POST' | 'PUT' | 'PATCH'; body?: unknown; key?: string; signal?: AbortSignal; anonymous?: boolean }

async function request<T>(path: string, options: Options, bearer?: string): Promise<T> {
  const headers = new Headers({ Accept: 'application/json' })
  if (bearer) headers.set('Authorization', 'Bearer ' + bearer)
  if (path.startsWith('/auth/')) headers.set('X-SriCare-Browser', '1')
  if (options.body !== undefined) headers.set('Content-Type', 'application/json')
  if (options.key) headers.set('Idempotency-Key', options.key)
  const response = await fetch(prefix + path, {
    method: options.method, signal: options.signal, credentials: 'include', headers,
    body: options.body === undefined ? undefined : JSON.stringify(options.body),
  })
  if (response.status === 204) return undefined as T
  const data = response.headers.get('Content-Type')?.includes('json') ? await response.json() : undefined
  if (!response.ok) throw new ApiError(response.status, data?.detail ?? data?.failureReason ?? data?.title ?? 'The service could not complete this request.')
  return data as T
}

export function refreshSession() {
  if (refreshWork) return refreshWork
  refreshWork = (async () => {
    try {
      const next = await request<Session>('/auth/refresh', { method: 'POST', body: { refreshToken: '' } })
      update(parsedSession(next))
      return true
    } catch {
      update(null)
      return false
    }
  })().finally(() => { refreshWork = undefined })
  return refreshWork
}

export async function api<T>(path: string, options: Options = {}): Promise<T> {
  const attempted = options.anonymous ? undefined : session?.accessToken
  try { return await request<T>(path, options, attempted) }
  catch (error) {
    if (!attempted || !(error instanceof ApiError) || error.status !== 401) throw error
    if (session?.accessToken === attempted && !(await refreshSession())) throw error
    if (!session) throw error
    return request<T>(path, options, session.accessToken)
  }
}

export async function login(userName: string, password: string) {
  const result = await api<Session>('/auth/login', { method: 'POST', body: { userName, password }, anonymous: true })
  const next = parsedSession(result)
  update(next)
  return next
}

export async function logout() {
  try { await api('/auth/logout', { method: 'POST', body: { refreshToken: '' }, anonymous: true }) }
  finally { update(null) }
}

export async function all<T>(path: string, signal?: AbortSignal): Promise<T[]> {
  const items: T[] = []
  const limit = 100
  for (let offset = 0; ; offset += limit) {
    const separator = path.includes('?') ? '&' : '?'
    const page = await api<Page<T>>(path + separator + 'limit=' + limit + '&offset=' + offset, { signal })
    items.push(...page.items)
    if (page.items.length < limit) return items
  }
}
