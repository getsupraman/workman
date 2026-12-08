import { createSignal } from 'solid-js'
import type { InviteView, PasswordChange, ResetView } from './admin.ts'
import type { ConnectedApps, RevokedApp } from './apps.ts'
import type { AppInfo, SessionTenant } from './connect.ts'
import type { Sharing } from './sharing.ts'

/** doc 10 — the frozen v1 shapes, as `Workman.Api/App/V1/V1Contract.cs` serialises them. */
export type ItemRef = {
  id: string
  ref: string
  qualifiedRef: string
  kind: string
  title: string
  status: string
  /** `project/run/ref`: what every copy button copies. */
  fullRef: string
}

export type Rollup = {
  total: number
  done: number
  inProgress: number
  review: number
  blocked: number
  open: number
  cancelled: number
  superseded: number
  /** Unclosed findings anywhere below: never part of `total`. */
  findingsOpen: number
  /** What is open below but outside `total` (mcp-fit/5); absent from a server before it. */
  notCounted?: NotCounted
}

/** The open waits and findings a rollup leaves out of its "X of Y". */
export type NotCounted = { waits: number; findings: number }

export type Session = {
  id: string
  name: string
  role: string
  tree: string | null
  lastSeenAt: string
}

/** One row of `/api/v1/sessions`: the session in full, what it holds, and its token. */
export type SessionDetail = Session & {
  externalRole: string | null
  origin: string | null
  launchedBy: string | null
  claudeSessionId: string | null
  cwd: string | null
  client: string | null
  firstSeenAt: string
}

/** `none` is a session only ever named by header. */
export type TokenState = 'none' | 'live' | 'revoked' | 'expired'

export type SessionHolding = { session: SessionDetail; claims: Claim[]; token: TokenState }

export type Sessions = { asOf: string; seq: number; sessions: SessionHolding[] }

export type Released = { sessionId: string; name: string; releasedAs: string }

export type Claim = {
  item: ItemRef
  run: ItemRef | null
  session: Session | null
  agent: string
  role: string
  tree: string | null
  acquiredAt: string
  heartbeatAt: string
  expiresAt: string
  expired: boolean
  /** The holding session's name; null when the claim was taken without one. */
  heldBySession?: string | null
  /** doc 16 §2: the item is still in progress and no live lease holds it. This claim is its last holder's. */
  unattended?: boolean
  /** When that last lease lapsed; null unless unattended. */
  unattendedSince?: string | null
}

export type JournalEvent = {
  seq: number
  at: string
  item: ItemRef | null
  run: ItemRef | null
  session: Session | null
  actor: string
  role: string
  kind: string
  summary: string | null
  /** On a `refused` event only: how many identical refusals it stands for (doc 16 §4). */
  count?: number
}

/**
 * `confirmed`: closed on a person's confirmation, counted in neither `doneUnverified` nor as verified (C343).
 * `substitute`, `inherited`: closed on another command or on another item's verification (doc 16 §3), never planned passes.
 */
export type Honesty = {
  doneUnverified: number
  forced: number
  ungated: number
  followupsOpen: number
  confirmed: number
  substitute?: number
  inherited?: number
}

/** What a verification observed (doc 16 §3). A server before it sends none, which reads as planned. */
export type Basis = 'planned' | 'substitute' | 'confirmed' | 'inherited'

export type RunOverview = {
  item: ItemRef
  rollup: Rollup
  branch: string | null
  worktree: string | null
  activeClaims: number
  lastEventAt: string | null
  inboxCount: number
  lastVerification: { passed: boolean; at: string; confirmed?: boolean } | null
}

export type ProjectOverview = {
  item: ItemRef
  rollup: Rollup
  runs: RunOverview[]
  archivedAt: string | null
  lastActivityAt: string | null
  openRuns: number
  sharing: Sharing
}

export type Overview = {
  asOf: string
  seq: number
  projects: ProjectOverview[]
  workingNow: Claim[]
  inboxCount: number
  honesty: Honesty
}

/** `confirmedBy` is set when the latest evidence is a person's confirmation, which is never a passed run. */
export type Verification = { passed: boolean; runBy: string; at: string; confirmedBy?: string | null; basis?: Basis }

