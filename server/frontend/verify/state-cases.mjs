/**
 * The state vocabulary, case by case, through the one function every view colours with
 * (`src/state.ts`), plus the plan filter and the link builder that sit on top of it. No server:
 * every input is written here, so a change to the precedence fails here before it reaches a page.
 *
 *   node verify/state-cases.mjs
 */
import { CLOSED, LEAF, answer, barInput, barTally, confirmation, confirmedText, countTitle, counted, findingsOpen, independent, notCounted, progress, state, tally } from '../src/state.ts'
import { DEFAULT_FILTER, FILTERS, asFilter, cancelledLines, plan, planOrder, planQuery, runPageHref, withoutCancelled } from '../src/plan.ts'
import { readFileSync } from 'node:fs'
import { KEYS, KEYS_COMMAND, isHelpKey, keysTable } from '../src/keys.ts'
import { activityDays, activityOrder, backlogOrder, projectOrder, projectRuns } from '../src/lists.ts'
import { isClearKey, listMove, openRuns, runMove, runOnPath, sideProjects, sideRuns, step, typingIn } from '../src/listnav.ts'
import { boardHref, copyValue, inboxHref, itemHref, pathCrumbs, routeReads, rowToggleHref } from '../src/nav.ts'
import { appIconHref, consentForm, consentStep, consentView, hiddenFields, iconStep, initials, isConnectPath, returnTarget, scopeLines, signInHref, signInStart, signInStep } from '../src/connect.ts'
import { formerName, isReleased, releasable, tokenLabel } from '../src/sessions.ts'
import { arrange, chordLabel, commands, entryHref, isPaletteChord, isSlash, matchCommands } from '../src/palette.ts'
import { HANDLE, LIST_MIN, PANEL_MIN, PANEL_SHARE, WIDTH_KEY, clampWidth, docks, panelWidth, rememberWidth, rememberedWidth } from '../src/split.ts'
import { MEMBERS_ANCHOR, memberLine, membersHref, projectOnPath, shareMarker } from '../src/sharing.ts'
import { PHONE_QUERY, closesOnMove, pageName } from '../src/menu.ts'
import { appLine, connectionLine, feedStatus, groupApps, groupLine, revokeWarning, sessionsLabel } from '../src/apps.ts'
import { BOARDS_MAX, boardsRead } from '../src/boards.ts'
import { PROMPTS_MAX, promptChunks, promptScopes, promptsByScope } from '../src/prompts.ts'
import { asInboxFilter, cardFacts, choreRow, decisionRow, filterInbox, forController, groupHousekeeping, inboxOrder, keepSelected, needsYou, needsYouCount, needsYouCounts, needsYouSections, rowGroup, NEEDS_YOU_GROUPS, rowProject, withInboxFilter } from '../src/inbox.ts'
import { expiresIn, isLastAdmin, isLinkPath, joinStep, joinToken, nameProblem, passwordMessage, passwordProblem, resetStep, resetToken, roleLabel, showSwitcher, slugFrom, slugProblem } from '../src/admin.ts'
import { addDays, agendaGroups, agendaOrder, agendaRowFacts, agendaUntil, dateChips, dayHeading, dueEnd, zonedDay } from '../src/dates.ts'
import { HONESTY_LABELS, INBOX_FILTERS, honestyCells, inboxKind } from '../src/inbox.ts'
import { agendaHref } from '../src/nav.ts'
import { agendaBack, backText, inboxBack, runBack } from '../src/back.ts'
import { CAL_VIEWS, DAYS_SPAN, asDay, calendarKey, calendarParams, dayGroups, dayView, monday, monthCell, monthGrid, parseCalendar, periodDays, periodRange, periodText, placeEntries, shiftPeriod, switchView, withCalendar } from '../src/calendar.ts'
import { calendarBack } from '../src/back.ts'
import { CALENDAR_SHARE, CALENDAR_WIDTH_KEY } from '../src/split.ts'
import { THEME_CHOICES, headerFacts, liveLabel, menuStep, shownTheme, storedForTheme, themeFromStored, toggledTheme } from '../src/account.ts'

let failures = 0

const check = (label, actual, expected) => {
  const ok = JSON.stringify(actual) === JSON.stringify(expected)
  if (!ok) failures += 1
  console.log(`   ${ok ? 'PASS' : 'FAIL'} ${label.padEnd(58)} ${JSON.stringify(actual)}${ok ? '' : `  (expected ${JSON.stringify(expected)})`}`)
}

const input = (over) => ({
  kind: 'task',
  status: 'open',
  resolution: null,
  claimExpired: false,
  proof: false,
  waitingOn: [],
  ...over,
})

console.log('── state(): every case, in precedence order ─────────────────────────────────')
const cases = [
  ['superseded', input({ status: 'superseded' }), { k: 'gone', label: 'Superseded' }],
  ['cancelled', input({ status: 'cancelled' }), { k: 'gone', label: 'Cancelled' }],
  ['blocked', input({ status: 'blocked' }), { k: 'stop', label: 'Blocked' }],
  ['blocked beats an expired claim', input({ status: 'blocked', claimExpired: true }), { k: 'stop', label: 'Blocked' }],
  ['in_progress, claim expired', input({ status: 'in_progress', claimExpired: true }), { k: 'stop', label: 'Claim expired' }],
  ['open, claim expired', input({ claimExpired: true }), { k: 'stop', label: 'Claim expired' }],
  ['done, stale claim row ignored', input({ status: 'done', claimExpired: true, proof: true }), { k: 'proven', label: 'Verified' }],
  ['in_progress', input({ status: 'in_progress' }), { k: 'doing', label: 'In progress' }],
  ['review', input({ status: 'review' }), { k: 'doing', label: 'In review' }],
  ['done + obsolete (a deferral)', input({ status: 'done', resolution: 'obsolete', proof: true }), { k: 'gone', label: 'Moved' }],
  ['done container (phase)', input({ kind: 'phase', status: 'done' }), { k: 'proven', label: 'Done' }],
  ['done container (run)', input({ kind: 'run', status: 'done' }), { k: 'proven', label: 'Done' }],
  ['done leaf, independent proof', input({ status: 'done', proof: true }), { k: 'proven', label: 'Verified' }],
  ['done leaf, no independent proof', input({ status: 'done' }), { k: 'claimed', label: 'Done, not verified' }],
  ['done question, answered (a human verification)', input({ kind: 'question', status: 'done', proof: true }), { k: 'proven', label: 'Answered' }],
  ['done question, no answer recorded', input({ kind: 'question', status: 'done' }), { k: 'claimed', label: 'Done, not verified' }],
  ['done leaf, proof unknown (ItemRef only)', input({ status: 'done', proof: null }), { k: 'claimed', label: 'Done' }],
  ['open, waiting on an open blocker', input({ waitingOn: ['m7/2.1'] }), { k: 'wait', label: 'Waiting on m7/2.1' }],
  ['ready, waiting on two', input({ status: 'ready', waitingOn: ['a', 'b'] }), { k: 'wait', label: 'Waiting on a, b' }],
  ['in_progress beats waiting', input({ status: 'in_progress', waitingOn: ['a'] }), { k: 'doing', label: 'In progress' }],
  ['open', input({}), { k: 'idle', label: 'Open' }],
  ['ready', input({ status: 'ready' }), { k: 'idle', label: 'Open' }],
]
for (const [label, i, expected] of cases) check(label, state(i), expected)

console.log('\n── answer(): the decision a done question closed with ───────────────────────')
const question = (status, notes) => ({ item: { id: 'q', kind: 'question', status }, notes })
const decision = (body, at, from = 'q', kind = 'decision') => ({ kind, body, from: { id: from }, createdAt: at })
check('done question, its decision note', answer(question('done', [decision('Use Postgres 17', '2026-10-29T10:00:00Z')])), 'Use Postgres 17')
check('the latest of two decisions', answer(question('done', [decision('old', '2026-10-28T10:00:00Z'), decision('new', '2026-10-29T10:00:00Z')])), 'new')
check('a decision from another item is not its answer', answer(question('done', [decision('elsewhere', '2026-10-29T10:00:00Z', 'x')])), null)
check('an observation is not an answer', answer(question('done', [decision('seen', '2026-10-29T10:00:00Z', 'q', 'observation')])), null)
check('an open question has no answer yet', answer(question('open', [decision('early', '2026-10-29T10:00:00Z')])), null)
check('a task has no answer', answer({ ...question('done', [decision('d', '2026-10-29T10:00:00Z')]), item: { id: 'q', kind: 'task', status: 'done' } }), null)

console.log('\n── the phone menu: the page name in its top bar, and what closes it ──────────')
const sidebar = [{ item: { id: 'p1', title: 'Skills' }, runs: [{ item: { id: 'r1', title: 'm64 backlog polish' } }] }]
check('the overview', pageName('/', sidebar), 'Overview')
check('needs you', pageName('/inbox', sidebar), 'Needs you')
check('a run, by its title', pageName('/runs/r1', sidebar), 'm64 backlog polish')
check('a run with an item open, by the run', pageName('/runs/r1/i9', sidebar), 'm64 backlog polish')
check('a run the overview has not loaded', pageName('/runs/r1', undefined), 'Run')
check('a project, by its title', pageName('/projects/p1', sidebar), 'Skills')
check('a project backlog', pageName('/projects/p1/backlog', sidebar), 'Skills · Backlog')
check('an admin page', pageName('/admin/users', sidebar), 'Admin')
check('an item page', pageName('/items/i9', sidebar), 'Item')
check('an unknown path', pageName('/nowhere', sidebar), 'Workman')
check('another page closes it', closesOnMove('/inbox', '/runs/r1'), true)
check('another query closes it', closesOnMove('/runs/r1', '/runs/r1?filter=all'), true)
check('the same URL keeps it open', closesOnMove('/runs/r1', '/runs/r1'), false)
check('the breakpoint matches index.css', PHONE_QUERY, '(max-width: 760px)')

console.log('\n── independent(): who may prove a leaf ──────────────────────────────────────')
check('passed, run by orchestrator', independent({ passed: true, runBy: 'orchestrator' }), true)
check('passed, run by ci', independent({ passed: true, runBy: 'ci' }), true)
check('passed, run by human', independent({ passed: true, runBy: 'human' }), true)
check('passed, run by the worker itself', independent({ passed: true, runBy: 'worker' }), false)
check('failed, run by orchestrator', independent({ passed: false, runBy: 'orchestrator' }), false)
check('no verification', independent(null), false)
check('leaf kinds', [...LEAF].sort(), ['followup', 'incident', 'question', 'spike', 'subtask', 'task'])
check('closed statuses', [...CLOSED].sort(), ['cancelled', 'done', 'superseded'])

// A board in the v1 shape: the run, a loose task, two phases. Pre-order, depth from the run.
let n = 0
const ref = (kind, status, title = kind) => ({ id: `id-${++n}`, ref: String(n), qualifiedRef: `r/${n}`, kind, title, status, fullRef: `p/r/${n}` })
const row = (item, depth, over = {}) => ({
  item,
  parentId: null,
  depth,
  seq: '1',
  hasChildren: false,
  resolution: null,
  priority: 0,
  severity: null,
  criteria: { checked: 0, total: 0 },
  rollup: null,
  claim: null,
  commit: null,
  verification: null,
  blockedBy: [],
  flags: [],
  openedAt: '2026-10-01T00:00:00Z',
  startedAt: null,
  closedAt: null,
  ...over,
})
const proven = { passed: true, runBy: 'orchestrator', at: '2026-10-02T00:00:00Z' }
const rows = [
  row(ref('run', 'in_progress'), 0),
  row(ref('task', 'open', 'loose'), 1),
  row(ref('phase', 'done', 'P1'), 1),
  row(ref('task', 'done'), 2, { verification: proven }),
  row(ref('task', 'done'), 2, { verification: { ...proven, runBy: 'worker' } }),
  row(ref('task', 'done'), 2, { resolution: 'obsolete' }),
  row(ref('phase', 'in_progress', 'P2'), 1),
  row(ref('task', 'blocked'), 2),
  row(ref('subtask', 'in_progress'), 3, { claim: { expired: true } }),
  row(ref('task', 'open'), 2, { blockedBy: [ref('task', 'blocked')] }),
  row(ref('task', 'cancelled'), 2),
]
const board = { rows }

console.log('\n── tally(): the segmented bar ───────────────────────────────────────────────')
const t = tally(rows)
check('counts', { proven: t.proven, claimed: t.claimed, doing: t.doing, stop: t.stop, wait: t.wait, idle: t.idle, gone: t.gone }, {
  proven: 1, claimed: 1, doing: 0, stop: 2, wait: 1, idle: 1, gone: 2,
})
check('total excludes gone, done = proven + claimed', [t.total, t.done], [6, 2])
check('segments drawn', t.leaves.length, 6)

console.log('\n── plan(): the filters ──────────────────────────────────────────────────────')
const shape = (groups) => groups.map((g) => [g.head?.item.title ?? 'Tasks', g.rows.length, g.tally ? `${g.tally.done}/${g.tally.total}` : '-'])
check('All, cancelled shown', shape(plan(board, 'all', true)), [['Tasks', 1, '-'], ['P1', 3, '2/2'], ['P2', 4, '0/3']])
check('All, cancelled hidden (the default)', shape(plan(board, 'all')), [['Tasks', 1, '-'], ['P1', 3, '2/2'], ['P2', 3, '0/3']])
check('Open', shape(plan(board, 'open')), [['Tasks', 1, '-'], ['P2', 3, '0/3']])
check('Open ignores the cancelled flag', shape(plan(board, 'open', true)), [['Tasks', 1, '-'], ['P2', 3, '0/3']])
check('Needs attention (stop or claimed)', shape(plan(board, 'attention')), [['P1', 1, '2/2'], ['P2', 2, '0/3']])
check('indent under a phase', plan(board, 'all', true)[2].rows.map((r) => r.indent), [0, 1, 0, 0])
check('cancelled lines the toggle counts', cancelledLines(board), 1)

