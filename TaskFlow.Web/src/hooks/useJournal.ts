import { useCallback } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import type { QueryClient, QueryKey } from '@tanstack/react-query'
import {
  getJournalDay,
  startJournalDay,
  getJournalTodos,
  removeJournalTodo,
  createLogEntry,
  deleteLogEntry,
  updateLogEntry,
  getJournalNotes,
  createJournalNote,
  updateJournalNote,
  deleteJournalNote,
} from '@/api/journal'
import type {
  JournalEntryResponseDto,
  JournalLogEntryResponseDto,
  TaskItemResponseDto,
  JournalNoteResponseDto,
} from '@/api/journal'
import type { CreateTaskItemDto } from '@/api/client/types.gen'
import { postApiV1TaskItems, patchApiV1TaskItemsById } from '@/api/client/sdk.gen'
import {
  taskKeys,
  useBlockTaskMutation,
  useUnblockTaskMutation,
  useEditBlockedReasonMutation,
  rollbackTaskCache,
} from '@/hooks/useTasks'
import { journalKeys } from '@/hooks/journalKeys'
import { filterPending, usePendingDeleteIds } from '@/hooks/useUndoableDelete'
import { isBlocked, mapCachedTask, withBlockedCompleted } from '@/lib/task-status'
import type { BlockableFields } from '@/lib/task-status'
import { addDays, getTimezoneOffsetMinutes, todayISO } from '@/lib/journal-utils'
import { usePrefs } from '@/context/usePrefs'

// Re-exported so existing imports from '@/hooks/useJournal' keep working.
export { journalKeys }

// ─── Queries ─────────────────────────────────────────────────────────────────

/** Hides tasks whose Tasks-page delete is still inside the undo window (top-level and subtasks). */
export function useJournalTodos(entryId: number | undefined) {
  const { pendingKeys } = usePendingDeleteIds()
  const select = useCallback(
    (res: Awaited<ReturnType<typeof getJournalTodos>>) => {
      const list = res.data as TaskItemResponseDto[] | undefined
      if (!list || pendingKeys.size === 0) return res
      const visible = filterPending('task', list, pendingKeys)
      return { ...res, data: visible } as typeof res
    },
    [pendingKeys],
  )
  return useQuery({
    queryKey: journalKeys.todos(entryId ?? 0),
    // The offset is not part of the key: invalidation relies on the ['journal', id, 'todos'] prefix.
    queryFn: () => getJournalTodos(entryId!, getTimezoneOffsetMinutes()),
    enabled: entryId != null,
    select,
  })
}

/**
 * Gets or creates a day's entry (the server carries tasks forward only into the user's today). For today the
 * journal and task caches are refreshed after every success: a lost race reports nothing moved although
 * another request moved the tasks. `onPosted` runs after the POST and before that refresh.
 */
async function startDay(qc: QueryClient, date: string, onPosted?: () => void): Promise<JournalEntryResponseDto> {
  // The offset is evaluated at call time (not render) so it stays correct across midnight.
  const res = await startJournalDay(date, getTimezoneOffsetMinutes())
  onPosted?.()
  if (date === todayISO()) {
    await qc.cancelQueries({ queryKey: journalKeys.all })
    qc.invalidateQueries({ queryKey: journalKeys.all })
    qc.invalidateQueries({ queryKey: taskKeys.all })
  }
  return res.data.entry
}

/**
 * The journal entry for a given ISO date. Today is started (POST) once per date view, then read with GET;
 * any other date is only read, so viewing it never creates it.
 */
