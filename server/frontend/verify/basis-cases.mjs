/**
 * ops-feedback/3 (doc 16 §3) — typed evidence on the dashboard: a substitute or inherited pass is shown as what it is,
 * has its own state and its own honesty counts, and is never counted as a planned pass. No server.
 *
 *   node verify/basis-cases.mjs
 */
import { readFileSync } from 'node:fs'
import { barTally, deviatedText, deviation, independent, progress, state, tally } from '../src/state.ts'
import { HONESTY_LABELS, honestyCells } from '../src/inbox.ts'

let failures = 0

const check = (label, actual, expected) => {
  const ok = JSON.stringify(actual) === JSON.stringify(expected)
  if (!ok) failures += 1
  console.log(`   ${ok ? 'PASS' : 'FAIL'} ${label.padEnd(58)} ${JSON.stringify(actual)}${ok ? '' : `  (expected ${JSON.stringify(expected)})`}`)
}

const input = (over) => ({ kind: 'task', status: 'done', resolution: null, claimExpired: false, proof: false, waitingOn: [], ...over })
const ref = (id) => ({ id, ref: id, qualifiedRef: `r/${id}`, fullRef: `p/r/${id}`, title: id, kind: 'task', status: 'done' })
const row = (id, verification) => ({ item: ref(id), parentId: null, depth: 1, hasChildren: false, resolution: 'accepted', claim: null, verification, blockedBy: [] })

const planned = { passed: true, runBy: 'orchestrator', at: '2026-12-04T10:00:00Z' }
const substitute = { ...planned, basis: 'substitute' }
const inherited = { ...planned, basis: 'inherited' }

console.log('── independent() and deviation(): a planned pass alone is proof ─────────────')
check('a planned pass is proof', independent({ ...planned, basis: 'planned' }), true)
check('a server before doc 16 sends no basis: still proof', independent(planned), true)
check('a substitute pass is never a planned pass', independent(substitute), false)
check('an inherited pass is never a planned pass', independent(inherited), false)
check('deviation() names the basis of a passed deviation', [deviation(substitute), deviation(inherited), deviation(planned)], ['substitute', 'inherited', null])
check('a red substitute deviates from nothing', deviation({ ...substitute, passed: false }), null)

console.log('\n── state(): its own state, after Verified, before Confirmed ─────────────────')
check('done leaf on a substitute', state(input({ deviated: 'substitute' })), { k: 'deviated', label: 'Verified by a substitute check' })
check('done leaf on an inherited verification', state(input({ deviated: 'inherited' })), { k: 'deviated', label: 'Verified by another item' })
check('a planned pass beats a deviation', state(input({ proof: true, deviated: 'substitute' })), { k: 'proven', label: 'Verified' })
check('open, a deviation recorded early is still open', state(input({ status: 'open', deviated: 'substitute' })), { k: 'idle', label: 'Open' })

const t = tally([row('a', planned), row('b', substitute), row('c', inherited), row('d', null)])
check('tally(): proven, deviated, claimed counted apart', [t.proven, t.deviated, t.claimed, t.done], [1, 2, 1, 4])
check('progress() names the deviated ones apart', progress(t), '4 of 4 done, 2 on a substitute or inherited check, 1 without independent proof.')
check('barTally() reads a /bars leaf the same', barTally([{ id: 'x', qualifiedRef: 'r/x', title: 't', kind: 'task', status: 'done', resolution: null, claimExpired: false, proof: false, waitingOn: [], deviation: 'inherited' }]).deviated, 1)

console.log('\n── wording, as every text surface prints it ─────────────────────────────────')
check('substitute', deviatedText({ basis: 'substitute', command: 'make check', reason: 'the filter matches nothing' }), 'Substitute: make check — the filter matches nothing')
check('inherited', deviatedText({ basis: 'inherited', inheritedFrom: 'run-a/1.2', reason: 'same commit' }), 'Inherited from run-a/1.2 — same commit')

console.log('\n── the honesty strip: one count per basis ───────────────────────────────────')
const cells = honestyCells({ doneUnverified: 2, forced: 1, ungated: 0, followupsOpen: 3, confirmed: 4, substitute: 5, inherited: 6 }, [])
check('the strip: every tile, in order', cells.map((c) => c.label), [...HONESTY_LABELS])
check('substitute has its own tile, never bad', cells[2], { n: 5, label: 'closed on a substitute check', bad: false })
check('inherited has its own tile, never bad', cells[3], { n: 6, label: "closed on another item's verification", bad: false })
check('neither is folded into the unverified count', cells[0], { n: 2, label: 'closed without independent proof', bad: true })
check('an older server sends neither: zero, not missing', honestyCells({ doneUnverified: 0, forced: 0, ungated: 0, followupsOpen: 0, confirmed: 0 }, []).slice(2, 4).map((c) => c.n), [0, 0])

console.log('\n── the evidence tab: its own card ───────────────────────────────────────────')
const detail = readFileSync(new URL('../src/views/Detail.tsx', import.meta.url), 'utf8')
const card = detail.slice(detail.indexOf('function DeviationCard'), detail.indexOf('const CONVENTIONS'))
check('the evidence tab routes a deviation to its own card', /fallback=\{<DeviationCard v=\{v\} \/>\}/.test(detail), true)
check('the card prints deviatedText, in its own style', [/deviatedText\(/.test(card), /ev-deviated/.test(card), /p-deviated/.test(card)], [true, true, true])
check('the card never wears the green Verified pill', /p-proven/.test(card), false)

console.log(failures === 0 ? '\nAll checks passed.' : `\n${failures} check(s) failed.`)
if (failures > 0) process.exitCode = 1
