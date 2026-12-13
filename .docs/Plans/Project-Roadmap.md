# Ninth Age — Project Roadmap

## Mandatory source-ownership constraint

**Mandatory third-party boundary:** Third-party code is read-only unless the user explicitly requests a change to the specific third-party code. This includes imported packages, plugins, SDKs, tools, and externally authored source anywhere in the repository (including `Assets/` and `Assets/Editor/`). **Never modify third-party namespaces**, identifiers, files, assembly definitions, metadata, or vendor-owned assets. Do not restyle, rename, relocate, patch, reformat, or regenerate them. Follow `AGENTS.md`; if the task requires a third-party change, stop and request explicit permission. GitHub issues, plans, general refactor requests, and coding standards do not grant that permission.


**Status:** Living implementation roadmap  
**Project:** Ninth Age  
**Branch:** `dev`  
**Scope:** Dependency-ordered delivery plan from the current working prototype through production readiness  
**Last updated:** 2026-12-13

---

## 1. Purpose

This document defines the implementation roadmap for Ninth Age.

Commercial, publicity, funding and community sequencing is tracked separately in the [Business, Publicity and Funding Roadmap](Business-Publicity-and-Funding-Roadmap.md).

It does not replace the MMORPG Master PDD or subsystem PDDs. Product behaviour remains owned by those documents. This roadmap determines **when** approved systems should be implemented, integrated, hardened and expanded.

The project is not a blank slate. The current codebase already includes working foundations for:

- graphical client and headless server execution;
- PurrNet networking;
- shared runtime actors and gameplay definitions;
- character creation and world entry;
- movement and interest management;
- additive world streaming;
- combat, spells, auras, cooldowns and auto-attacks;
- server ECS-backed simulation;
- inventory, equipment, stats and progression;
- NPC spawning and basic behaviour;
- Addressables;
- world-authoring/editor tooling;
- UI systems;
- prototype persistence.

The roadmap therefore prioritises **stabilising and generalising existing systems before adding breadth**.

---

## 2. Roadmap Principles

1. **Working behaviour is preserved unless a deliberate change is required.**
2. **Architecture cleanup precedes large feature growth where inconsistency would otherwise multiply.**
3. **Production-critical foundations are implemented early when postponing them would force broad rewrites later.**
4. **Every major phase ends in a playable or operational milestone.**
5. **Systems are validated in multiplayer, not only in isolated editor tests.**
6. **The headless server remains authoritative for important gameplay state.**
7. **The world-runtime architecture is completed and generalised rather than replaced without a separate architectural review.**
8. **Content pipelines must scale before large quantities of content are authored.**
9. **Performance is tested under representative MMORPG load, not empty-scene conditions.**
10. **A subsystem PDD must be sufficiently resolved before implementation treats its behaviour as permanent.**

---

## 3. Development Model

Repository work is performed on `dev`.

`main` represents the stable integration line and should only receive changes that have completed the relevant validation for their milestone.

Work should be organised into focused implementation issues rather than large mixed-system changes.

Each roadmap phase may contain parallel workstreams. Its accepted **implementation** milestone must reflect only the delivered, owner-approved scope. When the owner explicitly defers qualification work, record that decision and preserve the unmet verification gates separately; do not represent unrun tests as passed.

---

# Phase 0 — Codebase Stabilisation and Consistency

## Goal

Make the existing working codebase easier to extend safely before system count and cross-system dependencies increase substantially.

## Work

### C# architecture and style

- Implement the C# Restyling Plan.
- Complete namespace, filename, field and acronym consistency work.
- Standardise networking terminology:
  - genuine PurrNet RPC surfaces use `*Endpoint`;
  - shared in-process event surfaces use an event-oriented name where appropriate;
  - server cross-layer wiring uses `*Bindings`;
  - long-lived subsystem owners remain `*Manager`;
  - server domain capabilities remain `*Service`.
- Keep the terminology cleanup behaviour-preserving.

### Event and lifecycle hygiene

- Correct obviously ineffective event unsubscription patterns.
- Add missing lifecycle cleanup where subscriptions can outlive their owner.
- Prevent accidental duplicate binding registration.
- Review dead callback fields and remove only those proven unused repository-wide.

