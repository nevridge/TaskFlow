import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { renderHook, waitFor, act } from '@testing-library/react'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { createElement, StrictMode } from 'react'
import {
  useJournalTodos,
  useEnsureJournalEntry,
  useJournalNotes,
  useCreateJournalNoteMutation,
  useUpdateJournalNoteMutation,
  useDeleteJournalNoteMutation,
  useCreateTodoMutation,
  useToggleTodoMutation,
  useEditTodoMutation,
  useRemoveTodoMutation,
  useAddLogEntryMutation,
  useDeleteLogEntryMutation,
  useUpdateLogEntryMutation,
  openTodoCount,
  yesterdayOf,
  journalKeys,
} from './useJournal'
import { taskKeys } from './useTasks'
import { getTimezoneOffsetMinutes } from '@/lib/journal-utils'

vi.mock('@/api/journal', () => ({
  getJournalDay: vi.fn(),
  startJournalDay: vi.fn(),
  getJournalEntries: vi.fn(),
  getJournalTodos: vi.fn(),
  removeJournalTodo: vi.fn(),
  createLogEntry: vi.fn(),
  deleteLogEntry: vi.fn(),
  updateLogEntry: vi.fn(),
  getJournalNotes: vi.fn(),
  createJournalNote: vi.fn(),
  updateJournalNote: vi.fn(),
  deleteJournalNote: vi.fn(),
}))

vi.mock('@/api/client/sdk.gen', () => ({
  postApiV1TaskItems: vi.fn(),
  putApiV1TaskItemsById: vi.fn(),
  patchApiV1TaskItemsById: vi.fn(),
}))

vi.mock('@/context/usePrefs', () => ({
  usePrefs: vi.fn(() => ({ autoCompleteParentWhenChildrenDone: false })),
}))

import * as journalApi from '@/api/journal'
import * as sdk from '@/api/client/sdk.gen'

function makeWrapper() {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return ({ children }: { children: React.ReactNode }) =>
    createElement(QueryClientProvider, { client: queryClient }, children)
}

describe('useJournalTodos', () => {
  beforeEach(() => vi.clearAllMocks())

  it('calls getJournalTodos with entryId when provided', async () => {
    vi.mocked(journalApi.getJournalTodos).mockResolvedValue({ data: [], response: new Response() } as never)
    const { result } = renderHook(() => useJournalTodos(42), { wrapper: makeWrapper() })
    await waitFor(() => expect(result.current.isSuccess || result.current.isError).toBe(true))
    expect(journalApi.getJournalTodos).toHaveBeenCalledWith(42, getTimezoneOffsetMinutes())
  })

  it('does not call getJournalTodos when entryId is undefined', async () => {
    renderHook(() => useJournalTodos(undefined), { wrapper: makeWrapper() })
    // Give it a moment to potentially fire
    await act(async () => { await new Promise(r => setTimeout(r, 50)) })
    expect(journalApi.getJournalTodos).not.toHaveBeenCalled()
  })
})

const TODAY = '2026-06-10'
const YESTERDAY = '2026-06-09'
const TOMORROW = '2026-06-11'

const mkEntry = (id: number, date: string) =>
  ({ id, date, title: date, todoTaskItemIds: [], logEntries: [], createdAt: '', summary: null, updatedAt: null })
const ok = (data: unknown) => ({ data, response: new Response() }) as never
const started = (id: number, date: string) => ok({ entry: mkEntry(id, date), started: true, movedCount: 0, movedTaskItemIds: [] })
const noEntry = () => ({ error: { title: 'Not Found' }, response: { status: 404 } }) as never
const settle = () => act(async () => { await new Promise(r => setTimeout(r, 50)) })

function deferred() {
  let resolve!: (v: unknown) => void
  let reject!: (e: unknown) => void
  const promise = new Promise((res, rej) => { resolve = res; reject = rej })
  return { promise: promise as never, resolve, reject }
}

// retry: 1 is the app default, so a query that must not retry has to say so itself.
function setupClient({ strict = false } = {}) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: 1, retryDelay: 0, staleTime: 30_000 } } })
  const provider = ({ children }: { children: React.ReactNode }) =>
    createElement(QueryClientProvider, { client: queryClient }, children)
  const wrapper = strict
    ? ({ children }: { children: React.ReactNode }) => createElement(StrictMode, null, createElement(provider, null, children))
    : provider
  return { queryClient, wrapper }
}

const renderDay = (wrapper: ReturnType<typeof setupClient>['wrapper'], date: string) =>
  renderHook(({ d }) => useEnsureJournalEntry(d), { wrapper, initialProps: { d: date } })

function pinToday() {
  vi.resetAllMocks()
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date(2026, 5, 10, 12, 0, 0))
  vi.spyOn(Date.prototype, 'getTimezoneOffset').mockReturnValue(300)
}

function unpinToday() {
  vi.restoreAllMocks()
  vi.useRealTimers()
}

