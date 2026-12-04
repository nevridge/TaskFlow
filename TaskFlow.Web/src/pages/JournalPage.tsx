import { useMemo, useRef, useState, useEffect } from 'react'
import { useParams, useOutletContext, useNavigate, useLocation } from 'react-router-dom'
import { useEnsureJournalEntry } from '@/hooks/useJournal'
import { urlDateToISO, todayISO, isValidISODate, addDays, addWeekdays, isoToUrlDate, prevWeekday } from '@/lib/journal-utils'
import { DateNav } from '@/components/journal/DateNav'
import { JournalHeader } from '@/components/journal/JournalHeader'
import { TodosSection } from '@/components/journal/TodosSection'
import type { TodosSectionHandle } from '@/components/journal/TodosSection'
import { DailyLogSection } from '@/components/journal/DailyLogSection'
import type { DailyLogSectionHandle } from '@/components/journal/DailyLogSection'
import { NotesSection } from '@/components/journal/NotesSection'
import type { NotesSectionHandle } from '@/components/journal/NotesSection'
import { useJournalKeyboardShortcuts } from '@/hooks/useJournalKeyboardShortcuts'
import type { AppContext } from '@/components/Layout'
import '@/journal.css'
import type { JournalLogEntryResponseDto } from '@/api/journal'

// A stable reference for a day with no entry, so the log section's memo holds.
const EMPTY_LOGS: JournalLogEntryResponseDto[] = []

export function JournalPage() {
  const { date: urlDate } = useParams<{ date: string }>()
  const navigate = useNavigate()
  const location = useLocation()

  const isoDate = useMemo(
    () => (urlDate ? urlDateToISO(urlDate) : todayISO()),
    [urlDate],
  )

  // Fall back to today if the param is missing or malformed
  const effectiveDate = isValidISODate(isoDate) ? isoDate : todayISO()

  const { isDark, headerStyle, todoSort, projectStart, weekdaysOnly } = useOutletContext<AppContext>()

  // When weekdays-only is on, a weekend date loads Friday: the redirect effect navigates there, but the
  // entry hook runs first and must never start a weekend day.
  const entryDate = weekdaysOnly ? prevWeekday(effectiveDate) : effectiveDate
  const { entry, isMissing, isLoading, error, retry } = useEnsureJournalEntry(entryDate)

  const todosSectionRef = useRef<TodosSectionHandle>(null)
  const logSectionRef = useRef<DailyLogSectionHandle>(null)
  const notesSectionRef = useRef<NotesSectionHandle>(null)

  useEffect(() => {
    if (!weekdaysOnly) return
    const friday = prevWeekday(effectiveDate)
    if (friday !== effectiveDate) {
      // Keep any incoming one-shot state (e.g. focusTaskId from the details page); weekendRedirect is set last.
      navigate(`/journal/${isoToUrlDate(friday)}`, { replace: true, state: { ...(location.state ?? {}), weekendRedirect: true } })
    }
  }, [effectiveDate, weekdaysOnly, navigate, location.state])

  const [notificationMsg, setNotificationMsg] = useState<string | null>(() =>
    location.state?.weekendRedirect ? 'Weekdays only — redirected to Friday' : null
  )

  useEffect(() => {
    if (!notificationMsg) return
    const id = setTimeout(() => setNotificationMsg(null), 3000)
    return () => clearTimeout(id)
  }, [notificationMsg])

  const isFirstRender = useRef(true)
  useEffect(() => {
    if (isFirstRender.current) { isFirstRender.current = false; return }
    setNotificationMsg(weekdaysOnly ? 'Weekdays only on' : 'Weekdays only off')
  }, [weekdaysOnly])

  useJournalKeyboardShortcuts({
    onNewTodo: () => todosSectionRef.current?.focusDraftInput(),
    onNewLog: () => logSectionRef.current?.focusDraftInput(),
    onNewNote: () => notesSectionRef.current?.focusNewNote(),
    onPrevDay: () => { navigate(`/journal/${isoToUrlDate(weekdaysOnly ? addWeekdays(effectiveDate, -1) : addDays(effectiveDate, -1))}`) },
    onNextDay: () => { navigate(`/journal/${isoToUrlDate(weekdaysOnly ? addWeekdays(effectiveDate, 1) : addDays(effectiveDate, 1))}`) },
    onTodoNext: () => todosSectionRef.current?.focusAdjacentTodo('next') ?? false,
    onTodoPrev: () => todosSectionRef.current?.focusAdjacentTodo('prev') ?? false,
    onTodoOpen: () => todosSectionRef.current?.openFocusedTodo() ?? false,
    onTodoToggle: () => todosSectionRef.current?.toggleFocusedTodo() ?? false,
  })

  return (
    <div className={'journal-page' + (isDark ? ' is-dark' : '')}>
      <div className="j-shell">
        <DateNav isoDate={effectiveDate} weekdaysOnly={weekdaysOnly} />

        {notificationMsg && (
          <div className="j-notify">{notificationMsg}</div>
        )}

        {error && (
          <div className="j-error" role="alert">
            <span>Failed to load journal entry. Please refresh.</span>
            <button type="button" className="j-retry" onClick={retry}>Retry</button>
          </div>
        )}

        <article className="journal">
          <JournalHeader isoDate={effectiveDate} style={headerStyle} projectStart={projectStart} weekdaysOnly={weekdaysOnly} />

          {isLoading && !entry && !isMissing ? (
            <div className="j-loading">Loading…</div>
          ) : entry || isMissing ? (
            <>
              <section className="j-grid">
                <TodosSection
                  ref={todosSectionRef}
                  entryId={entry?.id}
                  isoDate={effectiveDate}
                  sort={todoSort}
                />
                {/* Keyed on the date, not the entry: creating the entry must not remount (and lose a draft). */}
                <DailyLogSection
                  ref={logSectionRef}
                  key={entryDate}
                  entryId={entry?.id}
                  isoDate={entryDate}
                  logEntries={entry?.logEntries ?? EMPTY_LOGS}
                />
              </section>

              <NotesSection
                ref={notesSectionRef}
                key={entryDate}
                entryId={entry?.id}
                isoDate={entryDate}
              />
            </>
          ) : null}
        </article>
      </div>

    </div>
  )
}
