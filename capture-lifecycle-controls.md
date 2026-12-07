---
updated: 2026-12-01
---

# Capture lifecycle controls ADR

The operator-control rework of the capture-to-map workflow. One ADR, two repos: the phone app UI lives in placeframe-capture-tool, the server and SDK changes live in placeframe. It consumes placeframe's reconstruction job lifecycle ADR (`job-lifecycle` branch) as a given. Pause, resume, deletion-as-cancellation, and the refusal channel all exist on the server and get no further lifecycle work here.

## Status and session protocol

1. **Framing and interview (complete, 2026-12-01).** Orientation over both repos, then operator rulings taken in one session: placement, the repo split, the pin strategy, the verb table, naming, modals, the status row, the server fixes, and the localization messaging. Every question opened during framing was closed in that session. None survived the bar, so the ADR is locked.
2. **Planning session.** Not yet run. A plan per the agent-style-guides `processes/plan.md` turns this into execution phases.

## Problem

The app starts a reconstruction the moment an upload finishes. `UIElements.Upload` calls `CreateReconstruction` directly after `CreateCaptureSessionAsync`, so the operator has no say in when the GPU goes to batch work. There is no way to stop an upload, no pause, no resume, and no cancellation of any kind. The one lifecycle verb, Retry, calls a route the job-lifecycle branch removes.

The server side has matching rot. `DELETE /capture_sessions/{id}` deletes the database row and nothing else, so the capture tar stays in S3 as an orphan. Worse, the generated datamodels declare `CaptureSession.reconstructions` with default relationship settings, so on delete SQLAlchemy nulls `capture_session_id` on the child rows before the row goes. The `ON DELETE RESTRICT` constraint never fires, the column is nullable, and deleting a capture that has reconstructions silently orphans the reconstruction rows along with their artifacts instead of refusing. The route has no test coverage.

The GPU contention story is invisible to the operator. Under contention the gpu-orchestrator hands the slot to whichever workload has demand, and while the localizer container is being swapped in the api answers `/localize` with 503 and a Retry-After header. That signal dies in a debug log inside the SDK's localize loop. The only visible symptom is the Metrics button turning red, which tells the operator nothing about whether the failure is a wait or a broken map.

## Settled design

### 1. Explicit reconstruction start

**Decision: uploading creates the capture session and stops there. A reconstruction is created only when the operator presses Reconstruct.**

An uploaded-but-unreconstructed capture exerts no batch demand, so under the contended policy the localizer stays the warm front door and the GPU goes to the reconstructor only when a map is asked for. The explicit step also makes the row's verbs honest: Reconstruct and Delete Capture both mean something only while no reconstruction exists.

### 2. The row state machine

**Decision: each capture row renders a status row above a buttons row, and the verb set follows the state.**

| Row state | Status row (draft text) | Buttons |
|---|---|---|
| Local only, never uploaded | Not uploaded | Upload |
| Upload queued | Upload queued [2/3] | Cancel Upload |
| Uploading | Fetching / Uploading 45% · 1.2 MB/s | Cancel Upload |
| Upload failed | Upload failed | Retry Upload |
| Uploaded, no reconstruction | Uploaded | Reconstruct, Delete Capture |
| Reconstruction queued | Reconstruction queued [1/2] | Pause, Cancel Reconstruction |
| Reconstruction working | stage plus progress, e.g. Extracting features [3/10] | Pause, Cancel Reconstruction |
| Reconstruction paused | Paused [3/10] | Resume, Cancel Reconstruction |
| Reconstruction failed | Failed (attempt 3/5) | Retry Reconstruction, Cancel Reconstruction |
| Succeeded, no map | Reconstruction complete | Create Map, Delete Reconstruction |
| Map created | Map created | Delete Map |

Transitions return to earlier states, never skip forward: Cancel Reconstruction and Delete Reconstruction return the row to the uploaded state, Delete Map returns it to the succeeded state, and Delete Capture returns it to the local-only state when a local or box copy exists and removes the row otherwise.

