import {
  useCallback,
  useEffect,
  useId,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  type ChangeEvent,
  type DragEvent,
  type KeyboardEvent,
  type ReactNode,
} from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import {
  acceptAllHeldChanges,
  acceptHeldChange,
  acceptReconciliationDiff,
  ApiError,
  cancelReconciliationDiff,
  declineAllHeldChanges,
  declineHeldChange,
  dismissTransferImport,
  exportData,
  exportListBackup,
  getHeldChanges,
  getPendingReconciliationDiff,
  getTransferImportStatus,
  importData,
  refreshAnime,
  reportOutcomesSeen,
  runReconciliation,
  setTimeZone,
  syncNow,
  triggerAiringFullRefresh,
  triggerSeriesBulkBuild,
} from '../api/client.ts'
import type {
  AnimeSearchResult,
  AppTimeZoneDto,
  ConnectError,
  HeldChangeDto,
  HeldChangeRecentChangeDto,
  HeldChangeValuesDto,
  HeldDecisionAction,
  JobPhase,
  NewerVersionDto,
  PendingReconciliationDiffDto,
  ReconciliationDiffChangeType,
  TransferImportStatusDto,
  WeeklyCheckDto,
} from '../api/types.ts'
import { ImportReportCard } from '../components/ImportReportCard.tsx'
import { ImportReportOverlay } from '../components/ImportReportOverlay.tsx'
import { JobProgressTrack } from '../components/JobProgressTrack.tsx'
import { LibraryDataEntry } from '../components/Setup/LibraryDataEntry.tsx'
import { LoadFailedNotice } from '../components/LoadFailedNotice.tsx'
import { LoadingNotice } from '../components/LoadingNotice.tsx'
import { NewMark } from '../components/NewMark.tsx'
import { RowPicture } from '../components/RowPicture.tsx'
import { CONNECT_ERROR_MESSAGES } from '../components/Setup/setupFormat.ts'
import { TmdbAttribution } from '../components/TmdbAttribution.tsx'
import { useActionFailure } from '../context/ActionFailureContext.tsx'
import { unseenOutcomes, useAppStatus } from '../context/AppStatusContext.tsx'
import { useContentFilter } from '../context/ContentFilterContext.tsx'
import { useScoreVisibility } from '../context/ScoreVisibilityContext.tsx'
import { useAnimeSearch } from '../hooks/useAnimeSearch.ts'
import { useClickOutside } from '../hooks/useClickOutside.ts'
import { STATUS_LABELS, formatTimestamp, pickDisplayTitle } from '../utils/anime.ts'
import { formatPlainDate, localDay } from '../utils/appTime.ts'
import { timeZoneRegions } from '../utils/timeZones.ts'
import './SettingsPage.css'

// A named group of controls (design.md decision 10): every control on the
// page belongs to exactly one of these, in an order that runs cheapest/most
// reversible first — instant preferences, the routine sync, the minutes-long
// jobs, the transfer between devices, the account connection last. Carries a
// name and nothing under it: each action inside explains itself (settings-page
// spec "Settings are organised into named groups").
function SettingsGroup({ title, children }: { title: string; children: ReactNode }) {
  return (
    <section className="settings-group">
      <div className="settings-group__header">
        <h2>{title}</h2>
      </div>
      <div className="settings-group__body">{children}</div>
    </section>
  )
}

// An instant preference (design.md decision 10): one compact row, control on
// the left, taking effect the moment it's changed — visually distinct from
// SettingsAction's titled block-with-a-button so a reader can tell the two
// apart without reading either's explanation.
function SettingsToggleRow({
  checked,
  onChange,
  label,
  hint,
}: {
  checked: boolean
  onChange: () => void
  label: string
  hint: string
}) {
  return (
    <label className="settings-toggle-row">
      <input type="checkbox" checked={checked} onChange={onChange} />
      <span className="settings-toggle-row__text">
        <span className="settings-toggle-row__label">{label}</span>
        <span className="settings-toggle-row__hint">{hint}</span>
      </span>
    </label>
  )
}

// The keys that change a closed list in place: a letter, and on Windows and Linux an arrow.
const CHANGES_CLOSED_LIST = /^(\S|Arrow\w+|Page(Up|Down)|Home|End)$/

// Set for the page that comes back from the reload after a new time zone.
const TIME_ZONE_SAVED_KEY = 'bettermal.timeZoneSaved'

// The app's time zone (settings-page spec "The time zone is set in Preferences",
// add-time-zone-setting-and-fix-dates design.md D9): a preference like the two above it, so
// choosing one is all there is to it. `zones` is the server's list, the one in use last. While it
// holds an earlier one, the row says from which day the one in use applies and offers it for all
// days.
function TimeZoneRow({ zones }: { zones: AppTimeZoneDto[] }) {
  const { zone: inUse, from } = zones[zones.length - 1]
  const regions = useMemo(() => timeZoneRegions(inUse), [inUse])
  const [saving, setSaving] = useState<string | null>(null)
  const rowRef = useRef<HTMLDivElement>(null)
  const reportFailure = useActionFailure()
  const hintId = useId()

  // Reloads the page once it's saved: Back's saved pages, the list of Wrapped years and the
  // navbar's links all hold days worked out in the former zone.
  async function save(zone: string, allDays: boolean) {
    setSaving(zone)
    try {
      await setTimeZone(zone, allDays)
      window.sessionStorage.setItem(TIME_ZONE_SAVED_KEY, 'true')
      window.location.reload()
    } catch (err) {
      setSaving(null)
      reportFailure({ title: "Couldn't save the time zone", reason: err instanceof ApiError ? err.reason : null })
    }
  }

  // A reloaded page starts at its top, and on a phone this row is further down than that shows.
  useLayoutEffect(() => {
    if (window.sessionStorage.getItem(TIME_ZONE_SAVED_KEY) === null) return
    window.sessionStorage.removeItem(TIME_ZONE_SAVED_KEY)
    rowRef.current?.scrollIntoView({ block: 'nearest' })
  }, [])

  // Typing "Tokyo" on the closed list would save Tallinn at the T, so a key opens the list instead,
  // where typing only finds a city. Safari can't be told to open it, but its arrows do so anyway.
  function handleKeyDown(event: KeyboardEvent<HTMLSelectElement>) {
    if (event.metaKey || event.ctrlKey || event.altKey || !CHANGES_CLOSED_LIST.test(event.key)) return
    const list = event.currentTarget
    const canOpen = 'showPicker' in list
    if (canOpen || event.key.length === 1) event.preventDefault()
    if (canOpen) list.showPicker()
  }

  return (
    <div ref={rowRef} className="settings-time-zone">
      <label className="settings-time-zone__pick">
        <span className="settings-toggle-row__label">Time zone</span>
        <select
          className="settings-time-zone__select"
          value={saving ?? inUse}
          disabled={saving !== null}
          onChange={(event) => void save(event.target.value, false)}
          onKeyDown={handleKeyDown}
          aria-describedby={hintId}
        >
          {regions.map(({ region, options }) => (
            <optgroup key={region} label={region}>
              {options.map(({ name, city }) => (
                <option key={name} value={name}>
                  {city}
                </option>
              ))}
            </optgroup>
          ))}
        </select>
      </label>
      <span id={hintId} className="settings-toggle-row__hint">
        Decides which day it is, and the clock times you see.
      </span>
      {from !== null && (
        <div className="settings-time-zone__offer">
          <span className="settings-toggle-row__hint">
            Days before {formatPlainDate(localDay(from))} keep their earlier time zone.
          </span>
          <button type="button" disabled={saving !== null} onClick={() => void save(inUse, true)}>
            Use this one for all days
          </button>
        </div>
      )}
    </div>
  )
}