describe('useEnsureJournalEntry on today', () => {
  beforeEach(pinToday)
  afterEach(unpinToday)

  it('starts the day exactly once with the client offset under StrictMode and rerenders, reading nothing first', async () => {
    const post = deferred()
    vi.mocked(journalApi.startJournalDay).mockReturnValue(post.promise)
    const { wrapper, queryClient } = setupClient({ strict: true })
    const { result, rerender } = renderDay(wrapper, TODAY)
    rerender({ d: TODAY })
    await settle()
    expect(result.current.isLoading).toBe(true)
    expect(journalApi.getJournalDay).not.toHaveBeenCalled()

    await act(async () => { post.resolve(started(7, TODAY)) })
    await waitFor(() => expect(result.current.entry?.id).toBe(7))
    rerender({ d: TODAY })
    await settle()

    expect(journalApi.startJournalDay).toHaveBeenCalledTimes(1)
    expect(journalApi.startJournalDay).toHaveBeenCalledWith(TODAY, -300)
    expect(journalApi.getJournalDay).not.toHaveBeenCalled()
    expect(journalApi.getJournalEntries).not.toHaveBeenCalled()
    expect(queryClient.getQueryData(journalKeys.byDate(TODAY))).toEqual(mkEntry(7, TODAY))
    expect(result.current.isLoading).toBe(false)
  })

  it('refreshes journal todos and tasks even when nothing was reported moved', async () => {
    vi.mocked(journalApi.startJournalDay).mockResolvedValue(started(7, TODAY))
    const { wrapper, queryClient } = setupClient()
    queryClient.setQueryData(journalKeys.todos(3), { data: [] })
    queryClient.setQueryData(taskKeys.all, { data: [] })
    const { result } = renderDay(wrapper, TODAY)
    await waitFor(() => expect(result.current.entry?.id).toBe(7))
    expect(queryClient.getQueryState(journalKeys.todos(3))?.isInvalidated).toBe(true)
    expect(queryClient.getQueryState(taskKeys.all)?.isInvalidated).toBe(true)
  })

  it('reads with GET on a later invalidation, without a second POST', async () => {
    vi.mocked(journalApi.startJournalDay).mockResolvedValue(started(7, TODAY))
    vi.mocked(journalApi.getJournalDay).mockResolvedValue(ok({ ...mkEntry(7, TODAY), title: 'fresh' }))
    const { wrapper, queryClient } = setupClient()
    const { result } = renderDay(wrapper, TODAY)
    await waitFor(() => expect(result.current.entry?.id).toBe(7))
    await act(async () => { await queryClient.invalidateQueries({ queryKey: journalKeys.all }) })
    await waitFor(() => expect(result.current.entry?.title).toBe('fresh'))
    expect(journalApi.getJournalDay).toHaveBeenCalledWith(TODAY, -300)
    expect(journalApi.startJournalDay).toHaveBeenCalledTimes(1)
  })

  it('starts again on remount and on returning to today, showing the cached entry while the POST runs', async () => {
    vi.mocked(journalApi.startJournalDay).mockResolvedValue(started(7, TODAY))
    vi.mocked(journalApi.getJournalDay).mockResolvedValue(ok(mkEntry(8, TOMORROW)))
    const { wrapper } = setupClient()
    const first = renderDay(wrapper, TODAY)
    await waitFor(() => expect(first.result.current.entry?.id).toBe(7))
    first.rerender({ d: TOMORROW })
    await waitFor(() => expect(first.result.current.entry?.id).toBe(8))
    await settle()

    vi.mocked(journalApi.startJournalDay).mockReturnValue(deferred().promise)
    first.rerender({ d: TODAY })
    expect(first.result.current.entry?.id).toBe(7)
    await waitFor(() => expect(journalApi.startJournalDay).toHaveBeenCalledTimes(2))
    first.unmount()

    vi.mocked(journalApi.startJournalDay).mockResolvedValue(started(7, TODAY))
    const { wrapper: freshWrapper } = setupClient()
    const again = renderDay(freshWrapper, TODAY)
    await waitFor(() => expect(again.result.current.entry?.id).toBe(7))
    again.unmount()
    await settle()
    renderDay(freshWrapper, TODAY)
    await waitFor(() => expect(journalApi.startJournalDay).toHaveBeenCalledTimes(4))
  })

  it('re-reads the day when a write invalidated it while the POST was in flight', async () => {
    const post = deferred()
    vi.mocked(journalApi.startJournalDay).mockReturnValue(post.promise)
    vi.mocked(journalApi.getJournalDay).mockResolvedValue(ok({ ...mkEntry(7, TODAY), title: 'with the new log' }))
    const { wrapper, queryClient } = setupClient()
    queryClient.setQueryData(journalKeys.byDate(TODAY), mkEntry(7, TODAY))
    const { result } = renderDay(wrapper, TODAY)
    await act(async () => { await queryClient.invalidateQueries({ queryKey: journalKeys.all }) })
    await act(async () => { post.resolve(started(7, TODAY)) })
    await waitFor(() => expect(result.current.entry?.title).toBe('with the new log'))
  })

  it('reports a failed start without retrying by itself, and Retry POSTs until it succeeds', async () => {
    vi.mocked(journalApi.startJournalDay)
      .mockRejectedValueOnce(new Error('first'))
      .mockRejectedValueOnce(new Error('second'))
      .mockResolvedValue(started(7, TODAY))
    vi.mocked(journalApi.getJournalDay).mockResolvedValue(noEntry())
    const { wrapper } = setupClient()
    const { result } = renderDay(wrapper, TODAY)
    await waitFor(() => expect(result.current.error?.message).toBe('first'))
    await settle()
    expect(journalApi.startJournalDay).toHaveBeenCalledTimes(1)

    act(() => result.current.retry())
    await waitFor(() => expect(result.current.error?.message).toBe('second'))
    act(() => result.current.retry())
    await waitFor(() => expect(result.current.entry?.id).toBe(7))
    expect(result.current.error).toBeNull()
    expect(journalApi.startJournalDay).toHaveBeenCalledTimes(3)
  })

  it.each([
    ['its entry', ok(mkEntry(7, TODAY)), 7, false],
    ['an empty day', noEntry(), undefined, true],
  ])('reads %s after a failed start with nothing cached, with the error still reported', async (_name, read, id, missing) => {
    vi.mocked(journalApi.startJournalDay).mockRejectedValue(new Error('boom'))
    vi.mocked(journalApi.getJournalDay).mockResolvedValue(read)
    const { wrapper } = setupClient()
    const { result } = renderDay(wrapper, TODAY)
    await waitFor(() => expect(journalApi.getJournalDay).toHaveBeenCalledWith(TODAY, -300))
    await waitFor(() => expect(result.current.isLoading).toBe(false))
    expect(result.current.entry?.id).toBe(id)
    expect(result.current.isMissing).toBe(missing)
    expect(result.current.error?.message).toBe('boom')
  })

  it.each([
    ['an entry', mkEntry(7, TODAY)],
    ['a confirmed empty day', null],
  ])('keeps %s readable and refreshable after a failed start, with the error still reported', async (_name, cached) => {
    vi.mocked(journalApi.startJournalDay).mockRejectedValue(new Error('boom'))
    vi.mocked(journalApi.getJournalDay).mockResolvedValue(ok({ ...mkEntry(7, TODAY), title: 'after the write' }))
    const { wrapper, queryClient } = setupClient()
    queryClient.setQueryData(journalKeys.byDate(TODAY), cached)
    const { result } = renderDay(wrapper, TODAY)
    await waitFor(() => expect(result.current.error?.message).toBe('boom'))
    expect(result.current.isMissing).toBe(cached === null)

    await act(async () => { await queryClient.invalidateQueries({ queryKey: journalKeys.byDate(TODAY) }) })
    await waitFor(() => expect(result.current.entry?.title).toBe('after the write'))
    expect(result.current.error?.message).toBe('boom')

    act(() => result.current.retry())
    await waitFor(() => expect(journalApi.startJournalDay).toHaveBeenCalledTimes(2))
  })
})

