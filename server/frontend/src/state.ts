import type { BarLeaf, BoardRow, ItemPage, ItemRef, NotCounted, Rollup } from './api.ts'

/** doc 10's Rollup leaves: the kinds that are a unit of work rather than a container of it. */
export const LEAF = new Set(['task', 'followup', 'subtask', 'spike', 'question', 'incident'])

/** Containers that are one unit of work while empty; `ApiQueries.RollupsAsync` counts the same. */
export const EMPTY_COUNTED = new Set(['phase', 'feature'])

export const CLOSED = new Set(['done', 'cancelled', 'superseded'])

export type StateKey = 'gone' | 'stop' | 'doing' | 'proven' | 'deviated' | 'confirmed' | 'claimed' | 'wait' | 'idle'

export type State = { k: StateKey; label: string }

/**
 * What `state()` needs to know, and nothing more. `proof` is three-valued: `null` means the caller
 * holds no verification data at all (an `ItemRef` alone), which is not the same as "none exists".
 */
export type StateInput = {
  kind: string
  status: string
  resolution: string | null
  claimExpired: boolean
  proof: boolean | null
  waitingOn: string[]
  /** Closed on a person's confirmation (C343): its own state, never `proven` and never `claimed`. */
  confirmed?: boolean
  /** Closed on a substitute check or another item's verification (doc 16 §3): its own state, never `proven`. */
  deviated?: 'substitute' | 'inherited' | null
}

/** Independent means someone other than the author ran it: a worker's own run is a claim, a person's word is not a run. */
export const independent = (
  v: { passed: boolean; runBy: string; confirmedBy?: string | null; basis?: string } | null | undefined,
): boolean => v != null && v.passed && v.runBy !== 'worker' && !v.confirmedBy && (v.basis ?? 'planned') === 'planned'

/** The latest evidence passed on another command or on another item's verification (doc 16 §3), else null. */
export const deviation = (v: { passed: boolean; basis?: string } | null | undefined): 'substitute' | 'inherited' | null =>
  v != null && v.passed && (v.basis === 'substitute' || v.basis === 'inherited') ? v.basis : null

/** doc 16 §3 — the one wording of evidence that is not the plan, as on every text surface. */
export const deviatedText = (v: { basis?: string; command?: string | null; reason?: string | null; inheritedFrom?: string | null }): string =>
  v.basis === 'inherited' ? `Inherited from ${v.inheritedFrom ?? '?'} — ${v.reason ?? ''}` : `Substitute: ${v.command ?? ''} — ${v.reason ?? ''}`

/** The latest evidence is a person's confirmation. */
export const confirmation = (v: { passed: boolean; confirmedBy?: string | null } | null | undefined): boolean =>
  v != null && v.passed && !!v.confirmedBy

/** C343 — a confirmation's one wording on the dashboard, as on every text surface. */
export const confirmedText = (person: string, quote: string): string => `Confirmed by ${person}: “${quote}”`

/** One vocabulary of state, used by every view. The order of the tests is the precedence. */
export function state(i: StateInput): State {
  if (i.status === 'superseded') return { k: 'gone', label: 'Superseded' }
  if (i.status === 'cancelled') return { k: 'gone', label: 'Cancelled' }
  if (i.status === 'blocked') return { k: 'stop', label: 'Blocked' }
  if (i.claimExpired && !CLOSED.has(i.status)) return { k: 'stop', label: 'Claim expired' }
  if (i.status === 'in_progress') return { k: 'doing', label: 'In progress' }
  if (i.status === 'review') return { k: 'doing', label: 'In review' }

  if (i.status === 'done') {
    if (i.resolution === 'obsolete') return { k: 'gone', label: 'Moved' }
    if (!LEAF.has(i.kind)) return { k: 'proven', label: 'Done' }
    if (i.kind === 'question' && i.proof === true) return { k: 'proven', label: 'Answered' }
    if (i.proof === true) return { k: 'proven', label: 'Verified' }
    if (i.deviated === 'substitute') return { k: 'deviated', label: 'Verified by a substitute check' }
    if (i.deviated === 'inherited') return { k: 'deviated', label: 'Verified by another item' }
    if (i.confirmed === true) return { k: 'confirmed', label: 'Confirmed by a person' }
    if (i.proof === null) return { k: 'claimed', label: 'Done' }
    return { k: 'claimed', label: 'Done, not verified' }
  }

  if (i.waitingOn.length > 0) return { k: 'wait', label: `Waiting on ${i.waitingOn.join(', ')}` }
  return { k: 'idle', label: 'Open' }
}

