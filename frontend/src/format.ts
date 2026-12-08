export function normalizeMobile(input: string) {
  const clean = input.trim().replace(/[\s()-]/g, '')
  if (/^07[0-9]{8}$/.test(clean)) return '+94' + clean.slice(1)
  if (/^94(?:7[0-9]{8})$/.test(clean)) return '+' + clean
  if (/^00947[0-9]{8}$/.test(clean)) return '+' + clean.slice(2)
  return clean
}

export function isPending(status: string) {
  return ['Pending', 'Processing', 'AwaitingReconciliation', 'PendingActivation', 'PendingDeactivation'].includes(status)
}

export function isPayable(bill: { outstandingAmount: number; status: string }) {
  return bill.outstandingAmount > 0 && bill.status !== 'Cancelled' && bill.status !== 'Paid'
}
