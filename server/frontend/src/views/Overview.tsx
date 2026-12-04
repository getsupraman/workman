import { For, Index, Show, createSignal } from 'solid-js'
import { A } from '@solidjs/router'
import { setArchived, type Claim, type ProjectOverview, type RunOverview } from '../api.ts'
import * as api from '../api.ts'
import { account, bars, inbox, load, overview, refreshOverview } from '../store.ts'
import { promptChunks, promptScopes, promptsByScope } from '../prompts.ts'
import { CLOSED, barTally, countTitle, counted, refState } from '../state.ts'
import { backlogHref, inboxHref, itemHref, projectHref, runHref } from '../nav.ts'
import { HONESTY_LABELS, forController, honestyCells, needsYou, needsYouCount, needsYouCounts, needsYouSections, openTasks } from '../inbox.ts'
import { byActivity } from '../projects.ts'
import { projectRuns, runRow } from '../lists.ts'
import { UNKNOWN, ago, claimHolder, clock, day, plural, projectName, projectTagline, short } from '../format.ts'
import { membersHref, shareMarker } from '../sharing.ts'
import { CopyRef, Dot, Known, Legend, ProjectName, Segs } from '../ui.tsx'
import { InboxRowView } from './Inbox.tsx'
import { PromptActions, SharedPrompts } from './Prompts.tsx'

const INBOX_SHOWN = 5

export default function Overview() {
  const [showArchived, setShowArchived] = createSignal(false)
  const live = () => (overview()?.projects ?? []).filter((p) => !p.archivedAt).sort(byActivity)
  const archived = () => (overview()?.projects ?? []).filter((p) => p.archivedAt).sort(byActivity)
  // Every card's prompts in one read (one per PROMPTS_MAX ids), not one per card.
  const prompts = load(
    () => promptScopes(overview()),
    async (key) => promptsByScope(await Promise.all(promptChunks(key).map(api.manyPrompts))),
  )

  const sub = () => {
    const o = overview()
    if (o === undefined) return 'Loading…'
    const open = openTasks(o.projects)
    const n = needsYouCount(inbox())
    const projects = `${o.projects.length} ${plural(o.projects.length, 'project')}${
      archived().length > 0 ? ` (${archived().length} archived)` : ''
    }`
    const you =
      n === undefined ? '' : n > 0 ? ` ${n} ${plural(n, 'thing')} ${n === 1 ? 'needs' : 'need'} you.` : ' Nothing needs you.'
    return `${open} ${plural(open, 'task')} open across ${projects}.${you}`
  }

  return (
    <SharedPrompts.Provider value={prompts.data}>
      <div class="page">
        <div class="page-h">
          <div>
            <h1>Overview</h1>
            <div class="sub">{sub()}</div>
          </div>
          <Show when={overview()}>{(o) => <div class="stamp">As of {day(o().asOf)}, {clock(o().asOf)}</div>}</Show>
        </div>

        <div class="stack">
          <div class="grid-2">
            <div class="panel">
              <div class="panel-h">
                <h2>Needs you</h2>
                <span class="n">{needsYouCount(inbox()) ?? UNKNOWN}</span>
                <A class="r" href="/inbox">
                  Open inbox
                </A>
              </div>
              <Known value={inbox()}>
                {(box) => {
                  const human = () => needsYouSections(needsYou(box().rows)).flatMap((s) => s.rows)
                  const counts = () => needsYouCounts(needsYou(box().rows))
                  const chores = () => forController(box().rows).length
                  return (
                    <>
                      <Show when={counts().length > 0}>
                        <div class="inbox-counts">{counts().map((c) => c.label).join(' · ')}</div>
                      </Show>
                      <Index each={human().slice(0, INBOX_SHOWN)} fallback={<div class="empty">Nothing needs you.</div>}>
                        {(row) => <InboxRowView row={row()} asOf={box().asOf} href={inboxHref(row().item.id)} compact />}
                      </Index>
                      <Show when={human().length > INBOX_SHOWN}>
                        <A class="row-more" href="/inbox">
                          +{human().length - INBOX_SHOWN} more in the inbox
                        </A>
                      </Show>
                      <Show when={chores() > 0}>
                        <A class="row-more" href="/inbox">
                          {chores()} housekeeping {plural(chores(), 'item')} for the controller
                        </A>
                      </Show>
                    </>
                  )
                }}
              </Known>
            </div>

            <div class="stack">
              <div class="panel">
                <div class="panel-h">
                  <h2>Working now</h2>
                  <span class="n">{overview()?.workingNow.length ?? UNKNOWN}</span>
                </div>
                <Known value={overview()}>
                  {(o) => (
                    <Index each={o().workingNow} fallback={<div class="empty">No agent holds a claim.</div>}>
                      {(claim) => <ClaimRow claim={claim()} asOf={o().asOf} />}
                    </Index>
                  )}
                </Known>
              </div>

              <div class="panel">
                <div class="counts">
                  <Show
                    when={overview()}
                    fallback={
                      <For each={[...HONESTY_LABELS]}>
                        {(label) => (
                          <div class="count">
                            <strong>{UNKNOWN}</strong>
                            <span>{label}</span>
                          </div>
                        )}
                      </For>
                    }
                  >
                    {(o) => (
                      <For each={honestyCells(o().honesty, o().projects)}>
                        {(cell) => (
                          <div class="count">
                            <strong class={cell.bad ? 'bad' : ''}>{cell.n}</strong>
                            <span>{cell.label}</span>
                          </div>
                        )}
                      </For>
                    )}
                  </Show>
                </div>
              </div>
            </div>
          </div>

          <Known value={overview()} class="panel empty">
            {(o) => (
              <>
                <Index
                  each={live()}
                  fallback={
                    <div class="panel empty">
                      {o().projects.length === 0 ? 'No project has been created yet.' : 'Every project is archived.'}
                    </div>
                  }
                >
                  {(project) => <ProjectPanel project={project()} />}
                </Index>
                <Show when={archived().length > 0}>
                  <button type="button" class="archived-link" aria-expanded={showArchived()} onClick={() => setShowArchived(!showArchived())}>
                    {showArchived()
                      ? `Hide ${archived().length} archived ${plural(archived().length, 'project')}`
                      : `${archived().length} archived ${plural(archived().length, 'project')}`}
                  </button>
                  <Show when={showArchived()}>
                    <Index each={archived()}>{(project) => <ProjectPanel project={project()} />}</Index>
                  </Show>
                </Show>
              </>
            )}
          </Known>

          <Legend />
        </div>
      </div>
    </SharedPrompts.Provider>
  )
}

