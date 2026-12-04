import React from 'react'
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MemoryRouter, Routes, Route, Link } from 'react-router-dom'

// The entry hook and the sections are stubbed, except where the empty-day tests below turn the real ones on.
const sections = vi.hoisted(() => ({ real: false }))

vi.mock('@/hooks/useJournal', async importOriginal => ({
  ...(await importOriginal<typeof import('@/hooks/useJournal')>()),
  useEnsureJournalEntry: vi.fn(),
}))

// Only the real sections reach these.
vi.mock('@/api/journal')
vi.mock('@/context/usePrefs', () => ({
  usePrefs: vi.fn(() => ({ autoCompleteParentWhenChildrenDone: false })),
}))
vi.mock('@/components/journal/TaskTypeahead', () => ({ TaskTypeahead: () => null }))

vi.mock('@/components/journal/DateNav', () => ({
  DateNav: ({ isoDate }: { isoDate: string }) => <div data-testid="date-nav">{isoDate}</div>,
}))

vi.mock('@/components/journal/JournalHeader', () => ({
  JournalHeader: () => <div data-testid="journal-header" />,
}))

vi.mock('@/components/journal/TodosSection', async importOriginal => {
  const { TodosSection: Real } = await importOriginal<typeof import('@/components/journal/TodosSection')>()
  const Stub = React.forwardRef((_props: unknown, ref: React.Ref<{ focusDraftInput: () => void }>) => {
    const inputRef = React.useRef<HTMLInputElement>(null)
    React.useImperativeHandle(ref, () => ({ focusDraftInput: () => inputRef.current?.focus() }))
    return (
      <div data-testid="todos-section">
        <input data-testid="todos-draft" ref={inputRef} />
      </div>
    )
  })
  return {
    TodosSection: React.forwardRef<TodosSectionHandle, React.ComponentPropsWithoutRef<typeof Real>>((props, ref) =>
      sections.real ? <Real {...props} ref={ref} /> : <Stub ref={ref} />),
  }
})

vi.mock('@/components/journal/DailyLogSection', async importOriginal => {
  const { DailyLogSection: Real } = await importOriginal<typeof import('@/components/journal/DailyLogSection')>()
  const Stub = React.forwardRef((_props: unknown, ref: React.Ref<{ focusDraftInput: () => void }>) => {
    const inputRef = React.useRef<HTMLInputElement>(null)
    React.useImperativeHandle(ref, () => ({ focusDraftInput: () => inputRef.current?.focus() }))
    return (
      <div data-testid="log-section">
        <input data-testid="log-draft" ref={inputRef} />
      </div>
    )
  })
  return {
    DailyLogSection: React.forwardRef<DailyLogSectionHandle, React.ComponentPropsWithoutRef<typeof Real>>((props, ref) =>
      sections.real ? <Real {...props} ref={ref} /> : <Stub ref={ref} />),
  }
})

vi.mock('@/components/journal/NotesSection', async importOriginal => {
  const { NotesSection: Real } = await importOriginal<typeof import('@/components/journal/NotesSection')>()
  const Stub = React.forwardRef((_props: unknown, ref: React.Ref<{ focusNewNote: () => void }>) => {
    const inputRef = React.useRef<HTMLInputElement>(null)
    React.useImperativeHandle(ref, () => ({ focusNewNote: () => inputRef.current?.focus() }))
    return (
      <div data-testid="notes-section">
        <input data-testid="notes-draft" ref={inputRef} />
      </div>
    )
  })
  return {
    NotesSection: React.forwardRef<NotesSectionHandle, React.ComponentPropsWithoutRef<typeof Real>>((props, ref) =>
      sections.real ? <Real {...props} ref={ref} /> : <Stub ref={ref} />),
  }
})

const mockNavigate = vi.fn()

vi.mock('react-router-dom', async (importOriginal) => {
  const actual = await importOriginal<typeof import('react-router-dom')>()
  return {
    ...actual,
    useNavigate: () => mockNavigate,
    useOutletContext: () => mockOutletContext,
  }
})

const mockOutletContext = {
  isDark: false,
  headerStyle: 'stat' as const,
  todoSort: 'manual' as const,
  projectStart: '2026-05-09',
  weekdaysOnly: false,
}

import * as journalApi from '@/api/journal'
import type { TodosSectionHandle } from '@/components/journal/TodosSection'
import type { DailyLogSectionHandle } from '@/components/journal/DailyLogSection'
import type { NotesSectionHandle } from '@/components/journal/NotesSection'
import { useEnsureJournalEntry } from '@/hooks/useJournal'
import { makeProviders } from '@/test/renderWithToast'
import { JournalPage } from './JournalPage'

