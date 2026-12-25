#nullable enable
using Assets.Scripts.Connection.WebSocket;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Assets.Scripts.World
{
    [Serializable]
    public sealed class ChunkPrefabCatalogEntry
    {
        public string prefabId = string.Empty;
        public GameObject? prefab;
    }

    // Scene-independent MonoBehaviour host that binds the authenticated WebSocketService
    // to ChunkRealtimeSocket<GameObject>, ChunkStreamer<GameObject> and UnityChunkPrefabs.
    // Attach to a unit-scale GameObject and provide approved prefab references explicitly;
    // no scene YAML edits, filesystem scans or unapproved IDs are used.
    [DisallowMultipleComponent]
    public sealed class ChunkSessionBehaviour : MonoBehaviour
    {
        [Header("World Manifest")]
        [SerializeField] private string _worldId = "roh-alpha";
        [SerializeField] [Min(1)] private int _baseVersion = 1;
        [SerializeField] [Min(1)] private int _generatorVersion = 1;
        [SerializeField] private int _seed = 12345;
        [SerializeField] [Min(1)] private int _chunkSizeMeters = 256;
        [SerializeField] [Min(1)] private int _catalogVersion = 1;

        [Header("Streaming")]
        [SerializeField] private Transform? _trackedTarget;
        [SerializeField] [Range(0, ChunkInterest.MaxRadius)] private int _interestRadiusChunks = 1;
        [SerializeField] [Min(1)] private int _frameBudget = 8;
        [SerializeField] [Min(0.25f)] private float _syncIntervalSeconds = 2f;

        [Header("Approved Prefab Catalog")]
        [SerializeField] private List<ChunkPrefabCatalogEntry> _catalogEntries = new List<ChunkPrefabCatalogEntry>();

        private ChunkRealtimeSocket<GameObject>? _binding;
        private ChunkRealtimeClient<GameObject>? _client;
        private ChunkCoord? _lastTargetChunk;
        private int _lastRadius = -1;
        private float _nextPollTime;
        private bool _configured;

        public bool IsBound => _binding != null;
        public int ActiveChunkCount => _client != null ? _client.ActiveCount : 0;
        public int PendingRequests => _client != null ? _client.PendingRequests : 0;
        public ChunkRealtimeClient<GameObject>? Client => _client;

        // Configures and binds the controller using Inspector-assigned catalog entries.
        public void Bind(WebSocketService socket, bool alreadyConnected = false)
        {
            if (socket == null)
                throw new ArgumentNullException(nameof(socket));

            var world = new ChunkWorldInfo(
                _worldId, _baseVersion, _generatorVersion, _seed, _chunkSizeMeters, _catalogVersion);
            var catalog = BuildCatalogFromEntries();
            Configure(socket, world, catalog, _trackedTarget, alreadyConnected);
        }

        // Programmatic entry point for scene bootstrap code and automated tests.
        public void Configure(
            WebSocketService socket,
            ChunkWorldInfo world,
            IReadOnlyDictionary<string, GameObject> catalog,
            Transform? trackedTarget,
            bool alreadyConnected = false)
        {
            if (socket == null)
                throw new ArgumentNullException(nameof(socket));
            if (world == null)
                throw new ArgumentNullException(nameof(world));
            if (catalog == null)
                throw new ArgumentNullException(nameof(catalog));
            if (transform.lossyScale != Vector3.one)
                throw new InvalidOperationException("ChunkSessionBehaviour requires a unit-scale transform.");

            Unbind();

            var streamer = new ChunkStreamer<GameObject>(key =>
                UnityChunkPrefabs.Create(key.X, key.Z, world.ChunkSizeMeters, catalog, transform));
            var session = new ChunkClientSession<GameObject>(world, streamer);
            var client = new ChunkRealtimeClient<GameObject>(session);
            var binding = new ChunkRealtimeSocket<GameObject>(socket, client);

            _trackedTarget = trackedTarget;
            _client = client;
            _binding = binding;
            _lastTargetChunk = null;
            _lastRadius = -1;
            _nextPollTime = Time.unscaledTime + _syncIntervalSeconds;
            _configured = true;

            binding.Bind();
            UpdateInterestIfNeeded(force: true);
            if (alreadyConnected)
                client.OnConnected();
        }

        public void Unbind()
        {
            if (_binding != null)
            {
                _binding.Dispose();
                _binding = null;
            }
            _client = null;
            _lastTargetChunk = null;
            _lastRadius = -1;
            _configured = false;
        }

        public void RequestImmediateSync()
        {
            if (_client == null || !_client.IsConnected)
                return;
            foreach (var coord in _client.Session.ActiveChunks)
            {
                if (!_client.Session.HasPendingRequestFor(coord))
                    _client.RequestSync(coord, forceSnapshot: false);
            }
        }

        private void Update()
        {
            if (!_configured || _binding == null || _client == null)
                return;

            UpdateInterestIfNeeded(force: false);

            if (_client.IsConnected && _syncIntervalSeconds > 0f && Time.unscaledTime >= _nextPollTime)
            {
                RequestImmediateSync();
                _nextPollTime = Time.unscaledTime + _syncIntervalSeconds;
            }

            _binding.Tick(Math.Max(1, _frameBudget));
        }

        private void OnDestroy()
        {
            Unbind();
        }

        private void UpdateInterestIfNeeded(bool force)
        {
            if (_client == null || _trackedTarget == null)
                return;

            Vector3 pos = _trackedTarget.position;
            int chunkSize = _client.World.ChunkSizeMeters;
            var currentChunk = new ChunkCoord(
                checked((int)Math.Floor((double)pos.x / chunkSize)),
                checked((int)Math.Floor((double)pos.z / chunkSize)));

            if (!force && _lastTargetChunk.HasValue && _lastTargetChunk.Value == currentChunk && _lastRadius == _interestRadiusChunks)
                return;

            _lastTargetChunk = currentChunk;
            _lastRadius = _interestRadiusChunks;
            _client.SetPosition(pos.x, pos.z, _interestRadiusChunks);
        }

        private Dictionary<string, GameObject> BuildCatalogFromEntries()
        {
            var dict = new Dictionary<string, GameObject>(StringComparer.Ordinal);
            for (int i = 0; i < _catalogEntries.Count; i++)
            {
                var entry = _catalogEntries[i];
                if (entry == null || string.IsNullOrWhiteSpace(entry.prefabId) || entry.prefab == null)
                    throw new InvalidOperationException("All catalog entries must define a prefabId and GameObject prefab.");
                if (!dict.TryAdd(entry.prefabId, entry.prefab))
                    throw new InvalidOperationException($"Duplicate prefabId '{entry.prefabId}' in catalog entries.");
            }
            return dict;
        }
    }
}