The status derivation also splits what today collapses into one Failed status with a decision tree behind its button: client upload failure and server reconstruction failure become distinct states with distinct verbs.

### 3. Verb naming

**Decision: a verb carries its target when the same verb appears for more than one target. Single-target verbs stay short.**

Suffixed: Cancel Upload, Cancel Reconstruction, Delete Capture, Delete Reconstruction, Delete Map, Retry Upload, Retry Reconstruction. Short: Upload, Reconstruct, Pause, Resume, Create Map.

### 4. Cancel is state-dependent

**Decision: the reconstruction-delete button reads Cancel Reconstruction while the job is queued, working, paused, or failed, and Delete Reconstruction once it has succeeded. Same endpoint, same modal.**

Cancel reads as stopping a job, delete reads as discarding a result. The failed state counts as recoverable rather than finished because the server's resume verb makes a failed job claimable again.

### 5. No cross-entity cascade deletes

**Decision: no delete route removes another entity's rows. A delete request that cannot be handled cleanly is a bug and raises.**

Two classes of cascade remain sanctioned: an entity's own blobs (a reconstruction's artifact prefix, a capture's tar) and subordinate rows with no independent existence (map camera positions, database level). The app drives everything else explicitly, one verb per state. No client-side sequencing hides inside a single verb.

### 6. Server fix bundle for capture deletion

**Decision: the capture delete route pre-checks for reconstructions and raises a documented 409, deletes the tar from S3, then deletes the row. `reconstructions.capture_session_id` becomes NOT NULL. The delete-reconstruction-with-map refusal changes from 404 to 409.**

The pre-check runs before the S3 deletion so a refused delete destroys nothing. The ordering inside the accepted path matches the reconstruction delete: blobs first, row second, so a synchronous failure leaves a recoverable state. NOT NULL is defense in depth. Even if a future code path reaches the ORM dissociation, the constraint turns silent orphaning into a loud failure. The schema ships without a migration per the job-lifecycle ADR's standing ruling, so a dev database is rebuilt from the schema directory once. The 409 bodies are documented through `raises=` on the handlers and reach the generated clients through the canonical regen commits. The route gains test coverage, which it has none of today.

### 7. Upload cancellation is client-side only

**Decision: no server change. Cancel aborts the POST during the wire phase, aborts the AOA read during the draining phase, and dequeues while queued.**

The api parses the multipart body before the handler runs, so an aborted POST leaves no row and no object. The phone pre-buffers the whole body, so the server sees either a complete request or a dropped connection.

Two costs are accepted openly. Aborting mid-drain can cost a box-side pipe teardown and reconnect, because the box drops undrained pipes after five seconds. And an abort that lands after the server committed but before the response was read leaves an uploaded-not-reconstructed row that shows up on the next refresh with Reconstruct and Delete Capture. The capture id is client-chosen, so that case is benign.

### 8. Confirm modals

**Decision: every destructive verb opens a modal with a title naming the action, a Yes button, and a No button. Nothing else.**

No conditional logic, no enumeration of what will be destroyed, no cascade choices. The modal is friction, not a second UI.

### 9. Status row

**Decision: one text row above the buttons carries state and progress across the whole lifecycle.**

Upload phase and speed, queue positions, reconstruction stage and progress, paused with surviving progress, failed with the attempt count, complete, map created. The exact strings are drafts to tune during implementation. The settled part is the separation: state and progress in the status row, verbs in the buttons.

### 10. Localization unavailability surfaces through the SDK

**Decision: the facade exposes the transport-level outcome of the localize loop, including the Retry-After value when the server sends one, so a consumer can tell temporary unavailability from other failures. The app does not sniff wire details.**