const baseEntry = {
  id: 1,
  date: '2026-05-28',
  title: 'May 28, 2026',
  todoTaskItemIds: [],
  logEntries: [],
  createdAt: '2026-05-28T00:00:00Z',
  summary: null,
  updatedAt: null,
}

function renderPage(path = '/journal/05-28-2026') {
  return render(
    <MemoryRouter initialEntries={[path]}>
      <Routes>
        <Route path="/journal/:date" element={<JournalPage />} />
      </Routes>
    </MemoryRouter>,
  )
}

/** The providers the real sections need, around a route that renders the page at the current date. */
function wrapperAt(path: string) {
  const Providers = makeProviders()
  return function Wrapper({ children }: { children: React.ReactNode }) {
    return (
      <Providers>
        <MemoryRouter initialEntries={[path]}>
          <Routes>
            <Route path="/journal/:date" element={children} />
          </Routes>
        </MemoryRouter>
      </Providers>
    )
  }
}

describe('JournalPage', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    mockOutletContext.weekdaysOnly = false
    vi.mocked(useEnsureJournalEntry).mockReturnValue({
      entry: baseEntry,
      isLoading: false,
      error: null,
    } as never)
  })

  afterEach(() => {
    document.body.innerHTML = ''
  })

  it('shows loading state', () => {
    vi.mocked(useEnsureJournalEntry).mockReturnValue({ entry: undefined, isLoading: true, error: null } as never)
    renderPage()
    expect(screen.getByText(/loading/i)).toBeInTheDocument()
  })

  it('shows error message when error is present', () => {
    vi.mocked(useEnsureJournalEntry).mockReturnValue({
      entry: undefined,
      isLoading: false,
      error: new Error('fetch failed'),
    } as never)
    renderPage()
    expect(screen.getByText(/failed to load journal entry/i)).toBeInTheDocument()
  })

  it('renders todos, log, and notes sections when entry is loaded', () => {
    renderPage()
    expect(screen.getByTestId('todos-section')).toBeInTheDocument()
    expect(screen.getByTestId('log-section')).toBeInTheDocument()
    expect(screen.getByTestId('notes-section')).toBeInTheDocument()
  })

  it('keeps the section order: DateNav, header, TODOs, Daily Log, Notes', () => {
    renderPage()
    const order = ['date-nav', 'journal-header', 'todos-section', 'log-section', 'notes-section']
      .map(id => screen.getByTestId(id))
    for (let i = 1; i < order.length; i++) {
      expect(order[i - 1].compareDocumentPosition(order[i]) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
    }
  })

  // Real page, entry hook and sections: only the API is mocked.
  describe('on a day with no entry', () => {
    const NO_TODOS = 'No TODOs yet — add one below.'
    const NO_LOGS = 'No log entries yet — capture what you worked on above.'
    const NO_NOTES = 'No notes yet — capture anything below.'

    beforeEach(async () => {
      sections.real = true
      const actual = await vi.importActual<typeof import('@/hooks/useJournal')>('@/hooks/useJournal')
      vi.mocked(useEnsureJournalEntry).mockImplementation(actual.useEnsureJournalEntry)
      vi.mocked(journalApi.getJournalDay).mockResolvedValue({ error: {}, response: { status: 404 } } as never)
    })

    afterEach(() => {
      sections.real = false
    })

    it.each([
      ['past', '01-05-2001', true],
      ['future', '01-04-2999', false],
    ])('shows header and all three sections when the day has no entry (%s)', async (_name, date, todoDisabled) => {
      render(<JournalPage />, { wrapper: wrapperAt(`/journal/${date}`) })
      expect(await screen.findByText(NO_TODOS)).toBeInTheDocument()
      expect(screen.getByText(NO_LOGS)).toBeInTheDocument()
      expect(screen.getByText(NO_NOTES)).toBeInTheDocument()
      expect(screen.getByTestId('journal-header')).toBeInTheDocument()
      expect(screen.queryByText(/loading/i)).not.toBeInTheDocument()
      expect(screen.queryByRole('alert')).not.toBeInTheDocument()

      const todoInput = screen.getByPlaceholderText(todoDisabled ? 'Adding tasks is disabled for past dates' : 'Add a TODO and press Enter')
      expect(todoInput).toHaveProperty('disabled', todoDisabled)
      expect(screen.queryByText(/cannot add tasks to past days/i) !== null).toBe(todoDisabled)
      // A disabled entry-less query would otherwise fetch todos or notes for a made-up id.
      expect(journalApi.getJournalTodos).not.toHaveBeenCalled()
      expect(journalApi.getJournalNotes).not.toHaveBeenCalled()
      expect(journalApi.startJournalDay).not.toHaveBeenCalled()
    })

    it('clears the log and note save alerts and drafts on a switch to a cached date', async () => {
      vi.mocked(journalApi.startJournalDay).mockRejectedValue(new Error('boom'))
      const Wrapper = wrapperAt('/journal/01-05-2999')
      render(
        <Wrapper>
          <Link to="/journal/01-04-2999">other day</Link>
          <Link to="/journal/01-05-2999">first day</Link>
          <JournalPage />
        </Wrapper>,
      )
      const logInput = () => screen.getByPlaceholderText(/what did you just work on/i)
      const noteInput = () => screen.getByPlaceholderText(/add a note/i)
      // Both dates are loaded first: a switch to an uncached one would remount the sections behind "Loading…".
      await screen.findByText(NO_LOGS)
      await userEvent.click(screen.getByRole('link', { name: 'other day' }))
      await screen.findByText(NO_LOGS)

      await userEvent.type(logInput(), 'a log{Enter}')
      await userEvent.type(noteInput(), 'a note{Enter}')
      await vi.waitFor(() => expect(screen.getAllByRole('alert')).toHaveLength(2))
      expect(logInput()).toHaveValue('a log')
      expect(noteInput()).toHaveValue('a note')

      await userEvent.click(screen.getByRole('link', { name: 'first day' }))
      expect(screen.queryByRole('alert')).not.toBeInTheDocument()
      expect(logInput()).toHaveValue('')
      expect(noteInput()).toHaveValue('')
    })
  })

  it.each([
    ['a cached entry', { entry: baseEntry, isMissing: false }],
    ['a cached empty day', { entry: undefined, isMissing: true }],
  ])('shows %s rather than the loading state', (_name, cached) => {
    vi.mocked(useEnsureJournalEntry).mockReturnValue({ ...cached, isLoading: true, error: null } as never)
    renderPage()
    expect(screen.getByTestId('log-section')).toBeInTheDocument()
    expect(screen.queryByText(/loading/i)).not.toBeInTheDocument()
  })

  it('offers Retry in the error banner and shows no sections when nothing is known', async () => {
    const retry = vi.fn()
    vi.mocked(useEnsureJournalEntry).mockReturnValue({ entry: undefined, isMissing: false, isLoading: false, error: new Error('x'), retry } as never)
    renderPage()
    expect(screen.getByRole('alert')).toHaveTextContent('Failed to load journal entry. Please refresh.')
    expect(screen.queryByTestId('log-section')).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Retry' }))
    expect(retry).toHaveBeenCalledTimes(1)
  })

  it('keeps cached sections under the error banner', () => {
    vi.mocked(useEnsureJournalEntry).mockReturnValue({ entry: baseEntry, isMissing: false, isLoading: false, error: new Error('x') } as never)
    renderPage()
    expect(screen.getByRole('alert')).toBeInTheDocument()
    expect(screen.getByTestId('log-section')).toBeInTheDocument()
  })

  it('parses date from URL and passes as isoDate to DateNav', () => {
    renderPage('/journal/05-28-2026')
    expect(screen.getByTestId('date-nav').textContent).toBe('2026-05-28')
  })

  it('does not crash with an invalid date in URL and passes today as isoDate', () => {
    vi.mocked(useEnsureJournalEntry).mockReturnValue({ entry: undefined, isLoading: false, error: null } as never)
    expect(() => renderPage('/journal/not-a-date')).not.toThrow()
    // Should call useEnsureJournalEntry with some valid date (today's fallback)
    expect(useEnsureJournalEntry).toHaveBeenCalled()
  })

  it('pressing t focuses todos-draft input', async () => {
    renderPage()
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 't', bubbles: true }))
    await vi.waitFor(() => {
      expect(document.activeElement).toBe(screen.getByTestId('todos-draft'))
    })
  })

  it('pressing l focuses log-draft input', async () => {
    renderPage()
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'l', bubbles: true }))
    await vi.waitFor(() => {
      expect(document.activeElement).toBe(screen.getByTestId('log-draft'))
    })
  })

  it('pressing n focuses notes-draft input', async () => {
    renderPage()
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'n', bubbles: true }))
    await vi.waitFor(() => {
      expect(document.activeElement).toBe(screen.getByTestId('notes-draft'))
    })
  })

  it('shortcuts are blocked when an input is focused', async () => {
    renderPage()
    const todosDraft = screen.getByTestId('todos-draft')
    const logDraft = screen.getByTestId('log-draft')
    todosDraft.focus()
    expect(document.activeElement).toBe(todosDraft)

    // Press 'l' — if the guard fires correctly, log-draft must NOT gain focus.
    // If the guard were absent, 'l' would call focusDraftInput on the log section
    // and activeElement would switch to log-draft, making the assertion below fail.
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'l', bubbles: true }))

    await new Promise(r => setTimeout(r, 50))
    expect(document.activeElement).not.toBe(logDraft)
    expect(document.activeElement).toBe(todosDraft)
  })

  it('keeps log and note drafts when the entry appears, and drops them on a date change', async () => {
    vi.mocked(useEnsureJournalEntry).mockReturnValue({ entry: undefined, isMissing: true, isLoading: false, error: null } as never)
    const ui = () => (
      <MemoryRouter initialEntries={['/journal/05-28-2026']}>
        <Link to="/journal/05-29-2026">next day</Link>
        <Routes>
          <Route path="/journal/:date" element={<JournalPage />} />
        </Routes>
      </MemoryRouter>
    )
    const { rerender } = render(ui())
    await userEvent.type(screen.getByTestId('log-draft'), 'half typed log')
    await userEvent.type(screen.getByTestId('notes-draft'), 'half typed note')

    vi.mocked(useEnsureJournalEntry).mockReturnValue({ entry: baseEntry, isMissing: false, isLoading: false, error: null } as never)
    rerender(ui())
    expect(screen.getByTestId('log-draft')).toHaveValue('half typed log')
    expect(screen.getByTestId('notes-draft')).toHaveValue('half typed note')

    await userEvent.click(screen.getByRole('link', { name: 'next day' }))
    expect(screen.getByTestId('log-draft')).toHaveValue('')
    expect(screen.getByTestId('notes-draft')).toHaveValue('')
  })

  it('redirects Saturday to preceding Friday when weekdaysOnly=true', () => {
    mockOutletContext.weekdaysOnly = true
    // 2026-05-30 is a Saturday; preceding Friday is 2026-05-29
    renderPage('/journal/05-30-2026')
    expect(mockNavigate).toHaveBeenCalledWith('/journal/05-29-2026', { replace: true, state: { weekendRedirect: true } })
  })

  it('never asks for a weekend day while weekdaysOnly redirects, so a weekend is never started', () => {
    mockOutletContext.weekdaysOnly = true
    renderPage('/journal/05-30-2026')
    const asked = new Set(vi.mocked(useEnsureJournalEntry).mock.calls.map(c => c[0]))
    expect(asked).toEqual(new Set(['2026-05-29']))
  })

  it('redirects Sunday to preceding Friday when weekdaysOnly=true', () => {
    mockOutletContext.weekdaysOnly = true
    // 2026-05-31 is a Sunday; preceding Friday is 2026-05-29
    renderPage('/journal/05-31-2026')
    expect(mockNavigate).toHaveBeenCalledWith('/journal/05-29-2026', { replace: true, state: { weekendRedirect: true } })
  })

  it('keeps focusTaskId and from through the weekend redirect, with weekendRedirect set last (#404)', () => {
    mockOutletContext.weekdaysOnly = true
    render(
      <MemoryRouter
        initialEntries={[{
          pathname: '/journal/05-30-2026',
          state: { from: '/journal/05-30-2026', focusTaskId: 7, weekendRedirect: false },
        }]}
      >
        <Routes>
          <Route path="/journal/:date" element={<JournalPage />} />
        </Routes>
      </MemoryRouter>,
    )
    expect(mockNavigate).toHaveBeenCalledTimes(1)
    expect(mockNavigate).toHaveBeenCalledWith('/journal/05-29-2026', {
      replace: true,
      state: { from: '/journal/05-30-2026', focusTaskId: 7, weekendRedirect: true },
    })
  })

  describe('keyboard shortcut weekdaysOnly navigation', () => {
    it('pressing [ skips to previous weekday when weekdaysOnly=true', async () => {
      mockOutletContext.weekdaysOnly = true
      // 2026-06-01 is a Monday; prev weekday = 2026-05-29 (Friday)
      renderPage('/journal/06-01-2026')
      document.dispatchEvent(new KeyboardEvent('keydown', { key: '[', bubbles: true }))
      await vi.waitFor(() => {
        expect(mockNavigate).toHaveBeenCalledWith('/journal/05-29-2026')
      })
    })

    it('pressing ] skips to next weekday when weekdaysOnly=true', async () => {
      mockOutletContext.weekdaysOnly = true
      // 2026-05-29 is a Friday; next weekday = 2026-06-01 (Monday)
      renderPage('/journal/05-29-2026')
      document.dispatchEvent(new KeyboardEvent('keydown', { key: ']', bubbles: true }))
      await vi.waitFor(() => {
        expect(mockNavigate).toHaveBeenCalledWith('/journal/06-01-2026')
      })
    })
  })

  describe('weekdaysOnly notification', () => {
    afterEach(() => {
      vi.useRealTimers()
    })

    it('shows notification when weekdaysOnly toggles to true', async () => {
      vi.useFakeTimers()
      const { rerender } = render(
        <MemoryRouter initialEntries={['/journal/05-28-2026']}>
          <Routes>
            <Route path="/journal/:date" element={<JournalPage />} />
          </Routes>
        </MemoryRouter>,
      )
      // weekdaysOnly starts false — no notification yet
      expect(screen.queryByText(/weekdays only on/i)).not.toBeInTheDocument()

      // Toggle weekdaysOnly to true
      mockOutletContext.weekdaysOnly = true
      rerender(
        <MemoryRouter initialEntries={['/journal/05-28-2026']}>
          <Routes>
            <Route path="/journal/:date" element={<JournalPage />} />
          </Routes>
        </MemoryRouter>,
      )

      await vi.waitFor(() => {
        expect(screen.getByText(/weekdays only on/i)).toBeInTheDocument()
      })
    })

    it('notification disappears after 3 seconds', async () => {
      vi.useFakeTimers()
      const { rerender } = render(
        <MemoryRouter initialEntries={['/journal/05-28-2026']}>
          <Routes>
            <Route path="/journal/:date" element={<JournalPage />} />
          </Routes>
        </MemoryRouter>,
      )

      // Toggle weekdaysOnly to true to trigger notification
      mockOutletContext.weekdaysOnly = true
      rerender(
        <MemoryRouter initialEntries={['/journal/05-28-2026']}>
          <Routes>
            <Route path="/journal/:date" element={<JournalPage />} />
          </Routes>
        </MemoryRouter>,
      )

      await vi.waitFor(() => {
        expect(screen.getByText(/weekdays only on/i)).toBeInTheDocument()
      })

      // Advance timers by 3 seconds — notification should disappear
      vi.runAllTimers()

      await vi.waitFor(() => {
        expect(screen.queryByText(/weekdays only on/i)).not.toBeInTheDocument()
      })
    })

    it('shows weekend-redirect notification when router state has weekendRedirect=true', async () => {
      vi.useFakeTimers()
      // weekdaysOnly is false so the redirect effect does not fire; only the state-based notification fires
      render(
        <MemoryRouter initialEntries={[{ pathname: '/journal/05-29-2026', state: { weekendRedirect: true } }]}>
          <Routes>
            <Route path="/journal/:date" element={<JournalPage />} />
          </Routes>
        </MemoryRouter>,
      )

      await vi.waitFor(() => {
        expect(screen.getByText(/weekdays only — redirected to friday/i)).toBeInTheDocument()
      })

      vi.runAllTimers()

      await vi.waitFor(() => {
        expect(screen.queryByText(/weekdays only — redirected to friday/i)).not.toBeInTheDocument()
      })
    })

    it('renders the banner between the DateNav and the header', async () => {
      render(
        <MemoryRouter initialEntries={[{ pathname: '/journal/05-29-2026', state: { weekendRedirect: true } }]}>
          <Routes>
            <Route path="/journal/:date" element={<JournalPage />} />
          </Routes>
        </MemoryRouter>,
      )

      const banner = await screen.findByText(/weekdays only — redirected to friday/i)
      const following = Node.DOCUMENT_POSITION_FOLLOWING
      expect(screen.getByTestId('date-nav').compareDocumentPosition(banner) & following).toBeTruthy()
      expect(banner.compareDocumentPosition(screen.getByTestId('journal-header')) & following).toBeTruthy()
    })
  })
})