function ClaimRow(props: { claim: Claim; asOf: string }) {
  const c = () => props.claim
  const lease = () =>
    c().unattended && c().unattendedSince
      ? `unattended ${ago(c().unattendedSince!, props.asOf)} · resume or take over`
      : c().expired
        ? `lease expired ${ago(c().expiresAt, props.asOf)}`
        : `lease ends ${ago(c().expiresAt, props.asOf)}`

  return (
    <A class="row" href={itemHref(c().item, c().run)}>
      <Dot k={c().expired ? 'stop' : 'doing'} />
      <div>
        <div class="row-t">{c().item.title}</div>
        <div class="row-m">
          <span class="who">{c().unattended ? `was ${claimHolder(c())}` : claimHolder(c())}</span> · {c().item.qualifiedRef} <CopyRef item={c().item} />·{' '}
          {c().tree ? `${c().tree} · ` : ''}
          {lease()}
        </div>
      </div>
      <span />
    </A>
  )
}

/** One project's card — the overview's panel, and the whole of the project page. */
export function ProjectPanel(props: { project: ProjectOverview }) {
  const tagline = () => projectTagline(props.project.item)
  const open = () => projectRuns(props.project).open
  const closed = () => projectRuns(props.project).closed
  const [showClosed, setShowClosed] = createSignal(false)

  return (
    <div class={`panel runs${props.project.archivedAt ? ' archived' : ''}`}>
      <div class="proj-h">
        <div>
          <h2>
            <A href={projectHref(props.project.item.id)}>
              <ProjectName project={props.project.item} />
            </A>{' '}
            <CopyRef item={props.project.item} />
          </h2>
          <Show when={tagline()}>
            <div class="strip-m">{tagline()}</div>
          </Show>
          <Show when={props.project.archivedAt}>{(at) => <div class="strip-m">Archived {day(at())}</div>}</Show>
        </div>
        <span class="n">
          {open().length} open, {closed().length} closed
        </span>
        <ShareMark project={props.project} />
        <A class="backlink" href={backlogHref(props.project.item.id)}>
          Backlog
        </A>
        <ArchiveControl project={props.project} />
        <PromptActions scope={props.project.item.id} />
      </div>
      <Index each={open()} fallback={<Show when={closed().length === 0}><div class="empty">No runs yet.</div></Show>}>
        {(run) => <RunStrip run={run()} />}
      </Index>
      <Show when={closed().length > 0}>
        <button type="button" class="row-more runs-more" aria-expanded={showClosed()} onClick={() => setShowClosed(!showClosed())}>
          {showClosed()
            ? `Hide ${closed().length} closed ${plural(closed().length, 'run')}`
            : `Show ${closed().length} closed ${plural(closed().length, 'run')}`}
        </button>
        <Show when={showClosed()}>
          <Index each={closed()}>{(run) => <RunStrip run={run()} />}</Index>
        </Show>
      </Show>
    </div>
  )
}

