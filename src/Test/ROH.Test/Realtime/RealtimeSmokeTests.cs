using Character = ROH.Context.Player.Entities.Characters.Character;

using Assets.Scripts.World;

using Grpc.Net.Client;

using MessagePack;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using MongoDB.Driver;

using Moq;

using PlayerService = ROH.Contracts.GRPC.Player.PlayerPosition.PlayerService;

using ROH.Api.Login;
using ROH.Contracts.GRPC.Player.NearbyPlayer;
using ROH.Worker.GetNearbyPlayer;
using PlayerConnectedService = ROH.Contracts.GRPC.Worker.PlayerSocket.PlayerConnectedService;
using ROH.Context.Account.Interface;
using ROH.Context.Account;
using ROH.Context.Player.Interface;
using ROH.Context.Player.Mongo.Entities;
using ROH.Context.Player.Mongo.Interface;
using ROH.Context.Player.Mongo.Repository;
using ROH.Context.Player;
using ROH.Contracts.WebSocket.Chat;
using ROH.Contracts.WebSocket.Player;
using ROH.Contracts.WebSocket;
using ROH.Gateway.Controllers.Websocket;
using ROH.Gateway.Realtime;
using ROH.Service.Account.Interface;
using ROH.Service.Exception.Interface;
using ROH.Service.Player.Grpc.Persistence;
using ROH.Service.Player.Grpc.Player;
using ROH.Service.Player.WebSocket.State;
using ROH.Service.World.State;
using ROH.StandardModels.Account;
using ROH.StandardModels.Response;
using ROH.StandardModels.World;

using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Net;
using System.Text.Json;

namespace ROH.Test.Realtime;

public partial class RealtimeSmokeTests
{
    private sealed class RealtimeSmokeAttribute : FactAttribute
    {
        public RealtimeSmokeAttribute()
        {
            if (Environment.GetEnvironmentVariable("ROH_SMOKE_MONGO_PORT") is null ||
                Environment.GetEnvironmentVariable("ROH_SMOKE_PG_PORT") is null)
                Skip = "Requires disposable local MongoDB and PostgreSQL. See docs/roh-baseline.md.";
        }
    }

