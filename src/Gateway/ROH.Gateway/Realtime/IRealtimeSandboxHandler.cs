using ROH.Contracts.WebSocket;

namespace ROH.Gateway.Realtime;

// Optional extension for isolated hosts. The normal Gateway has no registration.
public interface IRealtimeSandboxHandler
{
    Task HandleAsync(RealtimeClientSession session, RealtimeEnvelope envelope, CancellationToken token);
}