### Validation foundation

- Establish automated compilation/tests for Shared, Client, Server and Editor code.
- Run server-specific tests in CI where practical.
- Add focused regression coverage around:
  - login and world entry;
  - actor spawn/despawn;
  - movement;
  - combat;
  - persistence round-trips;
  - world streaming.

### Repository hygiene

- Remove confirmed obsolete code and stale test scaffolding.
- Keep technical architecture documentation aligned with the post-restyle structure.

## Exit milestone — Stable Foundation

A client can connect to the headless server, create/select a character, enter the world, move, interact with the existing combat/runtime systems and disconnect without regressions introduced by the cleanup.

---

# Phase 1 — Core Runtime and Production Infrastructure (foundation implementation complete)

## Goal

**Closed as an implementation milestone on 1 November 2026.** Stages 1.0–1.9 are accepted as the delivered Phase 1 foundation. The owner explicitly deferred the original Stage 1.10 operations/regression/CI programme and Stage 1.11 integrated benchmark/stress/capacity qualification to later work. Neither was executed or declared passed by this close-out. Phase 2 gameplay implementation may proceed, while confirmed foundational defects remain actionable.

This scope decision is recorded in [closed Phase 1 close-out #441](https://github.com/FrontierDev/ninthage/issues/441) and is detailed in the [Phase 1 Implementation Plan](Phase-1-Implementation-Plan.md). It claims no demonstrated maximum player count, full automated regression pass, high-density/soak benchmark pass, disaster-recovery qualification or production readiness. Optional [#440](https://github.com/FrontierDev/ninthage/issues/440) remains open as post-Phase-1 editor housekeeping; the cancelled Editor Suite #438/#439 is not part of the delivered scope.

Establish **the scalable runtime architecture and durable production infrastructure** required before broad gameplay/world implementation makes foundational changes expensive. Phase 1 must anticipate high-stress MMORPG workloads and implement the reusable performance mechanisms they will depend on; it must **not** defer identifiable architectural needs until they become bottlenecks.

Retain and productionise existing hybrid ECS/GameObject, PurrNet, headless-server, double-precision world-position, additive streaming and Addressables foundations rather than replacing them by default. Profile, validate and improve the existing implementation. Distinguish **architecture for scale**, **measured performance under a documented workload**, and **production-supported capacity**; the phase does not promise an arbitrary concurrency limit.

**Detailed implementation and deferred qualification contracts:** [Phase 1 Implementation Plan](Phase-1-Implementation-Plan.md). The owner-approved 1 November 2026 scope decision supersedes the former requirement for Stage 1.10/1.11 sign-off before Phase 2.

## Work

### Performance measurement and workload contracts

- Establish reproducible client/headless-server profiling and baseline instrumentation in the foundation programme; the automated benchmark/regression gates and evidence-based performance budget promotion remain deferred under former Stages 1.10–1.11.
- Design around dense cities, large-scale open-world PvP, heavy NPC/AI populations, world-boss and AoE combat, rapid world traversal, dense vegetation/settlements, login/reconnect bursts and extended server operation.
- Record representative hardware, workload sizes, CPU/tick and GPU frame-time, bandwidth, memory/GC, streaming and persistence metrics. Choose/configure budget thresholds from evidence rather than inventing capacity claims.

### Simulation, spatial and actor-runtime foundations

- Establish a coherent **authoritative fixed-step simulation clock**, tick ordering, high-/low-frequency scheduling, event/deadline processing, catch-up rules and overload visibility.
- Implement **instance-aware authoritative spatial indexing and range queries**, retaining world/map/instance identity, double-precision coordinates, visibility hysteresis and separation of environment streaming from actor replication.
- Clarify **ECS-versus-GameObject data ownership**, batched synchronisation and main-thread boundaries; implement Jobs/Burst for suitable proven workloads rather than requiring a wholesale ECS rewrite.
- Establish actor activity states, simulation LOD, sleep/wake semantics and relevance-based NPC perception/AI decision scheduling; preserve combat, timer, persistence and network authority across state transitions.
- Remove unnecessarily expensive recurring full-actor scans, allocations and per-NPC physics candidate searches in hot paths where the shared systems can provide equivalent correctness.

### Network replication and client rendering/resources

- Extend the existing PurrNet integration with measurable **instance/range-aware replication**, priority/update-frequency policies, change/batching strategies where supported, and per-connection bandwidth/backlog telemetry.
- Define client streaming/resource ownership, pooling/release lifecycle, loading/activation budgets, terrain/object/vegetation LOD, animation/VFX relevance, culling and rendering-density contracts compatible with **URP Forward+**.
- Validate seamless tile transitions, floating-origin behaviour and memory stability under repeated load/unload; choose instancing, batching and other rendering optimisations from profiling results.

### Persistence, sessions and authentication

Implement the Account, Character and Persistence PDD's production direction:

- establish the Master Server as the central identity/persistence service authority; immutable AccountID and CharacterID, relational SQL storage, constraints, explicit schema and migrations; migrate away from whole-file JSON;
- transactional item/ownership/progression changes; character roster, inventory/equipment, progression, persistent position and timed-state continuity;
- quest/reputation/profession persistence foundations as those systems come online; deletion/restoration and backup/restore foundations;
- Master Server-owned one authoritative session per account across World Servers, ownership/character-selection validation, initial world registration/admission authorisation, reconnect/disconnect grace, server restart and world/instance restoration;
- non-blocking authorised World Server-to-central-persistence integration with the simulation loop and measurable burst/concurrency behaviour.

**Locked deployment boundary:** one persistent world is simulated in one World Server process on one physical machine, including all its maps and private instances. World Servers connect to a separate Master Server; the Master Server does not run gameplay. Phase 1 establishes the identity, storage and session/control-plane foundation on the initial single-world test deployment; Phase 3 expands this to concurrently hosted independent World Server machines. Multi-machine sharding of one world is not part of Ninth Age's approved architecture.

### Release, content and operational foundations

Implement the Live Content and Versioning PDD's production direction:

- client and server build versions, network protocol version, gameplay-content revision, Addressables catalog revision, database-schema version and immutable release manifest;
- compatibility handshake **before world entry** with fail-closed behaviour for incompatible authoritative state;
- the approved complete **locally installed** Player and World Server Addressables launch baseline, immutable content revisions, manifest-v2 catalog identity and release content-state provenance; no CCD/HTTP catalog lookup, remote bundle download or remote login retry is required for initial startup;
- gameplay-definition content included in the locally installed Addressables baseline; remote hotfix download/activation and installer/patcher/distribution decisions remain future work;
- release/schema compatibility startup checks and runtime telemetry foundations; broader structured operational diagnostics, backup/restore rehearsal and failure-recovery evidence are deferred under former Stage 1.10.

### Integrated scalability validation (explicitly deferred; not a Phase 1 implementation gate)

- Run combined multiplayer workloads on headless server and graphical client, including dense player/AI combat, rapid streaming, mass actor activation, reconnect bursts and soak tests.
- Validate correctness under latency/loss, instance isolation, server authority, persistence interruptions and overload.
- Set measurable stage-exit gates; do not accept major new systems that bypass the shared scheduling, spatial, lifecycle, replication or resource-management contracts.
- Ensure that subsequent phases primarily **consume and extend** these foundations rather than implementing competing ones.

## Implementation order

**Completed Phase 1 foundation implementation:** (1.0) architecture/baseline → (1.1) simulation scheduling → (1.2) spatial/interest → (1.3) ECS ownership/hot paths → (1.4) activity/AI → (1.5) replication → (1.6) client streaming/resource lifetime → (1.7) persistence → (1.8) sessions/reconnect → (1.9) release identity/local Addressables.

**Deferred follow-on qualification (not a Phase 2 prerequisite):** former (1.10) operations/automated regression/CI gates → former (1.11) integrated benchmarks, stress/soak, recovery and capacity verification. Preserve their detailed scope in the [Phase 1 Implementation Plan](Phase-1-Implementation-Plan.md) for later scheduling.

Independent persistence schema, client fixtures and operational scaffolding may begin in parallel once their contracts are established; final integration follows the plan's prerequisite gates.

## Exit milestone — Durable Character / foundation implementation complete

**Owner acceptance: 1 November 2026.** The Phase 1 implementation foundations are closed through Stage 1.9: authoritative simulation/spatial/actor/network/resource architecture, Master-owned durable character persistence and session admission/reconnect, and immutable local content-release compatibility. Existing narrow checks do not substitute for comprehensive regression, recovery or representative stress qualification.

**Qualification still outstanding:** The former Stage 1.10 regression/operations programme and Stage 1.11 high-stress benchmark/soak/capacity programme are retained for later. Consequently this milestone is **not** a claim that all server/client performance budgets, resource-lifetime stress profiles, operational recovery rehearsals or automated regression gates have passed. Any confirmed foundational blocker discovered in Phase 2 must be addressed explicitly, not normalised as routine content-work debt.

---

# Phase 2 — Core Playable Vertical Slice

## Goal

Prove the complete fundamental MMORPG gameplay loop in one deliberately small content slice before broad content production.

**Current implementation sequence:** [Phase 2 Implementation Plan](Phase-2-Implementation-Plan.md) (13 December 2026). The plan records the dev codebase audit and the 18 dependency-ordered gameplay work packages, arranged by first player encounter. It guides current implementation without replacing the broader Phase 2 scope and exit milestone below.

## Work

### Character

- Finalise the implemented Level 1 character creation path.
- Apply race/class starting state from authoritative definitions.
- Complete core stat/resource calculation.
- Complete level/XP progression required for the slice.
- Complete learned ability/rank and talent foundations required for the slice.
- Ensure all relevant progression persists.

### Movement and traversal

- Complete baseline walking/running/jumping/falling/swimming behaviour required by the Movement PDD.
- Harden client-authoritative/server-validated movement.
- Validate correction behaviour under latency.
- Ensure movement interacts correctly with combat and world streaming.

### Combat

Complete the reusable combat substrate:

- hard targeting;
- range/facing/line-of-sight validation;
- auto-attacks;
- cast/channel execution;
- GCD and cooldowns;
- damage/healing resolution;
- hit/crit/avoidance/mitigation;
- auras and periodic effects;
- interrupts;
- crowd-control representation;
- threat;
- death and resurrection baseline;
- combat log and essential feedback.

### NPCs and AI

- Data-driven NPC definitions.
- Behaviour Definitions.
- perception/aggro;
- threat-driven target selection;
- melee/ranged/caster baseline behaviours;
- navigation and positioning;
- leash/reset/evasion;
- spawn/despawn/respawn;
- loot source integration.

### Items

- inventory;
- equipment;
- item requirements;
- durability;
- authored loot tables;
- basic loot ownership;
- vendors/repair where required for the loop;
- persistence.

### UI

Provide the minimum complete player-facing interface for the slice:

- login/character selection;
- HUD;
- target frame;
- action bars;
- cast bars;
- auras;
- combat text/log;
- inventory;
- equipment;
- character statistics;
- tooltips;
- basic settings.

## Vertical-slice content

Use a deliberately constrained content set:

- one small playable region;
- one settlement or service area;
- several ordinary creature archetypes;
- at least one elite encounter;
- enough authored items to exercise equipment progression;
- enough abilities to exercise the combat architecture;
- a short progression path rather than a full levelling experience.

## Exit milestone — Playable MMORPG Loop

A player can log in, enter a streamed multiplayer world, fight server-authoritative NPCs, gain progression, obtain/equip loot, die/recover, use abilities and retain all meaningful state after relogging.

The vertical slice must be playable as a game rather than as disconnected system demonstrations.

---

# Phase 3 — World Runtime and Content Pipeline

## Goal

Prove that Ninth Age can build and run the large continuous world it is designed around.

## Work

### World runtime

Complete/generalise the World Runtime and Instancing PDD architecture:

- authoritative double-precision world position;
- floating origin;
- origin-cell transitions;
- 256 × 256 world-tile streaming;
- additive environment scenes;
- actor interest independent from environment streaming;
- seamless tile boundaries;
- seamless public interiors;
- private seamless instance support;
- detached-map instance support;
- instance identity and lifecycle;
- group-aware transitions;
- reconnect into the correct runtime context.

### Multi-world server hosting and Master Server integration

Implement the distributed **service topology**, without distributing any single world's simulation:

- operate multiple distinct World Server processes on **separate physical machines**, exactly one persistent `WorldID` per process/machine, with every map and instance of that world owned locally;
- resolve permanent world IDs and world metadata through the Master Server's central registry rather than the temporary Stage 1.2 launch-generated GUIDs;
- implement authenticated World Server registration, heartbeat/availability and safe withdrawal from world selection;
- provide Master Server-backed world discovery, explicit player world selection, admission authorisation and routing to the selected World Server;
- implement authorised cross-world character transfer with preserved persistent gameplay state, exactly one active account session/character actor and failure-safe source/destination handoff;
- validate independent world restarts/failures without cross-world actor leakage or duplicate sessions.

**Non-goals:** server-to-server simulation-region handoff, a world split over several machines, separate dungeon/instance servers and a Master Server simulation loop.

### World authoring

Productionise the World Editor and associated tooling:

- terrain generation/import;
- terrain-tile placement;
- mesh-overlay workflow;
- biome/zone authoring;
- environment-object chunk authoring;
- spawn authoring;
- NPC/service placement;
- interior entrances/transitions;
- navigation generation;
- validation of Addressable scene/chunk metadata.

### Presentation

- Day/night cycle.
- Weather foundation.
- lighting/atmosphere compatible with the Graphical Approach PDD;
- terrain and environment LOD;
- vegetation/prop density rules;
- VFX/SFX distance/culling foundations.

### Performance budgets

Expand, tune and enforce the Phase 1 budgets against authored-zone density for:

- loaded world tiles;
- visible actors;
- server actor count;
- AI update cost;
- network bandwidth;
- CPU frame time;
- GPU frame time;
- memory;
- Addressable load/unload churn.

## Exit milestone — One Complete Zone

A representative zone can be traversed continuously, including settlement, wilderness and at least one seamless interior, with stable world streaming, floating origin, actor interest and representative visual density. At least two independent World Servers on separate machines can register with the Master Server, appear in world selection and support an authorised state-preserving cross-world transfer while each retains all its own maps/instances.

---

# Phase 4 — PvE Content Systems

## Goal

Turn the core combat/world technology into a real cooperative PvE game.

## Work

### Quests and narrative

- quest definitions and state;
- objective types;
- acquisition/completion;
- shared/group credit;
- rewards;
- dialogue;
- NPC interaction;
- world-state conditions;
- quest persistence;
- quest log/tracking UI.

### Factions and reputation

- faction definitions;
- hostility/friendliness;
- reputation progression;
- faction rewards/services;
- persistence and UI.

### Groups

- parties;
- invitations;
- leadership;
- party visibility;
- markers;
- ready checks where required;
- shared credit;
- group loot modes;
- group persistence/rejoin behaviour.

### Dungeon runtime

- private five-player instance creation;
- entry through world-connected entrances;
- group routing;
- disconnect/rejoin;
- checkpoint/reset behaviour;
- wipe recovery;
- instance cleanup;
- dungeon lockout/reward foundations.

### Encounter framework

- Encounter Definitions;
- encounter state;
- boss phase/state transitions;
- encounter reset;
- scripted mechanics layered over reusable AI;
- encounter telemetry/logging.

## Exit milestone — Five-Player Dungeon

Five players can form a party in the open world, enter a physically grounded dungeon instance, complete multiple encounters and bosses, receive/distribute loot, leave/rejoin correctly and retain progression.

---

# Phase 5 — Economy, Professions and Social Backbone

## Goal

Add the systems that turn a multiplayer RPG into a persistent social world.

## Work

### Crafting and gathering

Implement the Crafting PDD:

- gathering skills;
- profession slots;
- recipes;
- profession progression;
- exact-recipe mastery;
- craftsmanship tiers;
- cooperative crafting;
- profession UI;
- persistence.

### Economy

Implement the Economy PDD:

- currencies;
- vendors;
- player trade;
- economic sinks;
- bank/storage;
- market/auction system where specified;
- transaction validation;
- economic auditability.

### Communication

- Say/Yell/emotes;
- whispers;
- party/raid/guild chat, including Master Server-routed cross-world delivery where membership spans worlds;
- General/Trade/LFG channels scoped to one WorldID, not a global Master Server broadcast;
- custom channels;
- rich links;
- local history;
- spam/flood controls;
- reporting context;
- blocks;
- cross-world presence, permissions and message routing through the Master Server rather than direct World Server-to-World Server chat links.

### Friends and guilds

- account-level friends;
- blocks;
- guild identity/membership;
- ranks/permissions;
- guild chat;
- guild bank/treasury;
- audit log;
- guild hall ownership/rent foundations where required.

## Exit milestone — Persistent Social Economy

Players can gather/craft/trade, communicate, form persistent social relationships and guilds, and participate in an economy whose important transactions are authoritative and persistent.

---

# Phase 6 — Broad World Content

## Goal

Scale from one complete zone and one dungeon into a convincing persistent world without changing the core pipelines.

## Work

### World expansion

- multiple authored zones and biomes;
- settlements;
- transport networks/fast travel as designed;
- caves/interiors;
- exploration rewards;
- rare NPCs;
- ambient populations;
- profession resources;
- zone-specific factions and quests.

### Open-world PvE

- elite areas;
- encounter chains;
- open-world events;
- world bosses;
- contribution/reward rules;
- server-wide or region-wide event state where designed.

### Character-content breadth

- full intended playable class roster foundations;
- specialisations;
- talent trees;
- class trainers;
- ability progression;
- broader itemisation;
- equipment sets;
- gems/enchantments;
- consumables.

### Dungeon breadth

- additional five-player dungeons;
- varied encounter archetypes;
- profession interactions;
- optional bosses/routes;
- normal difficulty content coverage.

## Exit milestone — World Alpha

The game contains enough interconnected zones, class gameplay, quests, items, professions and group content to support sustained multiplayer play without relying on developer-only test content.

---

# Phase 7 — PvP and Endgame Systems

## Goal

Implement the systems that depend on a stable combat, progression, world and social foundation.

## Work

### PvP

- opt-in PvP rules for Normal worlds;
- permanent open-world flag rules for PvP worlds;
- faction and free-for-all relationship rules;
- duels;
- contest-zone objectives;
- honorable-kill validation;
- anti-repeat-kill rules;
- Honor;
- seasonal 14-rank progression;
- PvP-specific balance modifiers where required;
- runtime hooks for future battlegrounds/arenas.

### Maximum-level progression

- level-60 progression end state;
- non-level progression;
- Legacy/account-wide progression where defined;
- endgame faction/economic goals;
- max-level crafting/item progression.

### Raid foundation

- raid groups;
- larger encounter scaling;
- raid instance/runtime rules;
- raid lockouts/rewards;
- representative raid encounter.

## Exit milestone — Endgame Alpha

Maximum-level characters have durable PvE, social/economic and PvP goals, and the runtime has proven it can support content above the five-player dungeon scale.

---

# Phase 8 — Alpha Hardening

## Goal

Turn the feature-complete game architecture into a robust service.

## Work

### Scale and performance

Extend Phase 1 benchmarking and hardening to production-representative scale:

- multi-client load testing;
- actor-density testing;
- AI stress testing;
- network bandwidth profiling;
- interest-management validation;
- persistence concurrency tests;
- world-streaming soak tests;
- memory leak/load-unload testing;
- headless-server profiling.

### Correctness and security

- server-authority audit;
- movement exploit testing;
- combat validation audit;
- inventory/economy duplication testing;
- permission/ownership tests;
- persistence transaction failure tests;
- malformed RPC/request handling;
- rate limiting where required.

### Reliability

- reconnect/recovery;
- server restart recovery;
- database backup/restore;
- migration rehearsal;
- instance cleanup;
- world-state recovery;
- Master Server unavailability/recovery, world-registration/heartbeat expiry, inter-server message failure and cross-world transfer interruption without duplicate character authority;
- graceful failure when dependencies are unavailable.

### Player experience

- full input rebinding;
- controller architecture;
- UI scaling;
- accessibility options;
- subtitle/caption support;
- graphics settings;
- audio settings;
- onboarding polish;
- error/message consistency.

## Exit milestone — Closed Alpha Ready

A representative production environment can host sustained multiplayer sessions with monitored performance, reliable persistence and no known architecture-level blockers to content completion.

---

# Phase 9 — Beta and Release Readiness

## Goal

Finish content, balance and operations without changing fundamental architecture.

## Work

### Content completion

- launch world/zone coverage;
- launch class/spec/talent coverage;
- launch quests and narrative;
- launch dungeons;
- launch itemisation;
- launch professions/economy;
- launch faction/reputation content;
- launch social systems;
- launch endgame/PvP scope selected for release.

### Balance

- levelling pace;
- class performance;
- dungeon difficulty;
- encounter tuning;
- item progression;
- economy sources/sinks;
- profession value;
- PvP reward/balance curves.

### Release operations

- production Addressables/CDN flow;
- patch/update tests;
- immutable release manifests;
- rollback rehearsal;
- database migration rehearsal;
- maintenance workflow;
- monitoring/alerting;
- crash/error reporting;
- release build automation;
- dedicated-server deployment automation.

### QA

- regression suite;
- multiplayer compatibility testing;
- save migration testing;
- content validation;
- hardware/performance matrix;
- latency/loss testing;
- long-duration soak testing.

## Exit milestone — Release Candidate

No unresolved architectural migration is required for launch. Remaining work is limited to defects, balance, content corrections and release operations.

---

# Phase 10 — Live Service

## Goal

Operate and expand Ninth Age without destabilising the production world.

## Work

- content hotfixes through the approved live-content path;
- new zones;
- new dungeons/raids;
- new world events;
- additional class/spec/talent content where designed;
- new profession/economic content;
- structured PvP expansion;
- seasonal PvP progression;
- guild/social expansion;
- performance/scaling improvements;
- schema/content migrations;
- telemetry-guided balance changes.

Production changes follow the immutable Release State and compatibility rules in the Live Content and Versioning PDD.

---

# 4. Cross-Phase Workstreams

The following continue throughout the roadmap rather than belonging to one phase.

## 4.1 Design

- Resolve open decisions before implementation depends on them.
- Keep subsystem PDDs authoritative.
- Reconcile PDD conflicts explicitly.
- Keep Class Design and content-specific class documents ahead of class implementation.

## 4.2 Testing

- Add regression tests with every corrected defect.
- Prefer system/integration tests for cross-boundary gameplay.
- Test both graphical-client and headless-server execution.

## 4.3 Tooling

Any content type expected in quantity should have authoring and validation tools before mass content production begins.

Priority tooling includes:

- world/zone authoring;
- NPC/behaviour definitions;
- encounters;
- quests/dialogue;
- items/loot;
- abilities/talents;
- vendors;
- crafting/recipes;
- factions/reputation.

## 4.4 Performance

Performance budgets should become stricter as representative content becomes available. Optimisation must target actual gameplay scenes and server workloads.

## 4.5 Documentation

Update:

- C# Architecture when architecture changes;
- PDDs when product behaviour changes;
- this roadmap when dependencies or milestone scope materially change.

---

# 5. Milestone Summary

| Phase | Milestone |
|---|---|
| 0 | Stable Foundation |
| 1 | Durable Character — foundation implementation closed (1 Nov 2026); operations and stress qualification deferred |
| 2 | Playable MMORPG Loop |
| 3 | One Complete Zone |
| 4 | Five-Player Dungeon |
| 5 | Persistent Social Economy |
| 6 | World Alpha |
| 7 | Endgame Alpha |
| 8 | Closed Alpha Ready |
| 9 | Release Candidate |
| 10 | Live Service |

---

# 6. Immediate Priority Order

The next implementation work is **Phase 2 — Core Playable Vertical Slice**, using the simulation, spatial, replication, resource-lifetime, durable-persistence, session and release-compatibility foundations accepted in Phase 1.

The former Stage 1.10 (operations/regression/CI) and 1.11 (integrated stress/soak/capacity qualification) remain separately deferred and can be scheduled later by owner decision; they are **not** gates blocking Phase 2. Preserve their workload/budget evidence requirements and address any newly confirmed foundational defects as they arise. Post-Phase-1 editor menu issue #440 remains independently open.
