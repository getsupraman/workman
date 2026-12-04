import { For, Show, createEffect, createMemo, createSignal, on as onChange, onCleanup, onMount, type ParentProps } from 'solid-js'
import { A, useLocation, useNavigate } from '@solidjs/router'
import { account, bars, failure, inbox, overview } from './store.ts'
import { needsYouCount } from './inbox.ts'
import { link } from './live.ts'
import { setTheme, themeChoice } from './theme.ts'
import { THEME_CHOICES, headerFacts, liveLabel, menuStep } from './account.ts'
import { barTally, countTitle, counted } from './state.ts'
import { ACCOUNT, ADMIN, projectHref, runHref } from './nav.ts'
import { clock, short } from './format.ts'
import { ProjectName, TipLayer, tipFor } from './ui.tsx'
import {
  ActivityIcon,
  AdminIcon,
  AgendaIcon,
  InboxIcon,
  KeyboardIcon,
  MenuIcon,
  OverviewIcon,
  SearchIcon,
  SessionsIcon,
  SignOutIcon,
  UserIcon,
} from './icons.tsx'
import { Brand, BrandIcon } from './brand.tsx'
import { PHONE_QUERY, closesOnMove, pageName } from './menu.ts'
import { showSwitcher } from './admin.ts'
import { switchFailure, switchWorkspace } from './tenant.ts'
import Palette, { openPalette } from './Palette.tsx'
import KeyHelp, { openKeyHelp } from './KeyHelp.tsx'
import { chordLabel } from './palette.ts'
import { archivedOpen, setArchivedOpen } from './archived.ts'
import { openRuns, runMove, runOnPath, sideProjects, sideRuns, step } from './listnav.ts'
import { useDocumentKeys } from './listkeys.ts'
import { signOut, type ProjectOverview, type RunOverview } from './api.ts'

