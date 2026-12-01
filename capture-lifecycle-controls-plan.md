---
updated: 2026-12-01
---

# Capture lifecycle controls execution plan

Linear execution plan for `capture-lifecycle-controls.md` (the ADR, same repo root). The ADR is the design authority. This file is the sequencing authority and the progress record. Where this plan spells out a concrete choice the ADR leaves open, the choice is made here and is not to be re-deliberated during execution.

One ADR, two repos. Phases 1 through 3 execute in placeframe (`/workspace/placeframe`, branch `job-lifecycle`). Phases 4 through 8 execute in placeframe-capture-tool (`/workspace/placeframe-capture-tool`, branch `placeframe-job-lifecycle`). This plan and the ADR live in placeframe-capture-tool, so every phase session reads them from there no matter which repo it edits. The ADR consumes placeframe's reconstruction job lifecycle ADR (`/workspace/placeframe/reconstruction-job-lifecycle.md`) as a given and its phases are already done.

Concrete choices this plan fixes where the ADR leaves the shape open:

- The SDK surface (ADR settled design 10, which allows extending `FilterHealth` or adding an event): `FilterHealth` gains two fields, `LocalizerUnavailable` and `RetryAfterSeconds`. The app already polls `FilterHealth.Snapshot()` every frame in ValidationUI and in the metrics dialog, so the fields plug into existing consumption with no new subscription machinery.
- The S3 tar deletion uses the existing `Storage.delete_prefix` with the full object key as the prefix. Precedent: `import_reconstruction_tar`'s cleanup path in `workloads/api/src/routers/reconstructions.py`.
- The two refusal 409s are documented with a per-router `HTTPException` subclass carrying a class-level `status_code = HTTP_409_CONFLICT`, listed in the handler's `raises=`. This is the shape the lease-server's `LeaseRefusalException` already proved.
- The destructive-verb set that opens a confirm modal: Cancel Upload, Delete Capture, Cancel Reconstruction, Delete Reconstruction, Delete Map.
- The localization-unavailability grace period is 15 seconds, a named constant in the app. Tunable like the draft strings.
- `CaptureDataDialog` loses its duplicated status-labeled action button when the row gains its verb buttons. The verbs live in the row. Clear Local Files and the foldouts stay.
- Upload cancel splits the handling. `UIElements.Upload` rethrows `OperationCanceledException` and `CaptureController.EnqueueUpload` catches it and resets the row state. One reset site, one foreground-service release path.
- The ARFoundation tar fetch takes no cancellation token. Settled design 7 names the wire phase and the AOA read as the abort targets. The local-disk read is neither.
- `CaptureUploadStatus.Failed` with `serverCaptureExists` set derives to `ReconstructionNotStarted`, not `UploadFailed`. This implements settled design 7's accepted cost: a request that landed after the server committed leaves an uploaded-not-reconstructed row on the next refresh, and without this rule that row would dead-end on a Retry Upload that the server answers 409.

## Session mechanics

1. **Entry.** A session executing this plan reads this file first, then the ADR sections each phase cites. The ADR is at `/workspace/placeframe-capture-tool/capture-lifecycle-controls.md` for every phase. The first action after reading is `git status` in the phase's repo root on the phase's branch, and `git status` in `/workspace/placeframe-capture-tool` as well, because every phase commits its plan update there. A dirty tree in either stops the session. Phases 4 through 8 additionally require `/workspace/placeframe` clean on `job-lifecycle`, because the app's UPM path pins resolve against the live placeframe tree. Phase 8 additionally requires the placeframe HEAD to equal the SHA recorded in this plan's status table.
2. **Execute exactly one phase.** Phases run in numbered order. Never start a phase whose status is `done`, never run two phases in one session, never reorder. Each phase is sized for one session's fresh context.
3. **Partial phases.** If a phase cannot finish in the session, stop at a clean commit boundary, set its status to `in progress`, append a one-line resume note under the phase heading stating the last completed step, commit the plan update, and yield. The next session resumes from that step. Phase 8's step 1 is a deliberate use of this mechanism.
4. **Commits.** Commit as you go, one logical step per commit. Prose (`.md`) and code never share a commit. Codegen commits are always standalone with canonical messages: `Run generate-datamodels`, `Run generate-clients`. Subjects under 72 characters, no body, no trailers. Never push either repo. The sandbox cannot push.
5. **Yield.** At phase end: run the phase's Verification block, set the phase status to `done` with the date and the last commit SHA, commit the plan update as its own prose commit in placeframe-capture-tool (for every phase, including the placeframe phases), then yield to the operator with a summary that lists every error encountered and how it was resolved. Phase 3's completion entry must record the placeframe HEAD SHA. Phase 8's must record the capture-tool HEAD SHA.
6. **Ambiguity rule.** If the code contradicts the ADR in a way this plan does not anticipate, or a step cannot be executed as written, stop and surface it in the yield. Do not improvise design decisions.