const rowInput = (row: BoardRow): StateInput => ({
  kind: row.item.kind,
  status: row.item.status,
  resolution: row.resolution,
  claimExpired: row.claim?.expired === true,
  proof: independent(row.verification),
  waitingOn: row.blockedBy.map((b) => b.qualifiedRef),
  confirmed: confirmation(row.verification),
  deviated: deviation(row.verification),
})

export const rowState = (row: BoardRow): State => state(rowInput(row))

export function pageInput(page: ItemPage): StateInput {
  const latest = [...page.verifications].sort((a, b) => b.at.localeCompare(a.at))[0]

  return {
    kind: page.item.kind,
    status: page.item.status,
    resolution: page.resolution,
    claimExpired: page.claim?.expired === true,
    proof: independent(latest),
    confirmed: confirmation(latest),
    deviated: deviation(latest),
    waitingOn: page.links.in
      .filter((l) => l.type === 'blocks' && !CLOSED.has(l.item.status))
      .map((l) => l.item.qualifiedRef),
  }
}

/** A done question's answer: the decision note `work_status` wrote as it closed (doc 01 §4, condition 6). */
export function answer(page: ItemPage): string | null {
  if (page.item.kind !== 'question' || page.item.status !== 'done') return null
  const decided = page.notes
    .filter((n) => n.kind === 'decision' && n.from?.id === page.item.id)
    .sort((a, b) => b.createdAt.localeCompare(a.createdAt))[0]
  return decided?.body ?? null
}

/** For a bare `ItemRef`, where nothing says whether it was verified or what it waits on. */
export const refState = (ref: ItemRef): State =>
  state({ kind: ref.kind, status: ref.status, resolution: null, claimExpired: false, proof: null, waitingOn: [] })

/** One drawn segment of a bar: its colour and its tip, `<qualifiedRef> · <title> — <label>`. */
export type Seg = { qualifiedRef: string; title: string; state: State }

export type Tally = Record<StateKey, number> & { total: number; done: number; cancelled: number; leaves: Seg[] }

/** A leaf, or a phase or feature with nothing below it: `rows` is pre-order, so a child is the next row. */
const counts = (rows: BoardRow[], i: number): boolean => {
  const row = rows[i]!
  if (LEAF.has(row.item.kind)) return true
  return EMPTY_COUNTED.has(row.item.kind) && !row.hasChildren && !((rows[i + 1]?.depth ?? -1) > row.depth)
}

/** The numbers over counted items in order, each with its status and the segment it draws. */
function tallyOf(counted: { status: string; seg: Seg }[]): Tally {
  const t: Tally = { gone: 0, stop: 0, doing: 0, proven: 0, deviated: 0, confirmed: 0, claimed: 0, wait: 0, idle: 0, total: 0, done: 0, cancelled: 0, leaves: [] }

  for (const { status, seg } of counted) {
    const k = seg.state.k
    t[k] += 1
    if (status === 'cancelled') t.cancelled += 1
    if (k === 'gone') continue
    t.total += 1
    t.leaves.push(seg)
  }

  t.done = t.proven + t.deviated + t.confirmed + t.claimed
  return t
}

