# API Reference

Complete reference for TaskFlow.Api REST endpoints.

## Base URL

**Local Development:**
- Direct run: `https://localhost:{port}` (port shown in console)
- Docker: `http://localhost:8080`

**Production:**
- API: `https://taskflow-api.skalaforge.com`
- Web: `https://taskflow.skalaforge.com`

## Authentication

Currently, no authentication is required. All endpoints are publicly accessible.

## Content Type

All endpoints accept and return `application/json`.

## Date Wire Format

`dueDate` is a calendar date, `YYYY-MM-DD` (for example `"2026-05-01"`), with no time or timezone. It is read and written as the same day everywhere. `null` means no due date. A datetime string such as `"2026-05-01T00:00:00Z"`, an empty string, or any malformed date (`"05/01/2026"`, `"2026-13-40"`) is rejected with `400 Bad Request`. Other timestamp fields (`createdAt`, `updatedAt`, `blockedAt`, `startedAt`, `completedAt`) remain UTC instants. Existing stored due dates were converted to their date part by migration `20261030234403_ConvertTaskItemDueDateToDateOnly`, so any time-of-day part of older values was dropped, with no timezone conversion.

## Task Items API

### Current v1 Contract Highlights (May 2026)

The snippets below describe the currently implemented contract additions used by the Journal and Tasks screens.

#### Task response projection fields

`TaskItemResponseDto` now includes assignment, movement, and hierarchy metadata in addition to core task fields:

- `currentJournalEntryId: number | null`
- `currentJournalDate: string | null` (ISO date)
- `firstTaggedDate: string | null` (ISO date)
- `lastMovedDate: string | null` (ISO date)
- `daysTagged: number`
- `moveCount: number`
- `parentTaskItemId: number | null`
- `childTaskCount: number`
- `blockedReason: string | null`
- `blockedAt: string | null` (UTC instant)
- `startedAt: string | null` (UTC instant; set the first time the task enters `InProgress`, never cleared)
- `completedAt: string | null` (UTC instant, `Z` suffix; server-owned, see below)
- `projectId: number | null` (a request field on create and `PATCH`, see "Project and goal in a task request")
- `goalId: number | null` (a request field on create and `PATCH`, see below)
- `goalTitle: string | null` (read-only)

`completedAt` is set to the current UTC time when a task moves to `Completed` by any path (`PUT`, `PATCH`, Blocked to Completed, create with `status: Completed`, or parent auto-complete) and is cleared to `null` when the task is reopened. Completing again sets a new value. It is returned on every task read (task list/detail, project tasks, journal todos including child todos). A `completedAt` sent in a create, `PUT` or `PATCH` body is ignored. It is `null` for tasks that were completed before this field existed unless a genuine `Completed` history event could be found by the migration `AddTaskItemCompletedAt` (the latest `Completed` event after the latest `Reopened` event; synthetic events from the `IsComplete` merge are ignored). No date is invented for the rest.

`goalId` and `goalTitle` are returned on every task read and on create, `PUT` and `PATCH` responses. `goalTitle` is never a request field. `goalId` is a request field on create and `PATCH` (see "Project and goal in a task request"); a `goalId` sent in a `PUT` body is ignored. An update that sends no `goalId` keeps the task's goal unless it gives the task a new parent, whose goal it then takes, or changes its project. A goal can also be set through `POST api/v1/Goals/{id}/tasks`. A subtask's goal follows its parent. Moving a task to another project or removing its project clears the goal; a subtask moved back into its parent goal's project takes it again.

#### Project and goal in a task request

`POST /api/v1/TaskItems` and `PATCH /api/v1/TaskItems/{id}` accept optional `projectId` and `goalId` (integers), saved in the same request as the other fields. `PUT /api/v1/TaskItems/{id}` accepts neither and never changes a task's project or goal. The assign and unassign endpoints (`api/v1/Projects/{id}/tasks`, `api/v1/Goals/{id}/tasks`) are unchanged.

```json
{ "title": "Draft the release notes", "projectId": 4, "goalId": 9 }
```

In `PATCH`, an omitted field keeps the stored value and an explicit `null` clears it. Sending the project or goal the task already has is a no-op: no error (no `409`), no history event, and the rest of the request is applied.

The project is applied first, and the goal is judged against the resulting project:

- **Project changed, no `goalId`:** the goal resets as it does on project assignment. The task takes its parent's goal when that goal is in the new project, otherwise it has none, and its subtasks' goals are cleared. `projectId: null` clears the project, the task's goal and its subtasks' goals.
- **`goalId` set:** the goal must be open and in the resulting project. A parent's subtasks in that project move to the goal with it.
- **`goalId: null`:** clears the task's goal and its subtasks' goals in that goal.
- A project change writes one history event: "Assigned to project '<name>'.", "Project changed from '<a>' to '<b>'." or "Removed from project '<name>'."

Refusals, checked in this order. Any refusal saves nothing: no fields, no project, no goal, no planning and no history event (on create, no task).

| Case | Response |
|---|---|
| Unknown `projectId` | `422` `{ "code": "TASK_PROJECT_NOT_FOUND", "message": "The selected project was not found.", "details": ... }` |
| Unknown `goalId` | `404` `{ "message": "Goal not found." }` |
| `goalId` for a subtask (on create, `parentTaskItemId` is set). In `PATCH` this includes the goal the subtask already inherits, and `goalId: null` while the subtask has a goal. | `400` `{ "message": "A subtask's goal follows its parent and cannot be set directly." }` |
| The goal belongs to another project, or the resulting project is none (`projectId: null` with a `goalId`, or a create with a `goalId` and no `projectId`) | `400` `{ "message": "The task must be in the goal's project." }` |
| The goal is Done or Dropped | `400` `{ "message": "Tasks cannot be added to a Done or Dropped goal." }` |
| The resulting status and goal break the goal rule | `422` `TASK_GOAL_NOT_NOW` (see below) |