## Environment facts for every session

- Repos: placeframe at `/workspace/placeframe` on `job-lifecycle`, placeframe-capture-tool at `/workspace/placeframe-capture-tool` on `placeframe-job-lifecycle`. Neither is ever pushed.
- uv on PATH. Install from `https://astral.sh/uv/install.sh` if missing. Never run bare `docker compose` in placeframe. Always the `uv run boatyard` verbs. `boatyard.values.yaml` is pre-configured, never overwrite it.
- placeframe Python work: `uv sync --all-packages --extra cuda` from the repo root, never inside a service directory.
- placeframe checks: `uv run ruff check .`, `uv run ruff format .`, `uv run basedpyright`, `uv run pytest <scoped path>`.
- `generate-clients` requires Java 11+ on PATH. Install with `sudo apt-get install -y default-jre-headless` if missing.
- capture-tool app checks: `uv run build-unity --project CaptureTool --platform AndroidMobile`. Both flags are required and this is the local build shape and the compile sanity check. Timeout 1200000 on these calls. `uv run preflight-python` is the repo battery. There is no Unity test infrastructure for app scripts, so build-unity is the only app-side check.

## Coherence brackets

- **Bracket A (phases 1 and 2, placeframe).** Phase 1 changes API routes and the schema, so the datamodel and client staleness gates are red by design until the phase 2 regen commit. Inside bracket A run only `ruff`, `ruff format`, `basedpyright`, and scoped `pytest`. Never `scripts/preflight.py`, never `generate-clients --check`. The full battery runs at phase 2 and closes the bracket.
- **Bracket B (phases 4 through 7, capture-tool).** The app manifest carries `file:` path pins that resolve only beside a local placeframe checkout on `job-lifecycle`. `build-unity` stays green inside the bracket because it resolves the pins locally. CI cannot run on these commits because a CI runner has no sibling placeframe checkout. The bracket closes at phase 8's git-SHA repin, after which the tree is CI-shaped.

Outside the brackets both trees are green at every phase boundary.

## Status

| # | Phase | Repo | Status | Completed |
|---|---|---|---|---|
| 1 | Capture deletion server fix bundle | placeframe | done | 2026-12-01 · 63f737b1647aac1f35ec109ffc185c0b4edf02b9 |
| 2 | Client regen and the full battery | placeframe | done | 2026-12-01 · 90391b8c133bc26f12e38587f65237fe50587522 |
| 3 | SDK unavailability surface | placeframe | done | 2026-12-01 · e5bddde3e65218756975e03068e29bb5142f6c25 |
| 4 | UPM pin move and job-lifecycle client surface | capture-tool | done | 2026-12-01 · 3365b4dacca3aa92c51f8fc45f62e284be03cbd2 |
| 5 | Upload lifecycle: explicit start, cancel, failure split | capture-tool | done | 2026-12-01 · d0af8622fa92392e39e44f2ebdc2876520845762 |
| 6 | The row control surface | capture-tool | done | 2026-12-01 · 5d04c187ab0223eaadc3c42e49840cb5fb5dc0ea |
| 7 | The localization unavailability line | capture-tool | done | 2026-12-01 · f2f1c1fda18212fd325d8fa51609aa1c2aedcb79 |
| 8 | Git-SHA repin and endgame | capture-tool | done | 2026-12-01 · 6cf2f062c92944aeada8e786ef5ae663ab4a837e |

## Phase 1: Capture deletion server fix bundle (placeframe)

Goal: the schema forbids orphaned reconstructions, the capture delete route pre-checks and refuses with a documented 409, deletes the tar, then the row, the delete-with-map refusal becomes a 409, and both refusals have test coverage.

ADR cites: settled designs 5 and 6, and the problem statement's capture-delete defects.

Steps:

1. Edit `database/21_reconstructions.sql`: the `capture_session_id` column (line 26) becomes `capture_session_id uuid NOT NULL REFERENCES capture_sessions(id) ON DELETE RESTRICT`.
2. Rebuild a throwaway database carrying the new schema, the exact sequence `scripts/preflight.py` runs at its lines 20 through 65:
   - `uv run --locked boatyard build --targets 'postgres database-manager database-migrator'` (timeout 600000)
   - If `docker inspect pf-preflight-postgres` succeeds, `docker rm -f pf-preflight-postgres`
   - `POSTGRES_TAG=$(uv run --locked boatyard tree-tags postgres)` then
     `docker run --rm -d --name pf-preflight-postgres -p 55432:5432 --entrypoint /usr/local/bin/entrypoint-wrapper.sh -e POSTGRES_USER=postgres -e POSTGRES_PASSWORD=password ghcr.io/outernet-foundation/placeframe/postgres:$POSTGRES_TAG`
   - Wait for readiness with `docker exec pf-preflight-postgres pg_isready -q -h localhost -p 5432 -U postgres`, retrying for up to 30 seconds
   - `DATABASE_MANAGER_TAG=$(uv run --locked boatyard tree-tags database-manager)` then
     `docker run --rm --network host -e POSTGRES_HOST=localhost -e POSTGRES_PORT=55432 -e POSTGRES_ADMIN_USER=postgres -e POSTGRES_ADMIN_PASSWORD=password --entrypoint uv ghcr.io/outernet-foundation/placeframe/database-manager:$DATABASE_MANAGER_TAG run --no-sync python -m src.main --op create --name placeframe --owner-password password --api-user-password password --auth-user-password password --orchestration-user-password password`
   - `MIGRATOR_TAG=$(uv run --locked boatyard tree-tags database-migrator)` then
     `docker run --rm --network host -e DB_HOST=localhost -e DB_PORT=55432 -e DB_NAME=placeframe -e DB_USER=placeframe_owner -e DB_PASSWORD=password -e DATABASE_SCHEMA_DIR=database -e ALLOWED_HAZARDS=HAS_UNTRACKABLE_DEPENDENCIES ghcr.io/outernet-foundation/placeframe/database-migrator:$MIGRATOR_TAG`
3. `uv run generate-datamodels`. It introspects the throwaway database on port 55432 by default. Confirm the diff under `packages/generated/python/datamodels/` shows `capture_session_id` non-optional in `public_tables.py` and required in `ReconstructionCreate` in `public_dtos.py`.
4. Regen consumer cleanup. Run `uv run basedpyright` and fix every finding the regen surfaced. The known sites:
   - `workloads/api/src/routers/capture_sessions.py:208`: delete the now-redundant `assert r.capture_session_id is not None`
   - `workloads/api/src/routers/reconstructions.py:531`: the import path's `ReconstructionCreate(id=reconstruction_id)` gains `capture_session_id=capture_session_row.id`, and the direct assignment `reconstruction_row.capture_session_id = capture_session_row.id` on line 533 is deleted
5. `workloads/api/src/routers/capture_sessions.py`, the `delete_capture_session` rewrite:
   - New exception class, placed with the module constants above `create_capture_session`: `class CaptureDeleteRefusedException(HTTPException): status_code = HTTP_409_CONFLICT`. This is the `LeaseRefusalException` shape from `workloads/lease-server/src/lease_server/routers/leases.py`
   - The handler body in order: the missing-row `NotFoundException` as today, then a pre-check `select(Reconstruction.id).where(Reconstruction.capture_session_id == id)` whose first row raises `CaptureDeleteRefusedException(detail=f"Capture session with id {id} has reconstructions and cannot be deleted")`. The pre-check runs before any storage call so a refused delete destroys nothing. Then `get_storage().delete_prefix(settings.captures_bucket, f"{id}.tar")`. Then the row deletion, flush, and return as today
   - The decorator gains `raises=[CaptureDeleteRefusedException, NotFoundException]`
6. `workloads/api/src/routers/reconstructions.py`, `delete_reconstruction`: the with-map refusal on line 194 raises a new module-local `class ReconstructionDeleteRefusedException(HTTPException): status_code = HTTP_409_CONFLICT` instead of `NotFoundException`, keeping today's detail text. The class sits beside the module constants. The decorator gains `raises=[ReconstructionDeleteRefusedException, NotFoundException]`.
7. New `workloads/api/tests/test_capture_sessions.py` in the stub style of `test_reconstructions.py` (stub session, stub storage, no live stack):
   - Delete on a missing row raises `NotFoundException`
   - Delete with a reconstruction row raises `CaptureDeleteRefusedException` with `.status_code == 409`, with no storage call and no row deletion
   - Delete with no reconstructions calls `delete_prefix` with `(settings.captures_bucket, f"{id}.tar")` and deletes the row, with the storage call recorded before the row deletion in a shared event list the two stubs append to
   - Monkeypatch `capture_sessions.get_storage` with `lambda: stub`
8. `workloads/api/tests/test_reconstructions.py`: `test_delete_with_a_localization_map_is_refused` now expects `ReconstructionDeleteRefusedException` and asserts `.status_code == 409`.

Commits: the SQL change, the consumer cleanup, the route changes, and the tests as code commits. The regen as its own commit, message exactly `Run generate-datamodels`.