/** The segmented bar's numbers: every counted item under `rows`, gone ones counted but never drawn. */
export function tally(rows: BoardRow[]): Tally {
  const counted: { status: string; seg: Seg }[] = []
  for (let i = 0; i < rows.length; i++) {
    if (!counts(rows, i)) continue
    const row = rows[i]!
    counted.push({ status: row.item.status, seg: { qualifiedRef: row.item.qualifiedRef, title: row.item.title, state: rowState(row) } })
  }
  return tallyOf(counted)
}

/** A `/bars` leaf as `state()` reads it: the server sends the inputs, the colour is decided here. */
export const barInput = (leaf: BarLeaf): StateInput => ({
  kind: leaf.kind,
  status: leaf.status,
  resolution: leaf.resolution,
  claimExpired: leaf.claimExpired,
  proof: leaf.proof,
  waitingOn: leaf.waitingOn,
  confirmed: leaf.confirmed === true,
  deviated: leaf.deviation ?? null,
})

/** `tally()` over a run's `/bars` leaves, which the server already kept to the counted ones, in board order. */
export const barTally = (leaves: BarLeaf[]): Tally =>
  tallyOf(leaves.map((leaf) => ({ status: leaf.status, seg: { qualifiedRef: leaf.qualifiedRef, title: leaf.title, state: state(barInput(leaf)) } })))

/** Findings are never in an "X of Y"; the header names the open ones beside it. Empty when none. */
export const findingsOpen = (n: number): string => (n > 0 ? `${n} finding${n === 1 ? '' : 's'} open.` : '')

/** The run header's sentence. Gone leaves are outside `total`, so they are named, never dropped. */
export function progress(t: Tally): string {
  const moved = t.gone - t.cancelled
  return (
    `${t.done} of ${t.total} done` +
    (t.cancelled ? `, ${t.cancelled} cancelled` : '') +
    (moved ? `, ${moved} moved or superseded` : '') +
    (t.deviated ? `, ${t.deviated} on a substitute or inherited check` : '') +
    (t.confirmed ? `, ${t.confirmed} confirmed by a person` : '') +
    (t.claimed ? `, ${t.claimed} without independent proof` : '') +
    (t.doing ? `, ${t.doing} in progress` : '') +
    (t.stop ? `, ${t.stop} blocked` : '') +
    (t.wait ? `, ${t.wait} waiting on other tasks` : '') +
    '.'
  )
}

/** The same denominator as `tally()` from a server rollup, whose `total` counts every leaf and every empty phase. */
export const counted = (r: Rollup): { done: number; total: number; cancelled: number } => ({
  done: r.done,
  total: r.total - r.cancelled - r.superseded,
  cancelled: r.cancelled,
})

/** A compact "3/6" cell's tooltip, so the dense count still says what it leaves out. */
export const countTitle = (c: { done: number; total: number; cancelled: number }, left?: NotCounted): string =>
  `${c.done} of ${c.total} done${c.cancelled ? `, ${c.cancelled} cancelled` : ''}` +
  (notCountedList(left) ? ` · not counted: ${notCountedList(left)}` : '')

const plural = (n: number, noun: string): string => `${n} open ${noun}${n === 1 ? '' : 's'}`

/** "2 open waits, 1 open finding"; empty when nothing is left out. */
const notCountedList = (left?: NotCounted): string =>
  [left?.waits ? plural(left.waits, 'wait') : '', left?.findings ? plural(left.findings, 'finding') : '']
    .filter(Boolean)
    .join(', ')

/**
 * What the run header prints beside its "X of Y": the open waits and findings the rollup leaves out, as work_tree
 * names them. A server without `notCounted` falls back to the findings line. Empty when nothing is left out.
 */
export const notCounted = (r: { findingsOpen?: number; notCounted?: NotCounted }): string =>
  r.notCounted ? (notCountedList(r.notCounted) ? `Not counted: ${notCountedList(r.notCounted)}.` : '') : findingsOpen(r.findingsOpen ?? 0)