export default function Shell(props: ParentProps) {
  const location = useLocation()
  const on = (path: string) => location.pathname === path
  const [query, setQuery] = createSignal('')
  const searching = () => query().trim() !== ''
  const archivedShown = () => archivedOpen() || searching()
  const groups = createMemo(() => {
    const o = overview()
    return o ? sideProjects(o.projects, o.asOf, query()) : null
  })

  // Alt+ArrowDown / Alt+ArrowUp: the next / previous run as the sidebar lists them.
  const navigate = useNavigate()
  useDocumentKeys((e, typing, modal) => {
    const m = runMove(e, typing, modal)
    const g = groups()
    if (m === null || g === null) return false
    const runs = sideRuns(g, archivedShown())
    const here = runOnPath(location.pathname)
    const to = step(runs, runs.find((r) => r.item.id === here), m)
    if (to && to.item.id !== here) navigate(runHref(to.item.id))
    return true
  })

  // The page scrolls inside <main>, which the router's own scroll-to-top never touches. Moving
  // between items of one run keeps the plan where it is; any other move starts at the top.
  let main: HTMLElement | undefined
  createEffect(
    onChange(
      () => location.pathname.split('/').slice(0, 3).join('/'),
      () => {
        if (main) main.scrollTop = 0
      },
      { defer: true },
    ),
  )

  // Below 760px the sidebar is an overlay behind the top bar's Menu button.
  const [menu, setMenu] = createSignal(false)
  // The account header's menu; one Escape closes it before the phone menu around it.
  const [acct, setAcct] = createSignal(false)
  let acctButton: HTMLButtonElement | undefined
  const closeAcct = (refocus = true) => {
    if (!acct()) return
    setAcct(false)
    if (refocus) acctButton?.focus()
  }
  let menuButton: HTMLButtonElement | undefined
  let side: HTMLElement | undefined

  const openMenu = () => {
    setMenu(true)
    // A frame later: until the overlay is styled visible, focus() on its first link does nothing.
    requestAnimationFrame(() => side?.querySelector<HTMLElement>('a[href], button, input, select')?.focus())
  }
  const closeMenu = (refocus = true) => {
    if (!menu()) return
    setMenu(false)
    if (refocus) queueMicrotask(() => menuButton?.focus())
  }

  createEffect(
    onChange(
      () => location.pathname + location.search,
      (to, from) => {
        if (from !== undefined && closesOnMove(from, to)) {
          closeAcct(false)
          closeMenu()
        }
      },
    ),
  )

  onMount(() => {
    // Captured on the document: under the palette's window capture, which stops an Escape meant for
    // it, and ahead of a run sheet's own Escape, so one press closes one thing.
    const key = (e: KeyboardEvent) => {
      if (acct() && e.key === 'Escape') {
        e.stopPropagation()
        closeAcct()
        return
      }
      if (menu() && e.key === 'Escape') {
        e.stopPropagation()
        closeMenu()
      }
    }
    const phone = window.matchMedia(PHONE_QUERY)
    const widened = () => {
      if (!phone.matches) closeMenu(false)
    }
    document.addEventListener('keydown', key, true)
    phone.addEventListener('change', widened)
    onCleanup(() => {
      document.removeEventListener('keydown', key, true)
      phone.removeEventListener('change', widened)
    })
  })

  return (
    <div class={`app${menu() ? ' menu-open' : ''}`}>
      <header class="topbar" inert={menu() || undefined}>
        <button
          type="button"
          class="topbar-menu"
          aria-label="Menu"
          aria-controls="side"
          aria-expanded={menu()}
          ref={menuButton}
          onClick={openMenu}
        >
          <MenuIcon />
        </button>
        <A href="/" class="brand-mark" aria-label="Workman overview">
          <BrandIcon />
        </A>
        <span class="topbar-page">{pageName(location.pathname, overview()?.projects)}</span>
        <button
          type="button"
          class="topbar-find"
          aria-label="Search refs, items, commands"
          aria-haspopup="dialog"
          aria-keyshortcuts="Control+P Meta+P /"
          onClick={openPalette}
        >
          <SearchIcon />
          <kbd>{chordLabel(navigator.userAgent)}</kbd>
        </button>
      </header>

      <Show when={menu()}>
        <div class="scrim" aria-hidden="true" onClick={() => closeMenu()} />
      </Show>

      <aside class="side" id="side" ref={side}>
        <AccountHeader open={acct()} setOpen={setAcct} close={closeAcct} button={(el) => (acctButton = el)} />

        <div class="side-body">
          <A href="/" class="brand">
            <Brand ground="dark" />
          </A>

          <button
            type="button"
            class="side-find"
            aria-haspopup="dialog"
            aria-keyshortcuts="Control+P Meta+P /"
            onClick={openPalette}
          >
            <SearchIcon />
            <span class="side-find-t">Search refs, items, commands</span>
            <kbd>{chordLabel(navigator.userAgent)}</kbd>
          </button>

          <nav class="nav">
            <A href="/" class={on('/') ? 'on' : ''}>
              <OverviewIcon />
              Overview
            </A>
            <A href="/inbox" class={on('/inbox') || location.pathname.startsWith('/inbox/') ? 'on' : ''}>
              <InboxIcon />
              Needs you
              <Show when={needsYouCount(inbox())}>{(n) => <span class="badge">{n()}</span>}</Show>
            </A>
            <A href="/agenda" class={on('/agenda') || location.pathname.startsWith('/agenda/') ? 'on' : ''}>
              <AgendaIcon />
              Agenda
            </A>
            <A href="/activity" class={on('/activity') ? 'on' : ''}>
              <ActivityIcon />
              Activity
            </A>
            <A href="/sessions" class={on('/sessions') ? 'on' : ''}>
              <SessionsIcon />
              Sessions
            </A>
            <Show when={account()?.user.administers}>
              <A href={ADMIN} class={location.pathname.startsWith(ADMIN) ? 'on' : ''}>
                <AdminIcon />
                Admin
              </A>
            </Show>
          </nav>

          <div class="side-h">Projects</div>
          <input
            class="side-search"
            type="search"
            placeholder="Find a project"
            aria-label="Find a project by name or ref"
            value={query()}
            onInput={(e) => setQuery(e.currentTarget.value)}
          />
          <Show when={groups()}>
            {(g) => {
              return (
                <>
                  <SideGroup label="Active" projects={g().active} path={location.pathname} />
                  <SideGroup label="Quiet" projects={g().quiet} path={location.pathname} />
                  <Show when={g().archived.length > 0}>
                    <button
                      type="button"
                      class="side-toggle"
                      aria-expanded={archivedShown()}
                      onClick={() => setArchivedOpen(!archivedOpen())}
                    >
                      <span class="caret">{archivedShown() ? '▾' : '▸'}</span>
                      Archived ({g().archived.length})
                    </button>
                    <Show when={archivedShown()}>
                      <SideGroup projects={g().archived} path={location.pathname} />
                    </Show>
                  </Show>
                  <Show when={searching() && g().active.length + g().quiet.length + g().archived.length === 0}>
                    <div class="side-none">No project matches “{query().trim()}”.</div>
                  </Show>
                </>
              )
            }}
          </Show>
        </div>
      </aside>

      <main class="main" ref={main} inert={menu() || undefined}>
        <Show when={failure()}>
          {(message) => (
            <div class="page" style={{ 'padding-bottom': 0 }}>
              <div class="failure">Couldn't reach the API: {message()}</div>
            </div>
          )}
        </Show>
        {props.children}
      </main>

      <Palette />
      <KeyHelp />
      <TipLayer />
    </div>
  )
}