console.log('\n── an empty phase: listed as itself, counted as one item ────────────────────')
// The real case: one done task, two open follow-ups, one open phase with nothing in it yet.
const emptyRows = [
  row(ref('run', 'in_progress'), 0),
  row(ref('task', 'done', 'shipped'), 1, { verification: proven }),
  row(ref('followup', 'open', 'fu-a'), 1),
  row(ref('followup', 'open', 'fu-b'), 1),
  row(ref('phase', 'open', 'Empty'), 1),
]
const empty = { rows: emptyRows }
check('Open lists the open empty phase, no rows below it', shape(plan(empty, 'open')), [['Tasks', 2, '-'], ['Empty', 0, '0/0']])
check('All lists it too, unchanged', shape(plan(empty, 'all')), [['Tasks', 3, '-'], ['Empty', 0, '0/0']])
check('Needs attention leaves out an idle empty phase', shape(plan(empty, 'attention')), [])
check('tally() counts it: 1 of 4, as the rollup does', progress(tally(emptyRows)), '1 of 4 done.')
const emptyRollup = { total: 4, done: 1, inProgress: 0, review: 0, blocked: 0, open: 3, cancelled: 0, superseded: 0 }
check('the API rollup of that run, counted', counted(emptyRollup), { done: 1, total: 4, cancelled: 0 })
const lone = (phase) => ({ rows: [row(ref('run', 'in_progress'), 0), phase] })
const donePhase = lone(row(ref('phase', 'done', 'Closed'), 1))
check('a done empty phase stays hidden under Open', shape(plan(donePhase, 'open')), [])
check('a done empty phase is listed under All', shape(plan(donePhase, 'all')), [['Closed', 0, '0/0']])
check('a done empty phase is one done item', [tally(donePhase.rows).done, tally(donePhase.rows).total], [1, 1])
check('a blocked empty phase needs attention', shape(plan(lone(row(ref('phase', 'blocked', 'Stuck'), 1)), 'attention')), [['Stuck', 0, '0/0']])
check('an expired claim on an empty phase needs attention', shape(plan(lone(row(ref('phase', 'open', 'Held'), 1, { claim: { expired: true } })), 'attention')), [['Held', 0, '0/0']])
const gonePhase = lone(row(ref('phase', 'cancelled', 'Gone'), 1))
check('a cancelled empty phase: hidden, the toggle counts it', [shape(plan(gonePhase, 'all')), cancelledLines(gonePhase)], [[], 1])
const onlyCancelled = { rows: [row(ref('run', 'in_progress'), 0), row(ref('phase', 'open', 'P'), 1, { hasChildren: true }), row(ref('task', 'cancelled'), 2)] }
check('a phase whose only child is cancelled is not empty', shape(plan(onlyCancelled, 'open')), [])
check('a phase with children is still not counted itself', tally(rows).total, 6)
check('hasChildren alone keeps a phase out of the count', tally([row(ref('phase', 'open'), 1, { hasChildren: true })]).total, 0)
check('an empty run or a finding is not an item of work', tally([row(ref('run', 'open'), 0), row(ref('finding', 'open'), 1)]).total, 0)

console.log('\n── findings on the run: their own group, never counted ──────────────────────')
// 8 of 10 done over open findings filed on the run: they list after the phases, not among the tasks.
const findingRows = [
  row(ref('run', 'in_progress'), 0),
  row(ref('task', 'done', 'shipped'), 1, { verification: proven }),
  row(ref('finding', 'open', 'F-run'), 1),
  row(ref('phase', 'in_progress', 'P'), 1, { hasChildren: true }),
  row(ref('task', 'open', 'in-p'), 2, { hasChildren: true }),
  row(ref('finding', 'open', 'F-task'), 3),
  row(ref('finding', 'done', 'F-closed'), 1),
  row(ref('task', 'open', 'loose-late'), 1),
]
const findingBoard = { rows: findingRows }
const labelled = (groups) => groups.map((g) => [g.head?.item.title ?? g.label, g.rows.map((r) => r.row.item.title)])
check('Open: Tasks, the phase, then Findings', labelled(plan(findingBoard, 'open')), [
  ['Tasks', ['loose-late']], ['P', ['in-p', 'F-task']], ['Findings', ['F-run']],
])
check('All: a closed finding on the run is still under Findings', labelled(plan(findingBoard, 'all')), [
  ['Tasks', ['shipped', 'loose-late']], ['P', ['in-p', 'F-task']], ['Findings', ['F-run', 'F-closed']],
])
check('no findings on the run, no Findings group', labelled(plan(empty, 'all')).map((g) => g[0]), ['Tasks', 'Empty'])
check('the X of Y leaves findings out: 1 of 3', [tally(findingRows).done, tally(findingRows).total], [1, 3])
check('header: several open', findingsOpen(3), '3 findings open.')
check('header: one open', findingsOpen(1), '1 finding open.')
check('header: none, nothing printed', [findingsOpen(0), findingsOpen(undefined)], ['', ''])

console.log('\n── the rollup says what it leaves out (mcp-fit/5) ──────────────────────────')
check('not counted: waits and a finding', notCounted({ findingsOpen: 1, notCounted: { waits: 17, findings: 1 } }), 'Not counted: 17 open waits, 1 open finding.')
check('not counted: one wait only', notCounted({ findingsOpen: 0, notCounted: { waits: 1, findings: 0 } }), 'Not counted: 1 open wait.')
check('not counted: findings only', notCounted({ findingsOpen: 3, notCounted: { waits: 0, findings: 3 } }), 'Not counted: 3 open findings.')
check('not counted: nothing left out, nothing printed', notCounted({ findingsOpen: 0, notCounted: { waits: 0, findings: 0 } }), '')
check('not counted: an older server falls back to findings', notCounted({ findingsOpen: 2 }), '2 findings open.')
check('the compact tooltip names what it leaves out', countTitle({ done: 3, total: 6, cancelled: 0 }, { waits: 2, findings: 1 }), '3 of 6 done · not counted: 2 open waits, 1 open finding')
check('the compact tooltip without anything left out', countTitle({ done: 3, total: 6, cancelled: 0 }, { waits: 0, findings: 0 }), '3 of 6 done')

console.log('\n── the run page opens on Open, and its links keep an explicit filter ───────')
check('no filter in the URL is Open', asFilter(undefined), 'open')
check('an unknown filter is Open', asFilter('bogus'), 'open')
check('filter=all is All', asFilter('all'), 'all')
check('the default filter', DEFAULT_FILTER, 'open')
check('Open is the first filter in the nav', FILTERS[0], ['open', 'Open'])
check('query for the default leaves the filter out', planQuery('open', 'overview'), '')
check('query keeps an explicit All', planQuery('all', 'overview'), '?filter=all')
check('query keeps All, a tab and shown cancelled', planQuery('all', 'evidence', true), '?filter=all&tab=evidence&cancelled=show')
check('All survives a round trip through its own link', asFilter(new URLSearchParams(planQuery('all', 'overview')).get('filter') ?? undefined), 'all')

console.log('\n── the run sub line names what it leaves out ───────────────────────────────')
check('progress(), the sample board', progress(t), '2 of 6 done, 1 cancelled, 1 moved or superseded, 1 without independent proof, 2 blocked, 1 waiting on other tasks.')
const backlogRows = [
  row(ref('run', 'in_progress'), 0),
  ...[1, 2, 3].map(() => row(ref('followup', 'done'), 1, { verification: proven })),
  ...[1, 2, 3].map(() => row(ref('followup', 'open'), 1)),
  ...Array.from({ length: 13 }, () => row(ref('followup', 'cancelled'), 1)),
]
check('progress(), backlog: 3 done, 3 open, 13 cancelled', progress(tally(backlogRows)), '3 of 6 done, 13 cancelled.')
check('tally().cancelled', tally(backlogRows).cancelled, 13)
const rollup = { total: 19, done: 3, inProgress: 0, review: 0, blocked: 0, open: 3, cancelled: 13, superseded: 0 }
check('a rollup counted as tally() counts', counted(rollup), { done: 3, total: 6, cancelled: 13 })
check('the compact count tooltip', countTitle(counted(rollup)), '3 of 6 done, 13 cancelled')
check('the backlog toggle count, from its plan', cancelledLines({ rows: backlogRows }), 13)
const kids = [{ item: ref('task', 'open') }, { item: ref('task', 'cancelled') }, { item: ref('task', 'done') }]
check('child list, cancelled hidden', withoutCancelled(kids, false).shown.length, 2)
check('child list, cancelled shown', withoutCancelled(kids, true).shown.length, 3)
check('child list, count either way', [withoutCancelled(kids, false).count, withoutCancelled(kids, true).count], [1, 1])

console.log('\n── copy puts the full path on the clipboard ────────────────────────────────')
const shared = { id: 'S', ref: 'shared-server', qualifiedRef: 'shared-server', kind: 'followup', title: 't', status: 'open', fullRef: 'workman/backlog/shared-server' }
check('copyValue() is fullRef, not qualifiedRef', copyValue(shared), 'workman/backlog/shared-server')
const pj = { id: 'PJ', ref: 'workman', qualifiedRef: 'workman', kind: 'project', title: 'Workman', status: 'open', fullRef: 'workman' }
const bl = { id: 'BL', ref: 'backlog', qualifiedRef: 'backlog', kind: 'run', title: 'Backlog', status: 'open', fullRef: 'workman/backlog' }
const ph = { id: 'PH', ref: '1', qualifiedRef: 'backlog/1', kind: 'phase', title: 'P', status: 'open', fullRef: 'workman/backlog/1' }
const crumbs = (item, path) => pathCrumbs(item, path).map((c) => [c.text, c.item?.id ?? null])
check('item crumbs: the full path, each segment linked', crumbs(shared, [pj, bl, ph]), [['workman', 'PJ'], ['backlog', 'BL'], ['shared-server', null]])
check('run crumbs', crumbs(bl, [pj]), [['workman', 'PJ'], ['backlog', null]])
check('project crumbs', crumbs(pj, []), [['workman', null]])
check('a project and run of one name link in order', crumbs({ ...shared, fullRef: 'x/x/shared-server' }, [{ ...pj, ref: 'x' }, { ...bl, ref: 'x' }]), [['x', 'PJ'], ['x', 'BL'], ['shared-server', null]])

console.log('\n── itemHref() / routeReads(): every link has a page ─────────────────────────')
const run = { id: 'R', kind: 'run' }
check('a run', itemHref(run, null), '/runs/R')
check('a task inside a run', itemHref({ id: 'T', kind: 'task' }, run), '/runs/R/T')
check('a task with no run known', itemHref({ id: 'T', kind: 'task' }, null), '/items/T')
check('a project, even with a run given', itemHref({ id: 'P', kind: 'project' }, run), '/items/P')
check('the run passed as its own run', itemHref(run, run), '/runs/R')
const onBoard = (id) => id === 'T'
check('run page: its own item', boardHref('R', onBoard, { id: 'T', kind: 'task' }), '/runs/R/T')
check('run page: the run itself', boardHref('R', onBoard, run), '/runs/R')
check('run page: a blocker in another run', boardHref('R', onBoard, { id: 'X', kind: 'task' }), '/items/X')
check('run page: another run', boardHref('R', onBoard, { id: 'S', kind: 'run' }), '/runs/S')
check('the Run link: the run with filter, tab and cancelled kept', runPageHref('R', 'all', 'evidence', true), '/runs/R?filter=all&tab=evidence&cancelled=show')
check('the Run link on defaults is the bare run', runPageHref('R', 'open', 'overview'), '/runs/R')
check('the Run link has a page behind it', routeReads(runPageHref('R', 'attention', 'notes')), ['/api/v1/runs/R/board', '/api/v1/items/R'])
check('toggle: the selected row leads back to the run', rowToggleHref('R', 'T', onBoard, { id: 'T', kind: 'task' }), '/runs/R')
check('toggle: another row selects itself', rowToggleHref('R', 'U', onBoard, { id: 'T', kind: 'task' }), '/runs/R/T')
check('toggle: nothing selected, a row selects itself', rowToggleHref('R', undefined, onBoard, { id: 'T', kind: 'task' }), '/runs/R/T')
check('toggle: a row off the board still leaves', rowToggleHref('R', 'T', onBoard, { id: 'X', kind: 'task' }), '/items/X')
check('reads for /', routeReads('/'), ['/api/v1/overview'])
check('reads for /runs/R/T', routeReads('/runs/R/T?tab=evidence'), ['/api/v1/runs/R/board', '/api/v1/items/T'])
check('reads for /items/P', routeReads('/items/P'), ['/api/v1/items/P'])
check('reads for a backlog', routeReads('/projects/P/backlog'), ['/api/v1/backlog?project=P'])
check('reads for /sessions', routeReads('/sessions'), ['/api/v1/sessions'])
check('an unknown path has no page', routeReads('/runs'), [])

console.log('\n── the run split: docked or a sheet, by the measured width ─────────────────')
const fits = LIST_MIN + HANDLE + PANEL_MIN
check('docking width is list + handle + panel minimums', fits, 769)
check('docks at exactly the docking width', docks(fits), true)
check('a sheet one pixel below it', docks(fits - 1), false)
check('a phone-width run area is a sheet', docks(390), false)
check('a wide run area docks', docks(1600), true)

console.log('\n── the run split: a dragged width is clamped ───────────────────────────────')
check('below the panel minimum', clampWidth(100, 1600), PANEL_MIN)
check('past the list minimum', clampWidth(5000, 1600), 1600 - HANDLE - LIST_MIN)
check('inside both floors, rounded', clampWidth(500.4, 1600), 500)
check('at the docking width the panel has its minimum only', clampWidth(600, fits), PANEL_MIN)
check('default share before any drag', panelWidth(undefined, 1600), Math.round((1600 - HANDLE) * PANEL_SHARE))
check('a remembered width wider than the room yields', panelWidth(1400, 1000), 1000 - HANDLE - LIST_MIN)

console.log('\n── the run split: the remembered width ─────────────────────────────────────')
const memory = (value) => {
  const map = new Map(value === undefined ? [] : [[WIDTH_KEY, value]])
  return { getItem: (k) => map.get(k) ?? null, setItem: (k, v) => map.set(k, v), removeItem: (k) => map.delete(k), map }
}
const throwing = { getItem: () => { throw new Error('blocked') }, setItem: () => { throw new Error('blocked') }, removeItem: () => { throw new Error('blocked') } }
check('a stored width is read', rememberedWidth(() => memory('512')), 512)
check('nothing stored is no preference', rememberedWidth(() => memory(undefined)), undefined)
check('garbage stored is no preference', rememberedWidth(() => memory('wide')), undefined)
check('getItem throwing falls back', rememberedWidth(() => throwing), undefined)
check('localStorage itself throwing falls back', rememberedWidth(() => { throw new Error('SecurityError') }), undefined)
check('the fallback is the default share', panelWidth(rememberedWidth(() => throwing), 1600), panelWidth(undefined, 1600))
const kept = memory(undefined)
rememberWidth(487.6, () => kept)
check('a width is stored rounded', kept.map.get(WIDTH_KEY), '488')
rememberWidth(undefined, () => kept)
check('a reset forgets it', kept.map.has(WIDTH_KEY), false)
let threw = false
try { rememberWidth(400, () => throwing) } catch { threw = true }
check('storing into throwing storage does not throw', threw, false)

