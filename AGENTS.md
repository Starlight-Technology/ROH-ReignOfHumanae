# AGENTS.md

## 0. Development mission and agent operating contract

**Read [PLAN.md](PLAN.md) first.** It is the living roadmap, scope, priorities, acceptance criteria and handoff record for the playable ROH alpha and Living World Engine. This file defines mandatory engineering rules. [AGENT.md](AGENT.md) is a legacy reference; if it conflicts, follow this file and the current code. Read scoped instructions when present. Ask Rodrigo for creative, production, destructive or consequential changes; do not silently alter the game's vision.

### Current priorities

- Build a small, end-to-end playable MMORPG region before expanding the entire world: login/character selection, authoritative multiplayer, exploration, combat, loot/inventory, XP/quest, persistent player housing, and a first Demon Architect. Use the vertical slice acceptance checklist and task IDs in PLAN.md.
- Roughly 80% of development effort goes to ROH; the other 20% is for gradual, isolated Nebula experiments. **Nebula is not production-ready and must not block ROH.** Do not require it to build, run, play or deploy the game.
- Codex, OpenCode and Claude Code are interchangeable professional developer agents. **Only one professional agent may actively modify the project at a time.** Do not automatically delegate or start other paid agents. Nebula may run small read-only/test tasks concurrently only in an isolated clone/worktree and disposable development environment. Never share an active branch, Unity scene or database between writers.
- Preserve the original Humanæ lore, four races (Human, Elf, Dwarf, Demon), and original assets. Anime/game influences are inspirations, not specifications to reproduce. Ask for unknown canonical details instead of inventing facts. Prioritize playable features, not speculative breadth.
- This repository already contains `src/Unity/ROH.WorldBuilder`; read its README and implementation before changing terrain generation. Extend the existing package’s deterministic terrain, biome, vegetation, water, cave and NavMesh capabilities; do not build a competing generator. Inspect `src/Service/ROH.Service.World` before adding a new world service. The architecture in PLAN.md is proposed and must be implemented incrementally.

### How to work on a task

1. Inspect the current branch/status, task IDs and recent commits/PRs; read the affected files, tests and nested instructions. Do not discard local changes or assume documentation proves a feature works.
2. Select the highest-priority ready item in PLAN.md; make an isolated branch or worktree from the current authorized base; use a short plan with scope, tests, expected result and blockers. Use a distinct branch for Nebula experiments.
3. Implement the smallest complete, testable increment with existing C# conventions; reuse domain services/contracts, avoid unnecessary dependencies or wholesale rewrites. For broad tasks, deliver and verify several bounded increments in sequence.
4. Run focused checks, then relevant build/integration tests. On Unity changes, run Unity EditMode/PlayMode or a real client when available; a C# project build is not proof of Unity scene, HDRP or IL2CPP correctness. Test two clients for multiplayer/persistence; record exact commands, logs/results and blockers. Do not claim a check ran if it did not.
5. Review the diff for correctness, ownership/security, backward compatibility, race conditions, performance, generated files and unexpected changes. Work through failed tests with a bounded repair loop; stop and report repeated blockers, limits of usage/time or missing environment/decision rather than hiding errors.
6. Update the PLAN.md progress record or associated issue/PR with task ID, observable evidence, changed behavior, limitations and next steps. Mark done only when acceptance criteria are met; partial work remains in progress.
7. Create a local commit at the end of each completed stage after validation and diff review. Include only changes that belong to that stage. Push or publish a PR only when separately authorized. Never push directly to master, force-push, merge, close unrelated PRs, deploy production, delete data, change secrets or overwrite uncommitted work without explicit authorization. Leave clean handoff notes so the next professional agent can continue sequentially.

For a long authorized session, continue through independent ready tasks in priority order when the preceding increment is validated and scope/time/usage allow; do not wait for a new prompt after every trivial step. Stop at a genuine blocker, a required creative or high-risk decision, cancellation or the session budget. Do not run unbounded loops or make meaningless commits. Do not disable tests, fake success or widen permissions for convenience.

### Living World Engine invariants

