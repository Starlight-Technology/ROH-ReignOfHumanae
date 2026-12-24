using MessagePack;

namespace ROH.Gateway.Realtime;

internal static class SandboxMessagePack
{
    private static readonly MessagePackSerializerOptions Options =
        MessagePackSerializerOptions.Standard.WithSecurity(MessagePackSecurity.UntrustedData);

    internal static T? Decode<T>(byte[] payload, int fields) where T : class
    {
        // Requests use a fixed-size MessagePack array with fewer than 16 fields.
        if (payload is not { Length: > 0 and <= 1024 } || payload[0] != 0x90 + fields)
            return null;
        try
        {
            var value = MessagePackSerializer.Deserialize<T>(payload, Options, out int consumed);
            return consumed == payload.Length ? value : null;
        }
        catch (MessagePackSerializationException)
        {
            return null;
        }
    }
}