// An action that starts work (design.md decision 10): name, explanation,
// optional run state (a JobProgress for one of the page's background jobs,
// report-jobs-and-lost-mal-connection settings-page spec "Background jobs
// report progress the same way"), and a button — button is omitted for the
// MyAnimeList list import, which the app starts on its own. Two rows
// (simplify-settings-and-first-fetch-states D6): the head holds the name,
// explanation and button, so the button stays level with the name; the state
// sits beneath at the action's full width, so a long report or a progress bar
// never moves the button or narrows the explanation.
// className/onDrag*/onDrop are only ever passed by the import action, which
// is also a drop target (settings-page spec "Dropping a file starts an
// import") — every other caller leaves them undefined, so no handlers attach.
function SettingsAction({
  title,
  hint,
  state,
  button,
  className,
  onDragOver,
  onDragLeave,
  onDrop,
}: {
  title: string
  hint: string
  state?: ReactNode
  button?: ReactNode
  className?: string
  onDragOver?: (event: DragEvent<HTMLDivElement>) => void
  onDragLeave?: (event: DragEvent<HTMLDivElement>) => void
  onDrop?: (event: DragEvent<HTMLDivElement>) => void
}) {
  return (
    <div
      className={className ? `settings-action ${className}` : 'settings-action'}
      onDragOver={onDragOver}
      onDragLeave={onDragLeave}
      onDrop={onDrop}
    >
      <div className="settings-action__head">
        <div className="settings-action__info">
          <h3 className="settings-action__title">{title}</h3>
          <p className="settings-action__hint">{hint}</p>
        </div>
        {button && <div className="settings-action__control">{button}</div>}
      </div>
      {state && <div className="settings-action__state">{state}</div>}
    </div>
  )
}

// Renders the wording table of design.md D17 (report-jobs-and-lost-mal-
// connection): total is null while the job doesn't yet know how much work
// there is, never zero. retryAt/noRetryPlanned are only ever passed for the
// MyAnimeList list import, the only job that plans its own retry — every
// other caller leaves them undefined, so no "tries again" text is ever
// appended for them.
function progressWords(
  phase: JobPhase,
  done: number,
  total: number | null,
  noun: string,
  error?: string | null,
  retryAt?: string | null,
  noRetryPlanned?: boolean,
): string {
  if (phase === 'Running') {
    if (total === null) return done > 0 ? `Running… ${done} ${noun}` : 'Starting…'
    return `Running… ${done}/${total} ${noun}`
  }
  if (phase === 'Failed') {
    const base =
      total !== null
        ? `Failed after ${done}/${total} ${noun} — ${error ?? 'see backend logs.'}`
        : `Failed — ${error ?? 'see backend logs.'}`
    if (retryAt) return `${base} Tries again at ${formatTimestamp(retryAt)}.`
    if (noRetryPlanned) return `${base} Tries again when the app next starts.`
    return base
  }
  return total !== null ? `Complete — ${done}/${total} ${noun}` : `Complete — ${done} ${noun}`
}

// Labels for a reconciliation diff row's change type (design.md D9,
// report-partial-runs-and-mal-side-removals).
const RECONCILIATION_CHANGE_TYPE_LABELS: Record<ReconciliationDiffChangeType, string> = {
  Added: 'New entry',
  Updated: 'Updated',
  RemovedOnMal: 'Removed on MyAnimeList',
}

// The shared background-job readout (design.md decision 10, extended by
// report-jobs-and-lost-mal-connection design.md D17): the wording beside a
// JobProgressTrack (navbar-settings-status-indicator design.md D10), used
// identically by every background job the page shows so a reader learns to
// read it once. A job that has never run shows nothing rather than a zeroed
// state, and a failed run is marked visually distinct rather than differing
// only in wording.
function JobProgress({
  phase,
  done,
  total,
  noun,
  error,
  retryAt,
  noRetryPlanned,
  finishedAt,
  outcomeSeen,
}: {
  phase: JobPhase
  done: number
  total: number | null
  noun: string
  error?: string | null
  retryAt?: string | null
  noRetryPlanned?: boolean
  finishedAt: string | null
  outcomeSeen: boolean
}) {
  // Whether a completed run shows at all is decided once — the first time
  // this run (identified by finishedAt) is seen — and frozen for the rest of
  // this page load: the reporting effect below marking it seen the moment
  // the page shows it must not make this row vanish out from under someone
  // still looking at it. A run already reported seen before this page loaded (an
  // earlier visit's report already landed, or the app itself started with
  // it already flagged) never shows at all; a fresh one stays visible for
  // the rest of this page's life regardless of what gets reported meanwhile,
  // and only a later page load re-checks whether it's since been seen. Not
  // applied to Failed — a failure still wants my attention, so it never
  // disappears on its own.
  const [frozenRun, setFrozenRun] = useState(finishedAt)
  const [frozenSeen, setFrozenSeen] = useState(outcomeSeen)
  if (finishedAt !== frozenRun) {
    setFrozenRun(finishedAt)
    setFrozenSeen(outcomeSeen)
  }

  if (phase === 'NotStarted') return null
  if (phase === 'Complete' && finishedAt !== null && frozenSeen) return null
  const text = progressWords(phase, done, total, noun, error, retryAt, noRetryPlanned)
  // JobProgressTrack moves continuously only when its own total is null
  // (design D10) — that has to mean "running, total still unknown," not
  // "ended without ever learning one," so a total that's still null once the
  // run has ended is passed through as zero.
  let trackDone = done
  let trackTotal = phase === 'Running' ? total : (total ?? 0)
  if (phase === 'Complete' && !trackTotal) {
    // A completed run whose total was never meaningful — reconciliation
    // never learns one, and a run with nothing to do reports 0 — would
    // otherwise render that flat, empty bar right next to the word
    // "Complete", reading as broken rather than done. A job with a real
    // total already reaches 100% on its own once done catches up, so this
    // only overrides the falsy-total edge case.
    trackDone = 1
    trackTotal = 1
  }
  return (
    <div className={phase === 'Failed' ? 'job-progress job-progress--failed' : 'job-progress'}>
      <JobProgressTrack done={trackDone} total={trackTotal} valueText={text} />
      <span className="job-progress__counts">{text}</span>
    </div>
  )
}