export type BoardRow = {
  item: ItemRef
  parentId: string | null
  depth: number
  seq: string
  hasChildren: boolean
  resolution: string | null
  priority: number
  severity: string | null
  criteria: { checked: number; total: number }
  rollup: Rollup | null
  claim: Claim | null
  commit: string | null
  verification: Verification | null
  blockedBy: ItemRef[]
  flags: string[]
  openedAt: string
  startedAt: string | null
  closedAt: string | null
  /** deadlines/6: as written, a day `YYYY-MM-DD` or an instant in UTC; null without one. */
  due?: string | null
  notBefore?: string | null
  /** Closed as done after its due. */
  late?: boolean
  /** Times the due moved later. */
  slips?: number
  /** doc 16 §7: a blocked item's chase date, as written; null on every other. */
  followUp?: string | null
}

export type Board = {
  asOf: string
  seq: number
  run: ItemRef
  project: ItemRef | null
  intent: string | null
  branch: string | null
  worktree: string | null
  rollup: Rollup
  rows: BoardRow[]
}

export type Boards = {
  asOf: string
  seq: number
  boards: Board[]
}

/** One counted item of a `/bars` run, with the inputs `state()` takes; gone ones included, as `tally()` counts them. */
export type BarLeaf = {
  id: string
  qualifiedRef: string
  title: string
  kind: string
  status: string
  resolution: string | null
  claimExpired: boolean
  /** The latest verification passed and was not the worker's own. */
  proof: boolean
  /** The qualified refs of the open items that block it. */
  waitingOn: string[]
  /** The latest evidence is a person's confirmation: not proof, and not its absence either. */
  confirmed?: boolean
  /** The latest evidence is a substitute or an inherited verification: not a planned pass (doc 16 §3). */
  deviation?: 'substitute' | 'inherited' | null
}

/** What a run's bar draws: its leaves in board order, the first row holding a claim, and the run's close. */
export type RunBars = {
  run: string
  closedAt: string | null
  holder: { item: ItemRef; session: string | null; role: string } | null
  leaves: BarLeaf[]
}

export type Bars = { asOf: string; seq: number; runs: RunBars[] }

export type Report = {
  attempt: number
  session: Session | null
  agent: string | null
  startedAt: string
  endedAt: string | null
  status: string
  files: string[]
  verify: string | null
  redCheck: string | null
  deviations: string | null
  risks: string | null
  notDone: string | null
  at: string
}

export type VerificationRecord = {
  command: string | null
  resultLine: string
  passed: boolean
  runBy: string
  session: Session | null
  redCheck: string | null
  at: string
  /** A confirmation by a person: who, and their words (`resultLine` holds the same words). */
  confirmedBy?: string | null
  quote?: string | null
  /** doc 16 §3: a substitute names its `reason`; an inherited one its source in `inheritedFrom`, and its reason. */
  basis?: Basis
  reason?: string | null
  inheritedFrom?: string | null
}

export type Note = {
  id: string
  kind: string
  body: string
  from: ItemRef | null
  to: ItemRef | null
  consumedAt: string | null
  createdAt: string
  session: Session | null
}

export type ItemPage = {
  asOf: string
  seq: number
  item: ItemRef
  path: ItemRef[]
  intent: string | null
  verifyCmd: string | null
  /** The check is one a person makes, set explicitly with work_update (never read from the text). */
  verifyManual?: boolean
  riskTags: string[]
  priority: number
  severity: string | null
  source: string | null
  resolution: string | null
  closedBy: string | null
  openedAt: string
  startedAt: string | null
  closedAt: string | null
  criteria: { id: string; text: string; checked: boolean; evidence: string | null; checkedAt: string | null }[]
  claim: Claim | null
  reports: Report[]
  verifications: VerificationRecord[]
  artifacts: { kind: string; value: string; at: string }[]
  children: { item: ItemRef; criteria: { checked: number; total: number } }[]
  findings: { item: ItemRef; severity: string | null; source: string | null }[]
  notes: Note[]
  links: { out: { type: string; item: ItemRef }[]; in: { type: string; item: ItemRef }[] }
  assumptions: { ref: string; text: string; status: string; revisitWhen: ItemRef | null }[]
  events: JournalEvent[]
  eventsHasMore: boolean
  imported?: { path: string; anchor: string | null; why: string; importedBy: string; session: Session | null; at: string } | null
  due?: string | null
  notBefore?: string | null
  late?: boolean
  slips?: number
  followUp?: string | null
}