Verification: `uv run ruff check .`, `uv run ruff format .`, `uv run basedpyright`, `uv run pytest workloads/api`. Bracket A is open. Do not run preflight or `generate-clients --check`.

## Phase 2: Client regen and the full battery (placeframe)

Goal: the 409 documentation and the DTO shape reach the generated clients, the deferred consumer cleanup lands, and the whole battery is green.

ADR cites: settled design 6, whose 409 bodies reach the generated clients through the canonical regen commits.

Steps:

1. From the repo root: `uv sync --all-packages --extra cuda`.
2. `uv run generate-clients --config openapi-client-codegen.yaml`. Confirm the diff: the csharp, python, and typescript api clients document the 409 on `DeleteCaptureSession` and `DeleteReconstruction`, and `ReconstructionRead` and `ReconstructionCreate` carry `CaptureSessionId` non-optional.
3. Commit the regen, message exactly `Run generate-clients`.
4. The guard collapse moved from phase 1: `scripts/src/scripts/reconstruction.py:86`, the `if row.capture_session_id else None` guard collapses to `sessions_by_id.get(row.capture_session_id)`, which type-checks now that the client regen has made `capture_session_id` non-optional in the generated api client. Lands as a code commit.
5. The full battery: `uv run ruff check .`, `uv run ruff format .`, `uv run basedpyright`, `uv run pytest`, then `uv run --locked scripts/preflight.py` (timeout 600000). All green. Bracket A is closed. Fix anything raised. Fixes land as code commits, and if a fix changes the OpenAPI surface, rerun the regen and commit it canonically.

Verification: the battery green, `git status` clean, `git log --oneline` shows both codegen commits standing alone.

## Phase 3: SDK unavailability surface (placeframe)

Goal: the facade exposes the localize loop's transport outcome including the Retry-After value, and an editor test pins the classification.

ADR cites: settled designs 10 and 11 for the surfaced data, and 12 for the loop's untouched cadence.

Steps on `packages/unity/Placeframe/Assets/Package/Core/Runtime/VisualPositioningSystem.cs`:

1. `FilterHealth` (line 22) gains `public bool LocalizerUnavailable;` and `public int? RetryAfterSeconds;`. `Snapshot()` populates them from two new private static fields on `VisualPositioningSystem`, `_localizerUnavailable` and `_retryAfterSeconds`.
2. The classification lives inlined in `HandleLocalizeError` (single call site, no standalone helper): `(true, parsed)` when `exception is ApiException` with `ErrorCode` 503 and a `Retry-After` header value that parses as int, `(true, null)` when the header is absent or unparseable, `(false, null)` for every other exception. Null-safe on `ApiException.Headers`, which the generated client leaves null on the two-argument constructor. Case-insensitive on the header name, because the transport stack normalizes header casing differently across handlers. The api sends the header as `Retry-After` with an integer-seconds value (`workloads/api/src/routers/localization.py:151`).
3. `StartLocalizing`'s `onErrorResume` (line 201) becomes a call to a new public static handler `HandleLocalizeError(Exception exception)` — public so the editor tests reach it — which keeps today's `LogDebug(exception.Message)` and then runs the classification in place and stores the results into the two static fields.
4. The success clear: in `Localize`, immediately after `await _api.LocalizeImageAsync(...)` returns (line 246), set `_localizerUnavailable = false` and `_retryAfterSeconds = null`, before the empty-results check, so a served but empty response still clears the starting state.
5. `StartLocalizing`'s bootstrap reset block (lines 185 through 188) also resets both fields, so a stop and start cycle is a real recovery for the surfaced state too.
6. New editor test `packages/unity/Placeframe/Assets/Package/Core/Tests/Editor/LocalizeExceptionClassificationTests.cs` in the style of `RelocalizationFilterTests.cs`: six cases — a 503 with `Retry-After: 60`, a 503 with no headers, a 503 with an unparseable header value, a 400, a plain `InvalidOperationException`, and a lowercase `retry-after` header name — call `HandleLocalizeError` and assert on the public `LocalizerUnavailable` and `RetryAfterSeconds` properties. Construct exceptions with `new ApiException(503, "message", null, headers)` where headers is a `Multimap<string, string>` with `Add("Retry-After", "60")`.

Commits: code commits.

Verification: `uv run test-unity --project Placeframe` green. The python battery is untouched by this phase. The change is C# inside the UPM package tree.

## Phase 4: UPM pin move and job-lifecycle client surface (capture-tool)

Goal: the app compiles against the local placeframe tree carrying pause, resume, Paused, and the 409 documentation, and the job-lifecycle companion changes land.

ADR cites: settled design 13's path-reference step, and settled design 14.

