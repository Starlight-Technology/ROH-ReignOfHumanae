//-----------------------------------------------------------------------
// <copyright file="Program.cs" company="Starlight-Technology">
//     Author: https://github.com/Starlight-Technology/ROH-ReignOfHumanae
//     Copyright (c) Starlight-Technology. All rights reserved.
// </copyright>
//-----------------------------------------------------------------------
using MessagePack;
using MessagePack.Resolvers;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;

using ROH.Context.Player;
using ROH.Context.Player.Interface;
using ROH.Context.Player.Mongo;
using ROH.Context.Player.Mongo.Interface;
using ROH.Context.Player.Mongo.Repository;
using ROH.Context.Player.Repository;
using ROH.Gateway.Realtime;
using ROH.Service.Exception;
using ROH.Service.Exception.Communication;
using ROH.Service.Exception.Interface;
using ROH.Service.Player.WebSocket.Interface;
using ROH.Service.Player.WebSocket.State;

using System.Text;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

MessagePackSerializer.DefaultOptions =
    MessagePackSerializerOptions.Standard
    .WithResolver(StandardResolver.Instance)
    .WithSecurity(MessagePackSecurity.UntrustedData);

// Add services to the container.
builder.Services.AddControllers();

builder.Services.AddGrpc();

string tokenKey = Environment.GetEnvironmentVariable("ROH_KEY_TOKEN") ?? "thisisaverysecurekeywith32charslong!";

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(
        options => options.TokenValidationParameters =
            new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.ASCII.GetBytes(tokenKey)),
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                ValidIssuer = "ROH.Services.Authentication.AuthService",
                ValidAudience = "ROH.Gateway"
            });

builder.Services.AddAuthorization();
builder.Services
    .AddOptions<RealtimeOptions>()
    .Bind(builder.Configuration.GetSection("Realtime"))
    .PostConfigure(options => options.ApplySafeDefaults());

// The chunk sandbox is opt-in and only registered in Development. Production ignores it.
ChunkSandboxOptions chunkSandboxOptions = builder.Configuration
    .GetSection("ChunkSandbox")
    .Get<ChunkSandboxOptions>() ?? new();
if (chunkSandboxOptions.ShouldEnable(builder.Environment.IsDevelopment()))
{
    chunkSandboxOptions.Validate();
    builder.Services.AddSingleton(chunkSandboxOptions);
    builder.Services.AddSingleton(serviceProvider => chunkSandboxOptions.CreateSandbox(
        serviceProvider.GetRequiredService<IPlayerMongoContext>().Database));
    builder.Services.AddSingleton<RealtimeChunkSandbox>();
    builder.Services.AddSingleton<IRealtimeSandboxHandler, ChunkSandboxHandler>();
}

// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services
    .AddSwaggerGen(
        c =>
        {
            c.SwaggerDoc("v1", new OpenApiInfo { Title = "ROH-Gateway", Version = "v1" });

            c.AddSecurityDefinition(
                "Bearer",
                new OpenApiSecurityScheme
                {
                    Description =
                            "JWT Authorization header using the Bearer scheme. Example: \"Authorization: Bearer {token}\"",
                    Name = "Authorization",
                    In = ParameterLocation.Header,
                    Type = SecuritySchemeType.ApiKey,
                    Scheme = "Bearer"
                });
        });

// Configure Kestrel to listen on a specific port
builder.WebHost
    .ConfigureKestrel(
        options =>
        {
            options.Limits.MaxRequestBodySize = 1_073_741_824;
            options.ListenAnyIP(
                9001,
                listenOptions =>
                {
                    listenOptions.Protocols = HttpProtocols.Http1AndHttp2;
                });
            options.ListenAnyIP(
                9002,
                listenOptions =>
                {
                    listenOptions.Protocols = HttpProtocols.Http2;
                });
        });

builder.Services.Configure<FormOptions>(options => options.MultipartBodyLengthLimit = 1_073_741_824);

builder.Services.AddSingleton<ILogService, LogService>();

builder.Services.AddSingleton<IExceptionHandler, ExceptionHandler>();

builder.Services
    .AddSingleton<ROH.Gateway.Controllers.Websocket.IRealtimeConnectionManager, ROH.Gateway.Controllers.Websocket.RealtimeConnectionManager>(
        );

builder.Services.AddScoped<IPlayerContext, PlayerContext>();
builder.Services.AddScoped<ICharacterRepository, CharacterRepository>();
builder.Services.AddScoped<
    ROH.Context.Player.Interface.IPositionRepository,
    ROH.Context.Player.Repository.PositionRepository>();

builder.Services.AddSingleton<IPlayerMongoContext, PlayerMongoContext>();
builder.Services
    .AddSingleton<
        ROH.Context.Player.Mongo.Interface.IPositionRepository,
        ROH.Context.Player.Mongo.Repository.PositionRepository>();
builder.Services.AddSingleton<IChatRepository, ChatRepository>();
builder.Services.AddSingleton<IMongoIndexInitializer, MongoIndexInitializer>();

builder.Services.AddSingleton<IRealtimeIdentityService, RealtimeIdentityService>();
builder.Services.AddSingleton<IRealtimeSessionRegistry, RealtimeSessionRegistry>();
builder.Services.AddSingleton<IGlobalChatService, GlobalChatService>();

builder.Services.AddSingleton<IPlayerPositionServiceSocket>(
    serviceProvider =>
    {
        RealtimeOptions options = serviceProvider
            .GetRequiredService<Microsoft.Extensions.Options.IOptions<RealtimeOptions>>()
            .Value;
        return new PlayerPositionServiceSocket(TimeSpan.FromSeconds(options.PlayerPositionSaveIntervalSeconds));
    });

builder.Services.AddHostedService<MongoIndexHostedService>();
builder.Services.AddHostedService<ChatCleanupService>();

WebApplication app = builder.Build();

app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });

app.UseSwagger();
app.UseSwaggerUI();

app.UseAuthentication();
app.UseAuthorization();

app.MapGrpcService<PlayersConnected>();

app.MapControllers();
app.Map("/ws", RealtimeWebSocketEndpoint);

await app.RunAsync().ConfigureAwait(true);

static async Task RealtimeWebSocketEndpoint(HttpContext context)
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = 400;
        return;
    }

    System.Net.WebSockets.WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();

    ROH.Gateway.Controllers.Websocket.IRealtimeConnectionManager manager = context.RequestServices
        .GetRequiredService<ROH.Gateway.Controllers.Websocket.IRealtimeConnectionManager>();

    await manager.HandleClientAsync(context, socket);
}