export type InboxRow = {
  key: string
  kind: string
  item: ItemRef
  run: ItemRef | null
  what: string
  since: string
  call: string
  /** `human`: question, blocked. Every other kind is housekeeping for the controller. */
  audience: 'human' | 'controller'
  /** The one fact a person needs, one plain line. */
  detail: string | null
  actor: string | null
  tree: string | null
  target: ItemRef | null
  count: number
  url: string | null
  /** mcp-fit/7: decide, waiting, blocked-undated or housekeeping. Absent from an older server. */
  group?: string
  /** The due the row is read by (a waiting row's wait's), as written; and the instant it ends. */
  due?: string | null
  dueAt?: string | null
  /** doc 16 §7: a blocked row's own chase date, as written, and the instant it ends. */
  followUp?: string | null
  followUpAt?: string | null
}

export type InboxGroupCounts = { decide: number; waiting: number; blockedUndated: number; housekeeping: number }

export type Inbox = { asOf: string; seq: number; rows: InboxRow[]; groups?: InboxGroupCounts }

/** doc 10 `GET /api/v1/agenda`: one row of its three lists. */
export type AgendaRow = {
  item: ItemRef
  status: string
  due: string | null
  notBefore: string | null
  /** The instant the due is read as in the workspace's zone. */
  dueEnd: string | null
  readySince: string | null
  holder: string | null
  blockers: ItemRef[]
}

export type Agenda = {
  asOf: string
  seq: number
  /** The workspace's time zone (IANA). */
  zone: string
  until: string
  since: string
  scope: ItemRef | null
  overdue: AgendaRow[]
  due: AgendaRow[]
  actionable: AgendaRow[]
}

/** doc 10 `GET /api/v1/calendar`: one dated item, open or done. */
export type CalendarRow = {
  item: ItemRef
  kind: string
  status: string
  due: string | null
  notBefore: string | null
  /** The instant the due is read as in the workspace's zone. */
  dueEnd: string | null
  notBeforeStart: string | null
  /** Done at or after its due end; an open item past due is `dueEnd < asOf`, for the client to mark. */
  late: boolean
  closedAt: string | null
  holder: string | null
  blockers: ItemRef[]
}

export type Calendar = {
  asOf: string
  seq: number
  zone: string
  from: string
  to: string
  scope: ItemRef | null
  items: CalendarRow[]
}

export type JournalPage = { asOf: string; seq: number; cursor: number; hasMore: boolean; events: JournalEvent[] }

export type Backlog = {
  asOf: string
  seq: number
  run: ItemRef | null
  groups: { origin: ItemRef | null; items: ItemRef[] }[]
}

/** One prompt action (doc 13): the whole text a fresh session is started with. */
export type Prompt = { key: string; label: string; count: number | null; text: string }

export type Prompts = { asOf: string; seq: number; scope: ItemRef; prompts: Prompt[] }

/** `/api/v1/prompts?scopes=`: each scope asked for and seen, in the order asked, with what `scope=` returns for it. */
export type ManyPrompts = { asOf: string; seq: number; scopes: { scope: ItemRef; prompts: Prompt[] }[] }

/** `ref`: the query is the item's ref (resolve's rule); `prefix`: its ref starts with it; `text`: full text. */
export type SearchMatch = 'ref' | 'prefix' | 'text'

export type SearchHit = {
  item: ItemRef
  run: ItemRef | null
  project: ItemRef | null
  match: SearchMatch
  /** The matching fragment of the intent or title, plain text; only on a `text` hit. */
  snippet: string | null
}

export type Search = { asOf: string; seq: number; hits: SearchHit[] }