describe('useEnsureJournalEntry on other dates', () => {
  beforeEach(pinToday)
  afterEach(unpinToday)

  it.each([YESTERDAY, TOMORROW])('only reads %s, and a 404 is an empty day rather than an error', async date => {
    vi.mocked(journalApi.getJournalDay).mockResolvedValue(noEntry())
    const { wrapper } = setupClient()
    const { result } = renderDay(wrapper, date)
    await waitFor(() => expect(result.current.isMissing).toBe(true))
    expect(journalApi.getJournalDay).toHaveBeenCalledWith(date, -300)
    expect(journalApi.startJournalDay).not.toHaveBeenCalled()
    expect(result.current.entry).toBeUndefined()
    expect(result.current.error).toBeNull()
    expect(result.current.isLoading).toBe(false)
  })

  it('reports a non-404 read failure, and Retry reads again', async () => {
    vi.mocked(journalApi.getJournalDay).mockResolvedValue({ error: new Error('boom'), response: { status: 500 } } as never)
    const { wrapper } = setupClient()
    const { result } = renderDay(wrapper, YESTERDAY)
    await waitFor(() => expect(result.current.error?.message).toBe('boom'))
    expect(result.current.isMissing).toBe(false)

    vi.mocked(journalApi.getJournalDay).mockResolvedValue(ok(mkEntry(4, YESTERDAY)))
    act(() => result.current.retry())
    await waitFor(() => expect(result.current.entry?.id).toBe(4))
    expect(journalApi.startJournalDay).not.toHaveBeenCalled()
  })

  it('loads the new date when today\'s start succeeds after the user has switched away', async () => {
    const post = deferred()
    vi.mocked(journalApi.startJournalDay).mockReturnValue(post.promise)
    // The start's refresh cancels the read already in flight for the new date, so it must be issued again.
    vi.mocked(journalApi.getJournalDay)
      .mockReturnValueOnce(deferred().promise)
      .mockResolvedValue(ok(mkEntry(4, YESTERDAY)))
    const { wrapper, queryClient } = setupClient()
    const { result, rerender } = renderDay(wrapper, TODAY)
    rerender({ d: YESTERDAY })
    await waitFor(() => expect(journalApi.getJournalDay).toHaveBeenCalledTimes(1))
    await act(async () => { post.resolve(started(7, TODAY)) })
    await waitFor(() => expect(result.current.entry?.id).toBe(4))
    expect(result.current.error).toBeNull()
    expect(queryClient.getQueryData(journalKeys.byDate(TODAY))).toEqual(mkEntry(7, TODAY))
    expect(queryClient.getQueryData(journalKeys.byDate(YESTERDAY))).toEqual(mkEntry(4, YESTERDAY))
  })

  it('starts a viewed future day once when the local date reaches it, with the offset at that moment', async () => {
    vi.mocked(journalApi.getJournalDay).mockResolvedValue(noEntry())
    vi.mocked(journalApi.startJournalDay).mockResolvedValue(started(9, TOMORROW))
    const { wrapper } = setupClient()
    const { result, rerender } = renderDay(wrapper, TOMORROW)
    await waitFor(() => expect(result.current.isMissing).toBe(true))
    expect(journalApi.startJournalDay).not.toHaveBeenCalled()

    vi.setSystemTime(new Date(2026, 5, 11, 0, 5, 0))
    vi.mocked(Date.prototype.getTimezoneOffset).mockReturnValue(240)
    rerender({ d: TOMORROW })
    await waitFor(() => expect(result.current.entry?.id).toBe(9))
    rerender({ d: TOMORROW })
    await settle()
    expect(journalApi.startJournalDay).toHaveBeenCalledTimes(1)
    expect(journalApi.startJournalDay).toHaveBeenCalledWith(TOMORROW, -240)
  })

  it('never shows another date\'s entry or error after a switch while requests are in flight', async () => {
    const post = deferred()
    const read = deferred()
    vi.mocked(journalApi.startJournalDay).mockReturnValue(post.promise)
    vi.mocked(journalApi.getJournalDay).mockImplementation(date =>
      date === YESTERDAY ? read.promise : (Promise.resolve(noEntry()) as never))
    const { wrapper } = setupClient()
    const { result, rerender } = renderDay(wrapper, TODAY)
    rerender({ d: YESTERDAY })
    await act(async () => { post.reject(new Error('today failed')) })
    await settle()
    expect(result.current.error).toBeNull()
    expect(result.current.entry).toBeUndefined()
    expect(result.current.isLoading).toBe(true)

    rerender({ d: TOMORROW })
    await act(async () => { read.resolve(ok(mkEntry(4, YESTERDAY))) })
    await settle()
    expect(result.current.entry).toBeUndefined()
    expect(result.current.isMissing).toBe(true)
  })
})

