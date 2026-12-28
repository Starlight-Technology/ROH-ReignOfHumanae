# ROH - Reign Of Humanae

ROH is a lightweight, modular set of microservices and clients that make up a multiplayer game backend and tools used during development.

This repository contains multiple projects: gateway, APIs, gRPC services, Blazor server, utilities and Unity client integration samples.

## Status

Work in progress. Active development on branch `Feature/GetOtherPlayerPosition`.

## Contents

- `src/Gateway/ROH.Gateway` - API gateway that forwards HTTP and gRPC calls to backend services and exposes gRPC-Web for browser/Unity clients.
- `src/Api/*` - Minimal APIs that implement business logic for account, login, versioning and more.
- `src/Service/*` - Backend services, many exposing gRPC endpoints consumed by the gateway.
- `src/Blazor/ROH.Blazor.Server` - Blazor Server app for admin and dashboards.
- `src/Common/ROH.Utils` - Utility library used by multiple projects.
- `src/Database/*` - Database contexts and repositories.
- `src/Unity/ReignOfHumanae.Unity` - Unity game project.
- `src/Unity/ROH.WorldBuilder` - reusable Unity Package Manager tools for terrain, biomes, rivers/lakes, caves, vegetation, and NavMesh path validation.
- `src/Test/ROH.Test` - Unit tests.

## Version uploads with rootless Podman

The Site and Gateway allow six hours per individual file upload, ZIP analysis
or confirmation request. The Site accepts individual files up to 256 MiB.
Use ZIP for larger builds. The complete multipart request must fit within
1 GiB, including form headers. Extraction allows up to 5 GiB total, 512 MiB
per entry and 50,000 files. Confirm the analysis within 30 minutes.
Keep enough temporary space for multipart buffering and extraction.

Use the Podman override for local builds and starts. It maps the host user to
the API's `roh` user (UID/GID 1010) and applies a private SELinux label to the
upload directory. Use a dedicated directory owned by the current user. The
default is `./updateFiles`. Set `ROH_UPDATE_FILES_PATH` to keep an existing
dedicated directory. Avoid sharing this directory with other containers.

```bash
mkdir -p "${ROH_UPDATE_FILES_PATH:-./updateFiles}"
podman compose -f compose.yml -f compose.podman.yml up -d --build
podman exec ROH.Api.VersionFiles test -w /app/ROH/updateFiles
```

For an existing stack with dependencies already running, finish pending ZIP
reviews first. Recreating the API discards in-memory analyses. To update only
the three services that handle uploads, run

```bash
podman compose -f compose.yml -f compose.podman.yml build api-versionfiles gateway blazor
podman compose -f compose.yml -f compose.podman.yml up -d --no-deps --force-recreate api-versionfiles gateway blazor
```

## License

This project is open source and licensed under the MIT License. See `LICENSE` for details.

## Why MIT

Choosing an OSI-approved license like MIT makes the project easier to adopt, permits commercial use, and allows platforms like Tailscale to recognize the project as open source.

## Usage

- Gateway listens on ports 9001 (HTTP/1.1) and 9002 (HTTP/1.1 + HTTP/2) by default.
- gRPC services run on dedicated ports, many configured to use HTTP/2.

### World administration

1. Configure `ROH_WORLD_ADMIN_IDS` on the Site with comma-separated **account GUIDs**. The list starts empty. Asset Architect permissions are separate.
2. Use the same private, randomly generated ASCII signing key of at least 32 characters for `ROH_KEY_TOKEN` on the login service, Gateway and Site. World administration rejects the public development default.
3. Set `ROH_MONGO_WORLD_CONNECTION_STRING` and optionally `ROH_MONGO_WORLD_DATABASE` (default `ROHWorld`) on the Site. Point these settings at the same database as the simulation host. Restart the Site after changing its environment.
4. Sign in and open **World management** at `/Manager/World/WorldManager`. Select a world and base version to inspect saved chunks, terrain revisions, territories, active structures, settlement totals and the last ten construction records. **Refresh** reloads the inventory. It shows up to 100 world versions with ten settlements per page.

