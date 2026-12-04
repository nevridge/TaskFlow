import { describe, it, expect, vi, beforeEach } from 'vitest'
import { render, screen } from '@testing-library/react'
import { makeProviders } from '@/test/renderWithToast'
import { MemoryRouter, Routes, Route, Outlet } from 'react-router-dom'

vi.mock('@/api/journal')
vi.mock('@/context/usePrefs', () => ({
  usePrefs: vi.fn(() => ({ autoCompleteParentWhenChildrenDone: false })),
}))
vi.mock('@/components/journal/DateNav', () => ({ DateNav: () => null }))
vi.mock('@/components/journal/JournalHeader', () => ({ JournalHeader: () => <div data-testid="journal-header" /> }))
vi.mock('@/components/journal/TaskTypeahead', () => ({ TaskTypeahead: () => null }))

import * as journalApi from '@/api/journal'
import { JournalPage } from './JournalPage'

const context = { isDark: false, headerStyle: 'stat', todoSort: 'manual', projectStart: '2026-05-09', weekdaysOnly: false }

function renderPage(date: string) {
  const Providers = makeProviders()
  return render(
    <Providers>
      <MemoryRouter initialEntries={[`/journal/${date}`]}>
        <Routes>
          <Route element={<Outlet context={context} />}>
            <Route path="/journal/:date" element={<JournalPage />} />
          </Route>
        </Routes>
      </MemoryRouter>
    </Providers>,
  )
}

// Real page, hook and sections: only the API is mocked.
describe('JournalPage on a day with no entry', () => {
  beforeEach(() => {
    vi.resetAllMocks()
    vi.mocked(journalApi.getJournalDay).mockResolvedValue({ error: {}, response: { status: 404 } } as never)
  })

  it.each([
    ['a past day', '01-05-2001', true],
    ['a future day', '01-04-2999', false],
  ])('renders %s as an ordinary empty day, creating nothing', async (_name, date, todoDisabled) => {
    renderPage(date)
    expect(await screen.findByText('No TODOs yet — add one below.')).toBeInTheDocument()
    expect(screen.getByText('No log entries yet — capture what you worked on above.')).toBeInTheDocument()
    expect(screen.getByText('No notes yet — capture anything below.')).toBeInTheDocument()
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
})