In `PATCH`, "subtask" is judged on the resulting parent, so a request that detaches the task (`parentTaskItemId: null`) and sets `goalId` is accepted, and one that puts the task under a parent and sets `goalId` is refused. A `goalId: null` on a subtask that has no goal is a no-op.

#### Goal rule (`TASK_GOAL_NOT_NOW`)

A project has at most one Now goal. While it has one, a task in one of its Next or Parked goals cannot be started or completed. The request returns `422` and nothing is saved:

```json
{
  "code": "TASK_GOAL_NOT_NOW",
  "message": "This task's goal is not the current goal ...",
  "details": { "taskItemId": 12, "goalId": 3, "nowGoalId": 1, "nowGoalTitle": "Ship v1" }
}
```

It applies when:

- **Create:** a task created as `InProgress` or `Completed` with such a goal, either sent as `goalId` or taken from its parent. `details.taskItemId` is `null`.
- **`PUT` and `PATCH`:** the status changes to `InProgress` or `Completed`, or the goal changes while the resulting status is `InProgress`. The goal can change through a new parent, or in `PATCH` through `goalId` or a `projectId` change (for example an `InProgress` subtask moved into its parent's project, where it takes the parent's goal). In `PATCH` the rule is judged on the resulting status and goal, so starting a task and moving it into the Now goal in one request is accepted. A `PATCH` that moves a parent into such a goal is also refused when a subtask that would move with it is `InProgress`. Re-sending the stored status is accepted.
- **Project assignment** (`POST api/v1/Projects/{id}/tasks`): an `InProgress` subtask would be moved into its parent's project and join the parent's goal.
- **Goal assignment** (`POST api/v1/Goals/{id}/tasks`): an `InProgress` task, or a subtask that would move with it, would join such a goal.

Unblocking is not refused: `status: "Todo"` on a Blocked task that would restore `InProgress` against the rule succeeds and leaves the task `Todo`. Parent auto-complete that would break the rule is skipped, and the child's own change is still saved. Tasks with no goal, tasks in the Now goal, and projects with no Now goal are unaffected.

#### Create task with optional journal assignment

`POST /api/v1/TaskItems` accepts optional `journalDate`:

```json
{
  "title": "Prepare demo",
  "status": "todo",
  "journalDate": "2026-05-20"
}
```

Behavior:

- If `journalDate` is in the past, returns `422` with `TASK_CREATION_PAST_DAY_NOT_ALLOWED` (the same code is returned by `PUT`/`PATCH` when planning on a past day). "Today" comes from `timezoneOffsetMinutes`, falling back to the UTC date when omitted.
- If `journalDate` is today/future, the task is automatically assigned to that journal day.
- If `parentTaskItemId` refers to a parent whose stored status is Completed and the new task is not itself Completed, returns `422` with `TASK_PARENT_COMPLETED_NOT_ALLOWED`; nothing is created.
- A subtask takes its parent's goal. Creating it as `InProgress` or `Completed` against the goal rule returns `422` with `TASK_GOAL_NOT_NOW`; nothing is created.
- Optional `projectId` and `goalId` put the task in a project and a goal in the same save; see "Project and goal in a task request" for the rules and refusals.

#### Task history endpoint

`GET /api/v1/TaskItems/{id}/history` returns timeline entries (`TaskItemEventResponseDto[]`) in chronological order.

#### Hierarchy validation rules (422)

Task parent/child updates return machine-readable error payloads (`code`, `message`, `details?`) for:

- `TASK_PARENT_NOT_FOUND`
- `TASK_PARENT_SELF_NOT_ALLOWED`
- `TASK_PARENT_DEPTH_NOT_ALLOWED` (one subtask level only)
- `TASK_PARENT_COMPLETE_BLOCKED_BY_CHILDREN`
- `TASK_PARENT_STATUS_DERIVED` (`PUT` and `PATCH`: a parent with at least one open, non-Completed subtask cannot have its status changed directly, including block/unblock. Re-sending the stored status while changing other fields is accepted, as are `blockedReason`-only edits. When the new status is Completed, `TASK_PARENT_COMPLETE_BLOCKED_BY_CHILDREN` takes precedence. Auto-complete of a parent when its last subtask is completed is unaffected.)
- `TASK_PARENT_COMPLETED_NOT_ALLOWED` (`POST`, `PUT` and `PATCH`: a non-Completed task cannot be created under, or moved to, a parent whose stored status is Completed. It also applies when a Completed task is reopened while its resulting direct parent is Completed, even if the parent is unchanged; this wins over `TASK_REOPEN_PAST_DAY_NOT_ALLOWED`. A Completed child that stays Completed is accepted, as is reopening in the same request that detaches it or moves it under a non-Completed parent. An open child that already sits under a Completed parent and re-sends that parent with a status that stays open is accepted. Message: "A completed task can't have open subtasks. Reopen the parent first, or keep this subtask completed.")
- `TASK_PARENT_DELETE_BLOCKED_BY_CHILDREN`
- `TASK_REOPEN_PAST_DAY_NOT_ALLOWED`
- `TASK_PLAN_COMPLETED_NOT_ALLOWED`
- `TASK_PLAN_HAS_OPEN_SUBTASKS` (`PUT`, `PATCH` and Add a Todo: a task with at least one open, non-Completed subtask cannot be planned onto a different day; plan its subtasks instead)

#### Reopen past-day guard and `timezoneOffsetMinutes`