console.log('\n── the consent page: loading, client shown, approve, deny, error ────────────')
const search = '?response_type=code&client_id=c1&redirect_uri=http%3A%2F%2F127.0.0.1%3A7777%2Fcallback&scope=openid+mcp+offline_access&state=s&resource=r1&resource=r2'
const info = { clientName: 'Claude Code', clientHost: null, redirectHost: '127.0.0.1', loopbackOnly: true }
const loading = { k: 'loading' }
const shown = consentStep(loading, { t: 'loaded', info })
const pick = (v) => ({ client: v.client, canAnswer: v.canAnswer, approve: v.approveLabel, deny: v.denyLabel, error: v.error })
check('loading: no client, no answer yet', pick(consentView(loading)), { client: null, canAnswer: false, approve: 'Approve', deny: 'Deny', error: null })
check('client shown: name, may answer', pick(consentView(shown)), { client: 'Claude Code', canAnswer: true, approve: 'Approve', deny: 'Deny', error: null })
check('client shown: where the answer goes', [consentView(shown).destination, consentView(shown).declaredBy, consentView(shown).loopbackOnly], ['127.0.0.1', null, true])
check('an unregistered callback names no host', consentView(consentStep(loading, { t: 'loaded', info: { ...info, redirectHost: null } })).destination, null)
const approving = consentStep(shown, { t: 'answer', answer: 'granted' })
check('approve: one answer, labelled in flight', pick(consentView(approving)), { client: 'Claude Code', canAnswer: false, approve: 'Approving…', deny: 'Deny', error: null })
check('approve: a second press changes nothing', consentStep(approving, { t: 'answer', answer: 'denied' }), approving)
check('approve: posts every parameter back, then consent=granted', consentForm(search, 'granted'), [
  ['response_type', 'code'], ['client_id', 'c1'], ['redirect_uri', 'http://127.0.0.1:7777/callback'], ['scope', 'openid mcp offline_access'],
  ['state', 's'], ['resource', 'r1'], ['resource', 'r2'], ['consent', 'granted'],
])
const denying = consentStep(shown, { t: 'answer', answer: 'denied' })
check('deny: labelled in flight', pick(consentView(denying)), { client: 'Claude Code', canAnswer: false, approve: 'Approve', deny: 'Denying…', error: null })
check('deny: posts consent=denied', consentForm(search, 'denied').at(-1), ['consent', 'denied'])
check('an answer before the client is shown is ignored', consentStep(loading, { t: 'answer', answer: 'granted' }), loading)
check('error: 404 names the cause', consentView(consentStep(loading, { t: 'failed', status: 404 })).error, 'No client by that id is registered here. Start the connection again from your MCP client.')
check('error: no answer at all', consentView(consentStep(loading, { t: 'failed', status: 0 })).error, 'Workman did not answer. Check that it is running, then reload this page.')
check('error: cannot answer', consentView(consentStep(loading, { t: 'failed', status: 500 })).canAnswer, false)
check('a late failure does not replace a shown client', consentStep(shown, { t: 'failed', status: 500 }), shown)
check('a stale consent field is never forwarded twice', hiddenFields('?client_id=c1&consent=granted'), [['client_id', 'c1']])
check('what it gets: openid is not a line', scopeLines(search).map((l) => l.scope), ['mcp', 'offline_access'])
check('what it gets: mcp is controller access', scopeLines(search)[0].label, 'Full access to your Workman as controller')

console.log('\n── the consent page: the workspace it acts in, and the switch ───────────────')
const tenants = [
  { id: 't-a', slug: 'alpha', role: 'member', current: true },
  { id: 't-b', slug: 'beta', role: 'admin', current: false },
]
const inA = consentStep(loading, { t: 'loaded', info, tenants })
const where = (v) => ({ tenant: v.tenant?.slug ?? null, others: v.others.map((t) => t.slug), switching: v.switchingTo, canAnswer: v.canAnswer })
check('the session\'s tenant is named, the other offered', where(consentView(inA)), { tenant: 'alpha', others: ['beta'], switching: null, canAnswer: true })
check('one tenant: nothing to switch to', where(consentView(consentStep(loading, { t: 'loaded', info, tenants: [tenants[0]] }))), { tenant: 'alpha', others: [], switching: null, canAnswer: true })
check('no tenants answered: none named', consentView(shown).tenant, null)
const moving = consentStep(inA, { t: 'switch', to: 't-b' })
check('switching: named, and no answer meanwhile', where(consentView(moving)), { tenant: 'alpha', others: ['beta'], switching: 'beta', canAnswer: false })
check('switching: an answer meanwhile changes nothing', consentStep(moving, { t: 'answer', answer: 'granted' }), moving)
check('a switch to the current tenant changes nothing', consentStep(inA, { t: 'switch', to: 't-a' }), inA)
check('a switch to a tenant not offered changes nothing', consentStep(inA, { t: 'switch', to: 't-elsewhere' }), inA)
check('a switch during an answer changes nothing', consentStep(consentStep(inA, { t: 'answer', answer: 'granted' }), { t: 'switch', to: 't-b' }).k, 'answering')
check('a refused switch shows the server\'s words', consentView(consentStep(moving, { t: 'switch-failed', message: 'nope' })).error, 'nope')
check('approve: the tenant shown goes with the answer', consentForm(search, 'granted', 't-a').slice(-2), [['workman_tenant', 't-a'], ['consent', 'granted']])
check('a stale tenant field is never forwarded twice', hiddenFields('?client_id=c1&workman_tenant=t-a'), [['client_id', 'c1']])

console.log('\n── the consent page: the client\'s icon, or its initials ────────────────────')
check('the icon is asked of this origin, for this client', appIconHref('?client_id=https%3A%2F%2Fclaude.ai%2Foauth%2Fm&x=1'), '/connect/app-icon?client_id=https%3A%2F%2Fclaude.ai%2Foauth%2Fm')
check('no client id, no icon request', appIconHref('?scope=mcp'), null)
check('an icon that loads is shown', iconStep('loading', 'load'), 'image')
check('no icon (404 or broken): the initials', iconStep('loading', 'error'), 'initials')
check('a late load does not replace the initials', iconStep('initials', 'load'), 'initials')
check('initials: two words', initials('Claude Code'), 'CC')
check('initials: one word', initials('cursor'), 'CU')
check('initials: three words take the first two', initials('  my mcp   client '), 'MM')
check('initials: never empty', initials('   '), '?')
check('initials: a surrogate pair stays whole', initials('🦀 rust'), '🦀R')
check('an unknown scope is shown by name', scopeLines('?scope=mystery').map((l) => [l.scope, l.label]), [['mystery', 'mystery']])
check('the /api scopes in plain words', scopeLines('?scope=workman.read%20workman.sessions%20offline_access').map((l) => [l.scope, l.label]), [
  ['workman.read', 'Read your board and its live updates'],
  ['workman.sessions', 'Start agent sessions on your behalf'],
  ['offline_access', 'Stay connected'],
])
check('a lapsed session goes back through sign-in', signInHref('?client_id=c1&state=s'), '/connect/signin?returnUrl=%2Fconnect%2Fauthorize%3Fclient_id%3Dc1%26state%3Ds')

console.log('\n── the sign-in page: where it may continue to ───────────────────────────────')
check('authorize with a query', returnTarget('/connect/authorize?client_id=x'), '/connect/authorize?client_id=x')
check('bare authorize', returnTarget('/connect/authorize'), '/connect/authorize')
check('another origin', returnTarget('https://evil.example/connect/authorize?x'), null)
check('protocol-relative', returnTarget('//evil.example/connect/authorize'), null)
check('backslash trick', returnTarget('/\evil.example/connect/authorize'), null)
check('a lookalike path', returnTarget('/connect/authorizeX'), null)
check('a dashboard path', returnTarget('/api/v1/overview'), null)
check('none at all', returnTarget(null), null)
check('an invalid target never shows the form', signInStart('?returnUrl=https%3A%2F%2Fevil.example'), { k: 'invalid' })
const checking = signInStart('?returnUrl=%2Fconnect%2Fauthorize%3Fclient_id%3Dx')
check('a valid target checks for a session first', checking, { k: 'checking', target: '/connect/authorize?client_id=x' })
check('a session already there continues at once', signInStep(checking, { t: 'session', present: true }), { k: 'continuing', target: '/connect/authorize?client_id=x' })
const form = signInStep(checking, { t: 'session', present: false })
check('no session shows the form', form.k, 'form')
check('signing in continues', signInStep(form, { t: 'signed-in' }), { k: 'continuing', target: '/connect/authorize?client_id=x' })
check('the connect pages', ['/connect/signin', '/connect/consent', '/connect/authorize', '/'].map(isConnectPath), [true, true, false, false])

console.log('\n── sessions: who offers Release, and what the token says ────────────────────')
const tomb = 'mw-workflow~released~0192f1c2a3b44c5d8e9f00112233aabb'
check('a live name is not released', isReleased('mw-workflow'), false)
check('a tombstone is released', isReleased(tomb), true)
check('a tombstone shows the name it had', formerName(tomb), 'mw-workflow')
check('a live name offers Release', releasable({ session: { name: 'mw-workflow' } }), true)
check('a released row offers nothing', releasable({ session: { name: tomb } }), false)
check('every token state reads', ['none', 'live', 'revoked', 'expired'].map(tokenLabel), ['named by header, no token', 'token live', 'token revoked', 'token expired'])

console.log('\n── list keys: which keys move, when they stand down, where they land ───────')
const k = (over) => ({ key: 'ArrowDown', ctrlKey: false, metaKey: false, altKey: false, shiftKey: false, ...over })
check('ArrowDown is next, ArrowUp prev', [listMove(k({}), false, false), listMove(k({ key: 'ArrowUp' }), false, false)], ['next', 'prev'])
check('Home is first, End last', [listMove(k({ key: 'Home' }), false, false), listMove(k({ key: 'End' }), false, false)], ['first', 'last'])
check('other keys are not ours', [listMove(k({ key: 'j' }), false, false), listMove(k({ key: 'Enter' }), false, false)], [null, null])
check('focus in a text field: the key is typed', listMove(k({}), true, false), null)
check('the palette or a modal open: nothing moves', listMove(k({}), false, true), null)
check('any modifier held: nothing moves', ['ctrlKey', 'metaKey', 'altKey', 'shiftKey'].map((m) => listMove(k({ [m]: true }), false, false)), [null, null, null, null])
check('a key a handler already took is left alone', listMove(k({ defaultPrevented: true }), false, false), null)
check('Escape clears a docked selection', isClearKey(k({ key: 'Escape' }), false, false), true)
check('Escape in a text field belongs to the field', isClearKey(k({ key: 'Escape' }), true, false), false)
check('Escape with the palette, key help or menu open: theirs', isClearKey(k({ key: 'Escape' }), false, true), false)
check('Escape a handler already took is left alone', isClearKey(k({ key: 'Escape', defaultPrevented: true }), false, false), false)
check('Escape with a modifier, or another key: nothing', [isClearKey(k({ key: 'Escape', shiftKey: true }), false, false), isClearKey(k({}), false, false)], [false, false])
check('typing: input, textarea, select', ['INPUT', 'TEXTAREA', 'SELECT'].map((tagName) => typingIn({ tagName })), [true, true, true])
check('typing: contenteditable', typingIn({ tagName: 'DIV', isContentEditable: true }), true)
check('not typing: a link, the body, no target', [typingIn({ tagName: 'A' }), typingIn({ tagName: 'BODY' }), typingIn(null)], [false, false, false])
const abc = ['a', 'b', 'c']
check('next and prev', [step(abc, 'b', 'next'), step(abc, 'b', 'prev')], ['c', 'a'])
check('first and last', [step(abc, 'b', 'first'), step(abc, 'b', 'last')], ['a', 'c'])
check('the ends hold: Down on the last, Up on the first', [step(abc, 'c', 'next'), step(abc, 'a', 'prev')], ['c', 'a'])
check('no selection: Down takes the first, Up the last', [step(abc, undefined, 'next'), step(abc, undefined, 'prev')], ['a', 'c'])
check('a selection not in the list counts as none', step(abc, 'z', 'next'), 'a')
check('an empty list: nowhere to go', [step([], undefined, 'next'), step([], 'a', 'first')], [undefined, undefined])
check('the run page walks heads and rows as drawn (All)', planOrder(plan(board, 'all')).map((r) => r.item.title), [
  'loose', 'P1', 'task', 'task', 'task', 'P2', 'task', 'subtask', 'task',
])
check('the run page walks the Open filter only', planOrder(plan(board, 'open')).map((r) => r.item.id), ['id-2', 'id-7', 'id-8', 'id-9', 'id-10'])
console.log('\n── Alt+Up/Down: run to run in the sidebar order ────────────────────────────')
check('Alt+ArrowDown is next, Alt+ArrowUp prev', [runMove(k({ altKey: true }), false, false), runMove(k({ key: 'ArrowUp', altKey: true }), false, false)], ['next', 'prev'])
check('Alt+ArrowLeft/Right stay the browser\'s', [runMove(k({ key: 'ArrowLeft', altKey: true }), false, false), runMove(k({ key: 'ArrowRight', altKey: true }), false, false)], [null, null])
check('plain arrows are the list\'s, not the runs\'', runMove(k({}), false, false), null)
check('Alt with another modifier is left alone', ['ctrlKey', 'metaKey', 'shiftKey'].map((m) => runMove(k({ altKey: true, [m]: true }), false, false)), [null, null, null])
check('Alt+Down in a field (a select opens) or a modal: not ours', [runMove(k({ altKey: true }), true, false), runMove(k({ altKey: true }), false, true)], [null, null])
const runRollup = (open) => ({ total: 2, open, inProgress: 0, review: 0, blocked: 0 })
const sideRun = (id, status = 'in_progress', open = 1) => ({ item: { id, status }, rollup: runRollup(open) })
const sideProject = (id, at, runs, archivedAt = null) => ({ item: { id, ref: id, title: id, kind: 'project' }, lastActivityAt: at, archivedAt, runs })
const sideAsOf = '2026-11-06T00:00:00Z'
const side = [
  sideProject('older', '2026-11-01T00:00:00Z', [sideRun('o1'), sideRun('o2', 'done'), sideRun('o3', 'in_progress', 0)]),
  sideProject('newer', '2026-11-05T00:00:00Z', [sideRun('n1'), sideRun('n2')]),
  sideProject('quiet', '2026-01-01T00:00:00Z', []),
  sideProject('old', '2026-01-01T00:00:00Z', [sideRun('a1')], '2026-02-01T00:00:00Z'),
]
const sideGroups = sideProjects(side, sideAsOf, '')
check('groups as the sidebar draws them', Object.values(sideGroups).map((g) => g.map((p) => p.item.id)), [['newer', 'older'], ['quiet'], ['old']])
check('a project lists its open runs only (done and finished out)', openRuns(side[0]).map((r) => r.item.id), ['o1'])
check('order across projects, archived collapsed', sideRuns(sideGroups, false).map((r) => r.item.id), ['n1', 'n2', 'o1'])
check('archived runs count once their group is shown', sideRuns(sideGroups, true).map((r) => r.item.id), ['n1', 'n2', 'o1', 'a1'])
check('the search box narrows the order', sideRuns(sideProjects(side, sideAsOf, 'older'), false).map((r) => r.item.id), ['o1'])
const order = sideRuns(sideGroups, false)
const id = (r) => r?.item.id
check('from a run: the next and the previous', [id(step(order, order[1], 'next')), id(step(order, order[1], 'prev'))], ['o1', 'n1'])
check('the ends hold: no wrap past the last or the first', [id(step(order, order[2], 'next')), id(step(order, order[0], 'prev'))], ['o1', 'n1'])
check('off a run page: Down the first run, Up the last', [id(step(order, undefined, 'next')), id(step(order, undefined, 'prev'))], ['n1', 'o1'])
check('the run a path is on', [runOnPath('/runs/r1'), runOnPath('/runs/r1/i2'), runOnPath('/projects/p'), runOnPath('/')], ['r1', 'r1', undefined, undefined])
console.log('\n── list keys on Backlog, Project, Activity: each page\'s row order ─────────')
const ev = (seq, at, item = { id: `i${seq}` }) => ({ seq, at, item, run: null, session: null, actor: 'a', role: 'worker', kind: 'note', summary: null })
const journal = [ev(1, '2026-11-04T12:00:00Z'), ev(2, '2026-11-04T13:00:00Z', null), ev(3, '2026-11-05T12:00:00Z'), ev(4, '2026-11-05T13:00:00Z')]
check('activity: newest day first, newest event first', activityDays(journal).map((d) => d.events.map((e) => e.seq)), [[4, 3], [2, 1]])
check('activity: only the events that link an item are rows', activityOrder(activityDays(journal)), ['ev:4', 'ev:3', 'ev:1'])
check('activity: nothing yet, no rows', activityOrder(activityDays([])), [])
const backlogPage = { groups: [
  { origin: { id: 'r1' }, items: [{ id: 'a' }, { id: 'b' }] },
  { origin: null, items: [{ id: 'c' }] },
] }
check('backlog: each origin link, then its items', backlogOrder(backlogPage, []), ['from:r1', 'item:a', 'item:b', 'item:c'])
check('backlog: the cancelled ones last, when shown', backlogOrder(backlogPage, [{ id: 'x' }]).slice(-2), ['item:c', 'item:x'])
check('backlog: empty', backlogOrder({ groups: [] }, []), [])
const proj = { runs: [sideRun('p1', 'done'), sideRun('p2'), sideRun('p3', 'in_progress', 0), sideRun('p4')] }
check('project: the panel\'s open and closed split', Object.values(projectRuns(proj)).map((rs) => rs.map((r) => r.item.id)), [['p2', 'p4'], ['p1', 'p3']])
check('project: open runs first, then the closed', projectOrder(proj), ['run:p2', 'run:p4', 'run:p1', 'run:p3'])
console.log('\n── keyboard help: ? opens it, one table for the dialog and doc 13 ──────────')
check('? opens the help', isHelpKey(k({ key: '?', shiftKey: true }), false, false), true)
check('? in a field is typed', isHelpKey(k({ key: '?', shiftKey: true }), true, false), false)
check('? with the palette or the help open: nothing', isHelpKey(k({ key: '?' }), false, true), false)
check('Ctrl+? and Alt+? are left alone', [isHelpKey(k({ key: '?', ctrlKey: true }), false, false), isHelpKey(k({ key: '?', altKey: true }), false, false)], [false, false])
check('/ is still the palette\'s, not the help\'s', isHelpKey(k({ key: '/' }), false, false), false)
const doc13 = readFileSync(new URL('../../../docs/13-dashboard.md', import.meta.url), 'utf8').replace(/\r\n/g, '\n')
check('doc 13\'s Keyboard table is keysTable() verbatim', doc13.includes(`\n${keysTable()}\n`), true)
check('the table names every key the code binds', ['Ctrl+P', '↓ / ↑', 'Home / End', 'Enter', 'Alt+↓', 'Esc', '?'].every((key) => KEYS.some((r) => r.keys.includes(key))), true)
check('the palette finds Keyboard shortcuts', matchCommands([...commands([]), KEYS_COMMAND], 'keyboard').map((c) => c.label), ['Keyboard shortcuts'])
check('… by "shortcuts" and by "help" too', [matchCommands([KEYS_COMMAND], 'shortcuts').length, matchCommands([KEYS_COMMAND], 'help').length], [1, 1])
check('it is an action, not a page', [KEYS_COMMAND.action, entryHref({ kind: 'command', command: KEYS_COMMAND })], ['keys', null])
console.log('\n── the command palette: what opens it, what matches, what Enter opens ───────')
const key = (over) => ({ key: 'p', ctrlKey: false, metaKey: false, altKey: false, shiftKey: false, ...over })
check('Ctrl+P opens', isPaletteChord(key({ ctrlKey: true })), true)
check('Cmd+P opens', isPaletteChord(key({ metaKey: true })), true)
check('Ctrl+Shift+P is left alone', isPaletteChord(key({ ctrlKey: true, shiftKey: true })), false)
check('a bare p is typing', isPaletteChord(key({})), false)
check('caps lock still opens', isPaletteChord(key({ key: 'P', ctrlKey: true })), true)
check('/ outside a field opens', isSlash(key({ key: '/' }), false), true)
check('/ in a field is typed', isSlash(key({ key: '/' }), true), false)
check('the hint on a Mac', chordLabel('Mozilla/5.0 (Macintosh; Intel Mac OS X 14_5)'), '⌘P')
check('the hint elsewhere', chordLabel('Mozilla/5.0 (Windows NT 10.0; Win64; x64)'), 'Ctrl P')