Steps:

1. `apps/CaptureTool/Packages/manifest.json`: replace the three registry pins and add the client pin, four `file:` refs relative to the `Packages` folder. Four levels up reach the sibling placeframe checkout. The `org.outernet.placeframe.zedcaptureclient` file ref and the scopedRegistries block stay unchanged, and `org.outernet.logging` still resolves from npm:
   - `"org.outernet.placeframe": "file:../../../../placeframe/packages/unity/Placeframe/Assets/Package/Core"`
   - `"org.outernet.placeframe.arfoundation": "file:../../../../placeframe/packages/unity/Placeframe/Assets/Package/ARFoundation"`
   - `"org.outernet.placeframe.auth": "file:../../../../placeframe/packages/unity/Placeframe/Assets/Package/Auth"`
   - `"org.outernet.placeframe.apiclient": "file:../../../../placeframe/packages/generated/csharp/api-client/src/PlaceframeApiClient"`
2. Compile restoration, the client surface the job-lifecycle branch forced:
   - `apps/CaptureTool/Assets/Scripts/Capture/AppState.cs:213`: drop the `ReconstructionStatus.Cancelled` arm from the Failed case. Paused falls through to the default Reconstructing mapping
   - `apps/CaptureTool/Assets/Scripts/Capture/CaptureController.cs:138`: the `TakeUntil` completion set becomes `ReconstructionStatus.Succeeded or ReconstructionStatus.Failed or ReconstructionStatus.Paused`
   - `apps/CaptureTool/Assets/Scripts/Capture/CaptureRow.cs:276`: replace the `ReconstructionStatus.Cancelled => "Cancelled"` arm with `ReconstructionStatus.Paused => "Paused"`
   - `apps/CaptureTool/Assets/Scripts/Capture/CaptureRow.cs:225`: `RetryReconstructionAsync` becomes `ResumeReconstructionAsync`. The failed action's leaf is the resume call
3. `uv run build-unity --project CaptureTool --platform AndroidMobile` (timeout 1200000). Green compile. `apps/CaptureTool/Packages/packages-lock.json` updates to the local resolutions.
4. Commit the manifest, the code changes, and `packages-lock.json` together, subject `Point the app UPM pins at the local placeframe tree`.

Verification: the build-unity run green, `git status` clean in both repos. Bracket B opens with this phase.

## Phase 5: Upload lifecycle: explicit start, cancel, failure split (capture-tool)

Goal: uploading stops after the capture session, cancel works in all three upload phases, and upload failure and reconstruction failure are distinct states.

ADR cites: settled designs 1, 7, and 14, and settled design 2's status derivation split.

Steps:

1. `apps/CaptureTool/Assets/Scripts/Capture/AppState.cs`:
   - `CaptureUploadStatus` becomes `NotUploaded, Queued, Uploading, UploadFailed, ReconstructionNotStarted, Reconstructing, Paused, ReconstructionFailed, Uploaded, MapCreated`. `Failed` is removed and `UploadFailed`, `ReconstructionFailed`, and `Paused` are added
   - `ComputeStatus`: `CaptureClientPhase.Failed` maps to `UploadFailed` when `serverCaptureExists` is false and to `ReconstructionNotStarted` when it is true, the abort-after-commit acceptance in settled design 7. Reconstruction `Failed` maps to `ReconstructionFailed`, `Paused` maps to `Paused`, `Succeeded` maps to `Uploaded`, the working family maps to `Reconstructing`. The client-phase, map, and fallback arms otherwise stay as today
2. `apps/CaptureTool/Assets/Scripts/Capture/CaptureController.cs`:
   - New `private static readonly Dictionary<Guid, CancellationTokenSource> _uploadCancellations = new();`
   - New `public static void CancelUpload(Guid captureId)`: when the dictionary holds a source for the id, call `Cancel()` on it. No dispose here, the owner disposes
   - `EnqueueUpload`: create the source, register it in the dictionary, pass its token to `_uploadSemaphore.WaitAsync(token)`, pass it to `UIElements.Upload(capture, token)`, add a `catch (OperationCanceledException)` that logs Info with template `"Upload cancelled capture={CaptureId}"` and resets `clientPhase` to Idle and the three progress fields to null, and in the finally remove the source from the dictionary, dispose it, and release the foreground service. The existing try/finally shape is preserved, so the foreground-service refcount release covers the cancel path