/**
 * Whether the cookie is good. Flipped by any 401, which is the only signal the API gives: the
 * session cookie is httponly, so the document cannot read it and asking is the only way to know.
 */
const [signedIn, setSignedIn] = createSignal(true)
export { signedIn }

export class Unauthorized extends Error {
  constructor() {
    super('not signed in')
  }
}

export class NotFound extends Error {
  constructor(path: string) {
    super(`${path} → 404`)
  }
}

async function get(path: string): Promise<Response> {
  const response = await fetch(path, { credentials: 'same-origin' })

  if (response.status === 401) {
    setSignedIn(false)
    throw new Unauthorized()
  }

  if (response.status === 404) throw new NotFound(path)
  if (!response.ok) throw new Error(`${path} → ${response.status}`)

  setSignedIn(true)
  return response
}

const json = async <T,>(path: string): Promise<T> => (await get(path)).json() as Promise<T>

const id = (value: string) => encodeURIComponent(value)

export const overview = () => json<Overview>('/api/v1/overview')

export const board = (run: string) => json<Board>(`/api/v1/runs/${id(run)}/board`)

/** Every unarchived run's board without `runs`; with it, those runs' boards, an unknown id left out. */
export const boards = (runs?: string[]) =>
  json<Boards>(runs ? `/api/v1/boards?runs=${runs.map(id).join(',')}` : '/api/v1/boards')

/** The bars of every unarchived run without `runs`; with it, those runs', an unknown id left out (as `boards`). */
export const bars = (runs?: string[]) =>
  json<Bars>(runs ? `/api/v1/bars?runs=${runs.map(id).join(',')}` : '/api/v1/bars')

export const item = (item: string) => json<ItemPage>(`/api/v1/items/${id(item)}`)

/** `text/plain`, and it stays text all the way to the `<pre>`. Never parsed, never re-encoded. */
export const brief = async (item: string): Promise<string> =>
  (await get(`/api/v1/items/${id(item)}/brief?for=resume`)).text()

/** Every rule in the item's scope, unclipped: what the brief's `read work://workspace/conventions` names. */
export const conventions = async (item: string): Promise<string> =>
  (await get(`/api/v1/items/${id(item)}/conventions`)).text()

export const inbox = () => json<Inbox>('/api/v1/inbox')

/** `until` is a day `YYYY-MM-DD`, read as the end of that day in the workspace's zone; `since` defaults to this morning there. */
export const agenda = (until: string) => json<Agenda>(`/api/v1/agenda?until=${id(until)}`)

/** Every dated item, open and done, whose due or not_before falls in the days `from`..`to` (inclusive, in the workspace's zone; 100 days at most). */
export const calendar = (from: string, to: string) => json<Calendar>(`/api/v1/calendar?from=${id(from)}&to=${id(to)}`)

export const journal = (limit: number) => json<JournalPage>(`/api/v1/journal?limit=${limit}`)

export const backlog = (project: string) => json<Backlog>(`/api/v1/backlog?project=${id(project)}`)

export const prompts = (scope: string) => json<Prompts>(`/api/v1/prompts?scope=${id(scope)}`)

/** Many scopes' prompts in one read; the server refuses more than `PROMPTS_MAX` ids (`prompts.ts` splits for it). */
export const manyPrompts = (scopes: string[]) => json<ManyPrompts>(`/api/v1/prompts?scopes=${scopes.map(id).join(',')}`)

export const sessions = () => json<Sessions>('/api/v1/sessions')

export const search = (q: string) => json<Search>(`/api/v1/search?q=${id(q)}`)

/**
 * A dashboard write (doc 10). The header is the cross-site guard: a form on another site cannot
 * send it, and the server refuses the write without it. A refusal throws the server's own words.
 */
async function write(path: string): Promise<Response> {
  const response = await fetch(path, {
    method: 'POST',
    credentials: 'same-origin',
    headers: { 'X-Workman-Write': '1' },
  })

  if (response.status === 401) {
    setSignedIn(false)
    throw new Unauthorized()
  }

  if (!response.ok) {
    const body = (await response.json().catch(() => null)) as { error?: string } | null
    throw new Error(body?.error ?? `${path} → ${response.status}`)
  }

  return response
}