`PUT` and `PATCH /api/v1/TaskItems/{id}` accept optional `timezoneOffsetMinutes` (minutes to add to UTC to get the user's local time; negative west of UTC, e.g. `-300` for US Central CDT). When a completed task is reopened, the offset is used to compute the user's local today for the past-day guard.

The rule: a Completed task cannot be reopened once its **completion day** is before the user's today. The completion day is:

- the user's local day of the stored `completedAt` when it is set (so a task completed today can be reopened even if it is linked to a past journal day, and a task completed yesterday cannot, even if it is linked to today); otherwise
- the journal day the task is linked to (legacy rows with no `completedAt`).

A task with neither a `completedAt` nor a journal day is exempt and can always be reopened.

A rejected reopen returns `422` with the unchanged code and message, and the task stays completed:

```json
{
  "code": "TASK_REOPEN_PAST_DAY_NOT_ALLOWED",
  "message": "Completed tasks assigned to past days cannot be reopened.",
  "details": { "assignedDate": "2026-05-01" }
}
```

`details.assignedDate` holds the completion day (or the linked day when `completedAt` is null). If `timezoneOffsetMinutes` is omitted, the guard uses the UTC date. The same offset-derived "today" is used for the `journalDate` past-day check on update.

#### Planning a completed task

A task with a stored `completedAt` is shown on its completion day whatever its journal link, so `PUT`/`PATCH` with a `journalDate` that differs from its current link returns `422` `TASK_PLAN_COMPLETED_NOT_ALLOWED` and changes nothing:

```json
{
  "code": "TASK_PLAN_COMPLETED_NOT_ALLOWED",
  "message": "Completed tasks cannot be planned onto a different day.",
  "details": { "assignedDate": "2026-05-20", "completedAt": "2026-05-20T15:04:05Z", "journalDate": "2026-05-22" }
}
```

A `journalDate` equal to the current link, or a null/omitted one, is accepted. Completed tasks without a `completedAt` (legacy rows) can still be planned.

**A parent with open subtasks cannot be planned.** `PUT`/`PATCH` with a `journalDate` that differs from the current link of a task that has at least one open (not Completed) subtask returns `422` `TASK_PLAN_HAS_OPEN_SUBTASKS` and changes nothing; `details` holds `taskItemId` and `journalDate`. It is checked after the Completed-task and past-day rules. Plan the subtasks instead.

**Completing and planning in one request is rejected.** `PUT`/`PATCH` with `status: "Completed"` together with a `journalDate` on a task that is not yet completed returns `422` `TASK_PLAN_COMPLETED_NOT_ALLOWED` and the whole update is rolled back: the status stays unchanged, `completedAt` stays null, no journal entry or link is created and no history event is written. The completion is stamped before the link is attempted, so the task already counts as completed when the link is refused; `details` is `{ "assignedDate": null, "completedAt": null, "journalDate": "<requested day>" }`. Completing first and planning in a separate request is also rejected once `completedAt` exists (see above). To plan a task, plan it while it is still open. A single request that reopens a task and also changes its `journalDate` is rejected with this code: reopen first, plan second. When both the reopen rule and this rule would reject a request, the reopen error is returned.

### List All Tasks

Retrieves all task items with status information.

**Endpoint:** `GET /api/v1/TaskItems`

**Response:** `200 OK`

```json
[
  {
    "id": 1,
    "title": "Complete project documentation",
    "description": "Write comprehensive API documentation",
    "statusName": "To Do"
  },
  {
    "id": 2,
    "title": "Deploy to Azure",
    "description": "Set up production environment",
    "statusName": "Done"
  }
]
```

**Example:**
```bash
curl http://localhost:8080/api/v1/TaskItems
```

---

### Get Task by ID

Retrieves a specific task item with status information.

**Endpoint:** `GET /api/v1/TaskItems/{id}`

**Parameters:**
- `id` (path, integer, required) - Task item ID

**Response:** `200 OK`

```json
{
  "id": 1,
  "title": "Complete project documentation",
  "description": "Write comprehensive API documentation",
  "statusName": "To Do"
}
```

**Error Response:** `404 Not Found`

```json
{
  "type": "https://tools.ietf.org/html/rfc7231#section-6.5.4",
  "title": "Not Found",
  "status": 404
}
```

**Example:**
```bash
curl http://localhost:8080/api/v1/TaskItems/1
```

---

### Create Task

Creates a new task item with status assignment.

**Endpoint:** `POST /api/v1/TaskItems`

**Request Body:**

```json
{
  "title": "Complete project documentation",
  "description": "Write comprehensive API documentation",
  "statusId": 1
}
```

**Fields:**
- `title` (string, required, max 100 chars) - Task title
- `description` (string, optional) - Task description
- `statusId` (integer, optional, defaults to 1) - Status ID to assign
- `projectId` (integer, optional) - Project to put the task in. An unknown id returns `422` `TASK_PROJECT_NOT_FOUND` and nothing is created
- `goalId` (integer, optional) - Open goal in that project. Needs `projectId`, and is refused for a subtask; see "Project and goal in a task request"

**Response:** `201 Created`

```json
{
  "id": 3,
  "title": "Complete project documentation",
  "description": "Write comprehensive API documentation",
  "statusName": "To Do"
}
```

**Location Header:** `/api/v1/TaskItems/3`

**Validation Error:** `400 Bad Request`

```json
{
  "type": "https://tools.ietf.org/html/rfc7231#section-6.5.1",
  "title": "One or more validation errors occurred.",
  "status": 400,
  "errors": {
    "Title": ["Title is required"]
  }
}
```

**Example:**
```bash
curl -X POST http://localhost:8080/api/v1/TaskItems \
  -H "Content-Type: application/json" \
  -d '{
    "title": "New Task",
    "description": "Task description",
    "statusId": 1
  }'
```

---

### Update Task

Updates an existing task item, including status assignment and optional journal planning.

**Endpoint:** `PUT /api/v1/TaskItems/{id}`

**Parameters:**
- `id` (path, integer, required) - Task item ID to update

**Request Body:**

```json
{
  "title": "Updated task title",
  "description": "Updated description",
  "status": "InProgress",
  "journalDate": "2026-05-20"
}
```

**Fields:**
- `title` (string, required, max 100 chars) - Task title
- `description` (string, optional) - Task description
- `status` (string, optional) - Status name (`Draft`, `Todo`, `InProgress`, `Blocked`, `Completed`); omitted/`null` leaves it unchanged
- `journalDate` (string, ISO date, optional) - Journal day to plan the task on; see semantics below
- `timezoneOffsetMinutes` (integer, optional, -720..840) - Used to derive the user's today

**Response:** `200 OK`

```json
{
  "id": 1,
  "title": "Updated task title",
  "description": "Updated description",
  "status": "InProgress",
  "currentJournalDate": "2026-05-20"
}
```

**`journalDate` semantics (optional, also accepted by `PATCH`):**

- `null` or omitted leaves the planned day unchanged. There is no way to un-plan a task through an update.
- Only today or later is accepted. "Today" is derived from `timezoneOffsetMinutes` (same offset as the reopen guard); without an offset it falls back to the UTC date. A missing journal entry for the date is created.
- Sending the day the task is already planned on succeeds and applies the other changes, even when that day is in the past (this check runs before the past-day check).
- Planning a task already on another day moves it: the old link is removed, `moveCount` increases and a `ReassignedToJournalDay` event is recorded; `firstTaggedDate` is kept. The first assignment is not a move (`moveCount` stays 0).
- Planning is allowed for any status, and `status` may change in the same request.
- The field update and the planning are atomic: if planning fails nothing is saved.
- Planning a parent does not plan its subtasks, and planning never carries other tasks forward, even when the day is today. An API-only client carries unfinished tasks into today by starting the day with `POST /api/v1/JournalEntries/by-date/{date}` (see "Get or Start a Journal Day by Date"); this also works when planning has already created today's entry.
- The response is re-read from storage and shows the planned day in `currentJournalDate`.

**Error Responses:**

`404 Not Found` - Task doesn't exist
```json
{
  "type": "https://tools.ietf.org/html/rfc7231#section-6.5.4",
  "title": "Not Found",
  "status": 404
}
```

`400 Bad Request` - Validation failure (including `timezoneOffsetMinutes` outside -720..840)
```json
{
  "type": "https://tools.ietf.org/html/rfc7231#section-6.5.1",
  "title": "One or more validation errors occurred.",
  "status": 400,
  "errors": {
    "Title": ["Title cannot exceed 100 characters"]
  }
}
```

`422 Unprocessable Entity` - `journalDate` before the user's today; nothing is changed
```json
{
  "code": "TASK_CREATION_PAST_DAY_NOT_ALLOWED",
  "message": "You cannot plan a task on a past journal day.",
  "details": { "journalDate": "2026-05-01" }
}
```

`422 Unprocessable Entity` - `TASK_REOPEN_PAST_DAY_NOT_ALLOWED`: the task is Completed and its completion day (local day of `completedAt`, or the linked journal day when `completedAt` is null) is before the user's today; tasks with neither are exempt; the task stays completed
```json
{
  "code": "TASK_REOPEN_PAST_DAY_NOT_ALLOWED",
  "message": "Completed tasks assigned to past days cannot be reopened.",
  "details": { "assignedDate": "2026-05-01" }
}
```

`422 Unprocessable Entity` - `TASK_PLAN_COMPLETED_NOT_ALLOWED`: the task has a `completedAt` and `journalDate` differs from its current link; nothing is changed
```json
{
  "code": "TASK_PLAN_COMPLETED_NOT_ALLOWED",
  "message": "Completed tasks cannot be planned onto a different day.",
  "details": { "assignedDate": "2026-05-20", "completedAt": "2026-05-20T15:04:05Z", "journalDate": "2026-05-22" }
}
```

Other `422` business-rule codes: `TASK_PARENT_SELF_NOT_ALLOWED`, `TASK_PARENT_NOT_FOUND`, `TASK_PARENT_DEPTH_NOT_ALLOWED`, `TASK_PARENT_COMPLETE_BLOCKED_BY_CHILDREN`, `TASK_PARENT_STATUS_DERIVED` (`PUT`/`PATCH`), `TASK_PARENT_COMPLETED_NOT_ALLOWED` (create, parent change, or reopening a Completed child whose resulting direct parent is Completed), `TASK_PLAN_HAS_OPEN_SUBTASKS` (planning a task with open subtasks onto a different day), `TASK_BLOCK_DRAFT_NOT_ALLOWED`, `TASK_BLOCK_COMPLETED_NOT_ALLOWED`, `TASK_BLOCKED_REASON_REQUIRES_BLOCKED_STATUS`, `TASK_START_NOT_ALLOWED`, `TASK_GOAL_NOT_NOW` (see Goal rule; an unblock that would restore `InProgress` against it lands on `Todo` instead).

`409 Conflict` - another request planned the task on that day at the same time; nothing is changed
```json
{
  "code": "TASK_JOURNAL_ASSIGNMENT_CONFLICT",
  "message": "The task was planned on this day by another request."
}
```

**Example:**
```bash
curl -X PUT http://localhost:8080/api/v1/TaskItems/1 \
  -H "Content-Type: application/json" \
  -d '{
    "title": "Updated Title",
    "description": "Updated description",
    "status": "InProgress",
    "journalDate": "2026-05-20"
  }'
```

---

### Partially Update Task

Updates only the fields present in the request body (JSON Merge Patch semantics).

**Endpoint:** `PATCH /api/v1/TaskItems/{id}`

**Request Body:** any subset of `title`, `description`, `status`, `priority`, `dueDate`, `parentTaskItemId`, `autoCompleteParentWhenChildrenDone`, `timezoneOffsetMinutes`, `journalDate`, `projectId`, `goalId`.

- An omitted field is left unchanged and writes no history event.
- An explicit `null` clears `description`, `dueDate`, `parentTaskItemId`, `projectId` or `goalId`.
- `projectId` and `goalId` are saved together with the other fields, or not at all. Re-sending the stored value is a no-op. A project change without a `goalId` resets the goal. The rules and the `400`, `404` and `422` refusals are in "Project and goal in a task request". Parent auto-complete after a status change is still a separate save.
- `journalDate` plans the task on a journal day exactly as on `PUT` (see Update Task); an explicit `null` or omitting it leaves the planned day unchanged.
- `status` or `priority` set to `null` or omitted means unchanged.
- An empty `title` returns `400 Bad Request`; an unknown id returns `404 Not Found`.
- Completion is set only through `status` (`Completed`); `isComplete` and `completedAt` are not part of the request contract and are ignored if sent.
- Returns the same `422` responses as `PUT`: `TASK_REOPEN_PAST_DAY_NOT_ALLOWED` and `TASK_PLAN_COMPLETED_NOT_ALLOWED` (see Update Task), `TASK_PARENT_COMPLETED_NOT_ALLOWED` (also when reopening a Completed child whose direct parent is Completed), `TASK_PLAN_HAS_OPEN_SUBTASKS`, `TASK_GOAL_NOT_NOW` (see Goal rule; an unblock that would restore `InProgress` against it lands on `Todo` instead), plus the parent, block, start and past-day planning codes.

**Example:**
```bash
curl -X PATCH http://localhost:8080/api/v1/TaskItems/1 \
  -H "Content-Type: application/json" \
  -d '{"title": "Renamed"}'
```

---

### Delete Task

Deletes a task item.

**Endpoint:** `DELETE /api/v1/TaskItems/{id}`

**Parameters:**
- `id` (path, integer, required) - Task item ID to delete

**Response:** `204 No Content`

**Error Response:** `404 Not Found`

```json
{
  "type": "https://tools.ietf.org/html/rfc7231#section-6.5.4",
  "title": "Not Found",
  "status": 404
}
```

**Example:**
```bash
curl -X DELETE http://localhost:8080/api/v1/TaskItems/1
```

---

## Journal API

### Which day is a task a todo on?

A task is a todo row on **exactly one** journal day (`TaskFlow.Api/Helpers/JournalDayRule.cs`):

- A `Completed` task that has a `completedAt` is a todo on the **local day it was completed**, whatever day it is linked to.
- Every other task (open, or legacy `Completed` with a null `completedAt`) is a todo on the day it is linked to.
- Subtasks follow the same per-task rule. A subtask is its own row on its own day, whether or not its parent is a row of that day.

The local day is the UTC `completedAt` shifted by `timezoneOffsetMinutes`. Viewing day `D` covers the UTC range `[D - offset, D + 1 day - offset)`. When the offset is omitted the server uses UTC (unlike carry-forward, which never falls back to UTC).

### List Todos of a Journal Day

**Endpoint:** `GET /api/v1/JournalEntries/{entryId}/todos?timezoneOffsetMinutes={minutes}`

**Parameters:**
- `entryId` (path, integer, required)
- `timezoneOffsetMinutes` (query, integer, optional, -720 to 840) - the viewer's UTC offset in minutes (`-300` is UTC-5). Omitted means UTC.

**Response:** `200 OK` - a flat array of `TaskItemResponseDto` rows, one per task attributed to the day (roots and subtasks alike), ordered by `id`.
- Rows are never nested: `children` is omitted, and no parent row is added for a subtask whose parent is not a todo on this day.
- Every subtask row carries `parentTaskItemId`, and `parentTitle` (the parent's title; omitted on root rows), even when the parent is off-day. A parent and its subtask can both be rows of the same day.
- `childTaskCount` is the task's total subtasks; `openChildCount` is how many are not `Completed` (`Blocked` counts as open). `openChildCount` is only present on this endpoint.
- `currentJournalDate` is the task's **own linked day** (null when it was never linked), not the viewed day; `daysTagged` is derived from it. A task linked Monday and completed Wednesday appears on Wednesday with `currentJournalDate` = Monday.

**Errors:** `400 Bad Request` when the offset is outside -720..840; `404 Not Found` when the entry does not exist.

### Journal Entries

`GET /api/v1/JournalEntries`, `GET /api/v1/JournalEntries/{id}` and `GET /api/v1/JournalEntries/by-date/{date}` accept the same optional `timezoneOffsetMinutes` query parameter (400 outside -720..840). `todoTaskItemIds` lists every task, subtasks included, that is a todo on the entry's day under the rule above, computed in one batched query. For the same day and offset it equals the ids of the rows returned by the todos endpoint. `POST` responses, and the `409` `existingEntry`, use the request's offset when it has one and UTC otherwise. `PUT /api/v1/JournalEntries/{id}` takes no offset, so its response attributes `todoTaskItemIds` to **UTC days** and can differ from `GET` near day boundaries (known limitation, tracked as #406).

### Get or Start a Journal Day by Date

Two routes address a journal day by its date (`{date}` is `yyyy-MM-dd`). The API decides whether the entry is created and whether tasks carry forward, so a client does not list entries or handle a create race.

#### Start a day

**Endpoint:** `POST /api/v1/JournalEntries/by-date/{date}` with body `{ "timezoneOffsetMinutes": -300 }`

**Parameters:**
- `date` (path, ISO date, required)
- `timezoneOffsetMinutes` (body, integer, required, -720 to 840) - the caller's UTC offset in minutes. It is the only source of the caller's today; there is no UTC fallback.

Returns the entry for the date, creating it when it is missing with the title `Journal MM-dd-yyyy`. A past or future date is created too.

**Response:** `201 Created` when this call created the entry (with a `Location` header for `GET /api/v1/JournalEntries/{id}`), `200 OK` when it already existed. Never `409`: when two calls start the same missing date at once, both succeed and exactly one gets `201`.

```json
{
  "entry": { "id": 12, "date": "2026-05-20", "title": "Journal 05-20-2026", "todoTaskItemIds": [4, 7] },
  "started": true,
  "movedCount": 2,
  "movedTaskItemIds": [4, 7]
}
```

- `entry` - the journal entry, in the same shape as `GET /api/v1/JournalEntries/{id}` (abridged above). `todoTaskItemIds` is attributed with the request's offset. The entry's own `movedCount` and `movedTaskItemIds` are always `0` and `[]` here; read the top-level fields.
- `started` - `true` when this call created the entry.
- `movedCount`, `movedTaskItemIds` - the tasks this call carried forward into the day. `0` and `[]` when nothing moved.

**Carry-forward rule:** when `date` is the caller's today (worked out from `timezoneOffsetMinutes`), every call moves each task that is not `Completed` and is linked to an earlier day into today, whether the entry was created or already existed (for example because planning created it the day before). `Blocked` tasks move and keep their blocked fields; `Completed` tasks stay. Each moved task gets a `ReassignedToJournalDay` event and its `moveCount` increases. A repeat call moves nothing (`movedCount` is `0`). For any other date no task is moved or changed.

**Errors:** `400 Bad Request` when the body is missing or empty, or `timezoneOffsetMinutes` is missing, null or outside -720..840 (validation errors; a missing offset is not treated as `0`), or when `date` is not a valid date. Nothing is created.

#### Read a day

**Endpoint:** `GET /api/v1/JournalEntries/by-date/{date}?timezoneOffsetMinutes={minutes}`

**Parameters:**
- `date` (path, ISO date, required)
- `timezoneOffsetMinutes` (query, integer, optional, -720 to 840) - used only to attribute `todoTaskItemIds`. Omitted means UTC.

Read only: it never creates an entry and never moves a task.

**Responses:**
- `200 OK` - the entry, in the same shape as `GET /api/v1/JournalEntries/{id}` (not wrapped, and no `started`; its `movedCount` and `movedTaskItemIds` are always `0` and `[]`).
- `400 Bad Request` - `date` is not a valid date, or the offset is outside -720..840.
- `404 Not Found` - no entry exists for the date.

`POST /api/v1/JournalEntries` and `POST /api/v1/JournalEntries/{id}/carry-forward` are unchanged; `POST /api/v1/JournalEntries` still returns `409` for a date that already has an entry.

### Add a Todo

**Endpoint:** `POST /api/v1/JournalEntries/{entryId}/todos` with body `{ "taskItemId": 1, "timezoneOffsetMinutes": -300 }`

**Responses:** `204` on success; `404` entry or task missing; `409` already linked; `422` with `{ code, message }`:
- `TASK_ASSIGNMENT_PAST_DAY_NOT_ALLOWED` - the entry is before the user's today.
- `TASK_PLAN_COMPLETED_NOT_ALLOWED` - the task is already completed (has a `completedAt`); body is `{ code, message, details: { assignedDate, completedAt, journalDate } }`, the same shape as on `PUT`/`PATCH /api/v1/TaskItems`. Nothing is linked. `POST /api/v1/TaskItems` returns the same 422 when `status` is `Completed` and `journalDate` is set, and the task is not created.
- `TASK_PLAN_HAS_OPEN_SUBTASKS` - the task has at least one subtask that is not `Completed` (`Blocked` counts as open); plan its subtasks instead. Body is `{ code, message, details: { taskItemId, journalDate } }`; `journalDate` is `null` on this endpoint (the request names the entry, not a date). Nothing is linked. Checked after the other rules, so an already-linked parent still gets `409`. `PUT`/`PATCH /api/v1/TaskItems/{id}` with a `journalDate` different from the task's current link return the same 422 with `journalDate` set (after the completed-task and past-day rules; re-sending the current link is not rejected, and nothing is saved). Adding a subtask to an already-planned parent is allowed, and existing links are not migrated.

Removing a todo (`DELETE /api/v1/JournalEntries/{entryId}/todos/{taskItemId}`) unlinks only that task; its subtasks keep their own links.

### Append to a Summary

**Endpoint:** `POST /api/v1/JournalEntries/{id}/summary/append` with body `{ "text": "Shipped the release notes." }`

Adds text to the end of an entry's summary in one atomic step, so two appends sent at the same time both survive. `PUT /api/v1/JournalEntries/{id}` is unchanged and still replaces the whole summary.

- `text` is trimmed.
- When the summary is null or blank, the text becomes the summary. Otherwise the new summary is the existing one with trailing whitespace removed, a blank line (`\n\n`), then the text.

**Responses:**
- `200 OK` - the updated entry, in the same shape as the `PUT` response.
- `400 Bad Request` - `text` is missing, blank or whitespace-only (validation errors). Nothing is saved.
- `400 Bad Request` - the combined summary would be longer than 10000 characters. Nothing is saved. The body is `{ "message": "The summary would be 10050 characters, over the 10000 limit: the existing summary is 9900 and the new text 148 (plus a blank line between)." }`.
- `404 Not Found` - the entry does not exist.

---

## Goals API

Only the `position` field is described here; the OpenAPI document has the full Goals contract.

### Goal position on create and update

`POST /api/v1/Goals` and `PUT /api/v1/Goals/{id}` accept an optional `position` (integer, 1-based): the goal's place among its project's Next goals. The goal is saved and placed in one transaction, and the project's Next goals are renumbered without gaps.

```json
{ "projectId": 4, "title": "Ship v2", "status": "next", "position": 1 }
```

- `position` is a request field only. `GoalResponseDto.displayOrder` stays 0-based.
- Omitted: as before. A new goal goes to the end, an updated goal keeps its place, and a goal that becomes Next goes to the end.
- The allowed range is 1 to N+1, where N is the number of the project's other Next goals (the goal being saved is not counted, so N+1 moves a Next goal to the last place). Outside it: `400` `{ "message": "position 7 is out of range: use 1 to 3." }`, and nothing is written.
- When the resulting status is not Next: `400` `{ "message": "position only applies to a Next goal, and this one would be parked." }` (the status is in lowercase), and nothing is written.
- `PUT /api/v1/Goals/order` is unchanged.

---

## Status API

### List All Statuses

Retrieves all status items.

**Endpoint:** `GET /api/v1/Status`

**Response:** `200 OK`

```json
[
  {
    "id": 1,
    "name": "To Do",
    "description": "Task has not been started"
  },
  {
    "id": 2,
    "name": "In Progress",
    "description": "Task is currently being worked on"
  },
  {
    "id": 3,
    "name": "Done",
    "description": "Task has been completed"
  }
]
```

**Example:**
```bash
curl http://localhost:8080/api/v1/Status
```

---

### Get Status by ID

Retrieves a specific status item.

**Endpoint:** `GET /api/v1/Status/{id}`

**Parameters:**
- `id` (path, integer, required) - Status item ID

**Response:** `200 OK`

```json
{
  "id": 1,
  "name": "To Do",
  "description": "Task has not been started"
}
```

**Error Response:** `404 Not Found`

```json
{
  "type": "https://tools.ietf.org/html/rfc7231#section-6.5.4",
  "title": "Not Found",
  "status": 404
}
```

**Example:**
```bash
curl http://localhost:8080/api/v1/Status/1
```

---

### Create Status

Creates a new status item.

**Endpoint:** `POST /api/v1/Status`

**Request Body:**

```json
{
  "name": "In Review",
  "description": "Task is under review"
}
```

**Fields:**
- `name` (string, required, max 50 chars) - Status name (must be unique)
- `description` (string, optional, max 200 chars) - Status description

**Response:** `201 Created`

```json
{
  "id": 4,
  "name": "In Review",
  "description": "Task is under review"
}
```

**Location Header:** `/api/v1/Status/4`

**Validation Error:** `400 Bad Request`

```json
{
  "type": "https://tools.ietf.org/html/rfc7231#section-6.5.1",
  "title": "One or more validation errors occurred.",
  "status": 400,
  "errors": {
    "Name": ["Status name is required"],
    "Description": ["Status description cannot exceed 200 characters"]
  }
}
```

**Example:**
```bash
curl -X POST http://localhost:8080/api/v1/Status \
  -H "Content-Type: application/json" \
  -d '{
    "name": "In Review",
    "description": "Task is under review"
  }'
```

---

### Update Status

Updates an existing status item.

**Endpoint:** `PUT /api/v1/Status/{id}`

**Parameters:**
- `id` (path, integer, required) - Status item ID to update

**Request Body:**

```json
{
  "name": "Under Review",
  "description": "Task is being reviewed by the team"
}
```

**Fields:**
- `name` (string, required, max 50 chars) - Status name (must be unique)
- `description` (string, optional, max 200 chars) - Status description

**Response:** `200 OK`

Example response:
```json
{
  "id": 42,
  "name": "Under Review",
  "description": "Task is being reviewed by the team"
}
**Error Responses:**

`404 Not Found` - Status doesn't exist
```json
{
  "type": "https://tools.ietf.org/html/rfc7231#section-6.5.4",
  "title": "Not Found",
  "status": 404
}
```

`400 Bad Request` - Validation failure
```json
{
  "type": "https://tools.ietf.org/html/rfc7231#section-6.5.1",
  "title": "One or more validation errors occurred.",
  "status": 400,
  "errors": {
    "Name": [
      "Status name cannot exceed 50 characters",
      "A status with the same name already exists."
    ]
  }
}
```

**Example:**
```bash
curl -X PUT http://localhost:8080/api/v1/Status/4 \
  -H "Content-Type: application/json" \
  -d '{
    "name": "Under Review",
    "description": "Task is being reviewed by the team"
  }'
```

---

### Delete Status

Deletes a status item.

**Endpoint:** `DELETE /api/v1/Status/{id}`

**Parameters:**
- `id` (path, integer, required) - Status item ID to delete

**Response:** `204 No Content`

**Error Response:** `404 Not Found`

```json
{
  "type": "https://tools.ietf.org/html/rfc7231#section-6.5.4",
  "title": "Not Found",
  "status": 404
}
```

**Example:**
```bash
curl -X DELETE http://localhost:8080/api/v1/Status/4
```

---

## Health Check Endpoints

### Overall Health

Returns comprehensive health status including all registered checks.

**Endpoint:** `GET /health`

**Response:** `200 OK` (Healthy) or `503 Service Unavailable` (Unhealthy)

```json
{
  "status": "Healthy",
  "totalDuration": 25.4551,
  "results": [
    {
      "name": "database",
      "status": "Healthy",
      "description": "",
      "duration": 20.355,
      "exception": null,
      "data": null
    },
    {
      "name": "self",
      "status": "Healthy",
      "description": "Application is running",
      "duration": 1.0933,
      "exception": null,
      "data": null
    }
  ]
}
```

**Use case:** General health monitoring, load balancer health checks

**Example:**
```bash
curl http://localhost:8080/health
```

---

### Readiness Probe

Indicates if the application is ready to receive traffic.

**Endpoint:** `GET /health/ready`

**Response:** `200 OK` (Ready) or `503 Service Unavailable` (Not Ready)

```json
{
  "status": "Healthy",
  "totalDuration": 43.2066,
  "results": [
    {
      "name": "database",
      "status": "Healthy",
      "description": "",
      "duration": 40.8122,
      "exception": null,
      "data": null
    }
  ]
}
```

**Use case:** Kubernetes readiness probes, load balancer registration

**Example:**
```bash
curl http://localhost:8080/health/ready
```

---

### Liveness Probe

Indicates if the application is alive and responsive.

**Endpoint:** `GET /health/live`

**Response:** `200 OK` (Alive) or `503 Service Unavailable` (Dead)

```json
{
  "status": "Healthy",
  "totalDuration": 0.1649,
  "results": [
    {
      "name": "self",
      "status": "Healthy",
      "description": "Application is running",
      "duration": 0.0911,
      "exception": null,
      "data": null
    }
  ]
}
```

**Use case:** Kubernetes liveness probes, restart decisions

**Example:**
```bash
curl http://localhost:8080/health/live
```

---

## Response Status Codes

| Status Code | Meaning | When Used |
|------------|---------|-----------|
| `200 OK` | Success | GET requests successful |
| `201 Created` | Resource created | POST successful |
| `204 No Content` | Success with no body | PUT, DELETE successful |
| `400 Bad Request` | Validation error | Invalid input data |
| `404 Not Found` | Resource not found | Requested item doesn't exist |
| `422 Unprocessable Entity` | Business rule violated | Task update/create rejected with a `{ code, message, details }` body (for example `TASK_REOPEN_PAST_DAY_NOT_ALLOWED`, `TASK_PLAN_COMPLETED_NOT_ALLOWED`, `TASK_PLAN_HAS_OPEN_SUBTASKS`) |
| `500 Internal Server Error` | Server error | Unexpected server-side error |
| `503 Service Unavailable` | Service unhealthy | Health check failure |

## Error Response Format

All error responses follow RFC 7807 Problem Details format:

```json
{
  "type": "https://tools.ietf.org/html/rfc7231#section-6.5.1",
  "title": "One or more validation errors occurred.",
  "status": 400,
  "errors": {
    "FieldName": ["Error message"]
  }
}
```

## Validation Rules

### Task Item

**Title:**
- Required
- Maximum 200 characters
- Cannot be empty or whitespace

**Description:**
- Optional
- Maximum 1000 characters when provided

**Status:**
- Optional on create and update; an omitted value keeps the stored status
- Completion is expressed only through `Completed`; there is no `isComplete` field

### Status

**Name:**
- Required
- Maximum 50 characters
- Must be unique across all statuses
- Cannot be empty or whitespace

**Description:**
- Optional
- Maximum 200 characters when provided

## Swagger/OpenAPI Documentation

In Development mode, interactive API documentation is available via Swagger UI.

**Access Swagger:**
- Local: Navigate to `https://localhost:{port}` or `http://localhost:8080`
- Features:
  - Interactive endpoint testing
  - Request/response examples
  - Schema definitions
  - Try it out functionality

**Note:** Swagger is disabled in Production mode for security and performance.

## Postman Collection

A pre-configured Postman collection is available for testing:

**Collection URL:** https://studyplan-9664.postman.co/workspace/StudyPlan~b854a959-3425-41a8-9125-d9e7335da054/collection/102031-e46c6909-f827-46a6-affb-06cae2c01a09

**Setup:**
1. Import collection in Postman: **File → Import** → paste URL
2. Create environment with variable:
   - Name: `baseUrl`
   - Value: `http://localhost:8080` (or your deployment URL)
3. Run requests from the collection

## Rate Limiting

Currently, no rate limiting is implemented. All clients can make unlimited requests.

## CORS

CORS is configured to allow all origins in Development mode. For production deployments, configure specific allowed origins in `Program.cs`.

## Pagination

The current API does not implement pagination. All GET requests return all matching records.

**Future enhancement:** Consider adding pagination for large datasets:
```
GET /api/TaskItems?page=1&pageSize=20
```

## Filtering and Sorting

Currently not implemented. All tasks are returned in database order.

**Future enhancements:**
```
GET /api/TaskItems?status=Completed
GET /api/TaskItems?sortBy=createdAt&order=desc
```

## Examples

### Complete CRUD Workflow (Legacy)

```bash
# 1. Create a task
TASK_ID=$(curl -s -X POST http://localhost:8080/api/TaskItems \
  -H "Content-Type: application/json" \
  -d '{"title":"New Task","description":"Description"}' \
  | jq -r '.id')

echo "Created task with ID: $TASK_ID"

# 2. Get the task
curl http://localhost:8080/api/TaskItems/$TASK_ID

# 3. Update the task
curl -X PUT http://localhost:8080/api/TaskItems/$TASK_ID \
  -H "Content-Type: application/json" \
  -d '{"title":"Updated Task","description":"Updated description"}'

# 4. Get all tasks
curl http://localhost:8080/api/TaskItems

# 5. Delete the task
curl -X DELETE http://localhost:8080/api/TaskItems/$TASK_ID

# 6. Verify deletion (should return 404)
curl -I http://localhost:8080/api/TaskItems/$TASK_ID
```

### Complete CRUD Workflow (v1 - Recommended)

```bash
# 1. Create a task with status
TASK_ID=$(curl -s -X POST http://localhost:8080/api/v1/TaskItems \
  -H "Content-Type: application/json" \
  -d '{"title":"New Task","description":"Description","statusId":1}' \
  | jq -r '.id')

echo "Created task with ID: $TASK_ID"

# 2. Get the task (includes statusName)
curl http://localhost:8080/api/v1/TaskItems/$TASK_ID

# 3. Update the task with new status
curl -X PUT http://localhost:8080/api/v1/TaskItems/$TASK_ID \
  -H "Content-Type: application/json" \
  -d '{"title":"Updated Task","description":"Updated description","statusId":2}'

# 4. Get all tasks
curl http://localhost:8080/api/v1/TaskItems

# 5. Delete the task
curl -X DELETE http://localhost:8080/api/v1/TaskItems/$TASK_ID

# 6. Verify deletion (should return 404)
curl -I http://localhost:8080/api/v1/TaskItems/$TASK_ID
```

### Status Management Workflow

```bash
# 1. Create a status
STATUS_ID=$(curl -s -X POST http://localhost:8080/api/v1/Status \
  -H "Content-Type: application/json" \
  -d '{"name":"In Review","description":"Task is under review"}' \
  | jq -r '.id')

echo "Created status with ID: $STATUS_ID"

# 2. Get the status
curl http://localhost:8080/api/v1/Status/$STATUS_ID

# 3. Update the status
curl -X PUT http://localhost:8080/api/v1/Status/$STATUS_ID \
  -H "Content-Type: application/json" \
  -d '{"name":"Under Review","description":"Task is being reviewed by the team"}'

# 4. Get all statuses
curl http://localhost:8080/api/v1/Status

# 5. Delete the status
curl -X DELETE http://localhost:8080/api/v1/Status/$STATUS_ID

# 6. Verify deletion (should return 404)
curl -I http://localhost:8080/api/v1/Status/$STATUS_ID
```

### Health Check Workflow

```bash
# Check overall health
curl http://localhost:8080/health | jq '.status'

# Check readiness (database connectivity)
curl http://localhost:8080/health/ready | jq '.status'

# Check liveness (application responsiveness)
curl http://localhost:8080/health/live | jq '.status'

# Get health check details
curl http://localhost:8080/health | jq '.results'
```

## Additional Resources

- [Getting Started Guide](GETTING_STARTED.md) - Setup and local testing
- [Architecture Documentation](ARCHITECTURE.md) - API design and patterns
- [Deployment Guide](DEPLOYMENT.md) - Deploying to different environments

---

[← Back to README](../README.md) | [Getting Started](GETTING_STARTED.md) | [Deployment →](DEPLOYMENT.md)
