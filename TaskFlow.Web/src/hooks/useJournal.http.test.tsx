import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { renderHook, waitFor } from '@testing-library/react'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import type { ReactNode } from 'react'
import { client } from '@/api/client/client.gen'
import {
  useCreateTodoMutation,
  useCreateJournalNoteMutation,
  useAddLogEntryMutation,
  useEditTodoMutation,
  useRemoveTodoMutation,
  useUpdateJournalNoteMutation,
  useEnsureJournalEntry,
} from './useJournal'
import { todayISO } from '@/lib/journal-utils'
import { useCreateNoteMutation } from './useNotes'

// Real client + mocked fetch: a 5xx must run onError, never onSuccess (so typed text is not cleared).
describe('journal and note mutations on HTTP 500 (#232)', () => {
  const fetchMock = vi.fn()

  beforeEach(() => {
    vi.clearAllMocks()
    fetchMock.mockImplementation(() =>
      Promise.resolve(new Response(JSON.stringify({ message: 'boom' }), { status: 500, headers: { 'Content-Type': 'application/json' } })),
    )
    client.setConfig({ baseUrl: 'http://localhost', fetch: fetchMock as unknown as typeof fetch })
  })

  afterEach(() => {
    client.setConfig({ baseUrl: '', fetch: undefined })
  })

  function wrapper() {
    const qc = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
    return ({ children }: { children: ReactNode }) => <QueryClientProvider client={qc}>{children}</QueryClientProvider>
  }

  it.each([
    ['useCreateTodoMutation', () => useCreateTodoMutation(1, '2026-06-10'), 'todo'],
    ['useCreateJournalNoteMutation', () => useCreateJournalNoteMutation(1), 'note'],
    ['useCreateNoteMutation', () => useCreateNoteMutation(1), { content: 'note' }],
    ['useEditTodoMutation', () => useEditTodoMutation(1), { id: 2, title: 'edited' }],
    ['useRemoveTodoMutation', () => useRemoveTodoMutation(1), 2],
    ['useUpdateJournalNoteMutation', () => useUpdateJournalNoteMutation(1), { id: 3, content: 'edited' }],
  ] as const)('%s calls onError and not onSuccess', async (_name, useHook, vars) => {
    const onSuccess = vi.fn()
    const onError = vi.fn()
    const { result } = renderHook(() => useHook() as { mutate: (v: never, o: object) => void; isError: boolean }, { wrapper: wrapper() })
    result.current.mutate(vars as never, { onSuccess, onError })
    await waitFor(() => expect(onError).toHaveBeenCalledTimes(1))
    expect(onSuccess).not.toHaveBeenCalled()
  })

  it('useAddLogEntryMutation calls onError and not onSuccess', async () => {
    const onSuccess = vi.fn()
    const onError = vi.fn()
    const { result } = renderHook(() => useAddLogEntryMutation(1), { wrapper: wrapper() })
    result.current.mutate({ content: 'log' }, { onSuccess, onError })
    await waitFor(() => expect(onError).toHaveBeenCalledTimes(1))
    expect(onSuccess).not.toHaveBeenCalled()
  })
})

// Real client + mocked fetch: the by-date calls must read the status and unwrap the POST response.
describe('useEnsureJournalEntry over HTTP', () => {
  const fetchMock = vi.fn()
  const entry = { id: 7, date: '2026-01-05', title: 't', createdAt: '', todoTaskItemIds: [], logEntries: [] }
  const json = (status: number, body: unknown) =>
    Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }))
  const methods = () => fetchMock.mock.calls.map(c => (c[0] as Request).method)

  beforeEach(() => {
    vi.clearAllMocks()
    client.setConfig({ baseUrl: 'http://localhost', fetch: fetchMock as unknown as typeof fetch, throwOnError: true })
  })

  afterEach(() => {
    client.setConfig({ baseUrl: '', fetch: undefined, throwOnError: false })
  })

  function wrapper() {
    const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    return ({ children }: { children: ReactNode }) => <QueryClientProvider client={qc}>{children}</QueryClientProvider>
  }

  it('treats a GET 404 as an empty day, with no error and no POST', async () => {
    fetchMock.mockImplementation(() => json(404, { title: 'Not Found' }))
    const { result } = renderHook(() => useEnsureJournalEntry('2026-01-05'), { wrapper: wrapper() })
    await waitFor(() => expect(result.current.isMissing).toBe(true))
    expect(result.current.error).toBeNull()
    expect(methods()).toEqual(['GET'])
  })

  it('reports a GET 500 as an error', async () => {
    fetchMock.mockImplementation(() => json(500, { title: 'boom' }))
    const { result } = renderHook(() => useEnsureJournalEntry('2026-01-05'), { wrapper: wrapper() })
    await waitFor(() => expect(result.current.error).toEqual({ title: 'boom' }))
    expect(result.current.isMissing).toBe(false)
  })

  it('starts today with a by-date POST and takes the entry out of the response', async () => {
    const today = todayISO()
    fetchMock.mockImplementation(() => json(201, { entry: { ...entry, date: today }, started: true, movedCount: 0, movedTaskItemIds: [] }))
    const { result } = renderHook(() => useEnsureJournalEntry(today), { wrapper: wrapper() })
    await waitFor(() => expect(result.current.entry?.id).toBe(7))
    const request = fetchMock.mock.calls[0][0] as Request
    expect(request.url).toBe(`http://localhost/api/v1/JournalEntries/by-date/${today}`)
    expect(await request.clone().json()).toHaveProperty('timezoneOffsetMinutes')
    expect(methods()).toEqual(['POST'])
  })
})