const projects = [
  { item: { id: 'p1', ref: 'workman', title: 'Workman — the tracker', kind: 'project' } },
  { item: { id: 'p2', ref: 'aw', title: 'Autowork', kind: 'project' } },
]
const all = commands(projects)
const labels = (cs) => cs.map((c) => c.label)
check('every command, in order', labels(all), [
  'Go to Overview', 'Go to Needs you', 'Go to Activity', 'Go to Sessions',
  'Open project Workman', 'Open Workman backlog', 'Open project Autowork', 'Open Autowork backlog',
  'Go to Agenda',
  'Toggle theme',
])
check('a project and its backlog link through nav', all.slice(4, 6).map((c) => c.href), ['/projects/p1', '/projects/p1/backlog'])
check('empty query keeps them all', matchCommands(all, '  ').length, all.length)
check('a page by name', labels(matchCommands(all, 'activity')), ['Go to Activity'])
check('a label that starts with the query leads', labels(matchCommands(all, 'open project')), ['Open project Workman', 'Open project Autowork'])
check('every word must appear', labels(matchCommands(all, 'workman backlog')), ['Open Workman backlog'])
check('a project by its ref', labels(matchCommands(all, 'AW')), ['Open project Autowork', 'Open Autowork backlog'])
check('the theme by a keyword', labels(matchCommands(all, 'dark')), ['Toggle theme'])
check('a ref matches no command', labels(matchCommands(all, 'm/12')), [])

const hit = (id, match, run) => ({ item: { id, kind: 'task', ref: id, fullRef: id }, run, project: null, match, snippet: null })
const some = matchCommands(all, 'sessions')
const textOnly = arrange(some, [hit('t1', 'text', { id: 'r1' })])
check('commands lead without an exact ref', [textOnly.itemsFirst, textOnly.entries.map((e) => e.kind)], [false, ['command', 'item']])
const exact = arrange(some, [hit('t2', 'ref', { id: 'r1' }), hit('t3', 'prefix', null)])
check('an exact ref puts items first', [exact.itemsFirst, exact.entries.map((e) => e.kind)], [true, ['item', 'item', 'command']])
check('Enter on an item in a run opens its board', entryHref(exact.entries[0]), '/runs/r1/t2')
check('Enter on an item outside a run opens its page', entryHref(exact.entries[1]), '/items/t3')
check('Enter on a page command', entryHref(exact.entries[2]), '/sessions')
check('the theme navigates nowhere', entryHref({ kind: 'command', command: all.at(-1) }), null)

console.log('\n── admin: the rules the pages hint with, the switcher, the palette ──────────')
check('a password of 11 is short', passwordProblem('a'.repeat(11)), 'A password needs at least 12 characters.')
check('a password of 12 is enough', passwordProblem('a'.repeat(12)), null)
check('a blank name is refused', nameProblem('   ') !== null, true)
check('a name is trimmed before it is judged', nameProblem('  ada  '), null)
check('a control character is refused', nameProblem('ada\u0007') !== null, true)
check('slugs like default pass', ['default', 'team-two', 'a1'].map(slugProblem), [null, null, null])
check('slugs unlike them fail', ['Team', 'team--two', '-team', 'team-', 'tea m', ''].map((s) => slugProblem(s) !== null), [true, true, true, true, true, true])
check('a typed slug is lowered and hyphenated', slugFrom('  Team Two '), 'team-two')
check('roles read', ['admin', 'member', 'system-admin'].map(roleLabel), ['Admin', 'Member', 'System admin'])
check('one workspace shows no switcher', showSwitcher([{ id: 'a' }]), false)
check('two workspaces show it', showSwitcher([{ id: 'a' }, { id: 'b' }]), true)
const crew = [{ userId: 'u1', role: 'admin' }, { userId: 'u2', role: 'member' }]
check('the only admin is locked', isLastAdmin(crew, 'u1'), true)
check('a member is not', isLastAdmin(crew, 'u2'), false)
check('one of two admins is not', isLastAdmin([...crew, { userId: 'u3', role: 'admin' }], 'u1'), false)
const t0 = Date.parse('2026-10-28T12:00:00Z')
check('fourteen days out', expiresIn('2026-11-11T12:00:00Z', t0), 'in 14 days')
check('a day out reads in hours', expiresIn('2026-10-29T12:00:00Z', t0), 'in 24 hours')
check('minutes out', expiresIn('2026-10-28T12:05:00Z', t0), 'in 5 minutes')
check('past is expired', expiresIn('2026-10-28T11:00:00Z', t0), 'expired')

console.log('\n── the invite page: its path, and every step ───────────────────────────────')
const tok = 'Gx3c1oZk5mJ1VtJm6Vv3lR0yq8Jt4vWfZrjSx5i0bEk'
check('an invite path names its token', joinToken(`/join/${tok}`), tok)
check('not an invite path', ['/join/', '/join/a/b', '/joins/x', '/'].map(joinToken), [null, null, null, null])
check('the invite page is a link page', [isLinkPath(`/join/${tok}`), isLinkPath('/admin')], [true, false])
check('a link page is no connect page', isConnectPath(`/join/${tok}`), false)
const view = { tenantId: 't', tenant: 'team-two', role: 'member', expiresAt: '2026-11-11T12:00:00Z', signedInAs: null, member: false }
const invited = joinStep({ k: 'loading' }, { t: 'loaded', invite: view })
check('a usable invite shows the create form', [invited.k, invited.mode], ['shown', 'create'])
check('an unusable one says so in the server words', joinStep({ k: 'loading' }, { t: 'failed', status: 404, error: 'gone' }), { k: 'invalid', message: 'gone' })
check('no answer at all says so', joinStep({ k: 'loading' }, { t: 'failed', status: 0, error: null }).message, 'Workman did not answer. Check that it is running, then reload this page.')
check('sign in instead', joinStep(invited, { t: 'mode', mode: 'sign-in' }).mode, 'sign-in')
const accepting = joinStep(invited, { t: 'accept' })
check('accept is one at a time', [accepting.k, joinStep(accepting, { t: 'accept' }).k], ['accepting', 'accepting'])
check('a taken name goes back to the form with the reason', joinStep(accepting, { t: 'refused', status: 409, error: 'taken' }), { ...invited, error: 'taken' })
check('a link used meanwhile ends the page', joinStep(accepting, { t: 'refused', status: 404, error: null }).k, 'invalid')
check('throttled says to wait', joinStep(accepting, { t: 'refused', status: 429, error: null }).error, 'Too many attempts. Wait a minute, then try again.')
check('accepted', joinStep(accepting, { t: 'accepted' }), { k: 'joined', tenant: 'team-two' })

const withAccount = (account) => labels(commands(projects, account))
const reachable = [{ id: 'a', slug: 'default', current: true }, { id: 'b', slug: 'team-two', current: false }]
check('a member gets no admin command', withAccount({ administers: false, systemAdmin: false, tenants: reachable.slice(0, 1) }), labels(all))
check('an admin of several gets Admin and each switch', withAccount({ administers: true, systemAdmin: false, tenants: reachable }), [
  'Go to Overview', 'Go to Needs you', 'Go to Activity', 'Go to Sessions', 'Go to Admin',
  'Open project Workman', 'Open Workman backlog', 'Open project Autowork', 'Open Autowork backlog',
  'Switch to workspace team-two', 'Go to Agenda', 'Toggle theme',
])
const sys = commands(projects, { administers: true, systemAdmin: true, tenants: reachable })
check('a system administrator also gets Users', labels(sys).slice(4, 6), ['Go to Admin', 'Go to Users'])
check('admin commands open their pages', sys.slice(4, 6).map((c) => c.href), ['/admin', '/admin/users'])
const switchTo = sys.find((c) => c.action === 'tenant')
check('a switch names its workspace and opens nothing', [switchTo.tenant, entryHref({ kind: 'command', command: switchTo })], ['b', null])
check('a switch by the word workspace', labels(matchCommands(sys, 'workspace team')), ['Switch to workspace team-two'])
check('reads for the admin pages', ['/admin', '/admin/users', '/admin/tenants/T'].map(routeReads), [
  ['/api/admin/tenants'], ['/api/admin/users'], ['/api/admin/tenants', '/api/admin/tenants/T/members', '/api/admin/tenants/T/invites'],
])

console.log('\n── passwords: the reset page and the account page ─────────────────────────')
check('a reset path names its token', resetToken(`/reset/${tok}`), tok)
check('a reset page is a link page, an invite path no reset', [isLinkPath(`/reset/${tok}`), resetToken(`/join/${tok}`)], [true, null])
const resetShown = resetStep({ k: 'loading' }, { t: 'loaded', reset: { name: 'ada', expiresAt: '2026-10-29T12:00:00Z' } })
check('a usable reset link shows the form', resetShown, { k: 'shown', reset: { name: 'ada', expiresAt: '2026-10-29T12:00:00Z' }, error: null })
check('an unusable one says so', resetStep({ k: 'loading' }, { t: 'failed', status: 404, error: 'used' }), { k: 'invalid', message: 'used' })
const saving = resetStep(resetShown, { t: 'save' })
check('saving is one at a time', [saving.k, resetStep(saving, { t: 'save' }).k], ['saving', 'saving'])
check('a weak password goes back with the reason', resetStep(saving, { t: 'refused', status: 400, error: 'short' }).error, 'short')
check('a link used meanwhile ends the page', resetStep(saving, { t: 'refused', status: 404, error: null }).k, 'invalid')
check('saved names whose password it set', resetStep(saving, { t: 'saved' }), { k: 'done', name: 'ada' })
check('a change that worked says the other sessions ended', passwordMessage({ k: 'ok' }).startsWith('Password changed. Your other sessions are signed out'), true)
check('a wrong current password says nothing changed', passwordMessage({ k: 'wrong' }), 'The current password is not right. Nothing changed.')
check('a refusal is the server words', passwordMessage({ k: 'refused', error: 'A password needs at least 12 characters.' }), 'A password needs at least 12 characters.')
check('reads for the account page', routeReads('/account'), ['/api/session/me'])

console.log('\n── sharing: the overview marker, the Members panel, its palette command ────')
const mark = (sharing, me) => {
  const m = shareMarker(sharing, me)
  return [m.k, m.label, m.detail]
}
check('0 members: open to the workspace', mark({ members: 0, you: false, names: [] }, 'ada'), [
  'open', 'Open to the workspace', 'No one has joined yet, so everyone in the workspace can see it.',
])
check('1, you: private', mark({ members: 1, you: true, names: ['ada'] }, 'ada'), ['private', 'Private', 'Only you.'])
check('1, not you: private to them', mark({ members: 1, you: false, names: ['ben'] }), ['private', 'Private to ben', 'Only ben.'])
check('2, you: shared with the 1 other', mark({ members: 2, you: true, names: ['ada', 'ben'] }, 'ada'), ['shared', 'Shared with 1', 'You and ben.'])
check('3, you: shared with 2 others, named', mark({ members: 3, you: true, names: ['ada', 'ben', 'cy'] }, 'ben'), [
  'shared', 'Shared with 2', 'You, ada and cy.',
])
check('3, not you: the whole count', mark({ members: 3, you: false, names: ['ada', 'ben', 'cy'] }), ['shared', 'Shared with 3', 'ada, ben and cy.'])
check('you, own name not known yet: names everyone', mark({ members: 2, you: true, names: ['ada', 'ben'] }), ['shared', 'Shared with 1', 'ada and ben.'])
check('a member line: who added, when', memberLine({ addedBy: 'ada', disabledAt: null }, '29 Oct'), 'Added by ada 29 Oct')
check('a member line: no adder, disabled', memberLine({ addedBy: null, disabledAt: '2026-10-29T00:00:00Z' }, '29 Oct'), 'Added 29 Oct · disabled')
check('the Members anchor', [MEMBERS_ANCHOR, membersHref('P')], ['members', '/projects/P#members'])
check('a project page names its project, its backlog does not', ['/projects/P', '/projects/P/', '/projects/P/backlog', '/'].map(projectOnPath), [
  'P', 'P', null, null,
])
const onPage = commands(projects, undefined, 'P')
const manage = onPage.find((c) => c.label === 'Manage members')
check('Manage members on a project page opens its panel', manage && [manage.href, entryHref({ kind: 'command', command: manage })], [
  '/projects/P#members', '/projects/P#members',
])
check('no Manage members off a project page', commands(projects).some((c) => c.label === 'Manage members'), false)
check('Manage members by the word share', labels(matchCommands(onPage, 'share')), ['Manage members'])