- Development agents write code/tools; in-game NPC architects are **domain actors**, not shell/coding agents. Use a provider-agnostic planner with typed, bounded, validated commands; never execute arbitrary shell, filesystem paths, SQL, C# or editor scripting from runtime NPC/LLM output. Never give NPCs developer credentials or access to production admin APIs. Default to deterministic behavior if AI is off/unavailable.
- World state is server-authoritative. Client previews are untrusted; the server verifies identity, ownership, resource costs, bounds, permissions, collision/occupancy, rate limits, expected revision and idempotency. Preserve movement validation and WebSocket/gRPC compatibility.
- Use versioned, deterministic base-world data plus durable chunk state/patches and stable IDs for objects. Apply multi-chunk edits consistently; maintain revisions, recovery, audit and rollback. Redis is cache, not durable truth. Explicitly design transactional/reservation boundaries for costs and writes spanning databases.
- Share one validated construction pipeline for players and NPCs. NPC territory authority must not silently override player property. Development mode allows reviewed previews/exports; live mode respects economy, ownership, quotas and moderation. Large or irreversible changes need approval. An offline provider must not stop the game.
- Keep generation incremental, seeded and reproducible. Test negative coordinates, chunk boundaries, rolling/base version changes, restart/reconnect, duplicate commands and race conditions. Budget streaming bandwidth, update collider/NavMesh in bounded batches and profile costs before increasing scale. Do not introduce voxel terrain as a prerequisite.
- Asset Architect (`ROH.Service.World/AssetArchitect`, `ROH.WorldBuilder` procedural core/Editor bridge, Site admin `/Manager/AssetArchitect/AssetArchitectManager`) is offline-first and deterministic: semantic catalog + resolver + persistent idempotent request queue + automatic validation. Territorial architects can only request/consume approved assets through typed bridge tools; generation, regeneration, approval, rejection and publication are developer-only. Never auto-publish generated assets, default third-party packs to `RedistributionAllowed=false`, run leftover executable/script content, or call paid/Blender/external providers without explicit configuration/authorization. Blender support is optional (`scripts/blender/roh_generate_model.py`, allow-listed args only). Distribution uses supervised published descriptors and SHA-256-verified AssetBundles; server state must store stable asset IDs/versions, not local Unity paths.
- Use Unity Editor APIs for asset/scene/prefab changes and preserve GUID/.meta references, materials and licensed assets. Use the existing UPM package, appropriate runtime/editor assembly boundaries and Unity version from ProjectVersion.txt. Do not include Library, Temp, Obj, logs, generated IDE projects or uncontrolled binary assets in commits; respect current tracked-file and Git LFS policy, do not delete legacy tracked files without approval.
- Build an Editor Bridge with explicit tool schemas, preview, validation, Undo/rollback and safe local execution. Start with deterministic APIs and CLI before adding MCP or an LLM. Separate tool catalog for developer-only operations (build, scene save) and runtime NPC operations. Assets must resolve through approved catalog IDs.
- Never run an LLM per frame or depend on its output for validated gameplay. Prefer state machines/Utility AI/behavior trees for moment-to-moment NPC logic and tick-based abstract simulation in unloaded areas. Set limits, cancellation/fallback, and record decisions.

### Validation and environments

- Use repository `global.json` (.NET 10), initialize the Corona submodule, and inspect CI before changes: `git submodule update --init --recursive`.
- Backend known test project: `dotnet test src/Test/ROH.Test/ROH.Test.csproj`; shared launcher: `dotnet test src/Launcher/Application.Tests/ROH.Launcher.Application.Tests.csproj`. Use project-specific builds if platform MAUI workloads are absent. Preserve Avalonia and MAUI legacy projects; the current portable CI excludes MAUI only from its temporary runner solution.
- Unity project: `src/Unity/ReignOfHumanae.Unity`; use the installed version specified in ProjectSettings/ProjectVersion.txt, HDRP and .NET Standard 2.1/IL2CPP-compatible dependencies/serialization. Refer to package guide for the WorldBuilder. Never edit generated Assembly-CSharp.csproj as the primary means of integrating code.
- Run the heavyweight Unity Editor/builds/visual tests on the appropriate GPU-enabled workstation; lightweight server tasks and disposable databases may run on NebulaServer. Use no production credentials, tokens or real player datasets in tests. Respect local Podman/Docker restrictions; do not bypass sandbox/approval.
- Be honest about capabilities: the roadmap, UI, AI integrations and future tools are not implemented just because they are named. If hardware/SDK/Unity license, assets or runtime service are unavailable, record exact blockers and reproducible validation steps. Human playtest and approval are required for alpha/release.

## 1. Project Overview

**ROH - Reign Of Humanae** is an original MMORPG built on a modular .NET backend, Unity client and development tools.

This repository contains multiple projects:
- Gateway: API gateway that forwards HTTP and gRPC calls to backend services
- APIs: Minimal APIs implementing business logic for account, login, versioning, and more
- Services: Backend services exposing gRPC endpoints consumed by the gateway
- Blazor Server: Admin and dashboards UI
- Common libraries: Shared utilities, contracts, models, and mapping
- Database contexts: PostgreSQL and MongoDB contexts
- Unity game client and reusable ROH.WorldBuilder UPM package
- Test projects

**Problem solved**: Provides the backend infrastructure for a multiplayer game with player management, authentication, real-time communication, and data persistence.

**Current status**: Work in progress. Active development.

## 2. Repository Structure

