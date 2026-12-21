# placeframe-capture-tool

The capture tier of [Placeframe](https://github.com/outernet-foundation/placeframe): the phone-side Unity CaptureTool app plus the box. The box is the ZED-box appliance (zed-capture service, AOA bridge/gateway, box observability). placeframe remains the server stack. The repos join via registry pins — `placeframe-common`/`placeframe-core` from PyPI and the `org.outernet.placeframe*` Unity packages from npm, all at exact prerelease versions. The zed-capture client stays intra-repo: consumed via `file:`, never published.

## Agent-doc content law

Prose in any `AGENTS.md` is the home only of facts that are **expensive to re-derive**. Expensive means one of:

- **Wall-clock** — re-deriving requires running something: measurements, breakage observations, bring-up-and-observe. A guess-wrong gotcha ("don't do X, it breaks Y" — discovery means causing the break) counts.
- **External search** — the answer lives outside the repo: tool/library behavior, version-specific upstream facts, cross-repo facts. Written conditionally ("as of ZED SDK …").

Everything else dies. Reading this repo — `ls`, grep, `--help`, a test run, git log, the code itself — is free, and effort-of-attention is not cost. That includes design rationale: "we chose X because Y" where Y is thinkable reasoning is free to re-derive, and rot-resistance is not retention-justification. Before documenting a procedure, check whether a surface already serves it — a CLI verb, an API, a console, a code comment — prose that mirrors a surface is an unvalidated cache that rots and then hallucinates the better path it displaced. If knowledge is valuable and no surface holds it, the design owes you an organ, not a paragraph.

**Form**: atomic bullets — one load-bearing fact per bullet, with its conditional and its breakage consequence. The test is fact-count, not bytes: a long bullet holding one rule with its mechanism is fine; a bullet fusing several facts splits. Transition sentences, procedural step-ordering prose, and restated consequences are connective tissue — they die.

**Phrasing**: simplified technical English. Give each sentence one fact and at most 25 words. Use the active voice and name the actor. Replace every ambiguous pronoun with the noun it means. Use one term for each concept, and use that term everywhere. Use literal verbs, not idioms or metaphors. Use the present tense for present law. Keep identifiers, paths, error strings, measurements, and quoted material verbatim.

**Subsystem law lives in the doc, not in code block comments.** A comment is a single-line note explaining its specific site; a multi-paragraph comment holding subsystem law (how it must behave, what breaks if changed) belongs in the co-located `AGENTS.md`, and no doc points at a code comment as its source of truth — that is a two-hop cache outside the doc corpus's review discipline.

This law mirrors `/pulsar/AGENTS-SHARED.md`'s canonical statement (this repo's copy exists because non-sandbox agents don't load that file) — amend all copies in one sitting.

## Constraints

- **Codegen commit hygiene**: regenerated artifacts under `packages/generated/` and `workloads/zed-capture/openapi.json` live in their own dedicated commit with message exactly `Run generate-clients` — no body, no rationale.
- The box build set is the closure over declared edges: each image is declared by its workload file's `outernet.internal/dockerfile` annotation under `stack/score/`. A Dockerfile nothing declares is silently not built.
- `ALPINE_IMAGE` (barrier) and `CADDY_IMAGE` (edge) are boatyard-owned pin names: they enter `boatyard.lock.yml` through `owned_images`, never `base_images` — boatyard's config validation rejects them in `base_images`. This repo's gateway caddy base is `AOA_GATEWAY_IMAGE`.
- The compose renderings under `stack/generated/compose/` are a byproduct nothing consumes on the box — `install-zed` builds and ships images directly.
- After a placeframe release, repin each registry pin deliberately to the newest prerelease.
- Observability stock-image pinning and the mirror namespace: home is `scripts/AGENTS.md`.

## Docs tier

- **The README's home fact is the runnable demonstration:** depth defers, demonstration never defers.
- **Docs examples are executable or generated, never hand-typed.**
- **The placement law is binding across repos:** the docs repo owns system-level content — the funnel (deploy, test-drive, capture, validate, integrate), concepts, platform reference including the capture-tar wire contract, the version compatibility matrix, the ecosystem catalog, and operations; each client repo keeps a router README and documents itself beyond that; client content that outgrows its funnel section graduates to its own repo and leaves a catalog link.
- The capture-tool README is a router: what the app is, where the APK comes from, links into the docs site, and build-from-source.
- The app walkthrough's home is the Capture section of the docs repo, not this repo.

## Contracts

| Contract | Boundary | Home |
|---|---|---|
| Capture tar (`rig*/frames.csv` + stereo JPEGs + factory calibration) | box → placeframe reconstructor, **cross-repo** | wire types in `placeframe-core` (placeframe repo, PyPI-pinned) |
| Log drain (box-clock semantics, restamp at push boundary) | box → phone; ingestion edge **cross-repo** | split: box-clock/restamp here; ingestion edge in placeframe |

**Compat policy (paired versions)**: a change to any shared phone↔box surface ships phone and box together as a matched pair. Mismatches are unsupported, not engineered against. There is no additive-only CI gate. Phone-only changes never require a box update.

## Sandbox notes (COI)

The COI-sandbox environment facts (repo mounts, GPU passthrough, token capability boundary, push-handoff protocol, uv/Unity invocation guards) live in `/pulsar/AGENTS-SHARED.md`.

- Toolchain uv may predate the repo pin (`0.12.15`): use `~/.local/bin/uv` and invoke venv entry points as `env -u UV_PYTHON PATH="$HOME/.local/bin:$PATH" .venv/bin/<cmd>`. Capture exit codes explicitly; never pipe through `tail`.
- Never `docker compose up` the rig from the repo — the box is deployed exclusively via `install-zed` (compose is only ever rendered).

## Subsystem docs

- `apps/CaptureTool/AGENTS.md` — the phone app: AOA/internet HTTP paths, capture lifecycle, Android testing seams.
- `workloads/zed-capture/AGENTS.md` — the capture service actor, box constraints, `frames.csv` schema.
- `workloads/aoa-bridge/AGENTS.md` — the USB accessory handshake bridge.
- `scripts/AGENTS.md` — `install-zed` and the box deploy constraints.