export function useEnsureJournalEntry(isoDate: string) {
  const qc = useQueryClient()
  const isToday = isoDate === todayISO()
  const dayKey = journalKeys.byDate(isoDate)

  // A query rather than an effect, so one POST is shared per date view (StrictMode included). Its key stays
  // outside the ['journal'] prefix: an invalidation there must never POST again.
  const start = useQuery({
    queryKey: ['journal-start', isoDate],
    queryFn: async () => {
      // A cached day stays writable during the POST. A write that landed meanwhile invalidated the day and may be
      // missing from this response, so the invalidation is repeated: setQueryData would otherwise mark it fresh.
      let wroteMeanwhile = false
      const entry = await startDay(qc, isoDate, () => {
        wroteMeanwhile = qc.getQueryState(dayKey)?.isInvalidated === true
      })
      // A read left over from a failed start must not land on top of this entry.
      await qc.cancelQueries({ queryKey: dayKey })
      qc.setQueryData(dayKey, entry)
      if (wroteMeanwhile) void qc.invalidateQueries({ queryKey: dayKey })
      return entry
    },
    enabled: isToday,
    retry: false,
    staleTime: Infinity,
    gcTime: 0,
    refetchOnWindowFocus: false,
    refetchOnReconnect: false,
  })

  const day = useQuery({
    queryKey: dayKey,
    queryFn: async (): Promise<JournalEntryResponseDto | null> => {
      const res = await getJournalDay(isoDate, getTimezoneOffsetMinutes())
      if (res.response?.status === 404) return null
      if (res.error !== undefined) throw res.error
      return res.data as JournalEntryResponseDto
    },
    staleTime: 30_000,
    // Today is never read before its POST has settled. A failed POST must not hide a readable day, and cached
    // content must still follow invalidations (a disabled query ignores them).
    enabled: !isToday || start.isSuccess || start.isError,
  })

  const startError = isToday ? start.error : null
  const startFailed = isToday && start.isError
  const retry = () => { void (startFailed ? start.refetch() : day.refetch()) }

  return {
    entry: day.data ?? undefined,
    isMissing: day.data === null,
    isLoading: (isToday && start.isLoading) || day.isLoading,
    error: startError ?? day.error,
    retry,
  }
}

// ─── Journal notes queries and mutations ─────────────────────────────────────

const notesQuery = (entryId: number) => ({
  queryKey: journalKeys.notes(entryId),
  queryFn: () => getJournalNotes(entryId),
})

export function useJournalNotes(entryId: number | undefined) {
  return useQuery({
    ...notesQuery(entryId ?? 0),
    enabled: entryId != null,
    select: (res) => (res.data as JournalNoteResponseDto[] | undefined) ?? [],
  })
}

/** The entry to write to; a day with no entry yet gets one first. */
async function writableEntryId(qc: QueryClient, entryId: number | undefined, isoDate: string | undefined) {
  if (entryId != null) return entryId
  if (isoDate === undefined) throw new Error('A date is needed to create the journal entry.')
  return (await startDay(qc, isoDate)).id
}

export function useCreateJournalNoteMutation(entryId: number | undefined, isoDate?: string) {
  const qc = useQueryClient()
  return useMutation({
    // Captured at submit: the entry can appear while the write is still in flight.
    onMutate: () => ({ hadEntry: entryId != null, date: isoDate }),
    mutationFn: async (content: string) => {
      const id = await writableEntryId(qc, entryId, isoDate)
      await createJournalNote(id, content)
      return id
    },
    onSuccess: async (writtenId, _content, ctx) => {
      const query = notesQuery(writtenId)
      // A fetch started before the write must not be reused.
      await qc.cancelQueries({ queryKey: query.queryKey })
      if (ctx.hadEntry || ctx.date === undefined) return qc.invalidateQueries({ queryKey: query.queryKey })
      // The day had no entry: cache the notes before the entry appears, so it never shows as having none.
      await qc.prefetchQuery({ ...query, staleTime: 0 })
      return qc.invalidateQueries({ queryKey: journalKeys.byDate(ctx.date) })
    },
    onError: (_err, _content, ctx) => {
      // The entry may have been created although the write failed. Not returned: the error must show at once.
      if (ctx?.date !== undefined) void qc.invalidateQueries({ queryKey: journalKeys.byDate(ctx.date) })
    },
  })
}

export function useUpdateJournalNoteMutation(entryId: number) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: ({ id, content }: { id: number; content: string }) =>
      updateJournalNote(entryId, id, content),
    onSuccess: () => qc.invalidateQueries({ queryKey: journalKeys.notes(entryId) }),
  })
}

export function useDeleteJournalNoteMutation(entryId: number) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: (id: number) => deleteJournalNote(entryId, id),
    onSuccess: () => qc.invalidateQueries({ queryKey: journalKeys.notes(entryId) }),
  })
}

// ─── Todo mutations ───────────────────────────────────────────────────────────