```
/ (root)
├── compose.yml          # Docker Compose for PostgreSQL, MongoDB, and services
├── src/                # Main source code
│   ├── Api/            # ASP.NET Core minimal APIs
│   │   ├── ROH.Api.Account/
│   │   ├── ROH.Api.Login/
│   │   ├── ROH.Api.Player/
│   │   ├── ROH.Api.Version/
│   │   ├── ROH.Api.VersionFiles/
│   │   ├── ROH.Api.Log/
│   │   └── ROH.Api.WorldSync.Player/
│   ├── Common/           # Shared libraries
│   │   ├── ROH.Contracts/   # gRPC protos, MessagePack
│   │   ├── ROH.Utils/       # Utilities, Newtonsoft.Json
│   │   ├── ROH.Models/      # Response models
│   │   ├── ROH.StandardModels/ # Domain models
│   │   ├── ROH.Mapper/      # AutoMapper profiles (ROH.Mapping project)
│   │   └── ROH.Protos/      # Protobuf definitions
│   ├── Database/         # Entity Framework contexts
│   │   ├── ROH.Context.Account/
│   │   ├── ROH.Context.Player/
│   │   ├── ROH.Context.Player.Mongo/
│   │   ├── ROH.Context.File/
│   │   ├── ROH.Context.Log/
│   │   ├── ROH.Context.Version/
│   │   └── ROH.Context.Item/
│   ├── Gateway/          # API gateway (ports 9001/9002)
│   ├── Service/          # gRPC services
│   │   ├── ROH.Service.Account/
│   │   ├── ROH.Service.Authentication/
│   │   ├── ROH.Service.Player/
│   │   ├── ROH.Service.Player.WebSocket/
│   │   ├── ROH.Service.Player.Grpc/
│   │   ├── ROH.Service.WebSocket/
│   │   ├── ROH.Service.File/
│   │   ├── ROH.Service.Log/
│   │   ├── ROH.Service.Version/
│   │   └── ROH.Service.Exception/
│   ├── Test/             # xUnit unit tests
│   ├── Launcher/         # Avalonia launcher, shared application, legacy MAUI
│   ├── Unity/            # ReignOfHumanae.Unity and ROH.WorldBuilder
│   ├── Site/             # Blazor Server app
│   └── Worker/           # Background worker service
├── docker/               # Docker configurations
├── .devcontainer/        # Dev container config
├── tests/                # Test projects
├── updateFiles/          # Update files directory
├── ReignOfHumanae.sln    # Visual Studio solution
└── README.md             # Project overview and license
```

**Responsibilities**:
- `src/Api/*`: HTTP APIs with Swagger, minimal APIs
- `src/Gateway/ROH.Gateway`: Entry point, routing, authentication, WebSockets
- `src/Service/*`: Business logic, gRPC services
- `src/Database/*`: EF Core contexts and repositories
- `src/Common/*`: Shared libraries and utilities
- `src/Test/ROH.Test`: Unit tests
- `src/Launcher/`: Desktop/Mobile UI clients
- `src/Site/ROH.Site/`: Blazor admin UI
- `src/Unity/ReignOfHumanae.Unity/`: Unity game client (Unity 6 HDRP)
- `src/Unity/ROH.WorldBuilder/`: shared world-authoring UPM package

## 3. Architecture

**Layers**:
1. **Presentation**: Blazor Server, Maui, Avalonia, Unity clients
2. **API Layer**: Minimal ASP.NET Core APIs (Controllers, gRPC endpoints)
3. **Gateway**: Single entry point, authentication, routing, WebSocket management
4. **Service Layer**: Business logic, gRPC services
5. **Database Layer**: Entity Framework Core (PostgreSQL) and MongoDB

**Key components**:
- **Gateway** (`src/Gateway/ROH.Gateway`): Listens on ports 9001 (HTTP/1.1+HTTP/2) and 9002 (HTTP/2 only). Handles authentication via JWT, routes to backend services, supports gRPC-Web for Unity clients. Uses WebSockets for real-time communication.
- **APIs** (`src/Api/*`): Individual minimal APIs for account, login, player, version, version files, log. Each exposes Swagger/OpenAPI documentation.
- **Services** (`src/Service/*`): gRPC services for account, player, world, file, log, version, authentication, exception handling.
- **Database contexts**: 
  - `ROH.Context.Player` / `ROH.Context.Player.Mongo`: PostgreSQL and MongoDB player data
  - `ROH.Context.Account`: PostgreSQL account data
  - `ROH.Context.File`, `ROH.Context.Log`, `ROH.Context.Version`: Additional data contexts
- **Common libraries**:
  - `ROH.Contracts`: gRPC protos, MessagePack serialization
  - `ROH.Utils`: Utilities, JSON handling
  - `ROH.Models`: Response DTOs
  - `ROH.StandardModels`: Domain models
  - `ROH.Mapping`: AutoMapper profiles