Confirm **Pause** to block new simulation cycles for a settlement. A cycle already holding a lease may finish. **Resume** permits future cycles. Neither action starts a worker or changes player sessions. The Site records the latest administrator, timestamp and revision on the settlement. A stale confirmation reloads current state. No settlements are created automatically.

### Architect administration

#### Territorial architect sandbox

Planning is off by default. To enable it, configure the world administration settings above, run the Site in `Development` and set `ROH_ARCHITECT_SANDBOX_WORLD` to one existing flat test world ID. The sandbox uses base, generator and catalog version 1, seed 42 and 256 m chunks. Use a dedicated test database matching these settings. Compose passes the world ID to the Site and leaves the environment unchanged.

The Site checks up to eight staffed, unpaused settlements at startup and every minute. It can propose a cultural landmark and a house inside each NPC's own unprotected territory. The settlement, territory and funded NPC wallet must already exist. The worker never grants resources, triggers economic ticks, calls an LLM or places structures. Blocked plans become eligible for another preview after five minutes.

In **World management**, select the sandbox and refresh to see the proposed locations and total resource cost. **Approve and build** requires a MongoDB replica set. Confirmation rechecks the plan and atomically records the review, both structures, costs and receipts. A standalone database supports previews and rejection. Approval and rejection end planning for that settlement. Pause blocks new proposals and approvals. To disable the worker and its review actions, clear the world ID and restart the Site.

#### Asset Architect

The Asset Architect panel manages assets separately.

1. Set `ROH_ASSET_ARCHITECT_ADMIN_IDS` to a comma-separated list of authorized account GUIDs before starting the Site. An empty list denies access.
2. Sign in with a listed account and open `/Manager/AssetArchitect/AssetArchitectManager`.
3. Choose **Process pending** to process up to ten requests. Review generated assets and authorize publication separately.
4. In **Asset Distribution**, enter a platform and load the latest catalog. Publishing requires confirmation. A catalog includes only assets whose publication status is `Published`, normalizes the platform name, records each bundle's SHA-256 hash, byte size and optional remote URL, and rejects published assets that disallow redistribution or have missing/cyclic dependencies. The server records the catalog metadata only; it does not upload bundle files or contact the remote URL.

Compose stores the queue and distribution catalogs in MongoDB (`ROHWorld`). When running the Site separately, configure `ROH_MONGO_WORLD_CONNECTION_STRING` for persistence. The Site falls back to `ROH_MONGO_PLAYER_CONNECTION_STRING` when the world setting is absent and to in-memory storage when neither is configured.

### Unity (IL2CPP, .NET Standard 2.1)

Unity builds using IL2CPP and .NET Standard 2.1 must use gRPC-Web compatible handlers. Use `YetAnotherHttpHandler` (Cysharp) in the Unity client. Do not use Microsoft's `GrpcWebHandler` because it depends on .NET APIs not available in Unity.

Example (Unity):

```csharp
using Grpc.Net.Client;
using Cysharp.Net.Http;

var handler = new YetAnotherHttpHandler
{
    Http2Only = false,
    SkipCertificateVerification = true
};
_channel = GrpcChannel.ForAddress(gateway, new GrpcChannelOptions { HttpHandler = handler });
```

### ROH World Builder

The standalone `src/Unity/ROH.WorldBuilder` package can be installed into other Unity projects through a local UPM path or Git URL. The game project in this repository references it as a local package. See the [package guide](src/Unity/ROH.WorldBuilder/README.md) for setup and current generation limits.

## Contributing

Contributions are welcome. Please open issues and pull requests. When contributing, follow the existing code style and include tests where possible.

## Contact

Author: Starlight-Technology (https://github.com/Starlight-Technology/ROH-ReignOfHumanae)