describe('first write on a day with no entry', () => {
  beforeEach(pinToday)
  afterEach(unpinToday)

  const written = () => ok({ id: 1, content: 'x', journalEntryId: 21, createdAt: '' })

  it('starts the day before writing a log, with the returned id, then refreshes the day', async () => {
    const post = deferred()
    vi.mocked(journalApi.startJournalDay).mockReturnValue(post.promise)
    vi.mocked(journalApi.createLogEntry).mockResolvedValue(written())
    const { wrapper, queryClient } = setupClient()
    queryClient.setQueryData(journalKeys.byDate(TOMORROW), null)
    const { result } = renderHook(() => useAddLogEntryMutation(undefined, TOMORROW), { wrapper })
    act(() => result.current.mutate({ content: 'first', taskItemId: 4 }))
    await settle()
    expect(journalApi.createLogEntry).not.toHaveBeenCalled()

    await act(async () => { post.resolve(started(21, TOMORROW)) })
    await waitFor(() => expect(result.current.isSuccess).toBe(true))
    expect(journalApi.startJournalDay).toHaveBeenCalledWith(TOMORROW, -300)
    expect(journalApi.createLogEntry).toHaveBeenCalledWith(21, 'first', 4)
    // The write supplies the entry's appearance: nothing is cached from the POST response itself.
    expect(queryClient.getQueryData(journalKeys.byDate(TOMORROW))).toBeNull()
    expect(queryClient.getQueryState(journalKeys.byDate(TOMORROW))?.isInvalidated).toBe(true)
  })

  it('caches the first note before the day is refreshed, so it never shows as having none', async () => {
    vi.mocked(journalApi.startJournalDay).mockResolvedValue(started(21, TOMORROW))
    vi.mocked(journalApi.createJournalNote).mockResolvedValue(written())
    vi.mocked(journalApi.getJournalNotes).mockResolvedValue(ok([{ id: 1, content: 'x' }]))
    const { wrapper, queryClient } = setupClient()
    queryClient.setQueryData(journalKeys.byDate(TOMORROW), null)
    // Fresh but stale in fact: the app's staleTime must not let this stand in for the written note.
    queryClient.setQueryData(journalKeys.notes(21), { data: [] })
    const notesAtRefresh: unknown[] = []
    const invalidate = queryClient.invalidateQueries.bind(queryClient)
    vi.spyOn(queryClient, 'invalidateQueries').mockImplementation((filters, options) => {
      notesAtRefresh.push((queryClient.getQueryData(journalKeys.notes(21)) as { data: unknown[] }).data.length)
      return invalidate(filters, options)
    })
    const { result } = renderHook(() => useCreateJournalNoteMutation(undefined, TOMORROW), { wrapper })
    await act(async () => { await result.current.mutateAsync('x') })
    expect(journalApi.startJournalDay).toHaveBeenCalledWith(TOMORROW, -300)
    expect(journalApi.createJournalNote).toHaveBeenCalledWith(21, 'x')
    expect(notesAtRefresh).toEqual([1])
    expect(queryClient.getQueryState(journalKeys.byDate(TOMORROW))?.isInvalidated).toBe(true)
  })

  it('does not reuse a notes fetch that started before the write', async () => {
    const stale = deferred()
    vi.mocked(journalApi.getJournalNotes)
      .mockReturnValueOnce(stale.promise)
      .mockResolvedValue(ok([{ id: 1, content: 'x' }]))
    vi.mocked(journalApi.createJournalNote).mockResolvedValue(written())
    const { wrapper } = setupClient()
    const { result } = renderHook(
      () => ({ notes: useJournalNotes(21), create: useCreateJournalNoteMutation(21, TOMORROW) }),
      { wrapper },
    )
    await act(async () => { await result.current.create.mutateAsync('x') })
    await waitFor(() => expect(result.current.notes.data).toHaveLength(1))
    expect(journalApi.startJournalDay).not.toHaveBeenCalled()
  })

  it.each([
    ['log', () => useAddLogEntryMutation(undefined, TOMORROW), { content: 'x' }, 'createLogEntry'],
    ['note', () => useCreateJournalNoteMutation(undefined, TOMORROW), 'x', 'createJournalNote'],
  ] as const)('sends no %s when starting the day fails, and the day itself reports no error', async (_name, useHook, vars, write) => {
    vi.mocked(journalApi.startJournalDay).mockRejectedValue(new Error('boom'))
    vi.mocked(journalApi.getJournalDay).mockResolvedValue(noEntry())
    const { wrapper } = setupClient()
    const { result } = renderHook(
      () => ({ day: useEnsureJournalEntry(TOMORROW), add: useHook() as { mutate: (v: never) => void; isError: boolean } }),
      { wrapper },
    )
    await waitFor(() => expect(result.current.day.isMissing).toBe(true))
    act(() => result.current.add.mutate(vars as never))
    await waitFor(() => expect(result.current.add.isError).toBe(true))
    // The failed write re-reads the day; the page banner follows the day's error, which must stay clear.
    await waitFor(() => expect(journalApi.getJournalDay).toHaveBeenCalledTimes(2))
    await settle()
    expect(result.current.day.error).toBeNull()
    expect(result.current.day.isMissing).toBe(true)
    expect(journalApi[write]).not.toHaveBeenCalled()
  })

  it('reports a failed write at once, without waiting for the day to be re-read', async () => {
    vi.mocked(journalApi.startJournalDay).mockResolvedValue(started(21, TOMORROW))
    vi.mocked(journalApi.createLogEntry).mockRejectedValue(new Error('boom'))
    vi.mocked(journalApi.getJournalDay).mockResolvedValueOnce(noEntry()).mockReturnValue(deferred().promise)
    const { wrapper } = setupClient()
    const onError = vi.fn()
    const { result } = renderHook(
      () => ({ day: useEnsureJournalEntry(TOMORROW), add: useAddLogEntryMutation(undefined, TOMORROW) }),
      { wrapper },
    )
    await waitFor(() => expect(result.current.day.isMissing).toBe(true))
    act(() => result.current.add.mutate({ content: 'x' }, { onError }))
    await waitFor(() => expect(onError).toHaveBeenCalled())
    // The POST succeeded, so the day is re-read; that read is still hanging.
    expect(journalApi.getJournalDay).toHaveBeenCalledTimes(2)
    expect(result.current.day.error).toBeNull()
  })

  it('refreshes tasks and todos when a first write starts today, even if the write then fails', async () => {
    vi.mocked(journalApi.startJournalDay).mockResolvedValue(started(21, TODAY))
    vi.mocked(journalApi.createLogEntry).mockRejectedValue(new Error('boom'))
    const { wrapper, queryClient } = setupClient()
    queryClient.setQueryData(journalKeys.todos(3), { data: [] })
    queryClient.setQueryData(taskKeys.all, { data: [] })
    const { result } = renderHook(() => useAddLogEntryMutation(undefined, TODAY), { wrapper })
    act(() => result.current.mutate({ content: 'x' }))
    await waitFor(() => expect(result.current.isError).toBe(true))
    expect(queryClient.getQueryState(journalKeys.todos(3))?.isInvalidated).toBe(true)
    expect(queryClient.getQueryState(taskKeys.all)?.isInvalidated).toBe(true)
  })

  it('sends two quick writes to the same entry', async () => {
    vi.mocked(journalApi.startJournalDay).mockResolvedValue(started(21, TOMORROW))
    vi.mocked(journalApi.createLogEntry).mockResolvedValue(written())
    const { wrapper } = setupClient()
    const { result } = renderHook(() => useAddLogEntryMutation(undefined, TOMORROW), { wrapper })
    await act(async () => {
      await Promise.all([result.current.mutateAsync({ content: 'a' }), result.current.mutateAsync({ content: 'b' })])
    })
    expect(vi.mocked(journalApi.createLogEntry).mock.calls.map(c => [c[0], c[1]])).toEqual([[21, 'a'], [21, 'b']])
  })

  it('adds a todo without starting the day, refreshes the submitted date and does not stay pending on that', async () => {
    const create = deferred()
    vi.mocked(sdk.postApiV1TaskItems).mockReturnValue(create.promise)
    vi.mocked(journalApi.getJournalDay).mockResolvedValueOnce(noEntry()).mockReturnValue(deferred().promise)
    const { wrapper, queryClient } = setupClient()
    queryClient.setQueryData(journalKeys.byDate(YESTERDAY), null)
    const { result, rerender } = renderHook(
      ({ d }) => ({ day: useEnsureJournalEntry(d), add: useCreateTodoMutation(undefined, d) }),
      { wrapper, initialProps: { d: TOMORROW } },
    )
    await waitFor(() => expect(result.current.day.isMissing).toBe(true))
    act(() => result.current.add.mutate('Buy milk'))
    await waitFor(() => expect(sdk.postApiV1TaskItems).toHaveBeenCalled())
    // The section stays mounted across a date change.
    rerender({ d: YESTERDAY })
    await act(async () => { create.resolve(ok({ id: 1 })) })
    await waitFor(() => expect(result.current.add.isSuccess).toBe(true))
    expect(queryClient.getQueryState(journalKeys.byDate(TOMORROW))?.isInvalidated).toBe(true)
    expect(queryClient.getQueryState(journalKeys.byDate(YESTERDAY))?.isInvalidated).toBe(false)
    expect(journalApi.startJournalDay).not.toHaveBeenCalled()
  })

  it('re-reads the todos for a todo submitted before the new entry was known, even mid-read', async () => {
    const create = deferred()
    vi.mocked(sdk.postApiV1TaskItems).mockReturnValue(create.promise)
    // The first read of the new entry's todos started before this task was saved, and is still in flight.
    vi.mocked(journalApi.getJournalTodos)
      .mockReturnValueOnce(deferred().promise)
      .mockResolvedValue(ok([{ id: 1 }, { id: 2 }]))
    const { wrapper } = setupClient()
    const { result, rerender } = renderHook(
      ({ id }: { id: number | undefined }) => ({ todos: useJournalTodos(id), add: useCreateTodoMutation(id, TOMORROW) }),
      { wrapper, initialProps: { id: undefined as number | undefined } },
    )
    act(() => result.current.add.mutate('second'))
    await waitFor(() => expect(sdk.postApiV1TaskItems).toHaveBeenCalled())
    rerender({ id: 21 })
    await waitFor(() => expect(journalApi.getJournalTodos).toHaveBeenCalledTimes(1))
    await act(async () => { create.resolve(ok({ id: 2 })) })
    await waitFor(() => expect(result.current.todos.data?.data).toHaveLength(2))
  })
})