**Data flow**:
1. Client → Gateway (JWT auth, WebSocket upgrade)
2. Gateway → Services (gRPC)
3. Services → Database (EF Core PostgreSQL / MongoDB)
4. Responses flow back through the same path

For realtime movement, the Gateway checks the first sample against the session spawn or restored transform. PlayerSync validates subsequent samples against live state or the MongoDB position after eviction. NearbyPlayerPublisher distributes positions within a world. PlayersPersistenceService is in-process, so test the single-instance path before assuming distributed behavior.

In the development smoke host, RealtimeChunkSandbox binds current authenticated Gateway sessions to ChunkSandbox for one server-assigned plot. ChunkRepository stores snapshots and placement receipts in one MongoDB document. TrySaveAsync imports snapshots only before the first placement. ChunkReplica consumes snapshots or contiguous additions. The smoke host and the explicitly enabled Development ChunkSandbox supply IRealtimeSandboxHandler. It sends MessagePack pages of up to 256 objects over the authenticated sockets. ChunkTransfer applies complete responses in order. The default Gateway has no sandbox handler or public chunk events.

Territorial planning is disabled by default. Only a Development Site with world admin access configured and `ROH_ARCHITECT_SANDBOX_WORLD` set runs ArchitectWorker. It checks up to eight eligible settlements every minute in one flat sandbox (base/generator/catalog 1, 256 m chunks, seed 42). The worker only saves previews in world_settlements. A world admin can reject or explicitly approve a founding plan. Approval requires a replica set, revalidates ownership, footprints, resources and chunk revision, and commits the review with both NPC placements through ArchitectExecutor and BuildingPipeline in one transaction. Applied and rejected proposals are terminal. Do not schedule economic ticks or enable production mutations through this worker.

The Site initializes Asset Architect on authorized use and recovers interrupted work. An administrator listed in `ROH_ASSET_ARCHITECT_ADMIN_IDS` can explicitly process pending requests (up to ten per click). Review and publication remain separate human actions. Asset requests use a stable ID derived from the requester and idempotency key. Use `TryCreateRequestAsync` for submission so competing instances cannot overwrite an existing request. Only the successful insert writes the creation audit, in a separate operation. Processing and review locks remain local to each instance. Recovery and publication read pages ordered by request ID and update each request only if its status still matches. Publication applies only to the explicitly authorized asset ID and version. Publishing a distribution catalog is also an explicit admin action; catalogs include only `Published` assets, are stored under the normalized platform, and record bundle metadata/hashes without uploading files or fetching remote URLs.

The Site's `/Manager/World/WorldManager` checks a signed JWT and the separate `ROH_WORLD_ADMIN_IDS` account allowlist on every read and write. The development signing key is refused. The panel uses only `ROH_MONGO_WORLD_CONNECTION_STRING` and `ROH_MONGO_WORLD_DATABASE` (default `ROHWorld`). Settlement pauses and resumptions update the control revision, operator and timestamp atomically for one world, base version and settlement. A paused settlement rejects new tick leases. Current leases may finish. Resuming does not schedule work.

ArchitectExecutor checks the mutation ID derived from plan ID, seed and step index. BuildingPipeline verifies the original actor, role and command fingerprint on replay. New architect placements carry a server-assigned plan ID and step index in the structure document. Explicit rollback finds active structures for the world, base version, owner and plan in reverse step order, up to 16 per call. A fresh executor can retry after a restart without rebuilding the plan. Legacy structures without plan metadata still require an exact receipt replay to register them locally for rollback. Administrative placements incur no resource debit and generate no material refund on removal, even when an NPC initiates rollback.

The isolated realtime smoke host also supplies one WorldActionHandler. The normal Gateway does not register it. The handler serializes actions in one process for configured player characters and checks the current socket, restored world and last server-accepted transform. It accepts placement preview and execution, combat, quest acceptance and turn-in, equipment and character reads. Terrain, architect and consumable events are not routed. WorldActionService.InitializeAsync seeds disposable data before sockets open. BuildingPipeline and GameplayEngine use their own MongoDB stores, separate from ChunkSandbox. In the test host only, Smoke.Sync for (0, -1) reads the flat placement-only plot from the building store under the same gate and returns snapshots or contiguous additions. Smoke.Place is denied on that plot. Do not assume distributed atomicity, push updates or Unity integration.

The realtime smoke script starts one disposable MongoDB replica set member on loopback and waits for primary election. WorldActionsOptions.CreateService opts BuildingPipeline and GameplayEngine into MongoDB transactions. Construction validates state and commits wallet changes, chunk revision, structure and receipt in one session. A combat transaction covers the target, character (including loot and quests) and attack receipt. If a respawn tick was missed, a new valid attack resolves that target’s persisted deadline using server time. Replays and rejected attacks do not change the target. Equipment, quest changes, consumable use and respawn ticks also use scoped sessions in this mode. Only the existing allowlisted events reach the smoke sockets. Never silently downgrade to standalone writes on failure. Standalone repository callers retain the original nontransactional behavior. The world-only restart script exercises that compatibility path.