3. `apps/CaptureTool/Assets/Scripts/Capture/CaptureRow.cs`, `Upload(CaptureState capture, CancellationToken cancellationToken)`:
   - The ZED fetch becomes `ZedCaptureController.GetCapture(id, cancellationToken)`. The parameter already exists. The ARFoundation fetch `CaptureManager.GetCaptureTar(id)` is unchanged
   - The upload API call gains `cancellationToken: cancellationToken`
   - A new `catch (OperationCanceledException)` ahead of the existing catch: log Info with the same field set as the failure log, then `throw`. EnqueueUpload owns the reset
   - Delete the `CreateReconstruction` call and the `capture.reconstruction.value` assignment at lines 183 and 184. After `capture.serverCaptureExists.value = true`, the flow resets the client phase and progress fields and returns, and the row recomputes to `ReconstructionNotStarted`. Uploading creates the capture session and stops there
4. `apps/CaptureTool/Assets/Scripts/HttpProgress.cs`: `DrainingBuffer` gains a `CancellationToken` constructor parameter and calls `ThrowIfCancellationRequested()` at the top of `Write`. `BufferForProgressAsync` passes the token it already receives into the constructor. The wire phase already aborts through `ProgressReportingHttpHandler.SendAsync`'s registered `webRequest.Abort()`, and the AOA read already aborts through `JavaInputStreamWrapper.Read`'s per-chunk token check, which holds this same source's token because it flowed into `GetCapture`
5. The single-button UI's intermediate adaptation:
   - `apps/CaptureTool/Assets/Scripts/Capture/CaptureRow.cs` `CaptureStatusLabel`: `Queued` and `Uploading` map to `"Cancel Upload"`, `UploadFailed` to `"Retry Upload"`, `Paused` to `"Resume"`, and `ReconstructionFailed` to `"Retry"`
   - `CaptureStatusIsActionable` gains `Queued`, `Uploading`, `UploadFailed`, `Paused`, and `ReconstructionFailed`
   - `OnCaptureActionClicked`: `Queued` and `Uploading` call `CaptureController.CancelUpload(capture.id)`, `UploadFailed` calls `CaptureController.EnqueueUpload(capture).Forget()`, `Paused` and `ReconstructionFailed` call `Resume(capture).Forget()`, and the remaining arms stay as today
   - Rename the `Retry` helper to `Resume`. It already calls the resume route since phase 4
   - `apps/CaptureTool/Assets/Scripts/Capture/AppUI.cs:750`: the Clear Local Files interactable condition's `CaptureUploadStatus.Failed` arm becomes `CaptureUploadStatus.UploadFailed` and `CaptureUploadStatus.ReconstructionFailed`. The removal of `Failed` from the enum breaks this line, so the fix rides this phase

Commits: code commits.

Verification: `uv run build-unity --project CaptureTool --platform AndroidMobile` green (timeout 1200000), `git status` clean in both repos.

## Phase 6: The row control surface (capture-tool)

Goal: each capture row renders a status row above a buttons row, the verb set follows the state, and every destructive verb confirms through a modal.

ADR cites: settled designs 2, 3, 4, 5, 8, and 9.

Steps:

1. `apps/CaptureTool/Assets/Scripts/Capture/AppUI.cs`: new `ConfirmDialog` following `NamePromptDialog`'s dialog shape, with props struct `ConfirmDialogProps` carrying `string title` and `Action onConfirm`. Contents are exactly a Title bound to the title and one Row with two LabeledButtons. `"Yes"` invokes `onConfirm` and disposes the dialog, `"No"` disposes the dialog. Nothing else.
2. `apps/CaptureTool/Assets/Scripts/Capture/CaptureRow.cs`: split `CaptureStatusLabel` into a status-text function for the status row and a verb-set function for the buttons row. Status-row text, the ADR table's status column as drafts:
   - `NotUploaded`: `"Not uploaded"`
   - `Queued`: `"Upload queued"` with the existing queue suffix machinery, `"Upload queued [2/3]"`
   - `Uploading`: the existing phase, progress, and speed machinery, `"Fetching"`, `"Uploading 45% · 1.2 MB/s"`
   - `UploadFailed`: `"Upload failed"`
   - `ReconstructionNotStarted`: `"Uploaded"`
   - `Reconstructing` queued: `"Reconstruction queued"` with the existing queue suffix, `"Reconstruction queued [1/2]"`
   - `Reconstructing` working: the existing stage labels with progress suffixes, `"Extracting features [3/10]"`, `"Matching features"`, `"Training index"`, `"Verifying geometry"`, `"Reconstructing"`
   - `Paused`: `"Paused"` with the existing progress suffix, `"Paused [3/10]"`
   - `ReconstructionFailed`: `$"Failed (attempt {reconstruction.ErrorCount + 1}/5)"`
   - `Uploaded`: `"Reconstruction complete"`
   - `MapCreated`: `"Map created"`