/**
 * The top of the sidebar: who is signed in (initials, name, the workspace and their role in it) and the live dot.
 * The button opens the menu — Account, Theme System / Light / Dark, the workspaces when there is more than one,
 * Keyboard shortcuts, Sign out. ↓/↑ (and Home/End) move through it; the shell's Escape closes it and focus
 * returns to the button; so do Tab out of it and a click outside.
 */
function AccountHeader(props: {
  open: boolean
  setOpen: (open: boolean) => void
  close: (refocus?: boolean) => void
  button: (el: HTMLButtonElement) => void
}) {
  let box: HTMLDivElement | undefined
  let list: HTMLDivElement | undefined
  const tenants = () => account()?.tenants ?? []
  const facts = () => {
    const a = account()
    return a ? headerFacts(a.user.name, a.tenants) : null
  }
  const live = () => {
    const o = overview()
    return liveLabel(link(), o ? clock(o.asOf) : null)
  }
  const items = () => [...(list?.querySelectorAll<HTMLElement>('[role^="menuitem"]') ?? [])]

  createEffect(
    onChange(
      () => props.open,
      (open) => {
        if (!open) return
        queueMicrotask(() => items()[0]?.focus())
        const away = (e: PointerEvent) => {
          if (box && !box.contains(e.target as Node)) props.close(false)
        }
        document.addEventListener('pointerdown', away)
        onCleanup(() => document.removeEventListener('pointerdown', away))
      },
    ),
  )

  return (
    <div
      class="side-acct"
      ref={box}
      onFocusOut={(e) => {
        // Tab out of it; a click outside is the pointerdown above (Safari moves no focus to a clicked button).
        const to = e.relatedTarget
        if (props.open && to instanceof Node && !box?.contains(to)) props.close(false)
      }}
    >
      <div class="acct-row">
        <Show when={facts()} fallback={<span class="acct-who" />}>
          {(f) => (
            <button
              type="button"
              class="acct"
              aria-haspopup="menu"
              aria-expanded={props.open}
              aria-controls="acct-menu"
              ref={props.button}
              onClick={() => (props.open ? props.close() : props.setOpen(true))}
            >
              <span class="acct-av" aria-hidden="true">
                {f().initials}
              </span>
              <span class="acct-who">
                <span class="acct-n">{f().name}</span>
                <Show when={f().workspace}>
                  <span class="acct-ws">
                    {f().workspace} · {f().role}
                  </span>
                </Show>
              </span>
            </button>
          )}
        </Show>
        <span class={`live-dot ${live().dot}`} title={live().tip} aria-live="polite">
          <i aria-hidden="true" />
          <Show when={live().text} fallback={<span class="sr-only">Live</span>}>
            {(text) => <span>{text()}</span>}
          </Show>
        </span>
      </div>

      <Show when={props.open && facts()}>
        <div
          class="acct-menu"
          id="acct-menu"
          role="menu"
          aria-label="Account"
          ref={list}
          onKeyDown={(e) => {
            const all = items()
            const to = menuStep(e.key, all.indexOf(document.activeElement as HTMLElement), all.length)
            if (to === null) return
            e.preventDefault()
            e.stopPropagation()
            all[to]?.focus()
          }}
        >
          <div class="acct-g" role="group" aria-label="Theme">
            <span class="acct-l" aria-hidden="true">
              Theme
            </span>
            <div class="acct-segs">
              <For each={THEME_CHOICES}>
                {([choice, label]) => (
                  <button
                    type="button"
                    role="menuitemradio"
                    aria-checked={themeChoice() === choice}
                    tabIndex={-1}
                    onClick={() => setTheme(choice)}
                  >
                    {label}
                  </button>
                )}
              </For>
            </div>
          </div>
          <Show when={showSwitcher(tenants())}>
            <div class="acct-g" role="group" aria-label="Workspace">
              <span class="acct-l" aria-hidden="true">
                Workspace
              </span>
              <For each={tenants()}>
                {(t) => (
                  <button
                    type="button"
                    class="acct-tenant"
                    role="menuitemradio"
                    aria-checked={t.current}
                    tabIndex={-1}
                    onClick={() => {
                      if (!t.current) void switchWorkspace(t.id)
                    }}
                  >
                    {t.slug}
                  </button>
                )}
              </For>
            </div>
          </Show>
          <A href={ACCOUNT} class="acct-act" role="menuitem" tabIndex={-1} onClick={() => props.close(false)}>
            <UserIcon />
            Account
          </A>
          <button
            type="button"
            class="acct-act"
            role="menuitem"
            tabIndex={-1}
            onClick={() => {
              props.close()
              openKeyHelp()
            }}
          >
            <KeyboardIcon />
            Keyboard shortcuts
          </button>
          <button type="button" class="acct-act" role="menuitem" tabIndex={-1} onClick={() => void signOut()}>
            <SignOutIcon />
            Sign out
          </button>
        </div>
      </Show>
      <Show when={switchFailure()}>{(message) => <div class="side-none">{message()}</div>}</Show>
    </div>
  )
}
/**
 * One group of the sidebar. A project lists its open runs only; the rest are one "n closed" row
 * that opens the project page, where they sit behind "Show n closed runs".
 */
