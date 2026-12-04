import { client } from './client/client.gen'

export type JournalLogEntryResponseDto = {
  id: number
  content: string
  journalEntryId: number
  createdAt: string
  updatedAt?: string | null
  taskItemId?: number | null
  linkedTaskTitle?: string | null
  linkedTaskDeleted: boolean
}

export type JournalEntryResponseDto = {
  id: number
  title: string
  summary?: string | null
  date: string
  createdAt: string
  updatedAt?: string | null
  todoTaskItemIds: number[]
  logEntries: JournalLogEntryResponseDto[]
  movedCount?: number
  movedTaskItemIds?: number[]
}

/** The POST by-date response: the day's entry plus what starting it did. */
export type JournalDayResponseDto = {
  entry: JournalEntryResponseDto
  started: boolean
  movedCount: number
  movedTaskItemIds: number[]
}

export type UpdateJournalEntryDto = {
  title: string
  summary?: string | null
}

import type { TaskItemResponseDto as ClientTaskItemResponseDto } from './client/types.gen'
export type TaskItemResponseDto = Omit<
  ClientTaskItemResponseDto,
  'currentJournalDate' | 'moveCount' | 'daysTagged' | 'parentTaskItemId' | 'children' | 'openChildCount' | 'goalId'
> & {
  // completedAt comes from the generated type (nullable); no override needed.
  // The journal todos endpoint returns a flat list: `children` is never populated there.
  /** Set on subtask rows, even when the parent is not a row of this day. */
  parentTitle?: string | null
  /** Subtasks that are not Completed (Blocked counts as open). The generator types it number | string. */
  openChildCount?: number | null
  currentJournalDate?: string | null
  moveCount?: number
  daysTagged?: number
  parentTaskItemId?: number | null
  /** The task's goal; both null when it has none. The generator types goalId number | string. */
  goalId?: number | null
  goalTitle?: string | null
}

const J = { 'Content-Type': 'application/json' }
// throwOnError is a runtime flag, set globally by configureApiClient() at startup; the `true`
// generic is type-only. THROW is therefore redundant but kept (deferred-delete commits rely on
// rejection to restore the item and show the error toast).
const THROW = { throwOnError: true } as const

const offsetQuery = (timezoneOffsetMinutes?: number) =>
  timezoneOffsetMinutes === undefined ? {} : { query: { timezoneOffsetMinutes } }

export const getJournalEntries = (timezoneOffsetMinutes?: number) =>
  client.get<{ 200: JournalEntryResponseDto[] }, unknown, true>(
    { url: '/api/v1/JournalEntries', ...offsetQuery(timezoneOffsetMinutes) },
  )

/** Reads one day without creating it. Resolves on HTTP errors so the caller can read the status (404 = no entry). */
export const getJournalDay = (date: string, timezoneOffsetMinutes: number) =>
  client.get<{ 200: JournalEntryResponseDto }, unknown, false>(
    { url: '/api/v1/JournalEntries/by-date/{date}', path: { date }, query: { timezoneOffsetMinutes }, throwOnError: false },
  )

/** Gets or creates the day's entry; the server carries incomplete tasks only when the date is the user's today. */
export const startJournalDay = (date: string, timezoneOffsetMinutes: number) =>
  client.post<{ 200: JournalDayResponseDto; 201: JournalDayResponseDto }, unknown, true>(
    { url: '/api/v1/JournalEntries/by-date/{date}', path: { date }, body: { timezoneOffsetMinutes }, headers: J, ...THROW },
  )

export const updateJournalEntry = (id: number, body: UpdateJournalEntryDto) =>
  client.put<{ 200: JournalEntryResponseDto }, unknown, true>(
    { url: '/api/v1/JournalEntries/{id}', path: { id }, body, headers: J },
  )

export const getJournalTodos = (entryId: number, timezoneOffsetMinutes?: number) =>
  client.get<{ 200: TaskItemResponseDto[] }, unknown, true>(
    { url: '/api/v1/JournalEntries/{entryId}/todos', path: { entryId }, ...offsetQuery(timezoneOffsetMinutes) },
  )

export const addJournalTodo = (entryId: number, taskItemId: number) =>
  client.post<{ 204: unknown }, unknown, true>(
    { url: '/api/v1/JournalEntries/{entryId}/todos', path: { entryId }, body: { taskItemId }, headers: J },
  )

export const removeJournalTodo = (entryId: number, taskItemId: number) =>
  client.delete<{ 204: unknown }, unknown, true>(
    { url: '/api/v1/JournalEntries/{entryId}/todos/{taskItemId}', path: { entryId, taskItemId }, ...THROW },
  )

export const createLogEntry = (entryId: number, content: string, taskItemId?: number | null) =>
  client.post<{ 201: JournalLogEntryResponseDto }, unknown, true>(
    { url: '/api/v1/JournalEntries/{entryId}/logs', path: { entryId }, body: { content, taskItemId }, headers: J },
  )

export const updateLogEntry = (entryId: number, logId: number, content: string, taskItemId?: number | null) =>
  client.put<{ 200: JournalLogEntryResponseDto }, unknown, true>(
    { url: '/api/v1/JournalEntries/{entryId}/logs/{id}', path: { entryId, id: logId }, body: { content, taskItemId }, headers: J },
  )

export const deleteLogEntry = (entryId: number, logId: number) =>
  client.delete<{ 204: unknown }, unknown, true>(
    { url: '/api/v1/JournalEntries/{entryId}/logs/{id}', path: { entryId, id: logId }, ...THROW },
  )

export type JournalNoteResponseDto = {
  id: number
  content: string
  journalEntryId: number
  createdAt: string
  updatedAt?: string | null
}

export const getJournalNotes = (entryId: number) =>
  client.get<{ 200: JournalNoteResponseDto[] }, unknown, true>(
    { url: '/api/v1/JournalEntries/{entryId}/notes', path: { entryId } },
  )

export const createJournalNote = (entryId: number, content: string) =>
  client.post<{ 201: JournalNoteResponseDto }, unknown, true>(
    { url: '/api/v1/JournalEntries/{entryId}/notes', path: { entryId }, body: { content }, headers: J },
  )

export const updateJournalNote = (entryId: number, id: number, content: string) =>
  client.put<{ 200: JournalNoteResponseDto }, unknown, true>(
    { url: '/api/v1/JournalEntries/{entryId}/notes/{id}', path: { entryId, id }, body: { content }, headers: J },
  )

export const deleteJournalNote = (entryId: number, id: number) =>
  client.delete<{ 204: unknown }, unknown, true>(
    { url: '/api/v1/JournalEntries/{entryId}/notes/{id}', path: { entryId, id }, ...THROW },
  )