The .NET smoke clients feed complete replicas to the Unity client's ChunkPrefabLoader scheduling code with in-memory instances. The UnityChunkPrefabs adapter binds approved local GameObjects and checks colliders. Its isolated PlayMode tests run separately from the network smoke. MainWorld does not yet bind the loader to the socket.

**Communication**:
- Version ZIP uploads use authenticated multipart POSTs from the Site through the Gateway to VersionFiles. Both endpoints use `src/Common/VersionFiles/BuildZipUpload.cs` to read one `file` and the same nonempty `versionGuid` from the form or legacy query. Analysis and confirmation remain separate requests.
- **gRPC**: Between services and gateway (HTTP/2)
- **WebSockets**: Real-time player position, chat (port not explicitly defined, configured in code)
- **HTTP**: Between APIs and gateway, client ↔ gateway
- **MessagePack**: Serialization for WebSocket messages

## 4. Technology Stack

| Area | Technology |
|------|-----------|
| Language | C# |
| Framework | .NET 10.0 (primary); .NET Standard 2.1 for Unity-compatible shared libraries; verify specific project TFMs |
| Runtime | .NET 10.0 |
| Web Framework | ASP.NET Core Minimal APIs |
| gRPC | Grpc.AspNetCore, Grpc.Core |
| Database 1 | PostgreSQL (via Npgsql.EntityFrameworkCore.PostgreSQL) |
| Database 2 | MongoDB (via MongoDB.Driver) |
| Serialization | System.Text.Json, Newtonsoft.Json, MessagePack |
| Authentication | JWT (System.IdentityModel.Tokens.Jwt) |
| Validation | FluentValidation |
| Testing | xUnit, Moq, coverlet |
| Containerization | Docker/Podman where supported, Compose |
| Game engine | Unity 6 HDRP, IL2CPP; pin to ProjectVersion.txt |
| Launcher | Avalonia + shared application; MAUI legacy |
| Build | .NET MSBuild, Visual Studio Solution |

## 5. Development Environment

**Requirements**:
- .NET 10.0 SDK
- Docker and Docker Compose (for PostgreSQL and MongoDB)
- Visual Studio 2022 or VS Code with C# extension

**Tools**:
- `dotnet` CLI for build/test/restore
- `docker` and `docker-compose` for services
- `dotnet-ef` (Entity Framework tools, installed in devcontainer)
- `mongosh` for MongoDB management

**Dev container** (`.devcontainer/devcontainer.json`):
- Builds from `mcr.microsoft.com/devcontainers/dotnet:10.0`
- Installs `dotnet-ef` and `dotnet-aspnet-codegenerator` globally
- Includes C# and Docker extensions
- Uses host networking (`--network=host`)
- Restores packages on creation (`dotnet restore`)

**Environment variables** (from Docker Compose and project secrets):
- `ROH_KEY_TOKEN`: JWT signing key supplied through the environment.
- Database connection strings configured per-service in `appsettings.json` and Docker environment variables
- `DOTNET_SYSTEM_NET_HTTP_SOCKETSHTTPHANDLER_HTTP2UNENCRYPTEDSUPPORT`: "true" (enables HTTP/2 in gRPC/WebHandler)

**Services to run locally**:
- PostgreSQL (port 5432)
- MongoDB (port 27017)
- Gateway (ports 9001/9002)
- APIs (various ports 9102-9105)
- Blazor app (port 9010)

## 6. Build

**Restore dependencies**:
```bash
dotnet restore
```

**Build solution**:
```bash
dotnet build ReignOfHumanae.sln
# Or build individual projects:
dotnet build src/Api/ROH.Api.Account/ROH.Api.Account.csproj
dotnet build src/Gateway/ROH.Gateway/ROH.Gateway.csproj
dotnet build src/Test/ROH.Test/ROH.Test.csproj
```

**Publish**:
```bash
dotnet publish src/Api/ROH.Api.Account/ROH.Api.Account.csproj -c Release -o ./publish/account
dotnet publish src/Gateway/ROH.Gateway/ROH.Gateway.csproj -c Release -o ./publish/gateway
```

**Docker build** (from compose.yml):
- Gateway: `./src/Gateway/ROH.Gateway/Dockerfile`
- APIs: Various Dockerfiles under `src/Api/*`
- Blazor: `./src/Site/ROH.Site/ROH.Site/Dockerfile`

## 7. Run

**Start all services with Docker Compose**:
```bash
docker-compose up -d
# Or using the file name:
docker compose up -d
```