console.log('── connected apps: the account page rows ───────────────────────────────────')
const app = (over) => ({
  id: 'a1',
  clientId: 'c1',
  name: 'Claude Code',
  scopes: ['mcp', 'offline_access'],
  createdAt: '2026-10-27T12:00:00Z',
  lastUsedAt: '2026-10-30T11:55:00Z',
  sessions: 1,
  ...over,
})
const asOf = '2026-10-30T12:00:00Z'
check('sessions: 0, 1, 2', [0, 1, 2].map(sessionsLabel), ['0 agent sessions', '1 agent session', '2 agent sessions'])
check('a used app: scopes, connected, last used, sessions', appLine(app({}), asOf), 'mcp offline_access · connected 3d ago · last used 5m ago · 1 agent session')
check('never used', appLine(app({ lastUsedAt: null, sessions: 0 }), asOf), 'mcp offline_access · connected 3d ago · not used yet · 0 agent sessions')
check('no creation date', appLine(app({ createdAt: null }), asOf), 'mcp offline_access · last used 5m ago · 1 agent session')
check('revoke, no sessions', revokeWarning(app({ sessions: 0 })), 'Claude Code will need to sign in again.')
check('revoke, one session', revokeWarning(app({})), 'Claude Code will need to sign in again, and its agent session stops.')
check('revoke, three sessions', revokeWarning(app({ sessions: 3 })), 'Claude Code will need to sign in again, and its 3 agent sessions stop.')

console.log('── connected apps: one row per app, however many connections ─────────────────')
{
  // Every sign-in registers its own OAuth client: same name, different client ids.
  const a1 = app({ id: 's1', clientId: 'dyn-1', name: 'Supraman', scopes: ['mcp'], createdAt: '2026-10-20T12:00:00Z', lastUsedAt: '2026-10-29T12:00:00Z', sessions: 1 })
  const a2 = app({ id: 's2', clientId: 'dyn-2', name: ' supraman ', scopes: ['mcp', 'offline_access'], createdAt: '2026-10-28T12:00:00Z', lastUsedAt: '2026-10-30T11:00:00Z', sessions: 2 })
  const cc = app({ id: 'c1', clientId: 'dyn-3', name: 'Claude Code', lastUsedAt: '2026-10-30T11:55:00Z', sessions: 0 })
  const idle = app({ id: 'n1', clientId: 'dyn-4', name: 'Never used', lastUsedAt: null, sessions: 0 })
  const groups = groupApps([a1, idle, cc, a2])
  check('group: two connections of one name are one app, whatever their client ids', groups.map((g) => [g.name, g.connections.length]), [['Claude Code', 1], ['supraman', 2], ['Never used', 1]])
  const sup = groups[1]
  check('group: the latest use is the newest of its connections, not the first listed', sup.lastUsedAt, '2026-10-30T11:00:00Z')
  check('group: sessions add up', sup.sessions, 3)
  check('group: scopes are the union, in the order first seen', sup.scopes, ['mcp', 'offline_access'])
  check('group: connections latest used first; name and icon from the latest', [sup.connections.map((c) => c.id), sup.clientId], [['s2', 's1'], 'dyn-2'])
  check('group: ordered by last use, never-used last', groups.map((g) => g.key), ['claude code', 'supraman', 'never used'])
  check('group: no apps, no groups', groupApps([]), [])
  check('group line: count, latest use, sessions', groupLine(sup, asOf), '2 connections · last used 60m ago · 3 agent sessions')
  check('group line: one never-used connection', groupLine(groups[2], asOf), '1 connection · not used yet · 0 agent sessions')
  check('connection line: connected, last used, sessions', connectionLine(a1, asOf), 'connected 10d ago · last used 24h ago · 1 agent session')
  check('connection line: no creation date', connectionLine(app({ createdAt: null }), asOf), 'last used 5m ago · 1 agent session')
  const d = (iso) => iso.slice(0, 10)
  check('feed status: one exists', feedStatus({ exists: true, createdAt: '2026-11-02T09:00:00Z' }, d), 'You have a calendar URL, created 2026-11-02.')
  check('feed status: none yet', feedStatus({ exists: false, createdAt: null }, d), 'No calendar URL yet.')
}

console.log('── boards: one read per refresh, never one per run ─────────────────────────')
const withRuns = (count, archived = false) => ({
  projects: [
    { archivedAt: null, runs: Array.from({ length: count }, (_, n) => ({ item: { id: `r${n}` } })) },
    { archivedAt: archived ? '2026-10-01T00:00:00Z' : null, runs: [{ item: { id: 'old' } }] },
  ],
})
const heldAll = (count) => Object.fromEntries([...Array.from({ length: count }, (_, n) => `r${n}`), 'old'].map((id) => [id, {}]))
check('opening the store: one read of every run, 75 runs', boardsRead(withRuns(75), 'all', {}), 'all')
check('a frame naming two runs reads those two', boardsRead(withRuns(75), ['r3', 'r9'], heldAll(75)), ['r3', 'r9'])
check('a run with no board yet is read with them', boardsRead(withRuns(3), ['r1'], { r0: {}, r1: {}, old: {} }), ['r1', 'r2'])
check('a run of an archived project is not read', boardsRead(withRuns(2, true), [], { r0: {}, r1: {} }), null)
check('nothing named, everything held: no read', boardsRead(withRuns(3), [], heldAll(3)), null)
check('past the cap: one read of every run', boardsRead(withRuns(BOARDS_MAX + 1, true), [], {}), 'all')

console.log('── inbox: what the person sees, and the controller housekeeping ────────────')
const runA = { id: 'ra', ref: 'run-a', title: 'Run A' }
const runB = { id: 'rb', ref: 'run-b', title: 'Run B' }
const inboxRow = (kind, audience, over = {}) => ({
  key: `${kind}:${over.id ?? kind}`, kind, audience, run: runA, item: { id: over.id ?? kind, title: 't' },
  what: 'w', since: '2026-11-06T10:00:00Z', call: 'c', detail: null, actor: null, tree: null, target: null, count: 1, url: null,
  ...over,
})
const mixed = [
  inboxRow('question', 'human'),
  inboxRow('blocked', 'human'),
  inboxRow('done_unverified', 'controller', { id: 'u1' }),
  inboxRow('done_unverified', 'controller', { id: 'u2' }),
  inboxRow('done_unverified', 'controller', { id: 'u3', run: runB }),
  inboxRow('expired_claim', 'controller', { id: 'c1' }),
]
check('needs you: question and blocked only', needsYou(mixed).map((r) => r.kind), ['question', 'blocked'])
check('an unknown audience is shown to the person', needsYou([inboxRow('question', 'someone')]).length, 1)
check('housekeeping: every controller row', forController(mixed).length, 4)
check('badge count: human rows only', needsYouCount({ rows: mixed }), 2)
check('badge count before the inbox loads: unknown', needsYouCount(undefined), undefined)
check('groups: by kind and run, kinds in order', groupHousekeeping(mixed).map((g) => g.label), [
  '1 claim expired in Run A',
  '2 not verified in Run A',
  '1 not verified in Run B',
])
check('a group keeps its rows', groupHousekeeping(mixed)[1].rows.map((r) => r.item.id), ['u1', 'u2'])
check('a group key is stable across reads', groupHousekeeping(mixed)[1].key, 'done_unverified:ra')
check('a row with no run groups without "in"', groupHousekeeping([inboxRow('stale_in_progress', 'controller', { run: null })])[0].label, '1 stalled')
check('no controller rows: no groups', groupHousekeeping(needsYou(mixed)), [])
check('card: closed by, for not verified', cardFacts(inboxRow('done_unverified', 'controller', { actor: 'worker-u1' })), ['closed by worker-u1'])
check('card: agent and tree, for an expired claim', cardFacts(inboxRow('expired_claim', 'controller', { actor: 'aw-1', tree: 'p:/trees/a' })), ['by aw-1', 'on p:/trees/a'])
check('card: note count only when several', cardFacts(inboxRow('unconsumed_note', 'controller', { count: 3 })), ['3 notes'])
check('card: a question has no extra facts', cardFacts(inboxRow('question', 'human')), [])

console.log('── inbox: the decision row (title first, muted kind and ref, the detail, never the call) ──')
{
  const inboxProjects = [{ item: { ref: 'acme', title: 'Acme Store — the shop' } }]
  const human = (kind, over = {}) =>
    inboxRow(kind, 'human', {
      item: { id: 'i1', title: 'Pick the cache', fullRef: 'acme/run-a/2.1' },
      call: 'work_status(ref:"run-a/2.1", to:"in_progress")',
      ...over,
    })
  const question = decisionRow(human('question', { actor: 'wm-1', detail: 'Which cache do we keep?' }), inboxProjects)
  check('question row: title, kind, full ref', [question.title, question.kind, question.fullRef], ['Pick the cache', 'Question', 'acme/run-a/2.1'])
  check('question row: who, project, run', question.facts, ['by wm-1', 'Acme Store', 'Run A'])
  check("question row: the intent's first line as given", question.detail, 'Which cache do we keep?')
  const blocked = decisionRow(human('blocked', { detail: 'waits on: run-a/1.2' }), inboxProjects)
  check('blocked row: the dot and kind', [blocked.dot, blocked.kind], ['stop', 'Blocked'])
  check('blocked row: waits on, as the server wrote it', blocked.detail, 'waits on: run-a/1.2')
  check('a null detail prints no line', decisionRow(human('blocked'), inboxProjects).detail, null)
  check('a blank detail prints no line', decisionRow(human('question', { detail: '  ' }), inboxProjects).detail, null)
  const odd = decisionRow(human('waiting_on_rain'), inboxProjects)
  check('unknown kind: its words, the stop dot', [odd.kind, odd.dot], ['waiting on rain', 'stop'])
  for (const [label, m] of [['question', question], ['blocked', blocked], ['unknown kind', odd]])
    check(`${label} row: no field carries the call`, JSON.stringify(m).includes('work_status'), false)
  check('project unknown to the overview: the ref segment', rowProject(human('question'), []), 'acme')
  check('project before the overview loads: the ref segment', rowProject(human('question'), undefined), 'acme')
  check('a row with no run names no run', decisionRow(human('question', { run: null }), inboxProjects).facts, ['Acme Store'])
}

console.log('── inbox: housekeeping, one line per kind and run; unread notes nowhere ──')
{
  const withNotes = [
    ...mixed,
    inboxRow('unconsumed_note', 'controller', { id: 'n1', count: 2 }),
    inboxRow('unconsumed_note', 'human', { id: 'n2' }),
    inboxRow('unconsumed_note', 'someone', { id: 'n3' }),
  ]
  check('group lines: kind count · run, kinds in order', groupHousekeeping(withNotes).map((g) => g.line), [
    '1 claim expired · Run A',
    '2 not verified · Run A',
    '1 not verified · Run B',
  ])
  check('a group line with no run has no separator', groupHousekeeping([inboxRow('stale_in_progress', 'controller', { run: null })])[0].line, '1 stalled')
  check('unread notes: no housekeeping group', groupHousekeeping(withNotes).some((g) => g.kind === 'unconsumed_note'), false)
  check('unread notes: not in the controller rows', forController(withNotes).length, 4)
  check('unread notes: never a person row, whatever the audience', needsYou(withNotes).map((r) => r.kind), ['question', 'blocked'])
  check('unread notes: not in the badge count', needsYouCount({ rows: withNotes }), 2)
  check(
    'chore row: ref, title, who, since',
    choreRow(inboxRow('done_unverified', 'controller', { item: { id: 'u9', qualifiedRef: 'run-a/3.1', title: 'Ship it' }, actor: 'wm-2' })),
    { ref: 'run-a/3.1', title: 'Ship it', actor: 'wm-2', since: '2026-11-06T10:00:00Z' },
  )
}

console.log('── inbox: the item beside the list, and the keys that walk it ──')
{
  const q = inboxRow('question', 'human', { id: 'q1' })
  const b = inboxRow('blocked', 'human', { id: 'b1' })
  const b2 = inboxRow('question', 'human', { id: 'b1', key: 'question:b1' })
  const groups = groupHousekeeping(mixed)
  const open = new Set([groups[1].key])
  check('order: the person rows only, housekeeping hidden', inboxOrder([q, b], groups, false, open), ['q1', 'b1'])
  check('order: then the rows of each open group', inboxOrder([q, b], groups, true, open), ['q1', 'b1', 'u1', 'u2'])
  check('order: a closed group adds nothing', inboxOrder([q, b], groups, true, new Set()), ['q1', 'b1'])
  check('order: an item on two rows counts once', inboxOrder([q, b, b2], [], false, new Set()), ['q1', 'b1'])
  check('Down from nothing opens the first row', step(inboxOrder([q, b], groups, true, open), undefined, 'next'), 'q1')
  check('Down from the last person row enters an open group', step(inboxOrder([q, b], groups, true, open), 'b1', 'next'), 'u1')

  const ids = (k) => k.rows.map((r) => r.item.id)
  check('still in the inbox: the rows as read', [ids(keepSelected([q, b], [q, b], 'q1')), keepSelected([q, b], [q, b], 'q1').resolved], [['q1', 'b1'], null])
  const gone = keepSelected([q, b], [b], 'q1')
  check('selected and answered: kept in its place, resolved', [ids(gone), gone.resolved], [['q1', 'b1'], 'q1'])
  const later = keepSelected(gone.rows, [b], 'q1')
  check('… and still kept on the next read', [ids(later), later.resolved], [['q1', 'b1'], 'q1'])
  const moved = keepSelected(later.rows, [b], 'b1')
  check('the selection moves on: the resolved row goes', [ids(moved), moved.resolved], [['b1'], null])
  check('nothing selected: no row kept', ids(keepSelected([q, b], [b], undefined)), ['b1'])
  check('kept at the end when the list shrank under it', ids(keepSelected([q, b], [q], 'b1')), ['q1', 'b1'])

  check('filter: All keeps every person row', ids({ rows: filterInbox([q, b], 'all') }), ['q1', 'b1'])
  check('filter: Questions keeps the questions', ids({ rows: filterInbox([q, b], 'question') }), ['q1'])
  check('filter: Blocked keeps the blocked', ids({ rows: filterInbox([q, b], 'blocked') }), ['b1'])
  check('filter: an unknown or missing ?kind= is All', [asInboxFilter('nope'), asInboxFilter(undefined), asInboxFilter('blocked')], ['all', 'all', 'blocked'])
  check('filter: in the query beside tab, All adds nothing', [withInboxFilter('', 'all'), withInboxFilter('', 'question'), withInboxFilter('?tab=notes', 'blocked')], ['', '?kind=question', '?tab=notes&kind=blocked'])

  check('href: the list, and an item beside it', [inboxHref(), inboxHref('q1')], ['/inbox', '/inbox/q1'])
  check('reads for /inbox', routeReads('/inbox'), ['/api/v1/inbox'])
  check('reads for /inbox/I', routeReads('/inbox/I?tab=notes'), ['/api/v1/inbox', '/api/v1/items/I'])
  check('the top bar names /inbox/I Needs you', pageName('/inbox/I', sidebar), 'Needs you')
  check('the keys table names Needs you for ↓ / ↑', KEYS.some((k) => k.keys === '↓ / ↑' && k.where.includes('Needs you')), true)
}