/** A dashboard write with a JSON body and any method; a refusal throws the server's own words, as `write` does. */
async function send(method: 'POST' | 'PUT' | 'PATCH' | 'DELETE', path: string, body?: unknown): Promise<Response> {
  const response = await fetch(path, {
    method,
    credentials: 'same-origin',
    headers: { 'X-Workman-Write': '1', ...(body === undefined ? {} : { 'Content-Type': 'application/json' }) },
    body: body === undefined ? undefined : JSON.stringify(body),
  })

  if (response.status === 401) {
    setSignedIn(false)
    throw new Unauthorized()
  }

  if (!response.ok) {
    const answer = (await response.json().catch(() => null)) as { error?: string } | null
    throw new Error(answer?.error ?? `${path} → ${response.status}`)
  }

  return response
}

/** `GET /api/session/me`: who the cookie is, and whether the Admin page is theirs. */
export type SessionUser = { id: string; name: string; systemAdmin: boolean; administers: boolean }

export const me = () => json<SessionUser>('/api/session/me')

export type AdminTenant = {
  id: string
  slug: string
  createdAt: string
  members: number
  admins: number
  pendingInvites: number
  current: boolean
}

export type AdminMember = {
  userId: string
  name: string
  role: string
  systemAdmin: boolean
  joinedAt: string
  disabledAt: string | null
}

export type AdminUser = {
  id: string
  name: string
  systemAdmin: boolean
  createdAt: string
  disabledAt: string | null
  tenants: { id: string; slug: string; role: string }[]
}

export type PendingInvite = { id: string; role: string; createdBy: string | null; createdAt: string; expiresAt: string }

/** The only answer that carries the token: the server keeps its hash, so it cannot be shown again. */
export type CreatedInvite = { id: string; token: string; url: string; role: string; tenant: string; expiresAt: string }

export const adminTenants = () => json<AdminTenant[]>('/api/admin/tenants')

export const adminMembers = (tenant: string) => json<AdminMember[]>(`/api/admin/tenants/${id(tenant)}/members`)

export const adminInvites = (tenant: string) => json<PendingInvite[]>(`/api/admin/tenants/${id(tenant)}/invites`)

export const adminUsers = () => json<AdminUser[]>('/api/admin/users')

export const createTenant = async (slug: string): Promise<AdminTenant> =>
  (await send('POST', '/api/admin/tenants', { slug })).json() as Promise<AdminTenant>

export async function setMemberRole(tenant: string, user: string, role: string): Promise<void> {
  await send('PUT', `/api/admin/tenants/${id(tenant)}/members/${id(user)}`, { role })
}

export async function removeMember(tenant: string, user: string): Promise<void> {
  await send('DELETE', `/api/admin/tenants/${id(tenant)}/members/${id(user)}`)
}

export const createInvite = async (tenant: string, role: string): Promise<CreatedInvite> =>
  (await send('POST', `/api/admin/tenants/${id(tenant)}/invites`, { role })).json() as Promise<CreatedInvite>

export async function revokeInvite(tenant: string, invite: string): Promise<void> {
  await send('DELETE', `/api/admin/tenants/${id(tenant)}/invites/${id(invite)}`)
}

export async function setUserDisabled(user: string, disabled: boolean): Promise<void> {
  await send('POST', `/api/admin/users/${id(user)}/${disabled ? 'disable' : 'enable'}`)
}

/** An answer from a public page's call: the body when it is JSON, the server's error when it is one; status 0 is none. */
export type Answer<T> = { status: number; body: T | null; error: string | null }

async function answer<T>(request: Promise<Response>): Promise<Answer<T>> {
  try {
    const response = await request
    const parsed = (await response.json().catch(() => null)) as (T & { error?: string }) | null
    return response.ok
      ? { status: response.status, body: parsed, error: null }
      : { status: response.status, body: null, error: parsed?.error ?? null }
  } catch {
    return { status: 0, body: null, error: null }
  }
}

