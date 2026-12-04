/**
 * ops-feedback/4 (doc 16 §4) — journalled refusals on the dashboard: shown as refusals, with their count, and folded
 * out of Activity until asked for. No server.
 *
 *   node verify/refusal-cases.mjs
 */
import { foldRefused, isRefused, refusedCount } from '../src/lists.ts'

let failures = 0

const check = (label, actual, expected) => {
  const ok = JSON.stringify(actual) === JSON.stringify(expected)
  if (!ok) failures += 1
  console.log(`   ${ok ? 'PASS' : 'FAIL'} ${label.padEnd(58)} ${JSON.stringify(actual)}${ok ? '' : `  (expected ${JSON.stringify(expected)})`}`)
}

const ev = (seq, kind, count) => ({ seq, kind, ...(count === undefined ? {} : { count }) })
const events = [ev(1, 'status'), ev(2, 'refused', 3), ev(3, 'verified'), ev(4, 'refused', 1)]

console.log('── foldRefused(): refusals folded until asked for ──────────────────────────')
check('folded: the refusals are left out', foldRefused(events, false).shown.map((e) => e.seq), [1, 3])
check('folded: the fold says how many it holds', foldRefused(events, false).count, 2)
check('shown: every event, in order', foldRefused(events, true).shown.map((e) => e.seq), [1, 2, 3, 4])
check('shown: the count stays', foldRefused(events, true).count, 2)
check('no refusals: nothing folded', foldRefused([ev(1, 'status')], false).count, 0)

console.log('── isRefused() and refusedCount() ──────────────────────────────────────────')
check('a refused event is one', isRefused(ev(2, 'refused')), true)
check('a status event is not', isRefused(ev(1, 'status')), false)
check('counted three times: ×3', refusedCount(ev(2, 'refused', 3)), ' ×3')
check('counted once: nothing', refusedCount(ev(4, 'refused', 1)), '')
check('a server before doc 16 §4 sends no count: nothing', refusedCount(ev(5, 'refused')), '')

console.log(failures === 0 ? '\nAll checks passed.' : `\n${failures} check(s) failed.`)
if (failures > 0) process.exitCode = 1