// The update notice (add-update-notice design D10; settings-page "The update
// notice opens the page"): a newer BetterMAL is out. One entry in an action's
// shape, the title and explanation on the left and the link where an action's
// button sits, wrapping beneath them in a narrow window. It sits in a box of its
// own above the groups and is not one of them. It shows for as long as the
// server reports a newer version, which is until I update.
function UpdateNotice({ current, newer }: { current: string; newer: NewerVersionDto }) {
  // New is decided once per version per page life (settings-page "The update
  // notice is marked New on the visit that sees it"), as JobProgress freezes
  // its run: captured on the render where this version first appears, so the
  // report below marking it seen leaves the marking in place for the rest of
  // the visit. A version a poll brings in later is judged on its own render.
  const [frozenVersion, setFrozenVersion] = useState(newer.version)
  const [isNew, setIsNew] = useState(!newer.seen)
  if (newer.version !== frozenVersion) {
    setFrozenVersion(newer.version)
    setIsNew(!newer.seen)
  }

  return (
    <div className={isNew ? 'settings-update-notice settings-update-notice--new' : 'settings-update-notice'}>
      <div className="settings-action__head">
        <div className="settings-action__info">
          <h2 className="settings-action__title settings-update-notice__title">
            {isNew && <NewMark />}
            <span>BetterMAL {newer.version} is out</span>
          </h2>
          <p className="settings-action__hint">
            You have {current}. To update, run <code>git pull</code> and then <code>docker compose up -d --build</code>.
          </p>
        </div>
        {/* The address is the server's, built from the release's tag; nothing
            from GitHub's answer reaches this page (design D8). */}
        <div className="settings-action__control">
          <a
            className="settings-box__link"
            href={newer.releaseUrl}
            target="_blank"
            rel="noreferrer"
            aria-label={`What's new in BetterMAL ${newer.version}`}
          >
            What's new
          </a>
        </div>
      </div>
    </div>
  )
}

// The Sync group's "Weekly check" readout row (settings-page spec "The
// weekly check is reported in one line").
function formatWeeklyCheck(weekly: WeeklyCheckDto | null | undefined): string {
  if (!weekly) return 'Not run yet'
  const time = formatTimestamp(weekly.lastRunAt)
  if (weekly.failed === true) return `${time} — failed: ${weekly.error ?? 'unknown error'}`
  if (weekly.failed === false) return `${time} — no problems`
  return time
}

// Mirrors the backend's ActivityFeedComposer.Summarize for the small,
// uncollapsed slice of history a held row shows (design.md D4) — same
// ChangeType/ChangeDetail parsing, minus the episode-run collapsing and
// completion/score merging that only matter across a whole feed.
function summarizeHeldChange(change: HeldChangeRecentChangeDto): string {
  const detail = change.changeDetail
  switch (change.changeType) {
    case 'Added': {
      const prefix = 'Added as '
      const status = detail?.startsWith(prefix) ? (detail.slice(prefix.length) as keyof typeof STATUS_LABELS) : null
      if (status && status in STATUS_LABELS) return `Added to list as ${STATUS_LABELS[status]}`
      break
    }
    case 'Completed':
      return 'Completed'
    case 'StatusChanged': {
      const separator = ' -> '
      const separatorIndex = detail?.indexOf(separator) ?? -1
      if (detail && separatorIndex >= 0) {
        const from = detail.slice(0, separatorIndex) as keyof typeof STATUS_LABELS
        const to = detail.slice(separatorIndex + separator.length) as keyof typeof STATUS_LABELS
        if (from in STATUS_LABELS && to in STATUS_LABELS) return `${STATUS_LABELS[from]} → ${STATUS_LABELS[to]}`
      }
      break
    }
    case 'Removed':
      return 'Removed from list'
  }
  return detail ?? change.changeType.replace(/([a-z])([A-Z])/g, '$1 $2')
}

// The six pushed fields, rendered the same way the reconciliation diff
// renders them, so the two review surfaces read as one pattern.
function formatHeldValues(values: HeldChangeValuesDto): string {
  return `${STATUS_LABELS[values.status]}, ${values.episodesWatched} ep${values.myScore !== null ? `, score ${values.myScore}` : ''}`
}

// The failure the OAuth callback carried back after a re-authorization
// (?connectError=, mal-api-integration): shown in the Account section until I leave or
// reload the page.
function parseConnectError(value: string | null): ConnectError | null {
  return value === 'denied' || value === 'expired' || value === 'failed' ? value : null
}

// Which jobs the Settings page reloads other state for when they leave
// Running (design.md D16 of report-jobs-and-lost-mal-connection) — syncNow
// and listImport dropped out once the sync figures below started reading
// straight from the shared status (navbar-settings-status-indicator D1),
// which the poll already keeps current.
type TrackedJobPhases = {
  reconcile: JobPhase
  heldDecision: JobPhase
  fileImport: JobPhase
  fileImportFinishedAt: string | null
}

