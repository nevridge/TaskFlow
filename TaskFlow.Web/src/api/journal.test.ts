import { describe, it, expect, vi, beforeEach } from 'vitest'

vi.mock('./client/client.gen', () => ({
  client: {
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
    delete: vi.fn(),
    setConfig: vi.fn(),
  },
}))

import { client } from './client/client.gen'
import {
  getJournalEntries,
  getJournalTodos,
  getJournalDay,
  startJournalDay,
  updateLogEntry,
  removeJournalTodo,
  deleteLogEntry,
  deleteJournalNote,
} from './journal'

describe('journal api deletes reject on HTTP errors (mocked client)', () => {
  beforeEach(() => vi.clearAllMocks())

  it('removeJournalTodo passes throwOnError: true', () => {
    removeJournalTodo(10, 55)
    expect(client.delete).toHaveBeenCalledWith({
      url: '/api/v1/JournalEntries/{entryId}/todos/{taskItemId}',
      path: { entryId: 10, taskItemId: 55 },
      throwOnError: true,
    })
  })

  it('deleteLogEntry passes throwOnError: true', () => {
    deleteLogEntry(10, 99)
    expect(client.delete).toHaveBeenCalledWith({
      url: '/api/v1/JournalEntries/{entryId}/logs/{id}',
      path: { entryId: 10, id: 99 },
      throwOnError: true,
    })
  })

  it('deleteJournalNote passes throwOnError: true', () => {
    deleteJournalNote(10, 7)
    expect(client.delete).toHaveBeenCalledWith({
      url: '/api/v1/JournalEntries/{entryId}/notes/{id}',
      path: { entryId: 10, id: 7 },
      throwOnError: true,
    })
  })
})

describe('journal api by-date (mocked client)', () => {
  beforeEach(() => vi.clearAllMocks())

  it('getJournalDay GETs the date with the offset as a query and resolves on HTTP errors so a 404 can be read', () => {
    getJournalDay('2026-06-10', 0)

    expect(client.get).toHaveBeenCalledWith({
      url: '/api/v1/JournalEntries/by-date/{date}',
      path: { date: '2026-06-10' },
      query: { timezoneOffsetMinutes: 0 },
      throwOnError: false,
    })
  })

  it('startJournalDay POSTs the offset in a JSON body and rejects on HTTP errors', () => {
    startJournalDay('2026-06-10', -300)

    expect(client.post).toHaveBeenCalledWith({
      url: '/api/v1/JournalEntries/by-date/{date}',
      path: { date: '2026-06-10' },
      body: { timezoneOffsetMinutes: -300 },
      headers: { 'Content-Type': 'application/json' },
      throwOnError: true,
    })
  })
})

describe('journal api day-attribution offset query (mocked client)', () => {
  beforeEach(() => vi.clearAllMocks())

  it('getJournalTodos sends timezoneOffsetMinutes as a query param', () => {
    getJournalTodos(7, -300)

    expect(client.get).toHaveBeenCalledWith({
      url: '/api/v1/JournalEntries/{entryId}/todos',
      path: { entryId: 7 },
      query: { timezoneOffsetMinutes: -300 },
    })
  })

  it('getJournalTodos sends a zero offset rather than omitting it', () => {
    getJournalTodos(7, 0)

    const arg = vi.mocked(client.get).mock.calls[0][0] as { query?: unknown }
    expect(arg.query).toEqual({ timezoneOffsetMinutes: 0 })
  })

  it('getJournalTodos omits the query when no offset is supplied', () => {
    getJournalTodos(7)

    const arg = vi.mocked(client.get).mock.calls[0][0] as { query?: unknown }
    expect(arg.query).toBeUndefined()
  })

  it('getJournalEntries sends timezoneOffsetMinutes as a query param', () => {
    getJournalEntries(840)

    expect(client.get).toHaveBeenCalledWith({
      url: '/api/v1/JournalEntries',
      query: { timezoneOffsetMinutes: 840 },
    })
  })

  it('getJournalEntries omits the query when no offset is supplied', () => {
    getJournalEntries()

    const arg = vi.mocked(client.get).mock.calls[0][0] as { query?: unknown }
    expect(arg.query).toBeUndefined()
  })
})

describe('journal api updateLogEntry (mocked client)', () => {
  beforeEach(() => vi.clearAllMocks())

  it('PUTs the content and a null taskItemId to the log entry endpoint', () => {
    updateLogEntry(10, 5, 'edited text', null)

    expect(client.put).toHaveBeenCalledWith(
      expect.objectContaining({
        url: '/api/v1/JournalEntries/{entryId}/logs/{id}',
        path: { entryId: 10, id: 5 },
        body: { content: 'edited text', taskItemId: null },
      }),
    )
  })

  it('PUTs a linked taskItemId', () => {
    updateLogEntry(10, 5, 'edited text', 42)

    const arg = vi.mocked(client.put).mock.calls[0][0] as { body: { taskItemId?: number | null } }
    expect(arg.body.taskItemId).toBe(42)
  })
})