console.log('\n── dates: chip text, the Due filter, the Agenda across the zone (deadlines/8) ──')
{
  const ROME = 'Europe/Rome'
  const asOf = '2026-11-15T09:00:00Z'
  const texts = (item, zone = ROME, at = asOf) => dateChips(item, zone, at).map((c) => [c.k, c.text])

  check('a day due is shown as the day, not shifted', texts({ due: '2026-11-20', status: 'open' }), [['due', 'due 20 Nov']])
  check('… the same in any zone', texts({ due: '2026-11-20', status: 'open' }, 'America/New_York'), [['due', 'due 20 Nov']])
  check('an instant is shown in the workspace zone', texts({ due: '2026-11-20T16:00:00Z', status: 'open' }), [['due', 'due 20 Nov 17:00']])
  check('an instant past midnight there is the next day', texts({ due: '2026-11-20T23:30:00Z', status: 'open' }), [['due', 'due 21 Nov 00:30']])
  check('another year names it', texts({ due: '2027-01-03', status: 'open' }), [['due', 'due 3 Jan 2027']])
  check('no dates, no chips', texts({ due: null, notBefore: null, status: 'open' }), [])
  check('a day due is overdue only once that day has ended in the zone',
    [texts({ due: '2026-11-20', status: 'open' }, ROME, '2026-11-20T22:30:00Z'), texts({ due: '2026-11-20', status: 'open' }, ROME, '2026-11-20T23:30:00Z')],
    [[['due', 'due 20 Nov']], [['overdue', 'overdue · due 20 Nov']]])
  check('an instant due is overdue once passed', texts({ due: '2026-11-15T08:00:00Z', status: 'in_progress' }), [['overdue', 'overdue · due 15 Nov 09:00']])
  check('a closed item is never overdue; late says it closed after its due', texts({ due: '2026-11-10', status: 'done', late: true }), [['due', 'due 10 Nov'], ['late', 'late']])
  check('not_before while ahead, then the due', texts({ due: '2026-11-20', notBefore: '2026-11-18', status: 'open' }), [['not_before', 'not before 18 Nov'], ['due', 'due 20 Nov']])
  check('not_before reached (its day started in the zone): no chip', texts({ notBefore: '2026-11-15', status: 'open' }), [])
  check('not_before an instant, ahead', texts({ notBefore: '2026-11-15T10:00:00Z', status: 'ready' }), [['not_before', 'not before 15 Nov 11:00']])
  check('not_before on a closed item: no chip', texts({ notBefore: '2026-11-18', status: 'cancelled' }), [])
  check('the overdue chip draws in the stop colour', dateChips({ due: '2026-11-01', status: 'open' }, ROME, asOf)[0].k, 'overdue')

  check('a day ends at the next midnight in the zone', new Date(dueEnd('2026-11-20', ROME)).toISOString(), '2026-11-20T23:00:00.000Z')
  check('… across the spring DST change', new Date(dueEnd('2026-03-29', ROME)).toISOString(), '2026-03-29T22:00:00.000Z')
  check('an instant ends at itself', new Date(dueEnd('2026-11-20T16:00:00Z', ROME)).toISOString(), '2026-11-20T16:00:00.000Z')
  check('zonedDay of an instant late in the UTC day', [zonedDay('2026-11-20T23:30:00Z', 'UTC'), zonedDay('2026-11-20T23:30:00Z', ROME)], ['2026-11-20', '2026-11-21'])
  check('day headings', [dayHeading('2026-11-20', '2026-11-20'), dayHeading('2026-11-21', '2026-11-20'), dayHeading('2026-11-22', '2026-11-20')], ['Today', 'Tomorrow', 'Sun 22 Nov'])
  check('the agenda asks to today + 14 in the zone', [agendaUntil('2026-11-19T23:30:00Z', ROME), agendaUntil('2026-11-19T23:30:00Z', 'UTC')], ['2026-12-04', '2026-12-03'])

  // The Due filter: open items with a due, flat, soonest due END first (not the text as written).
  const runItem = ref('run', 'in_progress', 'Run')
  const phase = ref('phase', 'open', 'Phase')
  const dayDue = ref('task', 'open', 'day 20 Nov')
  const evening = ref('task', 'in_progress', 'instant 20 Nov 16:00')
  const early = ref('task', 'blocked', 'instant 19 Nov')
  const closed = ref('task', 'done', 'closed, dated')
  const undated = ref('task', 'open', 'undated')
  const dueBoard = {
    asOf,
    rows: [
      row(runItem, 0),
      row(dayDue, 1, { due: '2026-11-20' }),
      row(phase, 1, { hasChildren: true }),
      row(evening, 2, { due: '2026-11-20T16:00:00Z' }),
      row(early, 2, { due: '2026-11-19T10:00:00Z' }),
      row(closed, 2, { due: '2026-11-01' }),
      row(undated, 2),
    ],
  }
  const dueTitles = (zone) => planOrder(plan(dueBoard, 'due', false, zone)).map((r) => r.item.title)
  check('Due: dated open items, soonest due end first', dueTitles('UTC'), ['instant 19 Nov', 'instant 20 Nov 16:00', 'day 20 Nov'])
  check('Due: a day due ends after an instant due that day, in any zone', dueTitles(ROME), ['instant 19 Nov', 'instant 20 Nov 16:00', 'day 20 Nov'])
  check('Due: one flat group, no phase heads', plan(dueBoard, 'due', false, 'UTC').map((g) => [g.head, g.label, g.rows.map((r) => r.indent)]), [[null, 'Due', [0, 0, 0]]])
  check('Due: nothing dated, nothing listed', plan({ rows: [row(runItem, 0), row(undated, 1)] }, 'due'), [])
  check('Due is a filter in the nav, after the others', FILTERS.at(-1), ['due', 'Due'])
  check('filter=due round-trips through its link', asFilter(new URLSearchParams(planQuery('due', 'overview')).get('filter') ?? undefined), 'due')
  check('↓ walks the Due list as drawn', step(planOrder(plan(dueBoard, 'due', false, 'UTC')).map((r) => r.item.title), 'instant 19 Nov', 'next'), 'instant 20 Nov 16:00')

  // The Agenda: grouped by the day each due falls on IN THE WORKSPACE ZONE, never the UTC day.
  const it = (id) => ({ id, ref: id, qualifiedRef: `r/${id}`, kind: 'task', title: id, status: 'open', fullRef: `p/r/${id}` })
  const arow = (id, due, over = {}) => ({ item: it(id), status: 'open', due, notBefore: null, dueEnd: null, readySince: null, holder: null, blockers: [], ...over })
  const agenda = {
    asOf: '2026-11-19T23:30:00Z', // 00:30 on 20 Nov in Rome, still 19 Nov in UTC
    zone: ROME,
    overdue: [arow('late', '2026-11-18')],
    due: [
      arow('sunday', '2026-11-22'),
      arow('tonight', '2026-11-20T22:30:00Z'), // 23:30 on 20 Nov in Rome
      arow('after-midnight', '2026-11-20T23:30:00Z'), // 21 Nov in Rome, 20 Nov in UTC
      arow('today-day', '2026-11-20'),
      arow('too-far', '2026-12-30'),
    ],
    actionable: [arow('fresh', null, { readySince: '2026-11-19T23:10:00Z' }), arow('tonight', '2026-11-20T22:30:00Z', { readySince: '2026-11-19T23:05:00Z' })],
  }
  const grouped = agendaGroups(agenda).map((g) => [g.label, g.rows.map((r) => r.item.id)])
  check('agenda: Overdue, Today, Tomorrow, later days, then actionable', grouped, [
    ['Overdue', ['late']],
    ['Today', ['tonight', 'today-day']],
    ['Tomorrow', ['after-midnight']],
    ['Sun 22 Nov', ['sunday']],
    ['Actionable since this morning', ['fresh', 'tonight']],
  ])
  check('agenda: the same instants under UTC fall on UTC days',
    agendaGroups({ ...agenda, zone: 'UTC' }).map((g) => [g.label, g.rows.map((r) => r.item.id)]).slice(1, 3),
    [['Tomorrow', ['tonight', 'after-midnight', 'today-day']], ['Sun 22 Nov', ['sunday']]])
  check('agenda: the walk order counts an item once', agendaOrder(agendaGroups(agenda)), ['late', 'tonight', 'today-day', 'after-midnight', 'sunday', 'fresh'])
  check('agenda: nothing at all, no groups', agendaGroups({ asOf: agenda.asOf, zone: ROME, overdue: [], due: [], actionable: [] }), [])
  const facts = (r, g) => { const f = agendaRowFacts(r, g, ROME, agenda.asOf); return [f.dot, f.side, f.facts] }
  check('agenda row: an instant shows its time in the zone', facts(arow('tonight', '2026-11-20T22:30:00Z'), 'day:2026-11-20'), ['idle', '23:30', []])
  check('agenda row: a day due is all day', facts(arow('d', '2026-11-20'), 'day:2026-11-20'), ['idle', 'all day', []])
  check('agenda row: overdue is stop, with its due', facts(arow('late', '2026-11-18'), 'overdue'), ['stop', 'due 18 Nov', []])
  check('agenda row: blocked, held, waiting', facts(arow('b', '2026-11-20', { status: 'blocked', holder: 'aw-1', blockers: [it('x')] }), 'day:2026-11-20'), ['stop', 'all day', ['blocked', 'on it: aw-1', 'waits on r/x']])

  check('agenda: its href and reads', [agendaHref(), agendaHref('I'), routeReads('/agenda/I?tab=notes')[1], routeReads('/agenda')[0].startsWith('/api/v1/agenda?until=')], ['/agenda', '/agenda/I', '/api/v1/items/I', true])
  check('the top bar names the Agenda', [pageName('/agenda', sidebar), pageName('/agenda/I', sidebar)], ['Agenda', 'Agenda'])
  check('the palette goes to the Agenda, also by "due"', [matchCommands(commands([]), 'agenda').map((c) => c.href), matchCommands(commands([]), 'due').map((c) => c.label)], [['/agenda'], ['Go to Agenda']])
  check('the keys table names the Agenda for ↓ / ↑ and Esc', ['↓ / ↑', 'Esc'].every((key) => KEYS.some((k) => k.keys === key && k.where.includes('Agenda'))), true)

  // Needs you: overdue rows, their kind and filter.
  const od = inboxRow('overdue', 'human', { id: 'o1', detail: 'due 2026-11-19' })
  const q = inboxRow('question', 'human', { id: 'q9' })
  check('overdue reads Overdue, with the stop dot', [inboxKind('overdue').label, inboxKind('overdue').dot], ['Overdue', 'stop'])
  check('overdue rows are the person\'s', needsYou([od, q]).map((r) => r.item.id), ['o1', 'q9'])
  check('filter: Overdue keeps the overdue', filterInbox([od, q], 'overdue').map((r) => r.item.id), ['o1'])
  check('filter: ?kind=overdue is the Overdue filter', [asInboxFilter('overdue'), INBOX_FILTERS.at(-1)], ['overdue', ['overdue', 'Overdue']])
  check('an overdue decision row: the due as written on line 3', [decisionRow(od).kind, decisionRow(od).dot, decisionRow(od).detail], ['Overdue', 'stop', 'due 2026-11-19'])
}

console.log('\n── the account header: who, where, the live dot, the theme choice, the menu keys ──')
{
  const ts = [{ slug: 'default', role: 'member', current: false }, { slug: 'team-two', role: 'admin', current: true }]
  check('header: initials, name, the current workspace and role', headerFacts('Ada Lovelace', ts), { initials: 'AL', name: 'Ada Lovelace', workspace: 'team-two', role: 'Admin' })
  check('header: a one-word name gives two letters', headerFacts('ada', ts).initials, 'AD')
  check('header: a member reads Member', headerFacts('Ada', [{ slug: 'default', role: 'member', current: true }]).role, 'Member')
  check('header: no tenants yet, no workspace line', [headerFacts('Ada', []).workspace, headerFacts('Ada', []).role], [null, null])

  check('live: green, no words, the as-of time in the tip', liveLabel('live', '10:42'), { dot: 'live', text: null, tip: 'Live updates · data as of 10:42' })
  check('live: reconnecting after a read says so, never Live', liveLabel('connecting', '10:42'), { dot: 'connecting', text: 'Reconnecting…', tip: 'Live updates paused · data as of 10:42' })
  check('live: the first connect, before any read', liveLabel('connecting', null), { dot: 'connecting', text: 'Connecting…', tip: 'Live updates paused · loading' })
  check('live: closed and waiting to reopen is red, Reconnecting…', [liveLabel('down', '10:42').dot, liveLabel('down', '10:42').text], ['down', 'Reconnecting…'])
  check('live: words only when not live', ['live', 'connecting', 'down'].map((st) => liveLabel(st, '09:00').text !== null), [false, true, true])

  check('theme: the three choices, System first', THEME_CHOICES.map(([, label]) => label), ['System', 'Light', 'Dark'])
  check('theme: a stored value reads back', ['light', 'dark'].map(themeFromStored), ['light', 'dark'])
  check('theme: nothing or junk stored is System', [themeFromStored(null), themeFromStored('blue')], ['system', 'system'])
  check('theme: System stores nothing (removes the key)', storedForTheme('system'), null)
  check('theme: Light and Dark store themselves', [storedForTheme('light'), storedForTheme('dark')], ['light', 'dark'])
  check('theme: every choice round-trips through storage', ['system', 'light', 'dark'].map((c) => themeFromStored(storedForTheme(c))), ['system', 'light', 'dark'])
  check('theme: System follows the OS', [shownTheme('system', true), shownTheme('system', false)], ['dark', 'light'])
  check('theme: an explicit choice ignores the OS', [shownTheme('light', true), shownTheme('dark', false)], ['light', 'dark'])
  check('theme: the palette toggle flips what shows', [toggledTheme('system', true), toggledTheme('system', false), toggledTheme('dark', false), toggledTheme('light', true)], ['light', 'dark', 'light', 'dark'])

  check('menu: ↓ moves on and wraps', [menuStep('ArrowDown', 0, 4), menuStep('ArrowDown', 3, 4)], [1, 0])
  check('menu: ↑ moves back and wraps', [menuStep('ArrowUp', 2, 4), menuStep('ArrowUp', 0, 4)], [1, 3])
  check('menu: from nowhere, ↓ is the first and ↑ the last', [menuStep('ArrowDown', -1, 4), menuStep('ArrowUp', -1, 4)], [0, 3])
  check('menu: Home / End', [menuStep('Home', 2, 4), menuStep('End', 0, 4)], [0, 3])
  check('menu: other keys are not the menu\'s', [menuStep('Enter', 0, 4), menuStep('a', 0, 4), menuStep('ArrowDown', 0, 0)], [null, null, null])
  check('the keys table says Esc closes the account menu', KEYS.some((k) => k.keys === 'Esc' && k.where.includes('account menu')), true)
}