function SideGroup(props: { label?: string; projects: ProjectOverview[]; path: string }) {
  return (
    <Show when={props.projects.length > 0}>
      <Show when={props.label}>
        <div class="side-g">{props.label}</div>
      </Show>
      <For each={props.projects}>
        {(project) => {
          const open = () => openRuns(project)
          const closed = () => project.runs.length - open().length
          const href = () => projectHref(project.item.id)
          return (
            <>
              <A
                href={href()}
                class={`proj${project.archivedAt ? ' archived' : ''}${props.path === href() ? ' on' : ''}`}
                {...tipFor(() => ({ title: project.item.title, sub: project.item.fullRef }))}
              >
                <ProjectName project={project.item} />
              </A>
              <For each={open()}>
                {(run) => <RunLink run={run} current={props.path.startsWith(runHref(run.item.id))} />}
              </For>
              <Show when={closed() > 0}>
                <A href={href()} class="side-closed">
                  {closed()} closed
                </A>
              </Show>
            </>
          )
        }}
      </For>
    </Show>
  )
}

function RunLink(props: { run: RunOverview; current: boolean }) {
  const counts = () => {
    const bar = bars()[props.run.item.id]
    if (bar === undefined) return null
    return barTally(bar.leaves)
  }
  const width = (k: 'proven' | 'deviated' | 'confirmed' | 'claimed' | 'doing' | 'stop') => {
    const t = counts()
    return t && t.total > 0 ? `${(t[k] / t.total) * 100}%` : '0'
  }
  const closed = () => ['done', 'cancelled', 'superseded'].includes(props.run.item.status)

  return (
    <A
      href={runHref(props.run.item.id)}
      class={`runlink${props.current ? ' on' : ''}${closed() ? ' closed' : ''}`}
      {...tipFor(() => ({ title: props.run.item.title, sub: props.run.item.fullRef }))}
    >
      <span class="rl-title">{short(props.run.item.title)}</span>
      <span class="rl-count" title={countTitle(counts() ?? counted(props.run.rollup), props.run.rollup.notCounted)}>
        {`${(counts() ?? counted(props.run.rollup)).done}/${(counts() ?? counted(props.run.rollup)).total}`}
      </span>
      <span class="rl-bar">
        <i style={{ width: width('proven'), background: 'var(--proven)' }} />
        <i style={{ width: width('deviated'), background: 'var(--deviated)' }} />
        <i style={{ width: width('confirmed'), background: 'var(--confirmed)' }} />
        <i style={{ width: width('claimed'), background: 'var(--claimed)' }} />
        <i style={{ width: width('doing'), background: 'var(--doing)' }} />
        <i style={{ width: width('stop'), background: 'var(--stop)' }} />
      </span>
    </A>
  )
}