    [RealtimeSmoke]
    public async Task TwoClients_ReceiveChat_AndReconnectWithSavedPositionAndHistory()
    {
        // Bound cold migrations, login, data seeding and host startup separately
        // so they cannot consume the two-client WebSocket scenario's deadline.
        using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(1));
        CancellationToken token = timeout.Token;
        bool restart = Environment.GetEnvironmentVariable("ROH_VERIFY_RESTART") == "1";
        int port = int.Parse(Environment.GetEnvironmentVariable("ROH_SMOKE_MONGO_PORT")!);
        using MongoClient mongo = new($"mongodb://127.0.0.1:{port}/?directConnection=true&serverSelectionTimeoutMS=3000");
        IMongoDatabase db = mongo.GetDatabase("roh_realtime_smoke");
        Mock<IPlayerMongoContext> context = new();
        context.SetupGet(x => x.PlayerPositionGeoCollection).Returns(db.GetCollection<PlayerPositionGeo>("positions"));
        context.SetupGet(x => x.ChatMessagesCollection).Returns(db.GetCollection<ChatMessageEntity>("chat"));
        PositionRepository positions = new(context.Object);
        RealtimeSessionRegistry sessions = new();
        var options = Options.Create(new RealtimeOptions());
        GlobalChatService chat = new(new ChatRepository(context.Object), sessions, options,
            NullLogger<GlobalChatService>.Instance);
        var postgres = new Npgsql.NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1",
            Port = int.Parse(Environment.GetEnvironmentVariable("ROH_SMOKE_PG_PORT")!),
            Database = "roh_smoke",
            Username = "postgres",
            Password = Environment.GetEnvironmentVariable("POSTGRES_PASSWORD")
        };
        var (ownerOne, ownerTwo) = await LoginPlayers(postgres.ConnectionString, restart, token);
        Character one, two;
        var gateway = WebApplication.CreateSlimBuilder();
        gateway.Logging.ClearProviders();
        gateway.Services.AddScoped(_ =>
        {
            PlayerContext players = new();
            players.Database.SetConnectionString(postgres.ConnectionString);
            return players;
        });
        gateway.Services.AddScoped<IPlayerContext>(services => services.GetRequiredService<PlayerContext>());
        gateway.Services.AddScoped<ICharacterRepository, ROH.Context.Player.Repository.CharacterRepository>();
        gateway.Services.AddScoped<ROH.Context.Player.Interface.IPositionRepository, ROH.Context.Player.Repository.PositionRepository>();
        await using WebApplication app = gateway.Build();
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var players = scope.ServiceProvider.GetRequiredService<PlayerContext>();
            await players.Database.MigrateAsync(token);
            var characters = scope.ServiceProvider.GetRequiredService<ICharacterRepository>();
            async Task<Character> SelectCharacter(UserModel owner, string name)
            {
                Guid account = owner.Guid!.Value;
                if (!restart)
                    await characters.AddCharacterAsync(new Character(0, account, null, null, Guid.NewGuid(), name, default), token);

                return Assert.Single(await characters.GetAllCharactersAsync(account, token));
            }

            one = await SelectCharacter(ownerOne, "One");
            two = await SelectCharacter(ownerTwo, "Two");
        }
        RealtimeIdentityService identities = new(app.Services.GetRequiredService<IServiceScopeFactory>());

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(server =>
            server.Listen(System.Net.IPAddress.Loopback, 0, endpoint => endpoint.Protocols = HttpProtocols.Http2));
        builder.Services.AddGrpc();
        PlayersPersistenceService live = new();
        builder.Services.AddSingleton(new SavePosition(positions, live,
            Mock.Of<IExceptionHandler>(), new PlayerValidPositionService()));
        builder.Services.AddSingleton(new NearbyPlayers(live, Mock.Of<IExceptionHandler>()));
        await using WebApplication grpc = builder.Build();
        grpc.MapGrpcService<NearbyPlayers>();
        grpc.MapGrpcService<SavePosition>();
        await grpc.StartAsync(token);
        using GrpcChannel channel = GrpcChannel.ForAddress(grpc.Urls.Single());
        PlayerPositionServiceSocket movement = new(TimeSpan.FromMinutes(1), new PlayerService.PlayerServiceClient(channel));
        var sockets = WebApplication.CreateSlimBuilder();
        sockets.Logging.ClearProviders();
        sockets.WebHost.ConfigureKestrel(server =>
            server.Listen(IPAddress.Loopback, 0, endpoint => endpoint.Protocols = HttpProtocols.Http2));
        sockets.Services.AddGrpc();
        sockets.Services.AddSingleton(new PlayersConnected(movement));
        await using WebApplication socketApi = sockets.Build();
        socketApi.MapGrpcService<PlayersConnected>();
        await socketApi.StartAsync(token);
        using var gatewayChannel = GrpcChannel.ForAddress(socketApi.Urls.Single());
        NearbyPlayerPublisher publisher = new(new PlayerConnectedService.PlayerConnectedServiceClient(gatewayChannel),
            new NearbyPlayerService.NearbyPlayerServiceClient(channel));

        WorldManifest world = new("world", 1, 1, 42, 256, 1);
        string longId = new('x', 64);
        PrefabCatalog catalog = new(1, [new("piece", 2, 3, 4), new(longId, 2, 2, 2)]);
        ChunkRepository repository = new(db, world, catalog);
        if (!restart)
        {
            // A single unpaged response with this many long prefab IDs exceeds 64 KiB.
            var initial = Enumerable.Range(0, 512).Select(i => new ChunkObject(
                Guid.NewGuid().ToString("D"), longId, 1 + (i % 64) * 2, 0, 11 + (i / 64) * 2)).ToArray();
            Assert.True(await repository.TrySaveAsync(0, 0, 0, initial, token));
        }
        ChunkSandbox sandbox = new(repository, 0, 0, one.Guid, [two.Guid]);
        RealtimeChunkSandbox chunks = new(sessions, sandbox);
        var chunkAddress = sandbox.Address;
        var gameplay = new WorldSmoke(db, one.Guid, two.Guid, token);
        var worldHandler = await gameplay.InitializeAsync(sessions);
        RealtimeConnectionManager manager = new(Mock.Of<IExceptionHandler>(), movement,
            identities, sessions, positions, chat, options, NullLogger<RealtimeConnectionManager>.Instance,
            new ChunkSandboxHandler(chunks, sessions, worldHandler), worldHandler);

        app.Urls.Add("http://127.0.0.1:0");
        app.UseWebSockets();
        app.Run(async http =>
        {
            using WebSocket socket = await http.WebSockets.AcceptWebSocketAsync();
            await manager.HandleClientAsync(http, socket);
        });
        await app.StartAsync(token);
        token.ThrowIfCancellationRequested();
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        Uri address = new UriBuilder(app.Urls.Single()) { Scheme = "ws" }.Uri;
        using ClientWebSocket first = new(), second = new(), returning = new();
        string character = one.Guid.ToString();
        Uri Connect(UserModel owner, Character selected, string world = "world") =>
            new(address, $"?character_id={selected.Guid}&world_id={world}&access_token={owner.Token}");

        using ClientWebSocket rejected = new();
        await rejected.ConnectAsync(Connect(ownerOne, two), token);
        var denial = await rejected.ReceiveAsync(new ArraySegment<byte>(new byte[1024]), token);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, denial.CloseStatus);
        await rejected.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Done", token);

        await first.ConnectAsync(Connect(ownerOne, one), token);
        await second.ConnectAsync(Connect(ownerTwo, two), token);
        var initialOne = await Receive<InitialPlayerStateMessage>(first, RealtimeEventTypes.InitialPlayerState, token);
        var initialTwo = await Receive<InitialPlayerStateMessage>(second, RealtimeEventTypes.InitialPlayerState, token);
        Assert.Equal(character, initialOne.CharacterId);
        Assert.Equal(two.Guid.ToString(), initialTwo.CharacterId);
        Assert.Equal(restart, initialOne.RestoredFromPersistence);
        Assert.Equal(restart, initialTwo.RestoredFromPersistence);

        var writer = Assert.Single(sessions.Snapshot(), s => s.CharacterId == character);
        ChunkReplica ownerView = new(world, catalog, 0, 0);
        ChunkReplica readerView = new(world, catalog, 0, 0);
        var ownerLoader = new SmokeChunkLoader(world, catalog);
        var readerLoader = new SmokeChunkLoader(world, catalog);
        ChunkPlaceRequest command = new(new("626db51d-a977-4f63-8254-a546d4b06c00"), world, 0, 0, 1, "piece", 2, 3);
        async Task<ChunkPlacementReceipt> Place(WebSocket socket, ChunkPlaceRequest request)
        {
            await Send(socket, ChunkSandboxHandler.Place, request, token);
            var response = await Receive<ChunkPlacementReceipt>(socket, ChunkSandboxHandler.Receipt, token);
            Assert.Equal(request.MutationId, response.MutationId);
            return response;
        }

        async Task Sync(WebSocket socket, ChunkReplica view, ChunkStatus expected)
        {
            ChunkSyncRequest request = new(Guid.NewGuid(), world, 0, 0, view.Revision);
            await Send(socket, ChunkSandboxHandler.Sync, request, token);
            ChunkTransfer transfer = new(request.RequestId, view, world, 0, 0);
            long? previous = view.Revision;
            for (int i = 0; i < 4; i++)
            {
                var page = await Receive<ChunkPage>(socket, ChunkSandboxHandler.Page, token);
                Assert.Equal(request.RequestId, page.RequestId);
                Assert.Equal(expected, page.Status);
                Assert.Equal(previous, view.Revision);
                var result = transfer.Accept(page.RequestId, page.FromRevision, page.Revision,
                    page.Offset, page.Total, page.Objects);
                if (result is null)
                    continue;
                Assert.Equal(expected == ChunkStatus.Unchanged ? ChunkApplyResult.Ignored : ChunkApplyResult.Applied, result);
                Assert.Equal(page.Total, page.Offset + page.Objects.Length);
                return;
            }
            Assert.Fail("Incomplete chunk response.");
        }

        await Sync(second, readerView, ChunkStatus.Snapshot);
        Assert.Equal(restart ? 2 : 1, readerView.Revision);
        readerLoader.Load(readerView);
        Assert.Equal(ChunkStatus.Denied, (await Place(second, command)).Status);
        Assert.Equal(ChunkStatus.Incompatible, (await Place(first, new ChunkPlaceRequest(
            command.MutationId, world, -1, 0, command.ExpectedRevision, command.PrefabId,
            command.LocalX, command.LocalZ))).Status);
        Assert.Equal(ChunkStatus.Denied, (await Place(first, new ChunkPlaceRequest(
            command.MutationId, world, 0, -1, 0, "house_basic", 8, 248))).Status);
        await Send(first, ChunkSandboxHandler.Place, new string('a', 1025), token);
        Assert.Equal(ChunkStatus.Invalid, (await Receive<ChunkPlacementReceipt>(first, ChunkSandboxHandler.Receipt, token)).Status);
        var placement = await Place(first, command);
        Assert.Equal(restart ? ChunkStatus.Replayed : ChunkStatus.Applied, placement.Status);
        Assert.Equal(ChunkStatus.MutationIdReused, (await Place(first, new ChunkPlaceRequest(
            command.MutationId, world, 0, 0, command.ExpectedRevision, command.PrefabId,
            command.LocalX, 5))).Status);
        Assert.Equal(ChunkStatus.Conflict, (await Place(first, new ChunkPlaceRequest(
            Guid.NewGuid(), world, 0, 0, command.ExpectedRevision, command.PrefabId,
            command.LocalX, command.LocalZ))).Status);
        await Sync(second, readerView, restart ? ChunkStatus.Unchanged : ChunkStatus.Delta);
        Assert.Equal(placement.Revision, readerView.Revision);
        Assert.True(readerView.Objects.ContainsKey(Guid.Parse(placement.ObjectId!)));
        await Sync(first, ownerView, ChunkStatus.Snapshot);
        Assert.Equal(513, ownerView.Objects.Count);
        Assert.Equal(ownerView.Revision, readerView.Revision);
        Assert.Equal(ownerView.Objects, readerView.Objects);
        if (!restart)
            readerLoader.Load(readerView);
        ownerLoader.Load(ownerView);
        Assert.Equal(513, readerLoader.Spawns);
        Assert.Equal(513, ownerLoader.Spawns);
        Assert.True(ownerLoader.Visible.SetEquals(readerLoader.Visible));
        Assert.Contains(("piece", 2d, 0d, 3d), ownerLoader.Visible);
        readerLoader.Unload();
        Assert.Equal(513, ownerLoader.Visible.Count);
        ownerLoader.Unload();
        if (restart)
        {
            await gameplay.VerifyPersistedAsync(first);
            await gameplay.VerifyPlotAsync(second);
            await gameplay.VerifyRespawnAfterRestartAsync(first, second);
            Assert.Equal(-2f, initialOne.X);
            Assert.Equal(1f, initialTwo.X);
            await Send(second, RealtimeEventTypes.ChatHistoryRequest,
                new ChatHistoryRequest { Channel = ChatChannel.Global }, token);
            var restored = await Receive<ChatHistoryResponse>(second, RealtimeEventTypes.ChatHistoryResponse, token);
            var message = Assert.Single(restored.Messages);
            Assert.Equal(character, message.SenderCharacterId);
            Assert.Equal("Olá", message.Message);
            await first.CloseAsync(WebSocketCloseStatus.NormalClosure, "Done", token);
            await second.CloseAsync(WebSocketCloseStatus.NormalClosure, "Done", token);
            await app.StopAsync(token);
            return;
        }

        // A history reply acts as a barrier because the gateway processes frames in order.
        async Task Move(WebSocket socket, float x)
        {
            await Send(socket, RealtimeEventTypes.SavePlayerPosition, new PlayerPositionMessage
            {
                PlayerId = two.Guid.ToString(), ModelName = "test", X = x, RotW = 1
            }, token);
            await Send(socket, RealtimeEventTypes.ChatHistoryRequest,
                new ChatHistoryRequest { Channel = ChatChannel.Global }, token);
            await Receive<ChatHistoryResponse>(socket, RealtimeEventTypes.ChatHistoryResponse, token);
        }

        await Move(first, 500);
        Assert.Null(await live.GetPlayerState(character));
        await Move(first, -1);
        Assert.Null(await positions.GetPlayerPositionAsync(two.Guid.ToString(), token));
        await Move(second, 1);
        await publisher.PublishAsync(token);
        var seenByOne = await Receive<NearbyPlayersMessage>(first, RealtimeEventTypes.GetNearbyPlayers, token);
        var seenByTwo = await Receive<NearbyPlayersMessage>(second, RealtimeEventTypes.GetNearbyPlayers, token);
        var remoteTwo = Assert.Single(seenByOne.Players);
        var remoteOne = Assert.Single(seenByTwo.Players);
        Assert.Equal((two.Guid.ToString(), 1f), (remoteTwo.PlayerId, remoteTwo.X));
        Assert.Equal((character, -1f), (remoteOne.PlayerId, remoteOne.X));

        await Task.Delay(600, token);
        await Move(first, -100);
        Assert.Equal(-1f, (await live.GetPlayerState(character))!.PositionX);
        await gameplay.VerifyOutOfRangeAsync(first, "rejected");
        await gameplay.VerifyOutOfRangeAsync(first, "crawler");
        await Move(first, -2);
        Assert.Equal(-2f, (await live.GetPlayerState(character))!.PositionX);
        Assert.Equal(-1f, (await positions.GetPlayerPositionAsync(character, token))!.PositionX);

        await gameplay.PlayAsync(first, second);

        await Send(first, RealtimeEventTypes.ChatSend, new ChatSendMessage { Message = "Olá", Channel = ChatChannel.Global }, token);
        ChatMessage sent = await Receive<ChatMessage>(first, RealtimeEventTypes.ChatMessage, token);
        ChatMessage received = await Receive<ChatMessage>(second, RealtimeEventTypes.ChatMessage, token);
        Assert.Equal(character, received.SenderCharacterId);
        Assert.Equal("Olá", received.Message);
        Assert.Equal(sent.Id, received.Id);

        await first.CloseAsync(WebSocketCloseStatus.NormalClosure, "Reconnect", token);
        Assert.Null(await live.GetPlayerState(character));
        await publisher.PublishAsync(token);
        var afterExit = await Receive<NearbyPlayersMessage>(second, RealtimeEventTypes.GetNearbyPlayers, token);
        Assert.Empty(afterExit.Players);
        await returning.ConnectAsync(Connect(ownerOne, one, "other"), token);
        var state = await Receive<InitialPlayerStateMessage>(returning, RealtimeEventTypes.InitialPlayerState, token);
        Assert.True(state.RestoredFromPersistence);
        Assert.Equal("world", state.WorldId);
        Assert.Equal((-2f, 0f, 0f), (state.X, state.Y, state.Z));
        Assert.Equal(ChunkStatus.Denied, (await chunks.SyncAsync(writer, chunkAddress, null, token)).Status);
        Assert.Equal(ChunkStatus.Denied, (await chunks.PlaceAsync(writer, chunkAddress,
            new(command.MutationId, command.ExpectedRevision, command.PrefabId, command.LocalX, command.LocalZ), token)).Status);
        Assert.Equal(ChunkStatus.Denied, (await worldHandler.SyncBuildingsAsync(writer,
            new(Guid.NewGuid(), world, 0, -1, null), token)).Status);
        var retry = await Place(returning, command);
        await Sync(returning, ownerView, ChunkStatus.Unchanged);
        Assert.Equal(ChunkStatus.Replayed, retry.Status);
        Assert.Equal(placement.ObjectId, retry.ObjectId);
        await Move(returning, 100);
        Assert.Null(await live.GetPlayerState(character));
        await gameplay.VerifyOutOfRangeAsync(returning, "remote");
        await gameplay.VerifyPersistedAsync(returning);
        await Move(returning, -2);
        Assert.Equal(-2f, (await live.GetPlayerState(character))!.PositionX);
        Assert.Equal("world", (await positions.GetPlayerPositionAsync(character, token))!.WorldId);
        // Simulate eviction while the connection remains active, without the gateway spawn guard.
        await live.RemovePlayer(character);
        await Move(returning, 100);
        Assert.Null(await live.GetPlayerState(character));
        await Send(returning, RealtimeEventTypes.ChatHistoryRequest, new ChatHistoryRequest { Channel = ChatChannel.Global }, token);
        var history = await Receive<ChatHistoryResponse>(returning, RealtimeEventTypes.ChatHistoryResponse, token);
        Assert.Equal(sent.Id, Assert.Single(history.Messages).Id);
        await returning.CloseAsync(WebSocketCloseStatus.NormalClosure, "Done", token);
        await second.CloseAsync(WebSocketCloseStatus.NormalClosure, "Done", token);
        await app.StopAsync(token);
    }

    // Drive the Unity loader's scheduling code using the complete socket replicas.
    // Real GameObjects and physics are exercised separately in PlayMode.
    private sealed class SmokeChunkLoader
    {
        private sealed record Model(string Id, double X, double Y, double Z);
        private readonly ChunkPrefabLoader<Model> _loader;
        public HashSet<(string Id, double X, double Y, double Z)> Visible { get; } = [];
        public int Spawns { get; private set; }

        public SmokeChunkLoader(WorldManifest world, PrefabCatalog catalog, int x = 0, int z = 0)
        {
            _loader = new(x, z, world.ChunkSizeMeters,
                catalog.Entries.ToDictionary(p => p.Id, p => new Model(p.Id, 0, 0, 0)),
                (prefab, x, y, z) =>
                {
                    Spawns++;
                    Assert.True(Visible.Add((prefab.Id, x, y, z)));
                    return new Model(prefab.Id, x, y, z);
                }, item => Assert.True(Visible.Remove((item.Id, item.X, item.Y, item.Z))));
        }

        public void Load(ChunkReplica replica)
        {
            Assert.True(_loader.SetView(replica.Revision!.Value, replica.Objects.Select(pair =>
                new ChunkPiece(pair.Key, pair.Value.PrefabId, pair.Value.LocalX, pair.Value.Y, pair.Value.LocalZ))));
            Drain();
            Assert.Equal(replica.Objects.Count, _loader.InstanceCount);
        }

        public void Unload()
        {
            _loader.BeginUnload();
            Drain();
            Assert.Equal(0, _loader.InstanceCount);
            Assert.Empty(Visible);
        }

        private void Drain()
        {
            for (int i = 0; i < 64 && _loader.Pending > 0; i++)
                Assert.InRange(_loader.Process(16), 1, 16);
            Assert.Equal(0, _loader.Pending);
        }
    }

    private static async Task<(UserModel, UserModel)> LoginPlayers(string postgres, bool restart, CancellationToken token)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddLoginServices();
        builder.Services.AddScoped<IAccountContext>(_ =>
        {
            AccountContext accounts = new();
            accounts.Database.SetConnectionString(new Npgsql.NpgsqlConnectionStringBuilder(postgres)
            {
                Database = "roh_accounts"
            }.ConnectionString);
            return accounts;
        });
        builder.Services.AddScoped(_ => Mock.Of<IExceptionHandler>());
        await using WebApplication login = builder.Build();
        login.Urls.Add("http://127.0.0.1:0");
        login.MapLogin();
        string password = Environment.GetEnvironmentVariable("ROH_SMOKE_PASSWORD")!;
        await using (var scope = login.Services.CreateAsyncScope())
        {
            var accounts = (AccountContext)scope.ServiceProvider.GetRequiredService<IAccountContext>();
            await accounts.Database.MigrateAsync(token);
            if (!restart)
            {
                var users = scope.ServiceProvider.GetRequiredService<IUserService>();
                foreach (string name in new[] { "one", "two" })
                {
                    var result = await users.NewUserAsync(new UserModel
                    {
                        Email = $"{name}@example.test", UserName = name, Password = password
                    }, token);
                    Assert.Equal(HttpStatusCode.OK, result.HttpStatus);
                }
            }
        }
        await login.StartAsync(token);
        using HttpClient client = new() { BaseAddress = new Uri(login.Urls.Single()) };
        async Task<DefaultResponse> Authenticate(string name, string secret)
        {
            using var response = await client.PostAsJsonAsync("Login", new LoginModel
            {
                Login = name, Password = secret
            }, token);
            response.EnsureSuccessStatusCode();
            return Assert.IsType<DefaultResponse>(await response.Content.ReadFromJsonAsync<DefaultResponse>(token));
        }

        var denied = await Authenticate("one", "incorrect");
        Assert.Equal(HttpStatusCode.Unauthorized, denied.HttpStatus);
        Assert.Null(denied.ObjectResponse);
        async Task<UserModel> Login(string name)
        {
            var result = await Authenticate(name, password);
            Assert.Equal(HttpStatusCode.OK, result.HttpStatus);
            var user = Assert.IsType<JsonElement>(result.ObjectResponse).Deserialize<UserModel>(JsonSerializerOptions.Web);
            Assert.NotNull(user);
            Assert.False(string.IsNullOrEmpty(user.Token));
            return user;
        }
        var players = (await Login("one"), await Login("two@example.test"));
        await login.StopAsync(token);
        return players;
    }

    private static Task Send<T>(WebSocket socket, string type, T value, CancellationToken token)
    {
        RealtimeEnvelope envelope = new() { Type = type, Payload = MessagePackSerializer.Serialize(value) };
        return socket.SendAsync(new ArraySegment<byte>(MessagePackSerializer.Serialize(envelope)),
            WebSocketMessageType.Binary, true, token);
    }

    private static async Task<T> Receive<T>(WebSocket socket, string type, CancellationToken token)
    {
        byte[] buffer = new byte[65536];
        int offset = 0;
        ValueWebSocketReceiveResult result;
        do
        {
            Assert.True(offset < buffer.Length);
            result = await socket.ReceiveAsync(buffer.AsMemory(offset), token);
            Assert.Equal(WebSocketMessageType.Binary, result.MessageType);
            offset += result.Count;
        } while (!result.EndOfMessage);

        var envelope = MessagePackSerializer.Deserialize<RealtimeEnvelope>(buffer.AsMemory(0, offset));
        Assert.Equal(type, envelope.Type);
        return MessagePackSerializer.Deserialize<T>(envelope.Payload);
    }
}