console.log('── the panel return bar (src/back.ts) ───────────────────────────────────────')
{
  const run = runBack('R', 'Entity store', 'all', 'evidence', true)
  check('run: ← Run · <run title>', backText(run), '← Run · Entity store')
  check('run: the href is the run page with filter, tab and cancelled kept', run.href, '/runs/R?filter=all&tab=evidence&cancelled=show')
  check('run: the href equals Esc\'s runPageHref, every filter and tab', FILTERS.flatMap(([f]) => ['overview', 'notes'].flatMap((t) => [false, true].map((c) => runBack('R', 'x', f, t, c).href === runPageHref('R', f, t, c)))).every(Boolean), true)
  check('run: on defaults the bar goes to the bare run', runBack('R', 'x', DEFAULT_FILTER, 'overview').href, '/runs/R')
  check('run: the bar has a page behind it', routeReads(runBack('R', 'x', 'due', 'notes').href), ['/api/v1/runs/R/board', '/api/v1/items/R'])

  check('needs you: All names no context', [backText(inboxBack('all')), inboxBack('all').href], ['← Needs you', '/inbox'])
  check('needs you: a filter is named by its bar label', INBOX_FILTERS.map(([f]) => backText(inboxBack(f))), ['← Needs you', '← Needs you · Questions', '← Needs you · Blocked', '← Needs you · Overdue'])
  check('needs you: the href keeps the filter, as close did', INBOX_FILTERS.map(([f]) => inboxBack(f).href === `${inboxHref()}${withInboxFilter('', f)}`), [true, true, true, true])
  check('needs you: the filtered href', inboxBack('overdue').href, '/inbox?kind=overdue')

  check('agenda: ← Agenda back to the list', [backText(agendaBack()), agendaBack().href], ['← Agenda', agendaHref()])
  check('a page passes its own bar (← Calendar · <period>)', backText({ label: 'Calendar', context: 'Week of 16 Nov', href: '/agenda?view=week' }), '← Calendar · Week of 16 Nov')

  // The bar and Esc share one href: each page closes to back().href and hands the same back to SplitView.
  for (const page of ['Run', 'Inbox', 'Agenda']) {
    const src = readFileSync(new URL(`../src/views/${page}.tsx`, import.meta.url), 'utf8')
    check(`${page}: close() and the bar use the same back()`, [/const close = \(\) => navigate\(back\(\)\.href, \{ scroll: false \}\)/.test(src), /back=\{back\(\)\}/.test(src)], [true, true])
  }
  const split = readFileSync(new URL('../src/split-view.tsx', import.meta.url), 'utf8')
  check('split view: the sheet\'s Close only when no bar replaces it', /when=\{props\.open && props\.back\}[\s\S]*fallback=[\s\S]*Close/.test(split), true)
}


console.log('\n── the Agenda calendar (src/calendar.ts, account-calendar/5) ─────────────────')
{
  const ROME = 'Europe/Rome'
  const TODAY = '2026-11-15' // a Sunday
  const q = (cal) => withCalendar('', cal, TODAY)
  const back = (query) => parseCalendar(Object.fromEntries(new URLSearchParams(query)))

  // The URL: defaults left out, and every state reads back as itself.
  check('url: Days today is the bare page', q({ view: 'days', date: null }), '')
  check('url: a view on today keeps the view, no date', q({ view: 'week', date: null }), '?view=week')
  check('url: today written out is left out', q({ view: 'month', date: TODAY }), '?view=month')
  check('url: Days on another day keeps the date only', q({ view: 'days', date: '2026-11-20' }), '?date=2026-11-20')
  check('url: view and date', q({ view: 'week', date: '2026-11-20' }), '?view=week&date=2026-11-20')
  check('parse: nothing is Days on today', parseCalendar({}), { view: 'days', date: null })
  check('parse: a view without a date keeps the view', parseCalendar({ view: 'week' }), { view: 'week', date: null })
  check('parse: month with a date', parseCalendar({ view: 'month', date: '2026-12-03' }), { view: 'month', date: '2026-12-03' })
  check('parse: an unknown view is Days, an impossible date is today', parseCalendar({ view: 'year', date: '2026-02-30' }), { view: 'days', date: null })
  check('parse: junk dates are today', ['2026-11-5', 'tomorrow', '', null].map(asDay), [null, null, null, null])
  check('url: every view and date round-trips', CAL_VIEWS.flatMap(([v]) => [null, '2026-11-20', '2027-01-31'].map((d) => {
    const read = back(q({ view: v, date: d }))
    return read.view === v && (read.date ?? TODAY) === (d ?? TODAY)
  })).every(Boolean), true)
  check('url: a row link keeps tab and cancelled, then the calendar', withCalendar('?tab=notes&cancelled=show', { view: 'month', date: '2026-12-01' }, TODAY), '?tab=notes&cancelled=show&view=month&date=2026-12-01')
  check('url: a stale view/date in the query is replaced', withCalendar('?view=week&date=2026-01-01', { view: 'days', date: null }, TODAY), '')
  check('url: params as pairs', calendarParams({ view: 'week', date: '2026-11-20' }, TODAY), [['view', 'week'], ['date', '2026-11-20']])

  // Periods: weeks run Monday to Sunday; a month is six weeks from the Monday on or before the 1st.
  check('monday: a Sunday goes back six days, a Monday is itself', [monday('2026-11-15'), monday('2026-11-16'), monday('2026-11-18')], ['2026-11-09', '2026-11-16', '2026-11-16'])
  const nov = monthGrid('2026-11-20')
  check('month: six weeks of seven', [nov.length, nov.every((w) => w.length === 7)], [6, true])
  check('month: Nov 2026 starts Mon 26 Oct (the 1st is a Sunday), ends Sun 6 Dec', [nov[0][0], nov[5][6]], ['2026-10-26', '2026-12-06'])
  const feb = monthGrid('2027-02-14')
  check('month: a 1st on a Monday starts on it and still has six weeks', [feb[0][0], feb[5][6], feb.flat().length], ['2027-02-01', '2027-03-14', 42])
  check('month: across the DST change every day is there once', new Set(monthGrid('2026-03-10').flat()).size, 42)
  check('period: Days is 14 days from the anchor', [periodDays({ view: 'days', date: null }, TODAY).length, periodRange({ view: 'days', date: null }, TODAY)], [DAYS_SPAN, { from: '2026-11-15', to: '2026-11-28' }])
  check('period: Week is Monday to Sunday around the anchor', periodRange({ view: 'week', date: null }, TODAY), { from: '2026-11-09', to: '2026-11-15' })
  check('period: Month reads its whole grid (42 days, under 100)', [periodDays({ view: 'month', date: null }, TODAY).length, periodRange({ view: 'month', date: '2026-11-20' }, TODAY)], [42, { from: '2026-10-26', to: '2026-12-06' }])
  check('shift: Days moves 14 days', [shiftPeriod({ view: 'days', date: null }, 1, TODAY).date, shiftPeriod({ view: 'days', date: '2026-11-20' }, -1, TODAY).date], ['2026-11-29', '2026-11-06'])
  check('shift: Week moves to the next / previous Monday', [shiftPeriod({ view: 'week', date: '2026-11-18' }, 1, TODAY).date, shiftPeriod({ view: 'week', date: '2026-11-18' }, -1, TODAY).date], ['2026-11-23', '2026-11-09'])
  check('shift: Month moves to the 1st, across the year', [shiftPeriod({ view: 'month', date: '2026-12-20' }, 1, TODAY).date, shiftPeriod({ view: 'month', date: '2026-01-31' }, -1, TODAY).date], ['2027-01-01', '2025-12-01'])
  check('shift: keeps the view', shiftPeriod({ view: 'week', date: null }, 1, TODAY).view, 'week')
  check('switch: keeps the anchor', switchView({ view: 'days', date: '2026-11-20' }, 'month'), { view: 'month', date: '2026-11-20' })
  check('+N opens Days at that day', dayView('2026-11-20'), { view: 'days', date: '2026-11-20' })
  check('period text: Days, Week, Month', [periodText({ view: 'days', date: null }, TODAY), periodText({ view: 'week', date: '2026-11-18' }, TODAY), periodText({ view: 'month', date: '2026-11-18' }, TODAY)], ['15 Nov – 28 Nov', 'Week of 16 Nov', 'November 2026'])
  check('period text: another year names it', [periodText({ view: 'days', date: '2026-12-25' }, TODAY), periodText({ view: 'week', date: '2027-01-06' }, TODAY)], ['25 Dec – 7 Jan 2027', 'Week of 4 Jan 2027'])

  // ←/→: no modifier, not while typing.
  check('keys: ← and → move the period', [calendarKey({ key: 'ArrowLeft' }, false), calendarKey({ key: 'ArrowRight' }, false)], [-1, 1])
  check('keys: not while typing', calendarKey({ key: 'ArrowLeft' }, true), null)
  check('keys: no modifier (Alt+← is the browser back)', ['altKey', 'ctrlKey', 'metaKey', 'shiftKey'].map((m) => calendarKey({ key: 'ArrowRight', [m]: true }, false)), [null, null, null, null])
  check('keys: other keys are not the calendar\'s', ['ArrowUp', 'ArrowDown', 'Home', 'a'].map((key) => calendarKey({ key }, false)), [null, null, null, null])
  check('the keys table names ← / → for the Agenda calendar', KEYS.some((k) => k.keys === '← / →' && k.where.includes('Agenda calendar')), true)

  // Placement: the zone's calendar day, never the UTC day.
  const it = (id) => ({ id, ref: id, qualifiedRef: `r/${id}`, kind: 'task', title: id, status: 'open', fullRef: `p/r/${id}` })
  const crow = (id, over = {}) => ({ item: it(id), kind: 'task', status: 'open', due: null, notBefore: null, dueEnd: null, notBeforeStart: null, late: false, closedAt: null, holder: null, blockers: [], ...over })
  const asOf = '2026-11-19T12:00:00Z'
  const at = (rows, zone = ROME) => [...placeEntries(rows, zone, asOf)].map(([day, es]) => [day, es.map((e) => `${e.item.id}:${e.mark}${e.time ? `@${e.time}` : ''}`)]).sort()
  check('place: 23:30 UTC is the next day in Rome, at 00:30', at([crow('a', { due: '2026-11-19T23:30:00Z' })]), [['2026-11-20', ['a:due@00:30']]])
  check('place: … and the same day in UTC', at([crow('a', { due: '2026-11-19T23:30:00Z' })], 'UTC'), [['2026-11-19', ['a:due@23:30']]])
  check('place: just after UTC midnight is the day before in New York', at([crow('a', { due: '2026-11-20T02:00:00Z' })], 'America/New_York'), [['2026-11-19', ['a:due@21:00']]])
  check('place: a day due is that day in every zone, all day', [ROME, 'UTC', 'Pacific/Auckland'].map((z) => at([crow('d', { due: '2026-11-20' })], z)), [0, 1, 2].map(() => [['2026-11-20', ['d:due']]]))
  check('place: across the spring DST change in the zone', at([crow('before', { due: '2026-03-28T23:30:00Z' }), crow('after', { due: '2026-03-29T22:30:00Z' })]), [['2026-03-29', ['before:due@00:30']], ['2026-03-30', ['after:due@00:30']]])
  check('place: across the autumn DST change in the zone', at([crow('x', { due: '2026-10-24T22:30:00Z' }), crow('y', { due: '2026-10-25T23:30:00Z' })]), [['2026-10-25', ['x:due@00:30']], ['2026-10-26', ['y:due@00:30']]])
  check('place: not_before is a start mark on its own day', at([crow('n', { due: '2026-11-25', notBefore: '2026-11-20T08:00:00Z' })]), [['2026-11-20', ['n:start@09:00']], ['2026-11-25', ['n:due']]])
  check('place: in a day, whole days first, then by time', at([crow('late-t', { due: '2026-11-20T17:00:00Z' }), crow('early-t', { due: '2026-11-20T07:00:00Z' }), crow('day', { due: '2026-11-20' })]), [['2026-11-20', ['day:due', 'early-t:due@08:00', 'late-t:due@18:00']]])

  const one = (row, now = asOf) => {
    const e = [...placeEntries([row], ROME, now).values()].flat().find((x) => x.mark === 'due')
    return { dot: e.dot, overdue: e.overdue, done: e.done, late: e.late }
  }
  check('mark: open and past its due end is overdue, stop', one(crow('o', { due: '2026-11-18' })), { dot: 'stop', overdue: true, done: false, late: false })
  check('mark: a day due is overdue once it ended in the zone', [one(crow('o', { due: '2026-11-19' }), '2026-11-19T22:30:00Z').overdue, one(crow('o', { due: '2026-11-19' }), '2026-11-19T23:30:00Z').overdue], [false, true])
  check('mark: overdue at the exact due end, as the server and dateChips judge it (<=)', [one(crow('o', { due: '2026-11-19T12:00:00Z' }), '2026-11-19T11:59:59Z').overdue, one(crow('o', { due: '2026-11-19T12:00:00Z' }), '2026-11-19T12:00:00Z').overdue, one(crow('o', { due: '2026-11-19' }), '2026-11-19T23:00:00Z').overdue], [false, true, true])
  check('mark: the calendar and the chips agree at the boundary', [one(crow('o', { due: '2026-11-19T12:00:00Z' }), '2026-11-19T12:00:00Z').overdue, dateChips({ due: '2026-11-19T12:00:00Z', status: 'open' }, ROME, '2026-11-19T12:00:00Z')[0].k === 'overdue'], [true, true])
  check('mark: the server\'s dueEnd is used when given', one(crow('o', { due: '2026-11-19', dueEnd: '2026-11-19T11:00:00Z' })).overdue, true)
  check('mark: done is dimmed, never overdue; late marked', one(crow('d', { status: 'done', due: '2026-11-10', late: true, closedAt: '2026-11-12T10:00:00Z' })), { dot: 'claimed', overdue: false, done: true, late: true })
  check('mark: done on time is dimmed, not late', one(crow('d', { status: 'done', due: '2026-11-25' })), { dot: 'claimed', overdue: false, done: true, late: false })
  check('mark: an open wait has the dashed ring', one(crow('w', { due: '2026-11-25', blockers: [it('x')] })).dot, 'wait')
  check('mark: blocked is stop; in progress, review doing', ['blocked', 'in_progress', 'review'].map((st) => one(crow('s', { status: st, due: '2026-11-25' })).dot), ['stop', 'doing', 'doing'])
  check('mark: the tip names the item, the due and the zone', [...placeEntries([crow('t', { due: '2026-11-20T16:00:00Z' })], ROME, asOf).values()][0][0].title, 'p/r/t · t — due 2026-11-20 17:00 Europe/Rome')

  const placed = placeEntries([crow('a', { due: '2026-11-16' }), crow('b', { due: '2026-11-18' }), crow('c', { notBefore: '2026-11-18' })], ROME, asOf)
  check('days: only days with marks, in order', dayGroups(periodDays({ view: 'days', date: '2026-11-15' }, TODAY), placed).map((g) => [g.day, g.entries.length]), [['2026-11-16', 1], ['2026-11-18', 2]])
  const dues = (n) => Array.from({ length: n }, (_, i) => ({ mark: 'due', i }))
  check('month cell: three fit, no +N', [monthCell(dues(3)).shown.length, monthCell(dues(3)).more], [3, 0])
  check('month cell: five show two and +3', [monthCell(dues(5)).shown.length, monthCell(dues(5)).more], [2, 3])
  check('month cell: start marks are not drawn in Month', monthCell([{ mark: 'start' }, { mark: 'due' }]).shown.map((e) => e.mark), ['due'])
  check('month cell: an empty day', monthCell(undefined), { shown: [], more: 0 })

  // The return bar and the widths.
  const cb = calendarBack({ view: 'week', date: '2026-11-18' }, TODAY)
  check('bar: ← Calendar · <period>, same view and date', [backText(cb), cb.href], ['← Calendar · Week of 16 Nov', '/agenda?view=week&date=2026-11-18'])
  check('bar: Days on today goes to the bare Agenda', calendarBack({ view: 'days', date: null }, TODAY).href, '/agenda')
  check('bar: its href has a page behind it, calendar read included', routeReads(cb.href).some((r) => r.startsWith('/api/v1/calendar?from=')), true)
  const agendaSrc = readFileSync(new URL('../src/views/Agenda.tsx', import.meta.url), 'utf8')
  check('Agenda: calendarBack while the calendar is home; wide with no item', [/calendarHome\(\) \? calendarBack\(cal\(\), today\(\)\)/.test(agendaSrc), /wide=\{params\.item === undefined\}/.test(agendaSrc)], [true, true])
  check('width: the calendar has its own key and a wider default', [CALENDAR_WIDTH_KEY !== WIDTH_KEY, CALENDAR_SHARE > PANEL_SHARE, panelWidth(undefined, 1600, CALENDAR_SHARE) > panelWidth(undefined, 1600)], [true, true, true])
  check('width: the calendar default is 60% of the room', panelWidth(undefined, 1609, CALENDAR_SHARE), 960)
  const mem = new Map()
  const fake = () => ({ getItem: (k) => mem.get(k) ?? null, setItem: (k, v) => mem.set(k, v), removeItem: (k) => mem.delete(k) })
  rememberWidth(700, fake, CALENDAR_WIDTH_KEY)
  check('width: the calendar width is remembered on its own key only', [rememberedWidth(fake, CALENDAR_WIDTH_KEY), rememberedWidth(fake), [...mem.keys()]], [700, undefined, [CALENDAR_WIDTH_KEY]])
  rememberWidth(500, fake)
  check('width: the item width stays where it was', [rememberedWidth(fake), rememberedWidth(fake, CALENDAR_WIDTH_KEY)], [500, 700])
}

