# GGScale C# SDK

C# client for the [GG Scale](https://github.com/automoto/gg-scale) multiplayer game backend. It works in Unity, Godot, MonoGame and plain .NET, and has no runtime dependencies.

- [C# SDK guide](https://docs.ggscale.com/wiki/C-Sharp-SDK/): sign-in, realtime events, retries, errors and relay moves
- [Wiki](https://docs.ggscale.com/wiki/): how each feature works, with its limits and errors
- [API reference](https://docs.ggscale.com/api/): every HTTP route

Each public type and method has XML documentation, so your editor shows it.

## Supported engines

| Engine | Target | Notes |
|---|---|---|
| Unity 2021.3 or later | `netstandard2.1` | Mono and IL2CPP |
| Godot 4 (C#) | `net8.0` | Needs the .NET version of Godot |
| MonoGame, plain .NET | `net8.0` | |

The SDK can call your callbacks on any thread. Move to the main thread before you use engine objects.

## Install

There is no NuGet or Unity package yet. Clone the repository and add a reference to the project:

```sh
git clone https://github.com/automoto/gg-scale-sdk-C-Sharp.git
dotnet add path/to/YourGame.csproj reference ./gg-scale-sdk-C-Sharp/src/GGScale/GGScale.csproj
```

For Unity, build the library and copy `GGScale.dll` to `Assets/Plugins`:

```sh
dotnet build gg-scale-sdk-C-Sharp/src/GGScale/GGScale.csproj -c Release -f netstandard2.1
```

You need the .NET 8 SDK to build it.

## Quickstart

You need a server and a publishable key. The [server quickstart](https://docs.ggscale.com/wiki/Quickstart/) shows how to get both.

```csharp
using System;
using GGScale;

var apiKey = Environment.GetEnvironmentVariable("GGSCALE_API_KEY")!;
var store = new FileSessionStore(FileSessionStore.DefaultPath("my-game"));

using var client = new GGScaleClient(new GGScaleClientOptions
{
    BaseUrl = "http://localhost:8080",
    ApiKey = apiKey,
    OnSessionUpdate = session =>
    {
        if (session is not null)
        {
            store.Save(session);
        }
    },
});

await client.LoginAsync(new AnonymousAuth(client.Transport, apiKey, store));

var profile = await client.Profile.GetAsync();
```

## API keys

Put only the **publishable key** in a game build. The **secret key** is for a game server or backend. `GGScaleClient.Server` needs the secret key and gets a 403 with a publishable key. See [Core concepts](https://docs.ggscale.com/wiki/Core-Concepts/#api-key).

## Services

Each service is a property of `GGScaleClient`. The client is safe for concurrent use.

| Service | Use it for | Guide |
|---|---|---|
| `Auth` | Sign-up, email codes, passwords, Steam links, player deletion | [Authentication](https://docs.ggscale.com/wiki/Authentication-and-Players/), [Data deletion](https://docs.ggscale.com/wiki/Player-Data-Deletion/) |
| `Profile`, `Players` | Own profile, other players | [Player profiles](https://docs.ggscale.com/wiki/Player-Profiles/) |
| `Friends`, `Presence`, `Account` | Friend lists, blocks, online status, connect addresses | [Friends and presence](https://docs.ggscale.com/wiki/Friends-and-Presence/) |
| `Storage` | Saves and settings for each player | [Cloud saves](https://docs.ggscale.com/wiki/Cloud-Saves/) |
| `Leaderboards` | Scores, ranks, reset periods | [Leaderboards](https://docs.ggscale.com/wiki/Leaderboards/) |
| `Matchmaker` | Match tickets | [Matchmaking](https://docs.ggscale.com/wiki/Matchmaking/) |
| `Parties` | Groups that queue together | [Parties](https://docs.ggscale.com/wiki/Parties/) |
| `GameSessions`, `Invites` | P2P sessions, join codes, invites, WebRTC signals | [Game sessions and invites](https://docs.ggscale.com/wiki/Game-Sessions-and-Invites/) |
| `Relay` | TURN credentials | [P2P and TURN relay](https://docs.ggscale.com/wiki/P2P-Connectivity-and-TURN-Relay/) |
| `Realtime` | One-time WebSocket tickets | [Realtime events](https://docs.ggscale.com/wiki/Realtime-WebSocket-Events/) |
| `Fleets` | Lists of dedicated servers (beta) | [Server browser](https://docs.ggscale.com/wiki/Server-Browser/) |
| `Config` | Remote config | [Remote config](https://docs.ggscale.com/wiki/Remote-Config/) |
| `Server` | Calls from a game server or backend | [Server-tier API](https://docs.ggscale.com/wiki/Server-Tier-API/) |
| `Health` | Server status | [API reference](https://docs.ggscale.com/api/) |

## Development

```sh
make check             # lint, build and unit tests
make test-integration  # tests against a real server (needs Docker)
make openapi-check     # check that each API operation has a method
```

The server repository owns the API contract, [`openapi.yaml`](https://github.com/automoto/gg-scale/blob/main/openapi.yaml). `make openapi-check` downloads it for the server version in `SPEC_REF`. To use a local file, set `SPEC=<path>`. The check skips the management and operator routes, because games do not call them.

`make test-integration` starts Postgres, the server and two relays, and removes them after the tests. Set `KEEP_STACK=1` to keep them, or `GGSCALE_IMAGE` to use a different server image.

## License

Apache 2.0.