describe('useJournalNotes', () => {
  beforeEach(() => vi.clearAllMocks())

  it('calls getJournalNotes with entryId and selects inner data array', async () => {
    const notes = [{ id: 1, content: 'hello', journalEntryId: 5, createdAt: '' }]
    vi.mocked(journalApi.getJournalNotes).mockResolvedValue({ data: notes, response: new Response() } as never)
    const { result } = renderHook(() => useJournalNotes(5), { wrapper: makeWrapper() })
    await waitFor(() => expect(result.current.isSuccess).toBe(true))
    expect(journalApi.getJournalNotes).toHaveBeenCalledWith(5)
    expect(result.current.data).toEqual(notes)
  })
})

describe('useCreateJournalNoteMutation', () => {
  beforeEach(() => vi.clearAllMocks())

  it('calls createJournalNote with entryId and content', async () => {
    vi.mocked(journalApi.createJournalNote).mockResolvedValue({ data: { id: 1, content: 'note', journalEntryId: 5, createdAt: '' }, response: new Response() } as never)
    vi.mocked(journalApi.getJournalNotes).mockResolvedValue({ data: [], response: new Response() } as never)
    const { result } = renderHook(() => useCreateJournalNoteMutation(5), { wrapper: makeWrapper() })
    act(() => { result.current.mutate('note text') })
    await waitFor(() => expect(result.current.isSuccess || result.current.isError).toBe(true))
    expect(journalApi.createJournalNote).toHaveBeenCalledWith(5, 'note text')
  })
})

describe('useUpdateJournalNoteMutation', () => {
  beforeEach(() => vi.clearAllMocks())

  it('calls updateJournalNote with entryId, id, and content', async () => {
    vi.mocked(journalApi.updateJournalNote).mockResolvedValue({ data: { id: 3, content: 'updated', journalEntryId: 5, createdAt: '' }, response: new Response() } as never)
    vi.mocked(journalApi.getJournalNotes).mockResolvedValue({ data: [], response: new Response() } as never)
    const { result } = renderHook(() => useUpdateJournalNoteMutation(5), { wrapper: makeWrapper() })
    act(() => { result.current.mutate({ id: 3, content: 'updated' }) })
    await waitFor(() => expect(result.current.isSuccess || result.current.isError).toBe(true))
    expect(journalApi.updateJournalNote).toHaveBeenCalledWith(5, 3, 'updated')
  })
})

describe('useDeleteJournalNoteMutation', () => {
  beforeEach(() => vi.clearAllMocks())

  it('calls deleteJournalNote with entryId and noteId', async () => {
    vi.mocked(journalApi.deleteJournalNote).mockResolvedValue({ data: undefined, response: new Response() } as never)
    vi.mocked(journalApi.getJournalNotes).mockResolvedValue({ data: [], response: new Response() } as never)
    const { result } = renderHook(() => useDeleteJournalNoteMutation(5), { wrapper: makeWrapper() })
    act(() => { result.current.mutate(7) })
    await waitFor(() => expect(result.current.isSuccess || result.current.isError).toBe(true))
    expect(journalApi.deleteJournalNote).toHaveBeenCalledWith(5, 7)
  })
})

describe('useCreateTodoMutation', () => {
  beforeEach(() => vi.clearAllMocks())

  it('calls postApiV1TaskItems with title and journalDate', async () => {
    vi.mocked(sdk.postApiV1TaskItems).mockResolvedValue({ data: { id: 1, title: 'Buy milk' }, response: new Response() } as never)
    vi.mocked(journalApi.getJournalTodos).mockResolvedValue({ data: [], response: new Response() } as never)
    const { result } = renderHook(() => useCreateTodoMutation(10, '2026-05-28'), { wrapper: makeWrapper() })
    act(() => { result.current.mutate('Buy milk') })
    await waitFor(() => expect(result.current.isSuccess || result.current.isError).toBe(true))
    expect(sdk.postApiV1TaskItems).toHaveBeenCalledWith(
      expect.objectContaining({ body: expect.objectContaining({ title: 'Buy milk', journalDate: '2026-05-28' }) })
    )
  })

  it('never sends projectId in the create body', async () => {
    vi.mocked(sdk.postApiV1TaskItems).mockResolvedValue({ data: { id: 1, title: 'Buy milk' }, response: new Response() } as never)
    vi.mocked(journalApi.getJournalTodos).mockResolvedValue({ data: [], response: new Response() } as never)
    const { result } = renderHook(() => useCreateTodoMutation(10, '2026-05-28'), { wrapper: makeWrapper() })
    act(() => { result.current.mutate('Buy milk') })
    await waitFor(() => expect(result.current.isSuccess || result.current.isError).toBe(true))
    expect(vi.mocked(sdk.postApiV1TaskItems).mock.calls[0][0]?.body).not.toHaveProperty('projectId')
  })
})