The loop and its error swallowing live inside `VisualPositioningSystem`. The wire contract is knowledge the facade already holds at the point where it is discarded into a debug log: 503 with Retry-After means the localizer container is being spun up under GPU contention, 503 without it means unknown. A wrapping handler in the app was rejected because it couples the app to request paths and loses the distinction between transport failures and filter rejections. Extending `FilterHealth` or adding an event on the facade are both acceptable shapes, and planning picks one. Either way the signal reaches the app as data, not as a log line.

### 11. The temporary-unavailability message

**Decision: a persistent line near the Maps and play controls carries the temporary state, wording on the order of "Localization unavailable, localizer starting (~60s)", driven by 503 with Retry-After.**

The message lingers past the first successful response by a short grace period, because a running localizer container is not yet a serving one while models load. 503 without Retry-After and genuine filter loss keep today's treatment, the red Metrics button. The starting message is not an error state and colors nothing red.

### 12. The localize loop keeps its cadence

**Decision: the 1 Hz loop does not back off during unavailability.**

Every localize attempt is a localization demand heartbeat at the router seam, and that heartbeat is what triggers and sustains the GPU swap. Backing off to the Retry-After value would still sit inside the 600 second idle window, but the simple loop was ruled and the wasted 503s are cheap.

### 13. Pins

**Decision: both placeframe dependencies move in three steps. Path references for local development, the placeframe git SHA for CI, and published package versions once placeframe cuts them.**

The python packages for zed-capture already point at the job-lifecycle SHA on this branch. The UPM packages are the ones that must move: the app compiles against `org.outernet.placeframe` 2.0.0-dev.1428, which predates pause, resume, and the Paused status. The SDK change in settled design 10 lands in that same package, so the pin move and the SDK change ride together.

### 14. Polling and state plumbing

**Decision: the reconstruction poll's completion set gains Paused, so the half-second poll stops on pause while the five-second idle refresh keeps the row current. `CaptureUploadStatus` gains a Paused value and keeps upload failure distinct from reconstruction failure. The failed action's leaf becomes the resume call.**

## Open questions

None. The ADR is locked.

## Closed questions (interview record)

- Placement: capture rows, not the Maps picker. The Maps button is a target picker for validation mode and reconstruction verbs do not belong in it.
- Repo split: both repos change. Server fixes and the SDK surface in placeframe, the UI in the capture tool.
- Failed-row verb: Retry, not Resume, which settled design 4 then generalized.
- Succeeded and map-created rows: Create Map with Delete Reconstruction, and Delete Map alone.
- Status readout: a single status row. An intermediate no-readout ruling did not survive contact with the actual states, since the buttons alone cannot show stage and progress.
- Naming scope: the shared-verb rule in settled design 3.
- Localize cadence during unavailability: keep 1 Hz.
- Upload cancel server-side involvement: none, verified against the api's parse-then-handle ordering.
- Delete cascades: forbidden across entities, with the two sanctioned classes in settled design 5.

## Deliberately deferred (not open)

- Pausing uploads. Ruled out for now.
- Surfacing the raw error string. The attempt count is enough for the status row.
- Measured warm-up on the server. The 503 plus Retry-After contract covers the null-address window only, an existing deferral in the gpu-orchestrator doc.
- Exact status-row strings. Tunable during implementation.

## Consequences

- placeframe changes land on the job-lifecycle branch: the capture-delete fix bundle with the schema change, the SDK unavailability surface, and the client regen under the canonical codegen commit messages. A dev database is rebuilt once when it picks up the schema change.
- placeframe-capture-tool changes land on placeframe-job-lifecycle: the row rework, the modals, the localization messaging, and the pin moves.
- The job-lifecycle ADR's companion-change note, which asked the capture tool to drop the Cancelled arms, handle Paused, and call resume where it called retry, is superseded by this ADR's full control surface.
- The reconstructor, the lease-server, and the localizer are untouched. Pause reaches a working worker through the refusal channel and deletion through the 404 its next write hits, both already shipped.