3. The verb table, label and action per state:
   - `NotUploaded`: Upload, calls `CaptureController.EnqueueUpload(capture).Forget()`
   - `Queued` and `Uploading`: Cancel Upload, opens a `ConfirmDialog` titled `"Cancel Upload"` whose `onConfirm` calls `CaptureController.CancelUpload(capture.id)`
   - `UploadFailed`: Retry Upload, calls `CaptureController.EnqueueUpload(capture).Forget()`
   - `ReconstructionNotStarted`: Reconstruct calls the existing `Reconstruct` flow, and Delete Capture opens a `ConfirmDialog` titled `"Delete Capture"` whose `onConfirm` runs the new `DeleteCapture` verb
   - `Reconstructing`: Pause and Cancel Reconstruction
   - `Paused`: Resume and Cancel Reconstruction
   - `ReconstructionFailed`: Retry Reconstruction and Cancel Reconstruction
   - `Uploaded`: Create Map calls the existing `CreateMap` flow, and Delete Reconstruction
   - `MapCreated`: Delete Map
4. The new verb handlers in `CaptureRow.cs`, fire-and-forget with the modal wrap. Cancel Reconstruction and Delete Reconstruction share one handler, one endpoint, and the same `ConfirmDialog` component, with the title naming the invoking verb, `"Cancel Reconstruction"` or `"Delete Reconstruction"`:
   - `Pause`: `await VisualPositioningSystem.Api.PauseReconstructionAsync(capture.reconstruction.value.Id)` and store the result into `capture.reconstruction.value`
   - `Resume`: `await VisualPositioningSystem.Api.ResumeReconstructionAsync(capture.reconstruction.value.Id)` and store the result. Retry Reconstruction leaves through this same handler, because the server's resume verb makes a failed job claimable again
   - `DeleteReconstruction`: after the confirm, `await VisualPositioningSystem.Api.DeleteReconstructionAsync(capture.reconstruction.value.Id)` and then set `capture.reconstruction.value = null`. The row returns to the uploaded state
   - `DeleteCapture`: after the confirm, `await VisualPositioningSystem.Api.DeleteCaptureSessionAsync(capture.id)` and then, when `capture.hasLocalFiles.value` is true, set `capture.serverCaptureExists.value = false` so the row returns to local-only, otherwise `App.state.captures.Remove(capture.id)` and the row is gone
   - `DeleteMap`: after the confirm, `await VisualPositioningSystem.Api.DeleteLocalizationMapAsync(capture.localizationMapId.value)` and then set `capture.localizationMapId.value = Guid.Empty`. The row returns to the succeeded state
   - Every non-upload verb wraps its await in a catch that logs Info with the exception and swallows it. The five-second idle refresh reconciles the row. Upload-path verbs keep phase 5's existing failure behavior
5. The `CaptureRow(CaptureState capture)` presentation: replace the single `LabeledButton` row, the Row at lines 390 through 413, with a status `Text` row above a buttons Row of one or two `LabeledButton`s per the verb table, using the `Columns` layout pattern from `CaptureDataDialog`. Every rendered button is interactable, the state machine already picked the verbs
6. `AppUI.cs` `CaptureDataDialog`: delete the duplicated status-labeled action button, the `Columns` entry whose label is the `CaptureStatusLabel` observable at lines 768 through 784. Clear Local Files and the foldouts stay

Commits: code commits.

Verification: `uv run build-unity --project CaptureTool --platform AndroidMobile` green (timeout 1200000), `git status` clean in both repos.

## Phase 7: The localization unavailability line (capture-tool)

Goal: the persistent line near the Maps and play controls carries the temporary localizer-starting state.

ADR cites: settled designs 11 and 12. The loop's cadence is untouched and `LocalizationManager.cs` gets no change.

Steps on `apps/CaptureTool/Assets/Scripts/Capture/AppUI.cs` `ValidationUI`:

1. Extend the existing `lockupTick` subscription callback at lines 424 through 426: after storing the snapshot into `lockupHealth`, when the health has `LocalizerUnavailable` true and `RetryAfterSeconds` not null, record `Time.realtimeSinceStartup` into a local `lastLocalizerStartingAt` and hold the retry value. Maintain two new `ObservableValue`s, `localizerStartingVisible` and `localizerStartingText`.
2. Visibility rule: visible while `LocalizerUnavailable` is true with `RetryAfterSeconds` not null, or for the grace window after the last such frame, `Time.realtimeSinceStartup - lastLocalizerStartingAt < LocalizerStartingGraceSeconds`. The constant is `private const float LocalizerStartingGraceSeconds = 15f;`, tunable like the strings.
3. The text: `$"Localization unavailable, localizer starting (~{retryAfterSeconds}s)"` with the last recorded retry value, and it holds that text through the grace window.
4. The control: a `Text` bound to the two observables, positioned in the Zed status banner's slot, anchor `(0.5, 0)` with `anchoredPosition (0, 430)` and `sizeDelta (785, 60)`, above the bottom bar. Default text color, nothing red. The starting message is not an error state.
5. A 503 without Retry-After and genuine filter loss keep today's treatment. The red Metrics button path is untouched.