describe('useToggleTodoMutation', () => {
  beforeEach(() => vi.clearAllMocks())

  it('calls patchApiV1TaskItemsById with done=true (status completed)', async () => {
    vi.mocked(sdk.patchApiV1TaskItemsById).mockResolvedValue({ data: { id: 1 }, response: new Response() } as never)
    vi.mocked(journalApi.getJournalTodos).mockResolvedValue({ data: [], response: new Response() } as never)
    const { result } = renderHook(() => useToggleTodoMutation(10), { wrapper: makeWrapper() })
    act(() => { result.current.mutate({ id: 1, done: true }) })
    await waitFor(() => expect(result.current.isSuccess || result.current.isError).toBe(true))
    expect(sdk.patchApiV1TaskItemsById).toHaveBeenCalledWith(
      expect.objectContaining({
        path: { id: 1 },
        body: expect.objectContaining({ status: 'completed' }),
      })
    )
  })

  it('sends a PATCH body with exactly status, autoCompleteParentWhenChildrenDone and timezoneOffsetMinutes', async () => {
    const { usePrefs } = await import('@/context/usePrefs')
    vi.mocked(usePrefs).mockReturnValue({ autoCompleteParentWhenChildrenDone: false } as never)
    vi.mocked(sdk.patchApiV1TaskItemsById).mockResolvedValue({ data: { id: 1 }, response: new Response() } as never)
    vi.mocked(journalApi.getJournalTodos).mockResolvedValue({ data: [], response: new Response() } as never)
    const { result } = renderHook(() => useToggleTodoMutation(10), { wrapper: makeWrapper() })
    act(() => { result.current.mutate({ id: 1, done: true }) })
    await waitFor(() => expect(result.current.isSuccess || result.current.isError).toBe(true))
    const body = vi.mocked(sdk.patchApiV1TaskItemsById).mock.calls[0][0]?.body as Record<string, unknown>
    expect(Object.keys(body).sort()).toEqual(['autoCompleteParentWhenChildrenDone', 'status', 'timezoneOffsetMinutes'])
    for (const key of ['title', 'parentTaskItemId', 'description', 'dueDate', 'isComplete', 'projectId']) {
      expect(body).not.toHaveProperty(key)
    }
    expect(sdk.putApiV1TaskItemsById).not.toHaveBeenCalled()
  })

  it('calls patchApiV1TaskItemsById with done=false (status todo)', async () => {
    vi.mocked(sdk.patchApiV1TaskItemsById).mockResolvedValue({ data: { id: 2 }, response: new Response() } as never)
    vi.mocked(journalApi.getJournalTodos).mockResolvedValue({ data: [], response: new Response() } as never)
    const { result } = renderHook(() => useToggleTodoMutation(10), { wrapper: makeWrapper() })
    act(() => { result.current.mutate({ id: 2, done: false }) })
    await waitFor(() => expect(result.current.isSuccess || result.current.isError).toBe(true))
    expect(sdk.patchApiV1TaskItemsById).toHaveBeenCalledWith(
      expect.objectContaining({
        path: { id: 2 },
        body: expect.objectContaining({ status: 'todo' }),
      })
    )
  })

  it('explicit autoCompleteParentWhenChildrenDone:false overrides pref=true in HTTP body', async () => {
    const { usePrefs } = await import('@/context/usePrefs')
    vi.mocked(usePrefs).mockReturnValue({ autoCompleteParentWhenChildrenDone: true } as never)
    vi.mocked(sdk.patchApiV1TaskItemsById).mockResolvedValue({ data: { id: 3 }, response: new Response() } as never)
    vi.mocked(journalApi.getJournalTodos).mockResolvedValue({ data: [], response: new Response() } as never)
    const { result } = renderHook(() => useToggleTodoMutation(10), { wrapper: makeWrapper() })
    act(() => { result.current.mutate({ id: 3, done: true, autoCompleteParentWhenChildrenDone: false }) })
    await waitFor(() => expect(result.current.isSuccess || result.current.isError).toBe(true))
    expect(sdk.patchApiV1TaskItemsById).toHaveBeenCalledWith(
      expect.objectContaining({
        body: expect.objectContaining({ autoCompleteParentWhenChildrenDone: false }),
      })
    )
  })
})

describe('useEditTodoMutation', () => {
  beforeEach(() => vi.clearAllMocks())

  it('calls patchApiV1TaskItemsById with updated title', async () => {
    vi.mocked(sdk.patchApiV1TaskItemsById).mockResolvedValue({ data: { id: 3 }, response: new Response() } as never)
    vi.mocked(journalApi.getJournalTodos).mockResolvedValue({ data: [], response: new Response() } as never)
    const { result } = renderHook(() => useEditTodoMutation(10), { wrapper: makeWrapper() })
    act(() => { result.current.mutate({ id: 3, title: 'New title' }) })
    await waitFor(() => expect(result.current.isSuccess || result.current.isError).toBe(true))
    expect(sdk.patchApiV1TaskItemsById).toHaveBeenCalledWith(
      expect.objectContaining({ path: { id: 3 }, body: expect.objectContaining({ title: 'New title' }) })
    )
  })

  it('sends a PATCH body of exactly { title }, so a rename cannot touch any other field', async () => {
    vi.mocked(sdk.patchApiV1TaskItemsById).mockResolvedValue({ data: { id: 3 }, response: new Response() } as never)
    vi.mocked(journalApi.getJournalTodos).mockResolvedValue({ data: [], response: new Response() } as never)
    const { result } = renderHook(() => useEditTodoMutation(10), { wrapper: makeWrapper() })
    act(() => { result.current.mutate({ id: 3, title: 'New title' }) })
    await waitFor(() => expect(result.current.isSuccess || result.current.isError).toBe(true))
    expect(vi.mocked(sdk.patchApiV1TaskItemsById).mock.calls[0][0]?.body).toEqual({ title: 'New title' })
    expect(sdk.putApiV1TaskItemsById).not.toHaveBeenCalled()
  })
})

describe('todo PATCH mutations timezone offset', () => {
  beforeEach(() => vi.clearAllMocks())
  afterEach(() => vi.restoreAllMocks())

  it('toggle sends the current timezoneOffsetMinutes on every call', async () => {
    vi.mocked(sdk.patchApiV1TaskItemsById).mockResolvedValue({ data: { id: 1 }, response: new Response() } as never)
    vi.mocked(journalApi.getJournalTodos).mockResolvedValue({ data: [], response: new Response() } as never)
    const spy = vi.spyOn(Date.prototype, 'getTimezoneOffset')
    const { result } = renderHook(() => useToggleTodoMutation(10), { wrapper: makeWrapper() })

    spy.mockReturnValue(300)
    await act(async () => { await result.current.mutateAsync({ id: 1, done: false }) })
    spy.mockReturnValue(480)
    await act(async () => { await result.current.mutateAsync({ id: 1, done: false }) })

    const calls = vi.mocked(sdk.patchApiV1TaskItemsById).mock.calls
    expect(calls[0][0]?.body).toEqual(expect.objectContaining({ timezoneOffsetMinutes: -300 }))
    expect(calls[1][0]?.body).toEqual(expect.objectContaining({ timezoneOffsetMinutes: -480 }))
  })
})

describe('useRemoveTodoMutation', () => {
  beforeEach(() => vi.clearAllMocks())

  it('calls removeJournalTodo with entryId and taskItemId', async () => {
    vi.mocked(journalApi.removeJournalTodo).mockResolvedValue({ data: undefined, response: new Response() } as never)
    vi.mocked(journalApi.getJournalTodos).mockResolvedValue({ data: [], response: new Response() } as never)
    const { result } = renderHook(() => useRemoveTodoMutation(10), { wrapper: makeWrapper() })
    act(() => { result.current.mutate(55) })
    await waitFor(() => expect(result.current.isSuccess || result.current.isError).toBe(true))
    expect(journalApi.removeJournalTodo).toHaveBeenCalledWith(10, 55)
  })
})