/** The invite page's read: what the link joins, and who would accept it. No session needed. */
export const inviteInfo = (token: string) =>
  answer<InviteView>(fetch(`/api/invite/${id(token)}`, { credentials: 'same-origin' }))

/** Accepts as the signed-in user when there is one (the body is then ignored), else as a new user. */
export const acceptInvite = (token: string, body: { name: string; password: string } | null) =>
  answer<{ name: string; tenantId: string }>(
    fetch(`/api/invite/${id(token)}/accept`, {
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json', 'X-Workman-Write': '1' },
      body: JSON.stringify(body ?? {}),
    }),
  )

/** Ends this browser's session; the dashboard falls back to its sign-in gate, a public page reloads itself. */
export async function signOut(): Promise<void> {
  await fetch('/api/session', { method: 'DELETE', credentials: 'same-origin' }).catch(() => undefined)
  setSignedIn(false)
}

/** The only answer that carries a reset token: the server keeps its hash. */
export type CreatedReset = { userId: string; name: string; token: string; url: string; expiresAt: string }

export const createResetLink = async (user: string): Promise<CreatedReset> =>
  (await send('POST', `/api/admin/users/${id(user)}/reset-link`)).json() as Promise<CreatedReset>

/**
 * `POST /api/session/password`. A wrong current password is sign-in's bare 401, the same status a lapsed
 * session gets, so a 401 asks whether the session is still there before it says which one it was.
 */
export async function changePassword(current: string, next: string): Promise<PasswordChange> {
  const response = await fetch('/api/session/password', {
    method: 'POST',
    credentials: 'same-origin',
    headers: { 'Content-Type': 'application/json', 'X-Workman-Write': '1' },
    body: JSON.stringify({ current, next }),
  })

  if (response.status === 204) return { k: 'ok' }
  if (response.status === 429) return { k: 'throttled' }
  if (response.status === 401) {
    if (await hasSession()) return { k: 'wrong' }
    setSignedIn(false)
    throw new Unauthorized()
  }

  const body = (await response.json().catch(() => null)) as { error?: string } | null
  return { k: 'refused', error: body?.error ?? `The password was not changed (${response.status}).` }
}

/** The reset page's read: whose password the link sets. No session needed. */
export const resetInfo = (token: string) =>
  answer<ResetView>(fetch(`/api/reset/${id(token)}`, { credentials: 'same-origin' }))

/** Sets the new password; every session of that user ends, this browser's too. */
export const useReset = (token: string, password: string) =>
  answer<{ name: string }>(
    fetch(`/api/reset/${id(token)}`, {
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json', 'X-Workman-Write': '1' },
      body: JSON.stringify({ password }),
    }),
  )

/** `/api/projects/{id}/members` (doc 10, outside v1): a member of the project or a workspace admin, else 404. */
export type ProjectMember = { userId: string; name: string; addedAt: string; addedBy: string | null; disabledAt: string | null }

export type ProjectCandidate = { userId: string; name: string; disabledAt: string | null }

export type ProjectMembers = {
  projectId: string
  ref: string
  everyone: boolean
  members: ProjectMember[]
  candidates: ProjectCandidate[]
}

export const projectMembers = (project: string) => json<ProjectMembers>(`/api/projects/${id(project)}/members`)

/** One member of the workspace, or with `'all'` every one not in yet. */
export const addProjectMember = async (project: string, who: string | 'all'): Promise<ProjectMembers> =>
  (await send('POST', `/api/projects/${id(project)}/members`, who === 'all' ? { all: true } : { userId: who })).json() as Promise<ProjectMembers>

/** The 409 for the project's last member throws the server's own words. */
export async function removeProjectMember(project: string, user: string): Promise<void> {
  await send('DELETE', `/api/projects/${id(project)}/members/${id(user)}`)
}

export async function setArchived(project: string, archived: boolean): Promise<void> {
  await write(`/api/projects/${id(project)}/${archived ? 'archive' : 'unarchive'}`)
}

/** `/api/admin/tenants/{id}/settings`: the workspace's time zone, in which a date-only due is read. */
export type TenantSettings = { timezone: string }

export const tenantSettings = (tenant: string) => json<TenantSettings>(`/api/admin/tenants/${id(tenant)}/settings`)

