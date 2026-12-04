import { describe, it, expect, vi, beforeEach } from 'vitest'
import { render, screen, fireEvent, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider, useQuery } from '@tanstack/react-query'
import type { JournalEntryResponseDto } from '@/api/journal'

vi.mock('@/api/journal')
vi.mock('@/api/client/sdk.gen')
vi.mock('./TaskTypeahead', () => ({
  TaskTypeahead: ({ onChange }: { onChange: (id: number | null) => void }) => (
    <button type="button" data-testid="task-typeahead" onClick={() => onChange(99)}>link-task</button>
  ),
}))

import * as journalApi from '@/api/journal'
import { journalKeys, useEnsureJournalEntry } from '@/hooks/useJournal'
import { DailyLogSection } from './DailyLogSection'

const entry = {
  id: 10,
  title: 't',
  date: '2026-05-28',
  createdAt: '',
  todoTaskItemIds: [],
  movedCount: 0,
  movedTaskItemIds: [],
  logEntries: [
    { id: 1, content: 'Fixed the bug', journalEntryId: 10, createdAt: '2026-05-28T09:00:00Z', linkedTaskDeleted: false, taskItemId: 7, linkedTaskTitle: 'Old' },
  ],
} as unknown as JournalEntryResponseDto

// Feeds the section from the query cache, as the page does, so optimistic patches flow back as props.
// Refetching is off so the settle invalidation cannot restore the seeded entry.
function CachedSection() {
  const { data } = useQuery({ queryKey: journalKeys.byDate(entry.date), queryFn: () => entry, enabled: false })
  return <DailyLogSection entryId={10} logEntries={data?.logEntries ?? []} />
}

describe('DailyLogSection with the real update mutation', () => {
  beforeEach(() => vi.clearAllMocks())

  it('edit then relink: the second PUT carries the committed content', async () => {
    vi.mocked(journalApi.updateLogEntry).mockResolvedValue({ data: {} } as never)
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    queryClient.setQueryData(journalKeys.byDate(entry.date), entry)
    render(
      <QueryClientProvider client={queryClient}>
        <CachedSection />
      </QueryClientProvider>,
    )
    await userEvent.dblClick(screen.getByRole('button', { name: 'Fixed the bug' }))
    await userEvent.type(screen.getByRole('textbox', { name: 'Edit log entry' }), '!')
    // Focusing the typeahead blurs the edit input, which commits the text.
    fireEvent.blur(screen.getByRole('textbox', { name: 'Edit log entry' }))
    await waitFor(() => expect(screen.getByRole('button', { name: 'Fixed the bug!' })).toBeInTheDocument())
    await userEvent.click(screen.getAllByTestId('task-typeahead')[1])
    await waitFor(() => expect(journalApi.updateLogEntry).toHaveBeenCalledTimes(2))
    expect(journalApi.updateLogEntry).toHaveBeenNthCalledWith(1, 10, 1, 'Fixed the bug!', 7)
    expect(journalApi.updateLogEntry).toHaveBeenNthCalledWith(2, 10, 1, 'Fixed the bug!', 99)
  })
})

// Feeds the section from the real entry hook, as the page does, for a day that has no entry yet.
const FUTURE = '2999-01-04'
function DaySection() {
  const { entry: day, isMissing } = useEnsureJournalEntry(FUTURE)
  if (!day && !isMissing) return null
  return <DailyLogSection entryId={day?.id} isoDate={FUTURE} logEntries={day?.logEntries ?? []} />
}

describe('DailyLogSection first log on a day with no entry', () => {
  const log = { id: 1, content: 'First thing', journalEntryId: 21, createdAt: '2999-01-04T09:00:00Z', linkedTaskDeleted: false }
  const dayEntry = { ...entry, id: 21, date: FUTURE, logEntries: [] }
  let saved = false

  beforeEach(() => {
    vi.resetAllMocks()
    saved = false
    vi.mocked(journalApi.getJournalDay).mockImplementation(() =>
      Promise.resolve(
        (saved ? { data: { ...dayEntry, logEntries: [log] }, response: { status: 200 } } : { error: {}, response: { status: 404 } }),
      ) as never,
    )
    vi.mocked(journalApi.startJournalDay).mockResolvedValue({ data: { entry: dayEntry } } as never)
    vi.mocked(journalApi.createLogEntry).mockImplementation((() => { saved = true; return Promise.resolve({ data: log }) }) as never)
  })

  async function renderDay() {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    render(
      <QueryClientProvider client={queryClient}>
        <DaySection />
      </QueryClientProvider>,
    )
    return await screen.findByPlaceholderText(/what did you just work on/i)
  }

  it('appears after a keyboard submit and desktop focus returns to the log input', async () => {
    const input = await renderDay()
    await userEvent.type(input, 'First thing{Enter}')
    expect(await screen.findByRole('button', { name: 'First thing' })).toBeInTheDocument()
    await waitFor(() => expect(input).toHaveFocus())
    expect(input).toHaveValue('')
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })

  it('restores the text and link after a failed start, and the resubmit leaves one copy', async () => {
    vi.mocked(journalApi.startJournalDay).mockRejectedValueOnce(new Error('boom'))
    const input = await renderDay()
    await userEvent.click(screen.getByTestId('task-typeahead'))
    await userEvent.type(input, 'First thing{Enter}')
    expect(await screen.findByRole('alert')).toHaveTextContent("Couldn't save. Please try again.")
    expect(input).toHaveValue('First thing')
    expect(journalApi.createLogEntry).not.toHaveBeenCalled()

    await waitFor(() => expect(input).toHaveFocus())
    await userEvent.keyboard('{Enter}')
    expect(await screen.findByRole('button', { name: 'First thing' })).toBeInTheDocument()
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
    expect(screen.getAllByRole('button', { name: 'First thing' })).toHaveLength(1)
    expect(journalApi.createLogEntry).toHaveBeenCalledWith(21, 'First thing', 99)
  })
})