// Operational/settings page: sync status + manual triggers, pending
// reconciliation-diff review, MAL re-authorization, and on-demand
// force-refresh of a single anime's cached metadata. Every job's state, and
// the sync group's figures, come from the app-wide status read
// (context/AppStatusContext, mounted once in AppShell) rather than a poll of
// this page's own, so this page, the navbar, another browser, and a run
// started by the app itself always agree (background-jobs "A job's state is
// read from the server").
export function SettingsPage() {
  const [diff, setDiff] = useState<PendingReconciliationDiffDto | null>(null)
  const [heldChanges, setHeldChanges] = useState<HeldChangeDto[] | null>(null)
  const [importStatus, setImportStatus] = useState<TransferImportStatusDto | null>(null)
  const [initialLoading, setInitialLoading] = useState(true)

  const [startingSyncNow, setStartingSyncNow] = useState(false)
  const [startingReconcile, setStartingReconcile] = useState(false)
  const [reviewing, setReviewing] = useState(false)
  const [diffError, setDiffError] = useState<string | null>(null)
  const [heldActingId, setHeldActingId] = useState<number | null>(null)
  const [startingHeldAction, setStartingHeldAction] = useState<HeldDecisionAction | null>(null)
  const [heldError, setHeldError] = useState<string | null>(null)
  const [startingAiringRefresh, setStartingAiringRefresh] = useState(false)
  // Which of the two airing-date buttons started the run in front of me, so that one can
  // say it is running. Local: the job's status is the same for both.
  const [airingRefreshMode, setAiringRefreshMode] = useState<'refresh' | 'force' | null>(null)
  const [startingSeriesBulkBuild, setStartingSeriesBulkBuild] = useState(false)
  const [exporting, setExporting] = useState(false)
  const [exportError, setExportError] = useState<string | null>(null)
  const [exportedFileName, setExportedFileName] = useState<string | null>(null)
  const [backingUp, setBackingUp] = useState(false)
  const [backupError, setBackupError] = useState<string | null>(null)
  const [backupFileName, setBackupFileName] = useState<string | null>(null)
  const [importing, setImporting] = useState(false)
  const [importRefusal, setImportRefusal] = useState<string | null>(null)
  const [importDragOver, setImportDragOver] = useState(false)
  // The import's outcome card (simplify-settings-and-first-fetch-states D5).
  // Closing is optimistic: closedImportRun hides the run at once, by the time it
  // ended, and is undone if the server can't be told.
  const [closedImportRun, setClosedImportRun] = useState<string | null>(null)
  const [importCloseError, setImportCloseError] = useState<string | null>(null)
  const [importDetailsOpen, setImportDetailsOpen] = useState(false)
  const importInputRef = useRef<HTMLInputElement>(null)

  const {
    status: appStatus,
    failed: appStatusFailed,
    retry: retryAppStatus,
    applyJob,
    applyJobOutcomeSeen,
    applyWeeklyOutcomeSeen,
    applyUpdateSeen,
  } = useAppStatus()

  // Read once into state and taken out of the address, so a reload no longer shows it
  // (the same rule as the connect screen's).
  const [searchParams, setSearchParams] = useSearchParams()
  const [connectError] = useState(() => parseConnectError(searchParams.get('connectError')))
  useEffect(() => {
    if (!searchParams.has('connectError')) return
    const next = new URLSearchParams(searchParams)
    next.delete('connectError')
    setSearchParams(next, { replace: true })
  }, [searchParams, setSearchParams])

  const { alwaysShowCompletedScores, toggleAlwaysShowCompletedScores } = useScoreVisibility()
  const { hideHentai, toggleHideHentai } = useContentFilter()

  const load = useCallback(() => {
    return Promise.all([
      getPendingReconciliationDiff()
        .then(setDiff)
        .catch(() => setDiff(null)),
      getHeldChanges()
        .then(setHeldChanges)
        .catch(() => setHeldChanges(null)),
      getTransferImportStatus()
        .then(setImportStatus)
        .catch(() => setImportStatus(null)),
    ])
  }, [])

  useEffect(() => {
    load().finally(() => setInitialLoading(false))
  }, [load])

  const loading = initialLoading || appStatus === null

  // Once the run has ended (or none is), no button is "the one that started it".
  const airingPhase = appStatus?.jobs.airingRefresh.phase
  useEffect(() => {
    if (airingPhase !== undefined && airingPhase !== 'Running' && !startingAiringRefresh) setAiringRefreshMode(null)
  }, [airingPhase, startingAiringRefresh])

  // Reloads what each job changes once it leaves Running, from a ref of
  // previous phases rather than a state variable, so this never itself
  // triggers a re-render (design.md D16 table).
  const prevJobPhasesRef = useRef<TrackedJobPhases | null>(null)
  useEffect(() => {
    if (!appStatus) return
    const jobs = appStatus.jobs
    const prev = prevJobPhasesRef.current
    if (prev) {
      if (prev.reconcile === 'Running' && jobs.reconcile.phase !== 'Running') {
        void getPendingReconciliationDiff()
          .then(setDiff)
          .catch(() => {})
      }
      if (prev.heldDecision === 'Running' && jobs.heldDecision.phase !== 'Running') {
        void getHeldChanges()
          .then(setHeldChanges)
          .catch(() => {})
      }
      // A new run's end time is the other cue: a run that started and ended
      // between two polls was never seen Running, but its card still has to
      // come up. A read that fails leaves the ended job's own line to say how
      // it ended (importStatus null), rather than a stale card.
      if (
        (prev.fileImport === 'Running' && jobs.fileImport.phase !== 'Running') ||
        (jobs.fileImport.finishedAt !== null && jobs.fileImport.finishedAt !== prev.fileImportFinishedAt)
      ) {
        void getTransferImportStatus()
          .then(setImportStatus)
          .catch(() => setImportStatus(null))
      }
    }
    prevJobPhasesRef.current = {
      reconcile: jobs.reconcile.phase,
      heldDecision: jobs.heldDecision.phase,
      fileImport: jobs.fileImport.phase,
      fileImportFinishedAt: jobs.fileImport.finishedAt,
    }
  }, [appStatus])

  // Reports what this page is showing as seen (design.md D9) as soon as it
  // shows it: on opening, every outcome already here, and while it's open,
  // each further one as its job ends. There is no wait on the page, so a
  // quick visit clears the navbar's dot. Each outcome is reported once per
  // page lifetime, keyed by its run (finishedAt, or the weekly check's
  // lastRunAt) in reportedOutcomesRef across every poll. A failed report
  // forgets its key, so the next poll's read tries again, and says nothing.
  // Leaving the page cancels nothing: a report already sent still reaches
  // the server.
  //
  // It starts once the page itself has loaded, so every JobProgress row has
  // first seen its run as not yet seen (and frozen there, above) before
  // anything marks it seen. It marks the shared status seen as it reports,
  // and again whenever a poll still says unseen while that report is out or
  // has landed, rather than waiting for the answer. As a layout effect this
  // happens before the browser paints, so the dot never shows for an
  // outcome this page is showing.
  const reportedOutcomesRef = useRef<Set<string>>(new Set())
  useLayoutEffect(() => {
    if (loading || !appStatus) return
    const reported = reportedOutcomesRef.current
    const outcomes = unseenOutcomes(appStatus)

    for (const { name, finishedAt } of outcomes.jobs) {
      const key = `${name}:${finishedAt}`
      if (!reported.has(key)) {
        reported.add(key)
        reportOutcomesSeen({ jobs: [{ name, finishedAt }] }).catch(() => reported.delete(key))
      }
      applyJobOutcomeSeen(name, finishedAt)
    }

    const weeklyLastRunAt = outcomes.weeklyCheckLastRunAt
    if (weeklyLastRunAt !== null) {
      const key = `weekly:${weeklyLastRunAt}`
      if (!reported.has(key)) {
        reported.add(key)
        reportOutcomesSeen({ weeklyCheckLastRunAt: weeklyLastRunAt }).catch(() => reported.delete(key))
      }
      applyWeeklyOutcomeSeen(weeklyLastRunAt)
    }

    // The update notice, by the version it names (add-update-notice design
    // D7): the same once-per-page report, forgotten when it fails, and the
    // same merge before paint.
    const updateVersion = outcomes.updateVersion
    if (updateVersion !== null) {
      const key = `update:${updateVersion}`
      if (!reported.has(key)) {
        reported.add(key)
        reportOutcomesSeen({ updateVersion }).catch(() => reported.delete(key))
      }
      applyUpdateSeen(updateVersion)
    }
  }, [loading, appStatus, applyJobOutcomeSeen, applyWeeklyOutcomeSeen, applyUpdateSeen])

  async function handleSyncNow() {
    if (startingSyncNow || appStatus?.jobs.syncNow.phase === 'Running') return
    setStartingSyncNow(true)
    try {
      applyJob('syncNow', await syncNow())
    } catch {
      // Leave whatever status was already there; the button stays retryable.
    } finally {
      setStartingSyncNow(false)
    }
  }

  async function handleReconcileNow() {
    if (startingReconcile || appStatus?.jobs.reconcile.phase === 'Running') return
    setStartingReconcile(true)
    try {
      applyJob('reconcile', await runReconciliation())
    } catch {
      // Leave whatever status was already there; the button stays retryable.
    } finally {
      setStartingReconcile(false)
    }
  }

  async function handleAiringFullRefresh(force: boolean) {
    if (startingAiringRefresh || appStatus?.jobs.airingRefresh.phase === 'Running') return
    setStartingAiringRefresh(true)
    setAiringRefreshMode(force ? 'force' : 'refresh')
    try {
      applyJob('airingRefresh', await triggerAiringFullRefresh(force))
    } catch {
      // Leave whatever status was already there; the button stays retryable.
      setAiringRefreshMode(null)
    } finally {
      setStartingAiringRefresh(false)
    }
  }

  async function handleSeriesBulkBuild() {
    if (startingSeriesBulkBuild || appStatus?.jobs.seriesBuild.phase === 'Running') return
    setStartingSeriesBulkBuild(true)
    try {
      applyJob('seriesBuild', await triggerSeriesBulkBuild())
    } catch {
      // Leave whatever status was already there; the button stays retryable.
    } finally {
      setStartingSeriesBulkBuild(false)
    }
  }

  async function handleAcceptDiff() {
    if (reviewing) return
    setReviewing(true)
    setDiffError(null)
    try {
      await acceptReconciliationDiff()
      await load()
    } catch {
      setDiffError('Could not apply the diff. Please try again.')
    } finally {
      setReviewing(false)
    }
  }

  async function handleCancelDiff() {
    if (reviewing) return
    setReviewing(true)
    setDiffError(null)
    try {
      await cancelReconciliationDiff()
      await load()
    } catch {
      setDiffError('Could not discard the diff. Please try again.')
    } finally {
      setReviewing(false)
    }
  }

  const heldDecisionRunning = appStatus?.jobs.heldDecision.phase === 'Running'

  async function handleAcceptHeld(animeId: number) {
    if (heldActingId !== null || heldDecisionRunning) return
    setHeldActingId(animeId)
    setHeldError(null)
    try {
      const result = await acceptHeldChange(animeId)
      if (!result.applied) setHeldError(result.error ?? 'Could not apply that change. Please try again.')
      await load()
    } catch {
      setHeldError('Could not apply that change. Please try again.')
    } finally {
      setHeldActingId(null)
    }
  }

  async function handleDeclineHeld(animeId: number) {
    if (heldActingId !== null || heldDecisionRunning) return
    setHeldActingId(animeId)
    setHeldError(null)
    try {
      const result = await declineHeldChange(animeId)
      if (!result.applied) setHeldError(result.error ?? 'Could not discard that change. Please try again.')
      await load()
    } catch {
      setHeldError('Could not discard that change. Please try again.')
    } finally {
      setHeldActingId(null)
    }
  }

  async function handleAcceptAllHeld() {
    if (startingHeldAction || heldDecisionRunning) return
    setStartingHeldAction('Accept')
    setHeldError(null)
    try {
      applyJob('heldDecision', await acceptAllHeldChanges())
    } catch {
      setHeldError('Could not apply the held changes. Please try again.')
    } finally {
      setStartingHeldAction(null)
    }
  }

  async function handleDeclineAllHeld() {
    if (startingHeldAction || heldDecisionRunning) return
    setStartingHeldAction('Decline')
    setHeldError(null)
    try {
      applyJob('heldDecision', await declineAllHeldChanges())
    } catch {
      setHeldError('Could not discard the held changes. Please try again.')
    } finally {
      setStartingHeldAction(null)
    }
  }

  // Saves the file via a temporary object-URL anchor rather than a plain
  // `<a href>` link, so a failure shows the page's own in-place error
  // instead of a bare browser error page (design.md D7). Shared by the
  // export and the list backup (design.md D8 of export-my-list-backup).
  function saveFile(blob: Blob, fileName: string) {
    const url = URL.createObjectURL(blob)
    const anchor = document.createElement('a')
    anchor.href = url
    anchor.download = fileName
    anchor.click()
    URL.revokeObjectURL(url)
  }

  async function handleExport() {
    if (exporting) return
    setExporting(true)
    setExportError(null)
    setExportedFileName(null)
    try {
      const { blob, fileName } = await exportData()
      saveFile(blob, fileName)
      setExportedFileName(fileName)
    } catch {
      setExportError('The export could not be produced. Please try again.')
    } finally {
      setExporting(false)
    }
  }

  async function handleListBackup() {
    if (backingUp) return
    setBackingUp(true)
    setBackupError(null)
    setBackupFileName(null)
    try {
      const { blob, fileName } = await exportListBackup()
      saveFile(blob, fileName)
      setBackupFileName(fileName)
    } catch {
      setBackupError('The backup could not be produced. Please try again.')
    } finally {
      setBackingUp(false)
    }
  }

  const importRunning = appStatus?.jobs.fileImport.phase === 'Running'

  // Shared by the file picker and the drop target (settings-page spec
  // "Choosing a file starts an import" / "Dropping a file starts an
  // import") — a running import takes neither. The response already carries
  // the fresh Running state (design.md D1 of report-jobs-and-lost-mal-
  // connection), so it's applied to both the transfer-specific status (for
  // its report) and the shared job store at once, rather than waiting for
  // the next poll.
  async function handleImportFile(file: File) {
    if (importing || importRunning) return
    setImporting(true)
    setImportRefusal(null)
    try {
      const result = await importData(file)
      setImportStatus(result)
      applyJob('fileImport', {
        phase: result.phase,
        done: result.done,
        total: result.total,
        error: result.error,
        startedAt: null,
        finishedAt: null,
        retryAt: null,
        outcomeSeen: false,
      })
    } catch (err) {
      setImportRefusal(err instanceof ApiError && err.reason ? err.reason : 'The import was refused. Please try again.')
    } finally {
      setImporting(false)
    }
  }

  function handleChooseImportFile() {
    importInputRef.current?.click()
  }

  function handleImportFileInputChange(event: ChangeEvent<HTMLInputElement>) {
    const file = event.target.files?.[0]
    // Reset so choosing the same file again still fires this handler.
    event.target.value = ''
    if (file) void handleImportFile(file)
  }

  function handleImportDragOver(event: DragEvent<HTMLDivElement>) {
    event.preventDefault()
    if (importRunning) return
    setImportDragOver(true)
  }

  function handleImportDragLeave() {
    setImportDragOver(false)
  }

  function handleImportDrop(event: DragEvent<HTMLDivElement>) {
    event.preventDefault()
    setImportDragOver(false)
    if (importRunning) return
    const file = event.dataTransfer.files?.[0]
    if (file) void handleImportFile(file)
  }

  // Closes the ended import's outcome for every browser (device-transfer "The
  // import reports what it did"). The card goes at once; if the server can't
  // be told it comes back with a short line, and its × works again. The answer
  // is the status as it now stands, so a newer run is never hidden by a late
  // close.
  async function handleCloseImportReport() {
    const run = importStatus?.finishedAt
    if (!run) return
    setClosedImportRun(run)
    setImportCloseError(null)
    setImportDetailsOpen(false)
    try {
      setImportStatus(await dismissTransferImport(run))
      applyJobOutcomeSeen('fileImport', run)
    } catch {
      setClosedImportRun(null)
      setImportCloseError("Couldn't close this. Please try again.")
    }
  }

  // The status read failing with nothing held is a failure, not a page that
  // is still loading (page-load-states).
  if (appStatusFailed) return <LoadFailedNotice what="settings" onRetry={retryAppStatus} />
  if (loading || !appStatus) return <LoadingNotice className="settings-page__loading" />

  const jobs = appStatus.jobs

  // The import's outcome is a card once the run has ended and its status has
  // loaded for that same run; the ended job line is only the fallback for a
  // status that couldn't be read (D5). A run I closed stays hidden.
  const importEnded = jobs.fileImport.phase === 'Complete' || jobs.fileImport.phase === 'Failed'
  const importCard =
    importEnded &&
    importStatus !== null &&
    importStatus.finishedAt !== null &&
    jobs.fileImport.finishedAt !== null &&
    new Date(importStatus.finishedAt).getTime() === new Date(jobs.fileImport.finishedAt).getTime() &&
    !importStatus.dismissed &&
    closedImportRun !== importStatus.finishedAt
      ? importStatus
      : null

  return (
    <div className="settings-page">
      <div className="settings-page__header">
        <h1>Settings</h1>
        <p className="settings-page__subtitle">Sync status, corrective tools, and account connections.</p>
      </div>

      {/* Between the header and the first group, and only while a newer
          version is out, so it takes no space otherwise. */}
      {appStatus.appVersion.current !== null && appStatus.appVersion.newer !== null && (
        <UpdateNotice current={appStatus.appVersion.current} newer={appStatus.appVersion.newer} />
      )}

      <SettingsGroup title="Preferences">
        <SettingsToggleRow
          checked={alwaysShowCompletedScores}
          onChange={toggleAlwaysShowCompletedScores}
          label="Always show MAL scores for completed and dropped shows"
          hint="Even when scores are hidden."
        />
        <SettingsToggleRow
          checked={hideHentai}
          onChange={toggleHideHentai}
          label="Hide NSFW"
          hint="Hides Rx titles in seasons, years, games, studio pages and compared lists. A song video marked NSFW waits until you ask for it."
        />
        <TimeZoneRow zones={appStatus.time.zones} />
      </SettingsGroup>

      <SettingsGroup title="Sync">
        {jobs.listImport.phase !== 'NotStarted' && (
          <SettingsAction
            title="MyAnimeList list import"
            hint="Adds anime from your MyAnimeList list that aren't here yet."
            state={
              <JobProgress
                phase={jobs.listImport.phase}
                done={jobs.listImport.done}
                total={jobs.listImport.total}
                noun="anime"
                error={jobs.listImport.error}
                retryAt={jobs.listImport.retryAt}
                noRetryPlanned={jobs.listImport.phase === 'Failed' && jobs.listImport.retryAt === null}
                finishedAt={jobs.listImport.finishedAt}
                outcomeSeen={jobs.listImport.outcomeSeen}
              />
            }
          />
        )}

        <dl className="settings-stats">
          <div className="settings-stats__row">
            <dt>Pending / retrying</dt>
            <dd>{appStatus.sync.pendingCount}</dd>
          </div>
          <div className="settings-stats__row">
            <dt>Held for review</dt>
            {/* design.md D14: taken from the held-list payload, not
                sync.heldCount, so it never disagrees with the rows below. */}
            <dd>{heldChanges?.length ?? 0}</dd>
          </div>
          <div className="settings-stats__row">
            <dt>Last successful sync</dt>
            <dd>{formatTimestamp(appStatus.sync.lastSyncedAt)}</dd>
          </div>
          <div className="settings-stats__row">
            <dt>Weekly check</dt>
            <dd>{formatWeeklyCheck(appStatus.weeklyCheck)}</dd>
          </div>
        </dl>

        <SettingsAction
          title="Sync now"
          hint={
            heldChanges && heldChanges.length > 0
              ? 'Sends your unsent changes to MyAnimeList now. Held changes wait for your decision below.'
              : 'Sends your unsent changes to MyAnimeList now.'
          }
          state={
            <JobProgress
              phase={jobs.syncNow.phase}
              done={jobs.syncNow.done}
              total={jobs.syncNow.total}
              noun="sent"
              error={jobs.syncNow.error}
              finishedAt={jobs.syncNow.finishedAt}
              outcomeSeen={jobs.syncNow.outcomeSeen}
            />
          }
          button={
            <button type="button" onClick={handleSyncNow} disabled={startingSyncNow || jobs.syncNow.phase === 'Running'}>
              {jobs.syncNow.phase === 'Running' ? 'Resyncing…' : 'Resync now'}
            </button>
          }
        />

        <SettingsAction
          title="Run full reconciliation"
          hint="Compares your list with MyAnimeList. You review the differences before anything changes."
          state={
            <JobProgress
              phase={jobs.reconcile.phase}
              done={jobs.reconcile.done}
              total={jobs.reconcile.total}
              noun="anime read"
              error={jobs.reconcile.error}
              finishedAt={jobs.reconcile.finishedAt}
              outcomeSeen={jobs.reconcile.outcomeSeen}
            />
          }
          button={
            <button type="button" onClick={handleReconcileNow} disabled={startingReconcile || jobs.reconcile.phase === 'Running'}>
              {jobs.reconcile.phase === 'Running' ? 'Reconciling…' : 'Run full reconciliation'}
            </button>
          }
        />

        {heldChanges && heldChanges.length > 0 && (
          <div className="settings-subsection">
            <h3 className="settings-subsection__title">Changes held for review</h3>
            <p className="settings-subsection__hint">
              These changes never reached MyAnimeList. Accept sends yours; Decline keeps MyAnimeList's.
            </p>
            <ul className="settings-held-list">
              {heldChanges.map((item) => {
                const displayTitle = pickDisplayTitle(item.title, item.englishTitle)
                const busy = heldActingId === item.animeId || heldDecisionRunning
                const destructiveDecline = item.kind === 'Entry' && item.remoteValues === null && !item.remoteUnavailable
                return (
                  <li key={item.animeId} className="settings-held-row">
                    <RowPicture src={item.pictureUrl} className="settings-held-row__picture" />
                    <div className="settings-held-row__body">
                      <span className="settings-held-row__title" title={displayTitle}>
                        {displayTitle}
                      </span>
                      <span className="settings-held-row__meta">
                        {item.kind === 'Removal' ? 'Queued removal' : 'Unsent edit'} — held since{' '}
                        {formatTimestamp(item.heldAt)}
                      </span>
                      <ul className="settings-held-row__changes">
                        {item.recentChanges.map((change, index) => (
                          <li key={index}>
                            {summarizeHeldChange(change)} — {formatTimestamp(change.timestamp)}
                          </li>
                        ))}
                        {item.additionalChangeCount > 0 && <li>and {item.additionalChangeCount} more…</li>}
                      </ul>
                      <span className="settings-held-row__meta">
                        Would send: {item.localValues ? formatHeldValues(item.localValues) : 'remove from MyAnimeList'}
                      </span>
                      <span className="settings-held-row__meta">
                        MyAnimeList currently holds:{' '}
                        {item.remoteUnavailable
                          ? "couldn't be read"
                          : item.remoteValues
                            ? formatHeldValues(item.remoteValues)
                            : 'no entry for this anime'}
                      </span>
                      {destructiveDecline && (
                        <span className="settings-box__error">
                          MyAnimeList holds no entry for this anime — declining removes it from your list locally.
                        </span>
                      )}
                    </div>
                    <div className="settings-box__buttons settings-box__buttons--column">
                      <button type="button" onClick={() => handleDeclineHeld(item.animeId)} disabled={busy}>
                        {heldActingId === item.animeId ? 'Working…' : 'Decline'}
                      </button>
                      <button type="button" onClick={() => handleAcceptHeld(item.animeId)} disabled={busy}>
                        {heldActingId === item.animeId ? 'Working…' : 'Accept'}
                      </button>
                    </div>
                  </li>
                )
              })}
            </ul>
            <JobProgress
              phase={jobs.heldDecision.phase}
              done={jobs.heldDecision.done}
              total={jobs.heldDecision.total}
              noun="decided"
              error={jobs.heldDecision.error}
              finishedAt={jobs.heldDecision.finishedAt}
              outcomeSeen={jobs.heldDecision.outcomeSeen}
            />
            {heldError && <p className="settings-box__error">{heldError}</p>}
            <div className="settings-box__buttons">
              <button type="button" onClick={handleDeclineAllHeld} disabled={heldDecisionRunning || startingHeldAction !== null}>
                Decline all
              </button>
              <button type="button" onClick={handleAcceptAllHeld} disabled={heldDecisionRunning || startingHeldAction !== null}>
                Accept all
              </button>
            </div>
          </div>
        )}

        {diff && (
          <div className="settings-subsection">
            <h3 className="settings-subsection__title">Differences from MyAnimeList</h3>
            <p className="settings-subsection__hint">
              Found {formatTimestamp(diff.computedAt)}. Accept applies these; Cancel drops them.
            </p>
            <ul className="settings-diff-list">
              {diff.entries.map((entry) => (
                <li key={entry.animeId} className="settings-diff-row">
                  <RowPicture src={entry.pictureUrl} className="settings-diff-row__picture" />
                  <span className="settings-diff-row__title" title={entry.title}>
                    {entry.title}
                  </span>
                  <span className="settings-diff-row__detail">
                    {RECONCILIATION_CHANGE_TYPE_LABELS[entry.changeType]}
                    {entry.changeType === 'RemovedOnMal' ? ' — here: ' : ' — '}
                    {STATUS_LABELS[entry.status]},{' '}
                    {entry.episodesWatched} ep{entry.myScore !== null ? `, score ${entry.myScore}` : ''}
                  </span>
                </li>
              ))}
            </ul>
            {diffError && <p className="settings-box__error">{diffError}</p>}
            <div className="settings-box__buttons">
              <button type="button" onClick={handleCancelDiff} disabled={reviewing}>
                Cancel
              </button>
              <button type="button" onClick={handleAcceptDiff} disabled={reviewing}>
                {reviewing ? 'Applying…' : 'Accept'}
              </button>
            </div>
          </div>
        )}
      </SettingsGroup>

      <SettingsGroup title="Data tools">
        <SettingsAction
          title="Library data"
          hint="What setup brought in, and anything still loading."
          state={<LibraryDataEntry />}
        />

        <SettingsAction
          title="Airing dates"
          hint="Re-fetches episode air dates from AniList. Refresh all skips finished shows; Force all fetches everything again and takes longer."
          state={
            <JobProgress
              phase={jobs.airingRefresh.phase}
              done={jobs.airingRefresh.done}
              total={jobs.airingRefresh.total}
              noun="processed"
              error={jobs.airingRefresh.error}
              finishedAt={jobs.airingRefresh.finishedAt}
              outcomeSeen={jobs.airingRefresh.outcomeSeen}
            />
          }
          button={
            <div className="settings-action__stack">
              <button
                type="button"
                onClick={() => handleAiringFullRefresh(false)}
                disabled={startingAiringRefresh || jobs.airingRefresh.phase === 'Running'}
              >
                {jobs.airingRefresh.phase === 'Running' && airingRefreshMode !== 'force'
                  ? 'Refreshing…'
                  : 'Refresh all airing dates'}
              </button>
              <button
                type="button"
                onClick={() => handleAiringFullRefresh(true)}
                disabled={startingAiringRefresh || jobs.airingRefresh.phase === 'Running'}
              >
                {jobs.airingRefresh.phase === 'Running' && airingRefreshMode === 'force'
                  ? 'Forcing…'
                  : 'Force all airing dates'}
              </button>
            </div>
          }
        />

        <SettingsAction
          title="Build all series"
          hint="Finds the series for every anime in your list that isn't in one yet. Can take a while."
          state={
            <JobProgress
              phase={jobs.seriesBuild.phase}
              done={jobs.seriesBuild.done}
              total={jobs.seriesBuild.total}
              noun="processed"
              error={jobs.seriesBuild.error}
              finishedAt={jobs.seriesBuild.finishedAt}
              outcomeSeen={jobs.seriesBuild.outcomeSeen}
            />
          }
          button={
            <button type="button" onClick={handleSeriesBulkBuild} disabled={startingSeriesBulkBuild || jobs.seriesBuild.phase === 'Running'}>
              {jobs.seriesBuild.phase === 'Running' ? 'Building…' : 'Build all series from my list'}
            </button>
          }
        />

        <div className="settings-subsection">
          <h3 className="settings-subsection__title">Force-refresh anime metadata</h3>
          <p className="settings-subsection__hint">Refreshes one anime's details from MyAnimeList.</p>
          <AnimeRefreshPicker />
        </div>
      </SettingsGroup>

      <SettingsGroup title="Files">
        <SettingsAction
          title="Back up my list"
          hint="Saves your list as a file to keep."
          state={
            <>
              {backupFileName && <p className="settings-box__hint">Saved {backupFileName}.</p>}
              {backupError && <p className="settings-box__error">{backupError}</p>}
            </>
          }
          button={
            <button type="button" onClick={handleListBackup} disabled={backingUp}>
              {backingUp ? 'Backing up…' : 'Back up'}
            </button>
          }
        />

        {/* Opens the compare page, which takes the file itself; this action
            takes no file and starts nothing (settings-page "The compare
            action opens the compare page"), so it is no drop target. */}
        <SettingsAction
          title="Compare lists"
          hint="Compares someone else's list with yours."
          button={<Link to="/compare">Compare</Link>}
        />

        <SettingsAction
          title="Export to a file"
          hint="Saves your ranking, chosen pictures and titles, and edit history for your other device."
          state={
            <>
              {exportedFileName && <p className="settings-box__hint">Saved {exportedFileName}.</p>}
              {exportError && <p className="settings-box__error">{exportError}</p>}
            </>
          }
          button={
            <button type="button" onClick={handleExport} disabled={exporting}>
              {exporting ? 'Exporting…' : 'Export'}
            </button>
          }
        />

        <SettingsAction
          title="Import from a file"
          hint="Adds a file exported on your other device. Newer changes win, and it can't be undone."
          className={importDragOver ? 'settings-action--drop-target' : undefined}
          onDragOver={handleImportDragOver}
          onDragLeave={handleImportDragLeave}
          onDrop={handleImportDrop}
          state={
            <>
              {(jobs.fileImport.phase === 'Running' || importStatus === null) && (
                <JobProgress
                  phase={jobs.fileImport.phase}
                  done={jobs.fileImport.done}
                  total={jobs.fileImport.total}
                  noun="fetches"
                  error={
                    jobs.fileImport.phase === 'Failed'
                      ? `${jobs.fileImport.error ?? 'Unknown error'}. Nothing from the file was applied.`
                      : jobs.fileImport.error
                  }
                  finishedAt={jobs.fileImport.finishedAt}
                  outcomeSeen={jobs.fileImport.outcomeSeen}
                />
              )}
              {importRefusal && <p className="settings-box__error">{importRefusal}</p>}
              {importCard && (
                <ImportReportCard
                  status={importCard}
                  closeError={importCloseError}
                  onClose={handleCloseImportReport}
                  onDetails={() => setImportDetailsOpen(true)}
                />
              )}
            </>
          }
          button={
            <>
              <button type="button" onClick={handleChooseImportFile} disabled={importing || importRunning}>
                {importing || importRunning ? 'Importing…' : 'Choose file…'}
              </button>
              {/* Never shown itself, and kept out of the state row so that row is
                  empty (and takes no space) when there is nothing to report. */}
              <input
                ref={importInputRef}
                type="file"
                accept=".json,application/json"
                className="settings-import-input"
                onChange={handleImportFileInputChange}
              />
            </>
          }
        />
      </SettingsGroup>

      <SettingsGroup title="Account">
        {appStatus.malConnection.state === 'Lost' ? (
          <p className="settings-box__error">
            Lost connection to MyAnimeList on {formatTimestamp(appStatus.malConnection.lostAt)}, so your changes
            aren't being sent. Re-authorize to reconnect.
          </p>
        ) : (
          <p className="settings-box__hint">{appStatus.malConnection.state === 'Connected' ? 'Connected.' : 'Not connected.'}</p>
        )}
        {connectError && (
          <p className="settings-box__error" role="alert">
            {CONNECT_ERROR_MESSAGES[connectError]} Re-authorize to try again.
          </p>
        )}
        <a className="settings-box__link" href="/api/mal-auth/start">
          Re-authorize with MAL
        </a>
      </SettingsGroup>

      {/* Holds no control, so it follows Account, which stays the last group
          of controls (settings-page "Settings are organised into named
          groups"). TMDB's API terms require its logo and notice to be shown
          prominently in the app, and this page is the app's only
          about/credits-style surface; the picture picker shows the same
          attribution wherever it offers TMDB images. Always shown, key or not:
          it names a service the app supports, not one it has called. */}
      <SettingsGroup title="Credits">
        <TmdbAttribution />
        {/* The openings and endings, and the game built on them, come from
            AnimeThemes (anime-themes "AnimeThemes is credited in Settings"). A
            plain text credit: their logo is not ours to use. This is the only
            credit; a themes section and the game's reveal carry none. */}
        <p className="settings-box__hint settings-credit">
          Openings and endings come from{' '}
          <a href="https://animethemes.moe/" target="_blank" rel="noreferrer">
            AnimeThemes
          </a>
          . This application is not affiliated with AnimeThemes.
        </p>
      </SettingsGroup>

      {/* The running version (settings-page "The page names the running
          version"), beneath the last group and outside it, so Credits still
          closes the groups. Left out when the server can't read its version. */}
      {appStatus.appVersion.current !== null && (
        <p className="settings-box__hint settings-page__version">BetterMAL {appStatus.appVersion.current}</p>
      )}

      {importDetailsOpen && importCard?.report && (
        <ImportReportOverlay
          status={{ ...importCard, report: importCard.report }}
          onClose={() => setImportDetailsOpen(false)}
        />
      )}
    </div>
  )
}