describe('useAddLogEntryMutation', () => {
  beforeEach(() => vi.clearAllMocks())

  it('calls createLogEntry with entryId and content', async () => {
    vi.mocked(journalApi.createLogEntry).mockResolvedValue({ data: { id: 1, content: 'did work', journalEntryId: 10, createdAt: '', linkedTaskDeleted: false }, response: new Response() } as never)
    const { result } = renderHook(() => useAddLogEntryMutation(10), { wrapper: makeWrapper() })
    act(() => { result.current.mutate({ content: 'did work' }) })
    await waitFor(() => expect(result.current.isSuccess || result.current.isError).toBe(true))
    expect(journalApi.createLogEntry).toHaveBeenCalledWith(10, 'did work', undefined)
  })

  it('passes taskItemId to createLogEntry when provided', async () => {
    vi.mocked(journalApi.createLogEntry).mockResolvedValue({ data: { id: 2, content: 'linked work', journalEntryId: 10, createdAt: '', linkedTaskDeleted: false }, response: new Response() } as never)
    const { result } = renderHook(() => useAddLogEntryMutation(10), { wrapper: makeWrapper() })
    act(() => { result.current.mutate({ content: 'linked work', taskItemId: 42 }) })
    await waitFor(() => expect(result.current.isSuccess || result.current.isError).toBe(true))
    expect(journalApi.createLogEntry).toHaveBeenCalledWith(10, 'linked work', 42)
  })

  it('passes taskItemId null to createLogEntry when explicitly set to null', async () => {
    vi.mocked(journalApi.createLogEntry).mockResolvedValue({ data: { id: 3, content: 'test', journalEntryId: 10, createdAt: '', linkedTaskDeleted: false }, response: new Response() } as never)
    const { result } = renderHook(() => useAddLogEntryMutation(10), { wrapper: makeWrapper() })
    act(() => { result.current.mutate({ content: 'test', taskItemId: null }) })
    await waitFor(() => expect(result.current.isSuccess || result.current.isError).toBe(true))
    expect(journalApi.createLogEntry).toHaveBeenCalledWith(10, 'test', null)
  })
})

describe('useUpdateLogEntryMutation', () => {
  beforeEach(() => vi.clearAllMocks())

  it('calls updateLogEntry with entryId, logId, content, and taskItemId', async () => {
    const mockUpdated = { id: 5, content: 'updated work', journalEntryId: 10, createdAt: '', linkedTaskDeleted: false, taskItemId: 7, linkedTaskTitle: 'Some Task' }
    vi.mocked(journalApi.updateLogEntry).mockResolvedValue({ data: mockUpdated } as never)
    const { result } = renderHook(() => useUpdateLogEntryMutation(10), { wrapper: makeWrapper() })
    act(() => { result.current.mutate({ id: 5, content: 'updated work', taskItemId: 7 }) })
    await waitFor(() => expect(result.current.isSuccess || result.current.isError).toBe(true))
    expect(journalApi.updateLogEntry).toHaveBeenCalledWith(10, 5, 'updated work', 7)
  })

  it('invalidates journalKeys.all on success', async () => {
    const mockUpdated = { id: 5, content: 'updated work', journalEntryId: 10, createdAt: '', linkedTaskDeleted: false }
    vi.mocked(journalApi.updateLogEntry).mockResolvedValue({ data: mockUpdated } as never)
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    const invalidateSpy = vi.spyOn(queryClient, 'invalidateQueries')
    const wrapper = ({ children }: { children: React.ReactNode }) =>
      createElement(QueryClientProvider, { client: queryClient }, children)
    const { result } = renderHook(() => useUpdateLogEntryMutation(10), { wrapper })
    act(() => { result.current.mutate({ id: 5, content: 'updated work', taskItemId: null }) })
    await waitFor(() => expect(result.current.isSuccess || result.current.isError).toBe(true))
    expect(invalidateSpy).toHaveBeenCalledWith(expect.objectContaining({ queryKey: ['journal'] }))
  })

  describe('optimistic cache patch', () => {
    const logs = [
      { id: 5, content: 'original', journalEntryId: 10, createdAt: '', linkedTaskDeleted: true, taskItemId: 3, linkedTaskTitle: 'Old task' },
      { id: 6, content: 'untouched', journalEntryId: 10, createdAt: '', linkedTaskDeleted: false },
    ]
    const entries = [
      { id: 10, title: 't', date: '2026-05-28', createdAt: '', todoTaskItemIds: [], logEntries: logs, movedCount: 0, movedTaskItemIds: [] },
      { id: 11, title: 'other', date: '2026-05-27', createdAt: '', todoTaskItemIds: [], logEntries: [{ ...logs[0] }], movedCount: 0, movedTaskItemIds: [] },
    ]

    function setup() {
      const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
      entries.forEach(e => queryClient.setQueryData(journalKeys.byDate(e.date), e))
      // A sibling query under the same prefix with a different shape must not be touched.
      queryClient.setQueryData(journalKeys.notes(10), { data: [{ id: 10, content: 'note' }] })
      const wrapper = ({ children }: { children: React.ReactNode }) =>
        createElement(QueryClientProvider, { client: queryClient }, children)
      const invalidateSpy = vi.spyOn(queryClient, 'invalidateQueries')
      return { queryClient, wrapper, invalidateSpy }
    }

    const cachedLog = (qc: QueryClient, logId: number, entryId = 10) =>
      (qc.getQueryData(journalKeys.byDate(entries.find(e => e.id === entryId)!.date)) as (typeof entries)[number])
        .logEntries.find(l => l.id === logId)!

    function deferred() {
      let resolve!: (v: unknown) => void
      let reject!: (e: unknown) => void
      const promise = new Promise((res, rej) => { resolve = res; reject = rej })
      return { promise, resolve, reject }
    }

    it('patches the content and taskItemId in the cache before the request settles', async () => {
      const { queryClient, wrapper } = setup()
      const d = deferred()
      vi.mocked(journalApi.updateLogEntry).mockReturnValue(d.promise as never)
      const { result } = renderHook(() => useUpdateLogEntryMutation(10), { wrapper })
      act(() => { result.current.mutate({ id: 5, content: 'edited', taskItemId: 8 }) })
      await waitFor(() => expect(cachedLog(queryClient, 5).content).toBe('edited'))
      const log = cachedLog(queryClient, 5)
      expect(log.taskItemId).toBe(8)
      // A relink clears the deleted flag and leaves the chip text to the refetch.
      expect(log.linkedTaskDeleted).toBe(false)
      expect(log.linkedTaskTitle).toBe('Old task')
      expect(cachedLog(queryClient, 6).content).toBe('untouched')
      expect(cachedLog(queryClient, 5, 11).content).toBe('original')
      expect(queryClient.getQueryData(journalKeys.notes(10))).toEqual({ data: [{ id: 10, content: 'note' }] })
      d.resolve({ data: log })
      await waitFor(() => expect(result.current.isSuccess).toBe(true))
    })

    it('clears the chip title when relinked to None', async () => {
      const { queryClient, wrapper } = setup()
      const d = deferred()
      vi.mocked(journalApi.updateLogEntry).mockReturnValue(d.promise as never)
      const { result } = renderHook(() => useUpdateLogEntryMutation(10), { wrapper })
      act(() => { result.current.mutate({ id: 5, content: 'original', taskItemId: null }) })
      await waitFor(() => expect(cachedLog(queryClient, 5).taskItemId).toBeNull())
      expect(cachedLog(queryClient, 5).linkedTaskTitle).toBeNull()
      d.resolve({ data: {} })
      await waitFor(() => expect(result.current.isSuccess).toBe(true))
    })

    it('rolls back on error', async () => {
      const { queryClient, wrapper } = setup()
      vi.mocked(journalApi.updateLogEntry).mockRejectedValue(new Error('boom'))
      const { result } = renderHook(() => useUpdateLogEntryMutation(10), { wrapper })
      act(() => { result.current.mutate({ id: 5, content: 'edited', taskItemId: 8 }) })
      await waitFor(() => expect(result.current.isError).toBe(true))
      expect(cachedLog(queryClient, 5).content).toBe('original')
      expect(cachedLog(queryClient, 5).taskItemId).toBe(3)
    })

    it('invalidates journalKeys.all on settle', async () => {
      const { wrapper, invalidateSpy } = setup()
      vi.mocked(journalApi.updateLogEntry).mockResolvedValue({ data: {} } as never)
      const { result } = renderHook(() => useUpdateLogEntryMutation(10), { wrapper })
      act(() => { result.current.mutate({ id: 5, content: 'edited', taskItemId: null }) })
      await waitFor(() => expect(result.current.isSuccess).toBe(true))
      expect(invalidateSpy).toHaveBeenCalledWith(expect.objectContaining({ queryKey: ['journal'] }))
    })

    it('does not invalidate while a second update is in flight, and keeps its optimistic value', async () => {
      const { queryClient, wrapper, invalidateSpy } = setup()
      const first = deferred()
      const second = deferred()
      vi.mocked(journalApi.updateLogEntry)
        .mockReturnValueOnce(first.promise as never)
        .mockReturnValueOnce(second.promise as never)
      const { result } = renderHook(
        () => ({ a: useUpdateLogEntryMutation(10), b: useUpdateLogEntryMutation(10) }),
        { wrapper },
      )
      act(() => { result.current.a.mutate({ id: 5, content: 'first', taskItemId: 3 }) })
      await waitFor(() => expect(cachedLog(queryClient, 5).content).toBe('first'))
      act(() => { result.current.b.mutate({ id: 5, content: 'second', taskItemId: 3 }) })
      await waitFor(() => expect(cachedLog(queryClient, 5).content).toBe('second'))

      first.resolve({ data: {} })
      await waitFor(() => expect(result.current.a.isSuccess).toBe(true))
      expect(invalidateSpy).not.toHaveBeenCalled()
      expect(cachedLog(queryClient, 5).content).toBe('second')

      second.resolve({ data: {} })
      await waitFor(() => expect(result.current.b.isSuccess).toBe(true))
      expect(invalidateSpy).toHaveBeenCalledWith(expect.objectContaining({ queryKey: ['journal'] }))
    })

    it('a failed second update rolls back to the first update value, not the original', async () => {
      const { queryClient, wrapper } = setup()
      const first = deferred()
      const second = deferred()
      vi.mocked(journalApi.updateLogEntry)
        .mockReturnValueOnce(first.promise as never)
        .mockReturnValueOnce(second.promise as never)
      const { result } = renderHook(
        () => ({ a: useUpdateLogEntryMutation(10), b: useUpdateLogEntryMutation(10) }),
        { wrapper },
      )
      act(() => { result.current.a.mutate({ id: 5, content: 'first', taskItemId: 3 }) })
      await waitFor(() => expect(cachedLog(queryClient, 5).content).toBe('first'))
      act(() => { result.current.b.mutate({ id: 5, content: 'second', taskItemId: 3 }) })
      await waitFor(() => expect(cachedLog(queryClient, 5).content).toBe('second'))

      second.reject(new Error('boom'))
      await waitFor(() => expect(result.current.b.isError).toBe(true))
      expect(cachedLog(queryClient, 5).content).toBe('first')
      first.resolve({ data: {} })
      await waitFor(() => expect(result.current.a.isSuccess).toBe(true))
    })

    it('a failed first update does not clobber the second update that is still pending', async () => {
      const { queryClient, wrapper, invalidateSpy } = setup()
      const first = deferred()
      const second = deferred()
      vi.mocked(journalApi.updateLogEntry)
        .mockReturnValueOnce(first.promise as never)
        .mockReturnValueOnce(second.promise as never)
      const { result } = renderHook(
        () => ({ a: useUpdateLogEntryMutation(10), b: useUpdateLogEntryMutation(10) }),
        { wrapper },
      )
      act(() => { result.current.a.mutate({ id: 5, content: 'first', taskItemId: 3 }) })
      await waitFor(() => expect(cachedLog(queryClient, 5).content).toBe('first'))
      act(() => { result.current.b.mutate({ id: 5, content: 'second', taskItemId: 3 }) })
      await waitFor(() => expect(cachedLog(queryClient, 5).content).toBe('second'))

      first.reject(new Error('boom'))
      await waitFor(() => expect(result.current.a.isError).toBe(true))
      expect(cachedLog(queryClient, 5).content).toBe('second')
      expect(invalidateSpy).not.toHaveBeenCalled()

      second.resolve({ data: {} })
      await waitFor(() => expect(result.current.b.isSuccess).toBe(true))
      expect(invalidateSpy).toHaveBeenCalledWith(expect.objectContaining({ queryKey: ['journal'] }))
    })
  })
})