console.log('\n── barTally(): /bars leaves draw what tally() drew from the board ──────────')
{
  // The server's mapping of a counted board row to a /bars leaf: the state inputs, never a colour.
  const toLeaf = (r) => ({
    id: r.item.id,
    qualifiedRef: r.item.qualifiedRef,
    title: r.item.title,
    kind: r.item.kind,
    status: r.item.status,
    resolution: r.resolution,
    claimExpired: r.claim?.expired === true,
    proof: independent(r.verification),
    waitingOn: r.blockedBy.map((b) => b.qualifiedRef),
  })
  const leaves = rows.filter((r) => LEAF.has(r.item.kind)).map(toLeaf)
  check('same counts, same segments, same tips as tally(rows)', barTally(leaves), tally(rows))
  check('a gone leaf is counted, never drawn', [barTally(leaves).gone, barTally(leaves).leaves.some((s) => s.state.k === 'gone')], [2, false])
  check('the tip parts of a segment', barTally(leaves).leaves[0], { qualifiedRef: leaves[0].qualifiedRef, title: 'loose', state: { k: 'idle', label: 'Open' } })
  const waiting = leaves.find((l) => l.waitingOn.length > 0)
  check('waitingOn names the blocker as the board did', state(barInput(waiting)).label, `Waiting on ${waiting.waitingOn[0]}`)
  check('a claim that lapsed is stop, as on the board', state(barInput({ ...leaves[0], claimExpired: true })), { k: 'stop', label: 'Claim expired' })
  check('an empty bars run is an empty bar', barTally([]), tally([]))

  // No page load reads every board: the shell's store reads /bars, only a run page reads a board.
  const read = (path) => readFileSync(new URL(path, import.meta.url), 'utf8')
  const sources = ['../src/store.ts', '../src/Shell.tsx', '../src/views/Overview.tsx'].map(read)
  check('store, sidebar and Overview never call api.boards()', sources.map((src) => /\bboards\(/.test(src.replace(/boardsRead\(/g, ''))), [false, false, false])
  check('the store reads api.bars()', /api\.bars\(/.test(sources[0]), true)
}

{
  console.log('\nOverview prompts: one read for every card')
  const project = (id, archivedAt = null) => ({ item: { id }, archivedAt, runs: [] })
  check('no overview yet asks nothing', promptScopes(undefined), undefined)
  check('no project asks nothing', promptScopes({ projects: [] }), undefined)
  check('every card, archived too, in order', promptScopes({ projects: [project('p2'), project('p1', '2026-11-01T00:00:00Z')] }), 'p2,p1')
  check('the server limit is the client limit', PROMPTS_MAX, 200)
  check('a key within the limit is one read', promptChunks('a,b,c').length, 1)
  const many = Array.from({ length: PROMPTS_MAX * 2 + 1 }, (_, i) => `p${i}`).join(',')
  check('past the limit, one read per chunk', promptChunks(many).map((c) => c.length), [PROMPTS_MAX, PROMPTS_MAX, 1])
  const prompt = (key) => ({ key, label: key, count: null, text: key })
  const read = (scopes) => ({ asOf: '', seq: 0, scopes: scopes.map(([id, keys]) => ({ scope: { id }, prompts: keys.map(prompt) })) })
  check(
    'each card gets its own scope\'s prompts',
    promptsByScope([read([['p1', ['continue']], ['p2', ['status', 'plan']]]), read([['p3', []]])]),
    { p1: [prompt('continue')], p2: [prompt('status'), prompt('plan')], p3: [] },
  )
  check('a scope the read left out has none', promptsByScope([read([['p1', ['continue']]])]).p9, undefined)

  const read2 = (path) => readFileSync(new URL(path, import.meta.url), 'utf8')
  const overviewSource = read2('../src/views/Overview.tsx')
  check('Overview never calls api.prompts( per card', /\bapi\.prompts\(/.test(overviewSource), false)
  check('Overview reads api.manyPrompts once and provides it', [/\bapi\.manyPrompts\b/.test(overviewSource), /<SharedPrompts\.Provider\b/.test(overviewSource)], [true, true])
  check('a card reads its own scope only without a provider', /shared === undefined \? load\(/.test(read2('../src/views/Prompts.tsx')), true)
}

console.log('\n── a confirmation by a person: its own state, card and count (C343) ────────')
{
  const word = { passed: true, runBy: 'human', at: '2026-11-21T10:00:00Z', confirmedBy: 'Dana' }
  check('a confirmation is not independent proof', independent(word), false)
  check('a confirmation is a confirmation', confirmation(word), true)
  check('a question answer (human, no person) is still proof', [independent({ passed: true, runBy: 'human' }), confirmation({ passed: true, runBy: 'human' })], [true, false])
  check('done leaf, confirmed by a person', state(input({ status: 'done', confirmed: true })), { k: 'confirmed', label: 'Confirmed by a person' })
  check('an orchestrator run beats a confirmation', state(input({ status: 'done', proof: true, confirmed: true })), { k: 'proven', label: 'Verified' })
  check('open, a confirmation recorded early is still open', state(input({ confirmed: true })), { k: 'idle', label: 'Open' })
  check('the one wording', confirmedText('Dana', 'the order is placed'), 'Confirmed by Dana: “the order is placed”')

  const confirmedRows = [
    row(ref('run', 'in_progress'), 0),
    row(ref('task', 'done'), 1, { verification: word }),
    row(ref('task', 'done'), 1, { verification: proven }),
    row(ref('task', 'done'), 1),
  ]
  const ct = tally(confirmedRows)
  check('tally(): one each of proven, confirmed, claimed', [ct.proven, ct.confirmed, ct.claimed, ct.done], [1, 1, 1, 3])
  check('progress() names the confirmed one apart', progress(ct), '3 of 3 done, 1 confirmed by a person, 1 without independent proof.')
  check('barTally() reads a /bars leaf the same', barTally([{ id: 'x', qualifiedRef: 'r/x', title: 't', kind: 'task', status: 'done', resolution: null, claimExpired: false, proof: false, waitingOn: [], confirmed: true }]).confirmed, 1)

  const cells = honestyCells({ doneUnverified: 2, forced: 1, ungated: 0, followupsOpen: 3, confirmed: 4 }, [])
  check('the strip: five tiles, in order', cells.map((c) => c.label), [...HONESTY_LABELS])
  check('the confirmed tile counts confirmations alone, and is never bad', cells[1], { n: 4, label: "closed on a person's confirmation", bad: false })
  check('the unverified tile does not absorb it', cells[0], { n: 2, label: 'closed without independent proof', bad: true })

  const detail = readFileSync(new URL('../src/views/Detail.tsx', import.meta.url), 'utf8')
  const card = detail.slice(detail.indexOf('function ConfirmationCard'), detail.indexOf('const CONVENTIONS'))
  check('the evidence tab routes a confirmation to its own card', /fallback=\{<ConfirmationCard v=\{v\} \/>\}/.test(detail), true)
  check('the card has its own pill and style', [/p-confirmed/.test(card), /ev-confirmed/.test(card)], [true, true])
  check('the card never says Passed, never the green pill, never run by', [/Passed/.test(card), /p-proven/.test(card), /run by/.test(card)], [false, false, false])
  check('the card prints confirmedText', /confirmedText\(/.test(card), true)
}

console.log('\n── needs you in groups (mcp-fit/7): decide, waiting, blocked-undated ─────────')
{
  const at = (id, group, over = {}) => inboxRow(over.kind ?? 'blocked', 'human', { id, group, ...over })
  const rows = [
    at('w-late', 'waiting', { kind: 'wait', dueAt: '2099-06-01T00:00:00Z' }),
    at('b-undated', 'blocked-undated'),
    at('w-none', 'waiting', { kind: 'wait', dueAt: null }),
    at('q1', 'decide', { kind: 'question' }),
    at('b-held', 'waiting', { dueAt: '2099-06-01T00:00:00Z' }),
    at('w-soon', 'waiting', { kind: 'wait', dueAt: '2099-01-01T00:00:00Z' }),
    at('o1', 'decide', { kind: 'overdue' }),
  ]
  const sections = needsYouSections(rows)
  check('sections: decide, waiting, blocked-undated, in that order', sections.map((s) => s.key), ['decide', 'waiting', 'blocked-undated'])
  check('the section order is the groups order', NEEDS_YOU_GROUPS.map(([k]) => k), ['decide', 'waiting', 'blocked-undated'])
  check('each section counts its rows', sections.map((s) => s.rows.length), [2, 4, 1])
  check('decide keeps the server order', sections[0].rows.map((r) => r.item.id), ['q1', 'o1'])
  check('waiting reads by due, undated last, ties as sent', sections[1].rows.map((r) => r.item.id), ['w-soon', 'w-late', 'b-held', 'w-none'])
  check('an empty section is left out', needsYouSections([at('q1', 'decide')]).map((s) => s.key), ['decide'])
  check('overview card: counts per section, decide first', needsYouCounts(rows).map((c) => c.label), ['2 to decide', '4 waiting', '1 blocked, no date'])

  const old = [inboxRow('question', 'human', { id: 'q' }), inboxRow('blocked', 'human', { id: 'b' })]
  check('no group from an older server: a decision, as before', old.map(rowGroup), ['decide', 'decide'])
  check('an unknown group: a decision', rowGroup(at('x', 'later')), 'decide')
  check('no group: one decide section, the server order kept', needsYouSections(old).map((s) => [s.key, s.rows.map((r) => r.item.id)]), [['decide', ['q', 'b']]])
  check('no group: the card counts them all as decisions', needsYouCounts(old).map((c) => c.label), ['2 to decide'])

  const view = readFileSync(new URL('../src/views/Inbox.tsx', import.meta.url), 'utf8')
  const drawn = view.indexOf('each={sections()}')
  check('the page draws the sections before housekeeping', drawn > 0 && drawn < view.indexOf('Housekeeping for the controller'), true)
  check('arrow keys walk the rows as the sections draw them', /inboxOrder\(sections\(\)\.flatMap/.test(view), true)
  const card = readFileSync(new URL('../src/views/Overview.tsx', import.meta.url), 'utf8')
  check('the overview card prints the section counts', /needsYouCounts\(needsYou\(box\(\)\.rows\)\)/.test(card), true)
}

// ops-feedback/7 (doc 16 §7): a blocked item's chase date, on the item and plan row and in Needs you → waiting.
{
  const ROME = 'Europe/Rome'
  const asOf = '2026-11-15T09:00:00Z'
  const texts = (item, at = asOf) => dateChips(item, ROME, at).map((c) => [c.k, c.text])
  check('follow-up: a blocked item shows its chase date', texts({ followUp: '2026-11-20', status: 'blocked' }), [['follow_up', 'follow up 20 Nov']])
  check('follow-up: once the day has ended in the zone the chase is overdue',
    texts({ followUp: '2026-11-14', status: 'blocked' }), [['overdue', 'chase overdue · follow up 14 Nov']])
  check('follow-up: beside a due, after it', texts({ due: '2026-11-30', followUp: '2026-11-20', status: 'blocked' }),
    [['due', 'due 30 Nov'], ['follow_up', 'follow up 20 Nov']])
  check('follow-up: on a status other than blocked it is not drawn', texts({ followUp: '2026-11-20', status: 'in_progress' }), [])

  const row = (id, over) => inboxRow(over.kind ?? 'blocked', 'human', { id, group: 'waiting', ...over })
  const waiting = needsYouSections([
    row('w-late', { kind: 'wait', dueAt: '2026-12-01T00:00:00Z' }),
    row('b-chase', { followUp: '2026-11-20', followUpAt: '2026-11-20T23:00:00Z', dueAt: '2026-12-31T00:00:00Z' }),
    row('b-none', {}),
  ])[0]
  check('follow-up: waiting reads a blocked row by its chase date, not its due', waiting.rows.map((r) => r.item.id), ['b-chase', 'w-late', 'b-none'])
  check('follow-up: the row names the chase date', cardFacts(row('b', { followUp: '2026-11-20' })), ['chase 2026-11-20'])
}

console.log(failures === 0 ? '\nAll checks passed.' : `\n${failures} check(s) failed.`)
if (failures > 0) process.exitCode = 1