export function useCreateTodoMutation(entryId: number | undefined, isoDate: string) {
  const qc = useQueryClient()
  return useMutation({
    // Captured at submit: the section stays mounted when the viewed date changes.
    onMutate: () => ({ entryId, date: isoDate }),
    mutationFn: (title: string) => {
      // Pass browser timezone offset in minutes (e.g. -420 for PDT)
      const timezoneOffsetMinutes = getTimezoneOffsetMinutes();
      return postApiV1TaskItems({
        body: {
          title,
          status: 'todo',
          journalDate: isoDate,
          timezoneOffsetMinutes,
        } as CreateTaskItemDto,
      });
    },
    // Not returned or awaited: the add input stays disabled for the task create only.
    onSuccess: (_data, _title, ctx) => {
      // The server creates the day's entry if it had none.
      void qc.invalidateQueries({ queryKey: journalKeys.byDate(ctx.date) })
      if (ctx.entryId != null) {
        void qc.invalidateQueries({ queryKey: journalKeys.todos(ctx.entryId) })
      } else {
        // The entry's id was unknown at submit, so its todos may have been read, or be being read, without this
        // task. Cancel first: an invalidation would reuse a first fetch still in flight.
        const todoLists = { queryKey: journalKeys.all, predicate: (q: { queryKey: QueryKey }) => q.queryKey[2] === 'todos' }
        void qc.cancelQueries(todoLists).then(() => qc.invalidateQueries(todoLists))
      }
      void qc.invalidateQueries({ queryKey: taskKeys.all })
    },
  })
}

type TodosCache = { data?: TaskItemResponseDto[] } | undefined
type CacheSnapshot = Array<[QueryKey, unknown]>
/** A by-date query's data: the day's entry, or null when the day has none. */
type DayCache = JournalEntryResponseDto | null | undefined

const cachedDays = (qc: QueryClient) => qc.getQueriesData<DayCache>({ queryKey: journalKeys.byDateAll })

/**
 * Moves a just-completed task between the cached day lists: a task completed from another day than today is
 * attributed to today (its completion day), so it leaves the viewed day and joins today's completed tier.
 * The list is flat (roots and subtasks alike), so a subtask moves like any other row.
 */
function moveCompletedAcrossDays(
  qc: QueryClient,
  viewedKey: QueryKey,
  todayKey: QueryKey | null,
  id: number,
  complete: (task: TaskItemResponseDto) => TaskItemResponseDto,
) {
  const viewed = qc.getQueryData<TodosCache>(viewedKey)
  const rows = viewed?.data
  if (!Array.isArray(rows)) return
  const row = rows.find(t => Number(t.id) === id)
  if (row) {
    qc.setQueryData<TodosCache>(viewedKey, old => (old?.data ? { ...old, data: old.data.filter(t => Number(t.id) !== id) } : old))
    // When today's list is not cached nothing is inserted: seeding a one-row list would be a wrong partial
    // list. The row is simply absent from the viewed day; today's list loads (and includes it) on first view,
    // and the settle invalidation of the ['journal'] prefix refreshes it if it was cached meanwhile.
    if (todayKey && qc.getQueryData<TodosCache>(todayKey)?.data) {
      qc.setQueryData<TodosCache>(todayKey, old => {
        if (!old?.data) return old
        const exists = old.data.some(t => Number(t.id) === id)
        return { ...old, data: exists ? old.data.map(t => (Number(t.id) === id ? complete(t) : t)) : [...old.data, complete(row)] }
      })
    }
  }
}