/** A name the server does not know is a 400 whose words the field shows. */
export const setTenantTimezone = async (tenant: string, timezone: string): Promise<TenantSettings> =>
  (await send('PATCH', `/api/admin/tenants/${id(tenant)}/settings`, { timezone })).json() as Promise<TenantSettings>

/** `GET /api/session/calendar`: whether the user has a feed in this workspace, never its token. */
export type CalendarFeed = { exists: boolean; createdAt: string | null }

/** The only answer that carries the feed's token: the server keeps its hash. */
export type CreatedFeed = { token: string; url: string; createdAt: string }

export const calendarFeed = () => json<CalendarFeed>('/api/session/calendar')

/** A new URL; the old one, if any, stops working. */
export const createCalendarFeed = async (): Promise<CreatedFeed> =>
  (await send('POST', '/api/session/calendar')).json() as Promise<CreatedFeed>

export async function revokeCalendarFeed(): Promise<void> {
  await send('DELETE', '/api/session/calendar')
}

/** The signed-in user's OAuth approvals in this workspace (doc 13). */
export const connectedApps = () => json<ConnectedApps>('/api/session/apps')

/** Ends the approval, every token under it and the agent sessions minted with them. */
export const revokeApp = async (app: string): Promise<RevokedApp> =>
  (await write(`/api/session/apps/${id(app)}/revoke`)).json() as Promise<RevokedApp>

/** Frees the session's name for the next mint; the row stays, renamed, for its history (doc 11). */
export const releaseSession = async (session: string): Promise<Released> =>
  (await write(`/api/sessions/${id(session)}/release`)).json() as Promise<Released>

/** `throttled` is the sign-in rate limit (429); `rejected` never says which field was wrong. */
export type SignInResult = 'ok' | 'rejected' | 'throttled'

export async function signIn(username: string, password: string): Promise<SignInResult> {
  const response = await fetch('/api/session', {
    method: 'POST',
    credentials: 'same-origin',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ username, password }),
  })

  if (response.status === 204) {
    setSignedIn(true)
    return 'ok'
  }

  return response.status === 429 ? 'throttled' : 'rejected'
}

/** Whether the dashboard cookie is there, without touching the store. */
export async function hasSession(): Promise<boolean> {
  const response = await fetch('/api/session', { credentials: 'same-origin' })
  return response.status === 204
}

/** The workspaces the signed-in user may enter, the session's marked current; a status of 0 is no answer at all. */
export async function sessionTenants(): Promise<{ status: number; tenants: SessionTenant[] | null }> {
  try {
    const response = await fetch('/api/session/tenants', { credentials: 'same-origin' })
    return { status: response.status, tenants: response.ok ? ((await response.json()) as SessionTenant[]) : null }
  } catch {
    return { status: 0, tenants: null }
  }
}

/**
 * Moves the session to another workspace the user may enter. Null when it moved; otherwise the server's own
 * words. A dashboard write, so it carries the write header (doc 10).
 */
export async function switchTenant(id: string): Promise<string | null> {
  try {
    const response = await fetch('/api/session/tenant', {
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json', 'X-Workman-Write': '1' },
      body: JSON.stringify({ id }),
    })
    if (response.status === 204) return null
    const body = (await response.json().catch(() => null)) as { error?: string } | null
    return body?.error ?? `Workman could not switch the workspace (${response.status}). Reload the page to try again.`
  } catch {
    return 'Workman did not answer. Check that it is running, then reload this page.'
  }
}

/** The consent page's client; a status of 0 is no answer at all. */
export async function appInfo(search: string): Promise<{ status: number; info: AppInfo | null }> {
  const params = new URLSearchParams(search)
  const query = new URLSearchParams()
  for (const key of ['client_id', 'redirect_uri']) {
    const value = params.get(key)
    if (value !== null) query.set(key, value)
  }

  try {
    const response = await fetch(`/connect/app-info?${query}`, { credentials: 'same-origin' })
    return { status: response.status, info: response.ok ? ((await response.json()) as AppInfo) : null }
  } catch {
    return { status: 0, info: null }
  }
}