// Search-and-pick input feeding the existing single-anime refresh endpoint —
// same debounced search backing the navbar's SearchBar, just without
// navigation on selection.
type AnimeOnlySearchResult = Extract<AnimeSearchResult, { kind: 'anime' }>

function AnimeRefreshPicker() {
  const [query, setQuery] = useState('')
  const [selected, setSelected] = useState<AnimeOnlySearchResult | null>(null)
  const [refreshing, setRefreshing] = useState(false)
  const [message, setMessage] = useState<string | null>(null)
  const containerRef = useRef<HTMLDivElement>(null)
  const { results: rawResults, open, dismiss, reopen } = useAnimeSearch(query)
  // This picker refreshes a single anime's cached metadata — a series has no
  // such target, so its rows are filtered out rather than offered here.
  const results = rawResults.filter(
    (result): result is AnimeOnlySearchResult => result.kind === 'anime',
  )

  useClickOutside(containerRef, dismiss)

  function pick(result: AnimeOnlySearchResult) {
    setSelected(result)
    setQuery(pickDisplayTitle(result.title, result.englishTitle))
    dismiss()
    setMessage(null)
  }

  async function handleRefresh() {
    if (!selected || refreshing) return
    setRefreshing(true)
    setMessage(null)
    const displayTitle = pickDisplayTitle(selected.title, selected.englishTitle)
    try {
      await refreshAnime(selected.id)
      setMessage(`Refreshed "${displayTitle}".`)
    } catch {
      setMessage(`Couldn't refresh "${displayTitle}". Please try again.`)
    } finally {
      setRefreshing(false)
    }
  }

  return (
    <div className="settings-refresh-picker">
      <div className="settings-refresh-picker__search" ref={containerRef}>
        <input
          type="search"
          placeholder="Search anime…"
          value={query}
          onChange={(event) => {
            setQuery(event.target.value)
            setSelected(null)
            reopen()
          }}
          onFocus={reopen}
          aria-label="Search anime to refresh"
        />
        {open && results.length > 0 && (
          <ul className="settings-refresh-picker__dropdown">
            {results.map((result) => (
              <li key={result.id}>
                <button type="button" onClick={() => pick(result)}>
                  {result.pictureUrl && <RowPicture src={result.pictureUrl} className="settings-refresh-picker__thumb" />}
                  <span>{pickDisplayTitle(result.title, result.englishTitle)}</span>
                </button>
              </li>
            ))}
          </ul>
        )}
      </div>
      <button
        type="button"
        className="settings-refresh-picker__button"
        onClick={handleRefresh}
        disabled={!selected || refreshing}
      >
        {refreshing ? 'Refreshing…' : 'Refresh'}
      </button>
      {message && <p className="settings-box__hint">{message}</p>}
    </div>
  )
}