export function useToggleTodoMutation(entryId: number, isoDate?: string) {
  const qc = useQueryClient()
  const { autoCompleteParentWhenChildrenDone } = usePrefs()
  return useMutation({
    mutationFn: ({ id, done, autoCompleteParentWhenChildrenDone: overrideAutoComplete }: { id: number; done: boolean; autoCompleteParentWhenChildrenDone?: boolean }) =>
      patchApiV1TaskItemsById({
        path: { id },
        body: {
          status: done ? 'completed' : 'todo',
          autoCompleteParentWhenChildrenDone: overrideAutoComplete ?? autoCompleteParentWhenChildrenDone,
          timezoneOffsetMinutes: getTimezoneOffsetMinutes(),
        },
        throwOnError: true,
      }),
    // Completing a row is optimistic (Blocked rows also clear their blocked fields, completedAt is set locally);
    // startedAt is never touched, so an InProgress task keeps it. Unticking waits for the server.
    // From a past day the row also leaves that day and joins today's completed tier (its completion day).
    onMutate: async ({ id, done }): Promise<CacheSnapshot | undefined> => {
      if (!done) return undefined
      const viewedKey = journalKeys.todos(entryId)
      const viewedDay = isoDate ?? cachedDays(qc).find(([, day]) => day?.id === entryId)?.[1]?.date
      const today = todayISO()
      const todayEntryId = qc.getQueryData<DayCache>(journalKeys.byDate(today))?.id
      const leavesDay = viewedDay !== undefined && viewedDay !== today
      const todayKey = leavesDay && todayEntryId != null && todayEntryId !== entryId ? journalKeys.todos(todayEntryId) : null
      const keys: QueryKey[] = [viewedKey, ...(todayKey ? [todayKey] : []), taskKeys.all]
      await Promise.all(keys.map(queryKey => qc.cancelQueries({ queryKey })))
      const snapshot: CacheSnapshot = keys.map(key => [key, qc.getQueryData(key)])
      const completedAt = new Date().toISOString()
      const complete = <T extends BlockableFields>(task: T): T =>
        ({ ...(isBlocked(task.status) ? withBlockedCompleted(task) : { ...task, status: 'Completed' }), completedAt })
      if (leavesDay) {
        moveCompletedAcrossDays(qc, viewedKey, todayKey, id, complete)
      } else if (qc.getQueryData(viewedKey) !== undefined) {
        qc.setQueryData(viewedKey, (old: unknown) => mapCachedTask(old, id, complete))
      }
      if (qc.getQueryData(taskKeys.all) !== undefined) {
        qc.setQueryData(taskKeys.all, (old: unknown) => mapCachedTask(old, id, complete))
      }
      // Completing an open subtask also lowers its parent's cached openChildCount (when the parent row is in the
      // same list), so the parent does not keep hasOpenChildren (no Block button) until the refetch. Both lists
      // are in the snapshot, so onError restores them.
      const before = snapshot[0]?.[1] as TodosCache | undefined
      const completedRow = before?.data?.find(t => Number(t.id) === id)
      if (completedRow && completedRow.parentTaskItemId != null && completedRow.status !== 'Completed') {
        const parentId = Number(completedRow.parentTaskItemId)
        const dec = (old: TodosCache | undefined): TodosCache | undefined =>
          old?.data
            ? { ...old, data: old.data.map(t => (Number(t.id) === parentId ? { ...t, openChildCount: Math.max(0, Number(t.openChildCount ?? 0) - 1) } : t)) }
            : old
        qc.setQueryData<TodosCache>(viewedKey, dec)
        if (todayKey && qc.getQueryData<TodosCache>(todayKey)?.data) qc.setQueryData<TodosCache>(todayKey, dec)
      }
      return snapshot
    },
    onError: (_err, _vars, snapshot) => rollbackTaskCache(qc, snapshot),
    // The ['journal'] prefix covers the viewed day, today's list and the cached days.
    onSettled: () => {
      qc.invalidateQueries({ queryKey: journalKeys.all })
      qc.invalidateQueries({ queryKey: taskKeys.all })
    },
  })
}

/** Block a journal todo: optimistic, rolled back on failure. */
export function useBlockTodoMutation(entryId: number) {
  return useBlockTaskMutation([journalKeys.todos(entryId)])
}

/** Unblock a journal todo (server restores the previous status): optimistic, rolled back on failure. */
export function useUnblockTodoMutation(entryId: number) {
  return useUnblockTaskMutation([journalKeys.todos(entryId)])
}

/** Edit the reason of a blocked journal todo (PATCH { blockedReason } only). */
export function useEditBlockedReasonTodoMutation(entryId: number) {
  return useEditBlockedReasonMutation([journalKeys.todos(entryId)])
}

export function useEditTodoMutation(entryId: number) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: ({ id, title }: { id: number; title: string }) =>
      patchApiV1TaskItemsById({
        path: { id },
        body: { title },
      }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: journalKeys.todos(entryId) })
      qc.invalidateQueries({ queryKey: taskKeys.all })
    },
  })
}

export function useRemoveTodoMutation(entryId: number) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: (taskItemId: number) => removeJournalTodo(entryId, taskItemId),
    onSuccess: () => qc.invalidateQueries({ queryKey: journalKeys.todos(entryId) }),
  })
}

// ─── Log mutations ────────────────────────────────────────────────────────────

