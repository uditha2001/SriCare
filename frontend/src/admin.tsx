import { useState, type FormEvent } from 'react'
import { Plus } from 'lucide-react'
import { all, api, type Bill, type Category, type Product } from './api'
import { description, Dialog, Empty, Feedback, Heading, money, ReadState, Status, useLoad } from './ui'

type AdminProduct = Omit<Product, 'currency'> & { provisioningCode: string }
type BillingAccount = { customerId: string; subscriberId: string; mobileNumber: string }
const inventory = (signal: AbortSignal) => Promise.all([
  all<Category>('/admin/catalog/categories', signal), all<AdminProduct>('/admin/catalog/services', signal),
  all<BillingAccount>('/admin/subscribers/billing-accounts', signal),
])

export default function Admin() {
  const load = useLoad(inventory)
  const [categoryForm, setCategoryForm] = useState<Category | 'new'>()
  const [productForm, setProductForm] = useState<AdminProduct | 'new'>()
  const [result, setResult] = useState('')
  const [error, setError] = useState<string>()
  const [busy, setBusy] = useState(false)
  const [categories, products, accounts] = load.data ?? [[], [], []]

  async function act(action: () => Promise<string>, close?: () => void) {
    setError(undefined)
    setResult('')
    setBusy(true)
    try { setResult(await action()); close?.(); load.reload() }
    catch (failure) { setError(description(failure)) }
    finally { setBusy(false) }
  }

  function saveCategory(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    const id = categoryForm !== 'new' ? categoryForm?.id : undefined
    void act(async () => {
      await api('/admin/catalog/categories' + (id ? '/' + id : ''), {
        method: id ? 'PUT' : 'POST', body: { name: form.get('name'), description: form.get('description'), isActive: form.has('isActive') },
      })
      return 'Category saved.'
    }, () => setCategoryForm(undefined))
  }

  function saveProduct(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    const id = productForm !== 'new' ? productForm?.id : undefined
    void act(async () => {
      await api('/admin/catalog/services' + (id ? '/' + id : ''), {
        method: id ? 'PUT' : 'POST',
        body: {
          ...Object.fromEntries(form), price: Number(form.get('price')),
          validityDays: form.get('validityDays') ? Number(form.get('validityDays')) : null,
          repeatable: form.has('repeatable'),
        },
      })
      return 'Product saved.'
    }, () => setProductForm(undefined))
  }

  function generate(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const values = Object.fromEntries(new FormData(event.currentTarget))
    const account = accounts.find(item => item.subscriberId === values.subscriberId)
    if (!account) return
    void act(async () => {
      const bill = await api<Bill>('/admin/bills/generate', { method: 'POST',
        body: { customerId: account.customerId, subscriberId: account.subscriberId, month: values.month + '-01' } })
      return 'Bill ' + bill.billNumber + ' · ' + money(bill.totalAmount)
    })
  }

  const editingCategory = categoryForm === 'new' ? undefined : categoryForm
  const editingProduct = productForm === 'new' ? undefined : productForm
  return <><Heading title="Administration" detail="Manage catalog offerings and billing operations."/>
    <Feedback error={categoryForm || productForm ? undefined : error}/>
    {result && <div className="notice" role="status">{result}</div>}
    <ReadState loading={load.loading} error={load.error} retry={load.reload}>
      <section className="card"><header className="section-heading"><h2>Categories</h2>
        <button className="button" onClick={() => { setError(undefined); setCategoryForm('new') }}><Plus size={17}/>Add category</button></header>
        {categories.length ? categories.map(item => <div className="list-row" key={item.id}><div>{item.name}<small>{item.description}</small></div>
          <div className="row-actions"><Status value={item.isActive ? 'Active' : 'Inactive'}/>
            <button className="text-link" onClick={() => { setError(undefined); setCategoryForm(item) }}>Edit</button></div></div>) : <Empty>No categories.</Empty>}
      </section>
      <section className="card table-card mt-5"><header className="section-heading"><h2>Products</h2>
        <button className="button" disabled={!categories.length} onClick={() => { setError(undefined); setProductForm('new') }}><Plus size={17}/>Add product</button></header>
        {!products.length ? <Empty>No products.</Empty> : <table><thead><tr><th>Name</th><th>Category</th><th>Price</th><th>Status</th><th>Actions</th></tr></thead>
          <tbody>{products.map(item => <tr key={item.id}><td>{item.name}<small>{item.provisioningCode}</small></td><td>{categories.find(x => x.id === item.categoryId)?.name}</td>
            <td>{money(item.price)}</td><td><Status value={item.isActive ? 'Active' : 'Inactive'}/></td><td><div className="row-actions">
              <button className="text-link" onClick={() => { setError(undefined); setProductForm(item) }}>Edit</button>
              <button className="text-link" disabled={busy} onClick={() => void act(async () => {
                await api('/admin/catalog/services/' + item.id + '/status', { method: 'PATCH', body: { isActive: !item.isActive } })
                return item.isActive ? 'Product deactivated.' : 'Product activated.'
              })}>{item.isActive ? 'Deactivate' : 'Activate'}</button></div></td></tr>)}</tbody></table>}
      </section>
    </ReadState>
    <div className="detail-grid mt-5"><section className="card"><h2>Generate a monthly bill</h2>
      <form className="stack" onSubmit={generate}><label>Subscriber<select name="subscriberId" required defaultValue="">
        <option value="" disabled>Select a mobile number</option>
        {accounts.map(account => <option value={account.subscriberId} key={account.subscriberId}>{account.mobileNumber}</option>)}
      </select></label><label>Billing month<input name="month" type="month" required/></label>
      <button className="button" disabled={busy || !accounts.length}>Generate bill</button></form></section>
      <section className="card"><h2>Review due bills</h2><p>Generate reminders, overdue notices and disconnection warnings for eligible outstanding bills.</p>
        <button className="button button-quiet mt-4" disabled={busy} onClick={() => void act(async () => {
          const { reviewed } = await api<{ reviewed: number }>('/admin/bills/review-due?limit=100', { method: 'POST' })
          return 'Reviewed ' + reviewed + ' due bills.'
        })}>Run due review</button></section></div>
    {categoryForm && <Dialog title={editingCategory ? 'Edit category' : 'Add category'} close={() => setCategoryForm(undefined)} busy={busy}>
      <Feedback error={error}/><form className="stack" onSubmit={saveCategory}>
        <label>Name<input name="name" required maxLength={120} defaultValue={editingCategory?.name}/></label>
        <label>Description<textarea name="description" maxLength={1000} defaultValue={editingCategory?.description}/></label>
        <label className="checkbox"><input name="isActive" type="checkbox" defaultChecked={editingCategory?.isActive ?? true}/>Active</label>
        <button className="button" disabled={busy}>Save category</button></form></Dialog>}
    {productForm && <Dialog title={editingProduct ? 'Edit product' : 'Add product'} close={() => setProductForm(undefined)} busy={busy}>
      <Feedback error={error}/><form className="stack" onSubmit={saveProduct}>
        <label>Name<input name="name" required maxLength={120} defaultValue={editingProduct?.name}/></label>
        <label>Description<textarea name="description" maxLength={1000} defaultValue={editingProduct?.description}/></label>
        <label>Category<select name="categoryId" defaultValue={editingProduct?.categoryId}>{categories.map(item =>
          <option key={item.id} value={item.id}>{item.name}</option>)}</select></label>
        <label>Provisioning code<input name="provisioningCode" required maxLength={64} defaultValue={editingProduct?.provisioningCode}/></label>
        <div className="filters"><label>Billing type<select name="billingType" defaultValue={editingProduct?.billingType}><option value="Recurring">Recurring</option><option value="OneTime">One-time</option></select></label>
          <label>Price (LKR)<input name="price" type="number" min=".01" step=".01" max="1000000" required defaultValue={editingProduct?.price}/></label></div>
        <label>Validity in days<input name="validityDays" type="number" min="1" max="366" defaultValue={editingProduct?.validityDays}/></label>
        <label className="checkbox"><input name="repeatable" type="checkbox" defaultChecked={editingProduct?.repeatable}/>Repeatable one-time purchase</label>
        <button className="button" disabled={busy}>Save product</button></form></Dialog>}
  </>
}
