using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Moq;

using ROH.Context.Player.Mongo.Interface;
using ROH.Gateway.Controllers.Websocket;
using ROH.Gateway.Realtime;
using ROH.Service.Exception.Interface;
using ROH.Service.Player.WebSocket.Interface;

namespace ROH.Test.Realtime;

public class ChunkSandboxRegistrationTests
{
    [Fact]
    public void DefaultOptionsAreDisabledForEveryEnvironment()
    {
        ChunkSandboxOptions options = new();
        Assert.False(options.ShouldEnable(isDevelopment: false));
        Assert.False(options.ShouldEnable(isDevelopment: true));
    }

    [Fact]
    public void RealtimeManagerResolvesWithoutSandboxHandler()
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton(Mock.Of<IExceptionHandler>());
        services.AddSingleton(Mock.Of<IPlayerPositionServiceSocket>());
        services.AddSingleton(Mock.Of<IRealtimeIdentityService>());
        services.AddSingleton(Mock.Of<IRealtimeSessionRegistry>());
        services.AddSingleton(Mock.Of<IPositionRepository>());
        services.AddSingleton(Mock.Of<IGlobalChatService>());
        services.AddSingleton(Options.Create(new RealtimeOptions()));
        services.AddSingleton<IRealtimeConnectionManager, RealtimeConnectionManager>();
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<IRealtimeConnectionManager>());
    }
}
