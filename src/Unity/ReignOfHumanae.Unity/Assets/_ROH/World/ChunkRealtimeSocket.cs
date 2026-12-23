#nullable enable
using Assets.Scripts.Connection.WebSocket;
using Assets.Scripts.Helpers;
using Assets.Scripts.Models.Character;

using System;
using System.Threading.Tasks;

using UnityEngine;

namespace Assets.Scripts.World
{
    // Binds the transport-neutral chunk client to the existing authenticated socket.
    // Scene bootstrap supplies the approved catalog and world manifest; all state
    // changes and loader processing are marshalled to the Unity main thread.
    public sealed class ChunkRealtimeSocket<T> : IDisposable where T : class
    {
        private readonly WebSocketService _socket;
        private readonly ChunkRealtimeClient<T> _client;
        private readonly Action<Action> _dispatch;
        private volatile bool _bound;

        public ChunkRealtimeClient<T> Client => _client;

        public ChunkRealtimeSocket(WebSocketService socket, ChunkRealtimeClient<T> client)
            : this(socket, client, CreateUnityDispatch())
        {
        }

        public ChunkRealtimeSocket(WebSocketService socket, ChunkRealtimeClient<T> client, Action<Action> dispatch)
        {
            _socket = socket ?? throw new ArgumentNullException(nameof(socket));
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _dispatch = dispatch ?? throw new ArgumentNullException(nameof(dispatch));
        }

        public void Bind()
        {
            if (_bound)
                return;
            _bound = true;
            _socket.OnConnected += HandleConnected;
            _socket.OnDisconnected += HandleDisconnected;
            _socket.OnMessage += HandleMessage;
        }

        // Call from the Unity main thread each frame after the socket has dispatched.
        public void Tick(int frameBudget)
        {
            if (!_bound)
                return;
            while (_client.TryDequeueOutgoing(out var message))
                _ = SendAsync(message);
            _client.Process(frameBudget);
        }

        public void Dispose()
        {
            if (!_bound)
                return;
            _bound = false;
            _socket.OnConnected -= HandleConnected;
            _socket.OnDisconnected -= HandleDisconnected;
            _socket.OnMessage -= HandleMessage;
            _client.OnDisconnected();
        }

        private static Action<Action> CreateUnityDispatch()
        {
            var dispatcher = UnityMainThreadDispatcher.Instance();
            return action => dispatcher.Enqueue(action);
        }

        private void HandleConnected()
        {
            if (!_bound)
                return;
            _dispatch(() =>
            {
                if (_bound)
                    _client.OnConnected();
            });
        }

        private void HandleDisconnected()
        {
            if (!_bound)
                return;
            _dispatch(() =>
            {
                if (_bound)
                    _client.OnDisconnected();
            });
        }

        private void HandleMessage(RealtimeEnvelope envelope)
        {
            if (!_bound || envelope == null)
                return;
            string type = envelope.Type;
            byte[] payload = envelope.Payload ?? Array.Empty<byte>();
            _dispatch(() =>
            {
                if (_bound)
                    _client.TryHandleMessage(type, payload, out _);
            });
        }

        private async Task SendAsync(ChunkOutgoingMessage message)
        {
            try
            {
                await _socket.SendAsync(new RealtimeEnvelope
                {
                    Type = message.EventType,
                    Payload = message.Payload
                });
            }
            catch (Exception ex)
            {
                Debug.LogError($"[WS] Chunk send error: {ex.Message}");
                _dispatch(() =>
                {
                    if (_bound)
                        _client.OnDisconnected();
                });
            }
        }
    }
}
