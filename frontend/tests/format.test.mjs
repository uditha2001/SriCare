import test from 'node:test'
import assert from 'node:assert/strict'
import { normalizeMobile, isPayable, isPending } from '../src/format.ts'

test('normalizes a local mobile number and leaves the demo administrator name intact', () => {
  assert.equal(normalizeMobile('070 000 0001'), '+94700000001')
  assert.equal(normalizeMobile('0094 70 0000001'), '+94700000001')
  assert.equal(normalizeMobile(' demo.admin '), 'demo.admin')
})

test('offers checkout only on payable balances', () => {
  assert.equal(isPayable({ status: 'Unpaid', outstandingAmount: 150 }), true)
  assert.equal(isPayable({ status: 'Overdue', outstandingAmount: 150 }), true)
  assert.equal(isPayable({ status: 'Cancelled', outstandingAmount: 150 }), false)
  assert.equal(isPayable({ status: 'Paid', outstandingAmount: 0 }), false)
  assert.equal(isPending('AwaitingReconciliation'), true)
  assert.equal(isPending('Succeeded'), false)
})