**Start individual services**:
- Gateway: `dotnet run --project src/Gateway/ROH.Gateway/ROH.Gateway.csproj`
- Account API: `dotnet run --project src/Api/ROH.Api.Account/ROH.Api.Account.csproj`
- Player API: `dotnet run --project src/Api/ROH.Api.Player/ROH.Api.Player.csproj`
- MongoDB: `docker start ROH.MongoDB` or via compose
- PostgreSQL: `docker start ROH.PostgreSQL` or via compose

**Gateway ports**:
- 9001: HTTP/1.1 and HTTP/2
- 9002: HTTP/2 only

**API ports** (defined in compose.yml and each project's Kestrel configuration):
- Account: 9102
- Login: 9103
- Version: 9101
- VersionFiles: 9100
- Log: 9104
- Player: 9105

**Blazor app**: Port 9010

**Authentication**:
- JWT tokens issued by `ROH.Service.Authentication.AuthService`
- Validated by Gateway and APIs using the `ROH_KEY_TOKEN` environment variable
- Token issuer: "ROH.Services.Authentication.AuthService"
- Token audience: "ROH.Gateway"

## 8. Testing

**Test framework**: xUnit (Version 2.9.3)

**Test project**: `src/Test/ROH.Test/ROH.Test.csproj`

**Testing setup**:
- Target framework: .NET 10.0
- Test adapter: `xunit.runner.visualstudio`
- Code coverage: coverlet (`coverlet.msbuild`, `coverlet.collector`)
- In-memory database for EF Core tests: `Microsoft.EntityFrameworkCore.InMemory`

**Test categories** (located in `src/Test/ROH.Test/`):
- `Account/` - User service tests (LoginServiceTest, UserServiceTest, AccountServiceTest)
- `Authentication/` - JWT token tests (AuthServiceTest)
- `Realtime/` - Chat, session and two-client smoke tests
- `World/` - Manifest, prefab catalog, chunk persistence, placement, replay and replica tests
- `Version/` - Game version service tests
- `Player/` - Player position service tests
- `GameFile/` - Game file service tests

**Running tests**:
```bash
dotnet test src/Test/ROH.Test/ROH.Test.csproj
# Include disposable loopback PostgreSQL and MongoDB, restart both and rerun
bash scripts/roh-realtime-smoke.sh --restart -c Release
# Run isolated chunk prefab and physics tests with the Unity Editor from ProjectVersion.txt
bash scripts/roh-unity-chunks.sh
# With verbose output:
dotnet test --verbosity normal
# With coverage:
dotnet test src/Test/ROH.Test/ROH.Test.csproj --collect:"XPlat Code Coverage"
```

**Special notes**:
- Tests use Moq for mocking dependencies
- Tests use FluentValidation for model validation
- Some tests use `DefaultResponse` for API response testing
- Entity Framework InMemory provider used for database-independent tests
- `cancellationToken: CancellationToken.None` commonly used in test arrangements

## 9. Code Conventions

**Namespace organization**:
- `ROH.Service.Account` - Service implementations
- `ROH.Service.Account.Interface` - Service interfaces
- `ROH.Context.Account` - EF Core context
- `ROH.Context.Account.Interface` - Repository interfaces
- `ROH.Context.Account.Repository` - Repository implementations
- Similar patterns for Player, Service, etc.

**Dependency injection** (constructor injection):
- Services receive dependencies via constructor
- Interface-based programming (e.g., `IUserService`, `IAccountService`)
- Scoped lifetime for most services (`AddScoped`), singletons for configuration (`AddSingleton`)

**Async/await**: 
- All database and I/O operations use `async/await`
- Cancellation tokens propagated through call chains

**Error handling**:
- `IExceptionHandler` interface for consistent exception handling
- `DefaultResponse` class for standardized API responses
- Try-catch blocks in service methods with handler delegation
- HTTP status codes: 400 (BadRequest), 401 (Unauthorized), 404 (NotFound), 409 (Conflict), 500 (InternalServerError)

**FluentValidation**:
- Validators defined per model (e.g., `LoginModelValidator`, `UserModelValidator`)
- Applied via `IValidator<T>` in DI container
- Validation results checked before business logic

**AutoMapper**:
- `MapperConfiguration` created per API project
- Profiles defined in `ROH.Mapping` project
- Added as `AddSingleton` in `Program.cs`

**Protobuf/gRPC**:
- Protoc definitions in `ROH.Contracts/GRCPPLAYER/` and per-service protos
- `GrpcServices="Client"` or `"Server"` attribute on Protobuf Include
- Generated code used for gRPC communication

**JWT Authentication**:
- Token key from `ROH_KEY_TOKEN` env variable (32-char ASCII key)
- Issuer: "ROH.Services.Authentication.AuthService"
- Audience: "ROH.Gateway"
- Lifetime validated with `ClockSkew = TimeSpan.Zero`

## 10. Important Rules and Invariants

**Authentication/Authorization**:
- All API endpoints require valid JWT token (except public login/register)
- Gateway validates tokens on every request
- Token must have valid issuer and audience
- Passwords hashed using custom `SetPassword`/`VerifyPassword` methods

**Database**:
- Entity Framework Core migrations used for PostgreSQL schema updates
- MongoDB used for player position and real-time data
- Migrations must be applied on startup (`db.Database.Migrate()` in Program.cs)
- In-memory provider used for unit tests

**gRPC-Web**:
- Unity clients must use `YetAnotherHttpHandler` (Cysharp), NOT `Microsoft.GrpcWebHandler`
- gRPC-Web compatible handlers required for browser/Unity clients

**WebSocket**:
- KeepAlive interval: 15 seconds
- MessagePack serialization for binary messages
- Send locks per socket to prevent concurrent send issues

**Ports**:
- Default ports defined in compose.yml and project Program.cs
- Do not change ports without updating all related configurations

**User secrets**:
- Each API project has a `UserSecretsId` in .csproj
- Do not commit secret values to repository
- Use `dotnet user-secrets` for local development

## 11. Critical Areas

**1. Authentication (Gateway Program.cs:42-57)**:
- Location: `src/Gateway/ROH.Gateway/Program.cs`
- Sensitivity: JWT token validation; incorrect configuration breaks all authenticated endpoints
- Effects: All API calls fail without valid token; potential security vulnerability
- Validation: Test with valid/invalid tokens; verify `ROH_KEY_TOKEN` environment variable

**2. Database Migrations (Gateway Program.cs:79-84)**:
- Location: `src/Gateway/ROH.Gateway/Program.cs` and all API Program.cs files
- Sensitivity: `db.Database.Migrate()` called on startup; will fail if database schema out of sync
- Effects: Application crash on startup if migrations pending
- Validation: Ensure PostgreSQL migrations are up to date; use `dotnet-ef migrations`

**3. MongoDB Connection (compose.yml + APIs)**:
- Location: `compose.yml` and `src/Api/ROH.Api.PlayerSync.State/`
- Sensitivity: MongoDB connection string; wrong credentials or host breaks player sync
- Effects: Player position, real-time data unavailable
- Validation: Verify `ROH_Mongo_PLAYER_CONNECTION_STRING` and MongoDB container running

**4. gRPC Prototypes (ROH.Contracts)**:
- Location: `src/Common/ROH.Contracts/`
- Sensitivity: Proto definitions must match between server and client
- Effects: gRPC methods fail, deserialization errors
- Validation: Rebuild protobuf after changes; test gRPC calls

**5. Unity gRPC-Web (src/Unity/)**:
- Location: Unity client projects
- Sensitivity: Must use `YetAnotherHttpHandler`, not `GrpcWebHandler`
- Effects: Unity build fails to connect to gRPC services
- Validation: Check Unity client handler configuration

**6. Password handling (Service/ROH.Service.Account/UserService.cs)**:
- Location: `src/Service/ROH.Service.Account/UserService.cs`
- Sensitivity: `SetPassword` and `VerifyPassword` methods
- Effects: Authentication success/failure; security issue if implementation weak
- Validation: Review password hashing implementation; test login flow

## 12. External Dependencies

- **PostgreSQL**: Relational database for accounts, files, logs, versions
- **MongoDB**: Document database for player positions, real-time data
- **Docker**: Container orchestration (PostgreSQL, MongoDB, services)
- **.NET 10.0 SDK**: Runtime and build tools
- **Visual Studio 2022**: IDE for development (optional, CLI works too)

## 13. Configuration

**Configuration files**:
- `appsettings.json` - Per-project configuration (per API, Gateway)
- `appsettings.Development.json` - Development-specific overrides
- `compose.yml` - Docker service configuration

**Environment variables** (from compose.yml):
- `POSTGRES_USER`, `POSTGRES_PASSWORD` - PostgreSQL auth
- `ROH_KEY_TOKEN` - JWT signing key
- `ROH_DATABASE_CONNECTION_STRING_*` - Per-service PostgreSQL connections
- `ROH_MONGO_PLAYER_CONNECTION_STRING` - MongoDB player connection

**.env.example**: Not found in repository. Connection strings and secrets are managed via:
- Docker Compose environment variables
- User secrets (`dotnet user-secrets`)
- `appsettings.json` (not committed with real secrets)

## 14. Git and Contribution Guidelines

**Branch strategy**: Use the authorized current base (normally `master`) and short-lived, isolated feature/task branches. Follow section 0 and PLAN.md; review via PR before merging.

**Commit messages**: Use clear, scoped messages including task IDs where helpful. Commit locally at the end of each completed stage. Push only when separately authorized.

**Pull Requests**: Contributions welcome via PRs. Follow existing code style and include tests where possible (from README).

**CI/CD**: Read the current GitHub Actions workflows; use the .NET 10 SDK and recursive Corona checkout. CI must preserve actual Debug/Release validation where configured. Report Unity test coverage separately.

**Code style**: 
- EditorConfig supported (`.editorconfig` at root)
- `dotnet format` likely used (based on `<EnforceCodeStyleInBuild>True</EnforceCodeStyleInBuild>` in some projects)
- C# code conventions followed (implicit usings, nullable reference types)

## 15. Agent Guidelines

1. **Read existing code before modifying** - Understand the patterns, DI setup, and authentication flow
2. **Prefer small, isolated changes** - Each service/API has clear boundaries; modify one at a time
3. **Preserve APIs and contracts** - gRPC interfaces, API endpoints, and JWT configuration must remain compatible
4. **Do not introduce dependencies without need** - All packages tracked in .csproj files; adding new deps requires updating multiple projects
5. **Do not rewrite existing components** - If functionality works, extend rather than replace; services have specific interfaces
6. **Run relevant tests after changes** - Especially for authentication, database, and gRPC routes
7. **Do not alter production configurations** - Docker compose, environment variables, and secrets must not be changed without understanding impact
8. **Do not expose secrets** - `ROH_KEY_TOKEN`, connection strings, and user secrets must remain protected
9. **Do not remove code without verifying references** - Code may be referenced via proto contracts, DI, or project references
10. **Update documentation when architecture changes** - Any changes to ports, authentication, or data flow must be reflected in AGENTS.md
11. **Before modifying critical areas** (auth, database, gRPC), locate consumers and tests first
12. **Preserve HTTP protocol support** - Gateway supports both Http1AndHttp2 and Http2; API configurations must be consistent

## 16. Common Pitfalls

1. **HTTP/2 configuration**: Gateway and APIs must have `DOTNET_SYSTEM_NET_HTTP_SOCKETSHTTPHANDLER_HTTP2UNENCRYPTEDSUPPORT: "true"` for HTTP/2 support in Docker; forgetting this causes gRPC failures

2. **MongoDB connection**: `ROH_Mongo_PLAYER_CONNECTION_STRING` must include `?retryWrites=false&serverSelectionTimeoutMS=5000&connectTimeoutMS=10000`; missing parameters cause connection failures

3. **gRPC-Web for Unity**: Using `GrpcWebHandler` causes build errors in Unity; must use `YetAnotherHttpHandler` (Cysharp) instead

4. **JWT token key**: Configure `ROH_KEY_TOKEN` consistently across token issuers and validators. Keep the value out of source control.

5. **Database migrations**: Running `dotnet ef migrations add` without proper setup will fail; use `ROH.Context.*` projects with proper provider configuration

6. **Port conflicts**: Each API service has a default port (9100-9105, 9001-9002, 9010); changing one requires updating compose.yml, Program.cs, and potentially Dockerfiles

7. **FluentValidation integration**: Validators must be registered as `IValidator<T>` in DI container; forgetting to add `AddScoped<IValidator<UserModel>, UserModelValidator>` breaks model validation

8. **AutoMapper profiles**: Must be added to `MapperConfiguration` in each API's Program.cs; missing profiles cause null reference mappings

9. **Solution build order**: Solution has many projects; building individual projects may miss dependencies; prefer `dotnet build ReignOfHumanae.sln`

10. **WebSocket keepalive**: Gateway uses 15-second keepalive; short-lived connections may drop unexpectedly; ensure client handles reconnection

## 17. Useful Commands

# Restore
```bash
dotnet restore
# Or restore solution
dotnet restore ReignOfHumanae.sln
```

# Build
```bash
dotnet build                # Build all projects in solution
dotnet build src/Api/ROH.Api.Account/ROH.Api.Account.csproj  # Build specific API
dotnet build src/Gateway/ROH.Gateway/ROH.Gateway.csproj     # Build gateway
```

# Test
```bash
dotnet test                 # Run all tests in solution
dotnet test src/Test/ROH.Test/ROH.Test.csproj  # Run main test project
dotnet test --collect:"XPlat Code Coverage"  # Run with coverage
```

# Run
```bash
# Start all services via Docker Compose
docker-compose up -d

# Start gateway locally
dotnet run --project src/Gateway/ROH.Gateway/ROH.Gateway.csproj

# Start account API locally
dotnet run --project src/Api/ROH.Api.Account/ROH.Api.Account.csproj

# Start MongoDB
docker start ROH.MongoDB

# Start PostgreSQL
docker start ROH.PostgreSQL
```

# Format
```bash
dotnet format                # Format all code in solution
dotnet format src/Api/ROH.Api.Account/ROH.Api.Account.csproj  # Format specific project
```

# Docker
```bash
docker-compose up -d       # Start all services
docker-compose down        # Stop all services
docker ps                  # Check running containers
```