describe('useDeleteLogEntryMutation', () => {
  beforeEach(() => vi.clearAllMocks())

  it('calls deleteLogEntry with entryId and logId', async () => {
    vi.mocked(journalApi.deleteLogEntry).mockResolvedValue({ data: undefined, response: new Response() } as never)
    const { result } = renderHook(() => useDeleteLogEntryMutation(10), { wrapper: makeWrapper() })
    act(() => { result.current.mutate(99) })
    await waitFor(() => expect(result.current.isSuccess || result.current.isError).toBe(true))
    expect(journalApi.deleteLogEntry).toHaveBeenCalledWith(10, 99)
  })
})

describe('openTodoCount', () => {
  it('returns 0 for empty array', () => {
    expect(openTodoCount([])).toBe(0)
  })

  it('counts only items whose status is not Completed', () => {
    const todos = [
      { id: 1, title: 'A', status: 'Todo' },
      { id: 2, title: 'B', status: 'Draft' },
      { id: 3, title: 'C', status: 'Completed' },
    ]
    expect(openTodoCount(todos as never)).toBe(2)
  })

  it('a Todo item is open and a Completed item is closed, decided by status alone', () => {
    const todos = [
      { id: 1, title: 'A', status: 'Todo' },
      { id: 2, title: 'B', status: 'Completed' },
    ]
    expect(openTodoCount(todos as never)).toBe(1)
  })

  it('PascalCase "Completed" is excluded; lowercase "completed" is not excluded', () => {
    const todos = [
      { id: 1, title: 'A', status: 'Completed' },
      { id: 2, title: 'B', status: 'completed' },
    ]
    // 'Completed' excluded, 'completed' counted (open)
    expect(openTodoCount(todos as never)).toBe(1)
  })
})

describe('yesterdayOf', () => {
  it('returns the day before for a mid-month date', () => {
    expect(yesterdayOf('2026-05-28')).toBe('2026-05-27')
  })

  it('crosses month boundary correctly', () => {
    expect(yesterdayOf('2026-06-01')).toBe('2026-05-31')
  })
})