/**
 * Who shares the project, as one quiet marker: Private, Shared with N, or Open to the workspace. Hover or focus
 * names the members from the overview's own `sharing`, with no call per card; it opens the project's Members panel.
 */
function ShareMark(props: { project: ProjectOverview }) {
  const marker = () => shareMarker(props.project.sharing, account()?.user.name)
  return (
    <A
      class={`share share-${marker().k}`}
      href={membersHref(props.project.item.id)}
      data-tip={marker().detail}
      aria-label={`${marker().label}. ${marker().detail} Manage members`}
    >
      {marker().label}
    </A>
  )
}

/**
 * The operator's archive switch. Archiving asks first and says what it does; unarchiving only
 * brings the project back, so it does not.
 */
function ArchiveControl(props: { project: ProjectOverview }) {
  const [confirming, setConfirming] = createSignal(false)
  const [busy, setBusy] = createSignal(false)
  const [error, setError] = createSignal<string>()

  const write = async (archived: boolean) => {
    setBusy(true)
    setError(undefined)
    try {
      await setArchived(props.project.item.id, archived)
      setConfirming(false)
      await refreshOverview()
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : String(failure))
    } finally {
      setBusy(false)
    }
  }

  return (
    <>
      <Show
        when={props.project.archivedAt}
        fallback={
          <button type="button" class="proj-act" disabled={busy() || confirming()} onClick={() => setConfirming(true)}>
            Archive
          </button>
        }
      >
        <button type="button" class="proj-act" disabled={busy()} onClick={() => void write(false)}>
          Unarchive
        </button>
      </Show>
      <Show when={confirming()}>
        <div class="confirm" role="alertdialog" aria-label={`Archive ${projectName(props.project.item)}?`}>
          <p>
            Archive <strong>{projectName(props.project.item)}</strong>? It leaves the sidebar's active lists and this
            overview, behind <em>Archived</em>. Nothing is deleted: agents still open it by its ref and its repo, new work
            for it unarchives it, and you can unarchive it here at any time.
          </p>
          <div class="confirm-b">
            <button type="button" class="proj-act danger" disabled={busy()} onClick={() => void write(true)}>
              Archive
            </button>
            <button type="button" class="proj-act" disabled={busy()} onClick={() => setConfirming(false)}>
              Cancel
            </button>
          </div>
        </div>
      </Show>
      <Show when={error()}>{(message) => <div class="failure confirm-err">Couldn't change it: {message()}</div>}</Show>
    </>
  )
}

function RunStrip(props: { run: RunOverview }) {
  const bar = () => bars()[props.run.item.id]
  const t = () => {
    const b = bar()
    return b ? barTally(b.leaves) : undefined
  }
  const closed = () => CLOSED.has(props.run.item.status)

  const meta = () => {
    const holding = bar()?.holder
    if (holding) {
      return (
        <>
          <span class="who">{claimHolder({ heldBySession: holding.session, session: null, role: holding.role })}</span> is on{' '}
          {holding.item.qualifiedRef} <CopyRef item={holding.item} />
        </>
      )
    }
    const status = props.run.item.status
    if (status === 'done') {
      const closedAt = bar()?.closedAt
      return closedAt ? `Closed ${day(closedAt)}` : 'Closed'
    }
    if (status === 'cancelled' || status === 'superseded') return refState(props.run.item).label
    const tt = t()
    return tt ? `${tt.idle + tt.wait} open` : `${props.run.rollup.open} open`
  }

  return (
    <A class={`strip${closed() ? ' closed' : ''}`} href={runHref(props.run.item.id)} data-row={runRow(props.run)}>
      <div>
        <div class="strip-t" title={props.run.item.title}>
          {short(props.run.item.title)}
        </div>
        <div class="strip-m">
          <span class="item-ref">{props.run.item.qualifiedRef}</span>
          <CopyRef item={props.run.item} />
          {meta()}
        </div>
      </div>
      <Show when={t()} fallback={<div class="segs" />}>
        {(tt) => <Segs leaves={tt().leaves} />}
      </Show>
      <div class="strip-n" title={countTitle(t() ?? counted(props.run.rollup), props.run.rollup.notCounted)}>
        <strong>{(t() ?? counted(props.run.rollup)).done}</strong>
        <span> / {(t() ?? counted(props.run.rollup)).total}</span>
      </div>
    </A>
  )
}