Commits: code commits.

Verification: `uv run build-unity --project CaptureTool --platform AndroidMobile` green (timeout 1200000), `git status` clean in both repos.

## Phase 8: Git-SHA repin and endgame (capture-tool)

Goal: every placeframe pin points at the final job-lifecycle SHA, the tree is CI-shaped and green, and the handoff is complete.

ADR cites: settled design 13's git-SHA step, and the consequences list.

Steps:

1. The operator gate. Phase 3's completion entry in this plan records the final placeframe SHA. Verify `/workspace/placeframe` is clean and `git rev-parse HEAD` equals that SHA. That SHA exists only locally, the sandbox cannot push it, and both the UPM git pins and the python relock must fetch it from origin. Set phase 8's status to `in progress`, append the resume note `awaiting push of job-lifecycle at <SHA>`, commit the plan update, and yield asking the operator to push `job-lifecycle`. The orchestrator stops the run at this gate. When the operator re-points a session at this plan, phase 8 resumes at step 2.
2. Verify the push: from `/workspace/placeframe`, `git ls-remote origin job-lifecycle` shows the recorded SHA.
3. `apps/CaptureTool/Packages/manifest.json`: the four placeframe-family pins become git refs at the recorded SHA, the `com.fofx.nessle` pin's shape:
   - `"org.outernet.placeframe": "https://github.com/outernet-foundation/placeframe.git?path=packages/unity/Placeframe/Assets/Package/Core#<SHA>"`
   - `"org.outernet.placeframe.arfoundation": "https://github.com/outernet-foundation/placeframe.git?path=packages/unity/Placeframe/Assets/Package/ARFoundation#<SHA>"`
   - `"org.outernet.placeframe.auth": "https://github.com/outernet-foundation/placeframe.git?path=packages/unity/Placeframe/Assets/Package/Auth#<SHA>"`
   - `"org.outernet.placeframe.apiclient": "https://github.com/outernet-foundation/placeframe.git?path=packages/generated/csharp/api-client/src/PlaceframeApiClient#<SHA>"`
4. `workloads/zed-capture/pyproject.toml`: both `rev` values under `[tool.uv.sources]` become the recorded SHA. `scripts/pyproject.toml`: the `placeframe-common` `rev` becomes the recorded SHA.
5. From the capture-tool root: `uv run lock-python`, which regenerates `uv.lock` and `workloads/zed-capture/pylock.toml`.
6. `uv run preflight-python`, the repo battery, green.
7. `uv run build-unity --project CaptureTool --platform AndroidMobile` (timeout 1200000), green with the git pins resolving from origin. `packages-lock.json` updates.
8. Commit the manifest, both pyprojects, both lock files, and `packages-lock.json`, subject `Point all placeframe pins at the capture-lifecycle SHA`.
9. Set phase 8 done with the date and HEAD SHA, commit the plan update, and yield the handoff. It must list explicitly:
   - the branch `placeframe-job-lifecycle` and its HEAD SHA for the operator to push
   - that placeframe's `job-lifecycle` was pushed by the operator at the gate
   - that the published-version pin step of settled design 13 waits for placeframe to cut package versions and is the operator's, not agent work
   - every error encountered across the phase and its resolution

Verification: `uv run preflight-python` green, the build-unity run green, `git status` clean in both repos, and `git log --oneline` in placeframe shows the two canonical codegen commits standing alone.

## Out of scope (do not do)

- The gpu-orchestrator, the localizer, the reconstructor, and the lease-server, in both repos.
- Any migration path for pre-existing databases. The schema rebuild replaces it, the job-lifecycle ADR's standing ruling folded into settled design 6.
- The published-version pin step of settled design 13. It waits for placeframe to cut versions.
- Pausing uploads, surfacing the raw error string, and measured server warm-up, all ADR-deferred.
- Backoff on the localize loop. Settled design 12 keeps the 1 Hz cadence, so `LocalizationManager.cs` is untouched.
- The ADR's status-row strings beyond the drafts recorded in phase 6. They are implementation-tunable and changing them is not a plan change.
- `CaptureDataDialog` beyond removing the duplicated action button. Clear Local Files keeps its current behavior.
- On-device end-to-end verification. The plan's verification is compile and battery level, and field exercise is the operator's.