export function useAddLogEntryMutation(entryId: number | undefined, isoDate?: string) {
  const qc = useQueryClient()
  return useMutation({
    onMutate: () => ({ date: isoDate }),
    mutationFn: async ({ content, taskItemId }: { content: string; taskItemId?: number | null }) =>
      createLogEntry(await writableEntryId(qc, entryId, isoDate), content, taskItemId),
    onSuccess: () => qc.invalidateQueries({ queryKey: journalKeys.all }),
    onError: (_err, _vars, ctx) => {
      // The entry may have been created although the write failed. Not returned: the error must show at once.
      if (ctx?.date !== undefined) void qc.invalidateQueries({ queryKey: journalKeys.byDate(ctx.date) })
    },
  })
}

type LogCacheSnapshot = [QueryKey, DayCache][]

function holdsEntry(cache: DayCache, entryId: number): cache is JournalEntryResponseDto {
  return cache?.id === entryId && Array.isArray(cache.logEntries)
}

/** Patches one log entry inside the cached day that holds it. */
function applyOptimisticLogUpdate(
  qc: QueryClient,
  entryId: number,
  logId: number,
  content: string,
  taskItemId: number | null,
): LogCacheSnapshot {
  const snapshot = cachedDays(qc).filter(([, day]) => holdsEntry(day, entryId))
  const patch = (log: JournalLogEntryResponseDto): JournalLogEntryResponseDto => {
    const relinked = (log.taskItemId ?? null) !== taskItemId
    // A relink leaves the chip text to the refetch, except None, which has no chip at all.
    return {
      ...log,
      content,
      taskItemId,
      ...(relinked ? { linkedTaskDeleted: false, ...(taskItemId === null ? { linkedTaskTitle: null } : {}) } : {}),
    }
  }
  snapshot.forEach(([key]) => {
    qc.setQueryData<DayCache>(key, old =>
      holdsEntry(old, entryId) ? { ...old, logEntries: old.logEntries.map(l => (l.id === logId ? patch(l) : l)) } : old,
    )
  })
  return snapshot
}

// Orders log updates so a failed one can tell whether a later one is still in flight.
let logUpdateSeq = 0

export function useUpdateLogEntryMutation(entryId: number) {
  const qc = useQueryClient()
  const mutationKey = journalKeys.logUpdate(entryId)
  return useMutation({
    mutationKey,
    mutationFn: ({ id, content, taskItemId }: { id: number; content: string; taskItemId?: number | null }) =>
      updateLogEntry(entryId, id, content, taskItemId),
    onMutate: async ({ id, content, taskItemId }) => {
      const seq = ++logUpdateSeq
      await qc.cancelQueries({ queryKey: journalKeys.all })
      return { seq, snapshot: applyOptimisticLogUpdate(qc, entryId, id, content, taskItemId ?? null) }
    },
    onError: (_err, _vars, ctx) => {
      if (!ctx) return
      // A later update still in flight has patched on top of this one: restoring this snapshot would clobber that
      // patch. Leave the cache to its settle invalidation instead.
      const laterPending = qc
        .getMutationCache()
        .findAll({ mutationKey, status: 'pending' })
        .some(m => ((m.state.context as { seq?: number } | undefined)?.seq ?? 0) > ctx.seq)
      if (!laterPending) ctx.snapshot.forEach(([key, data]) => qc.setQueryData(key, data))
    },
    // While another update is in flight, skip the refetch: it would overwrite that update's optimistic patch.
    // This mutation is still counted as mutating inside onSettled, so 1 means it is the last one.
    onSettled: () => {
      if (qc.isMutating({ mutationKey }) <= 1) return qc.invalidateQueries({ queryKey: journalKeys.all })
    },
  })
}

export function useDeleteLogEntryMutation(entryId: number) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: (logId: number) => deleteLogEntry(entryId, logId),
    onSuccess: () => qc.invalidateQueries({ queryKey: journalKeys.all }),
  })
}

// ─── Helpers ──────────────────────────────────────────────────────────────────

/** Count open todos among the rendered work rows (context headers are never passed in). */
export function openTodoCount(todos: TaskItemResponseDto[]): number {
  // Blocked counts as open (not done).
  return todos.filter(t => t.status !== 'Completed').length
}

/** Count blocked todos among the rendered work rows. */
export function blockedTodoCount(todos: TaskItemResponseDto[]): number {
  return todos.filter(t => t.status === 'Blocked').length
}

/** ISO date of yesterday relative to a given ISO date. */
export function yesterdayOf(isoDate: string): string {
  return addDays(isoDate, -1)
}
