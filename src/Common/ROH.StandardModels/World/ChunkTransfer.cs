using System;
using System.Collections.Generic;

namespace ROH.StandardModels.World
{
    // One ordered response per request. Discard an incomplete transfer on timeout or disconnect.
    public sealed class ChunkTransfer
    {
        public const int MaxPageObjects = 256;

        private readonly Guid _requestId;
        private readonly ChunkReplica _target;
        private readonly WorldManifest _world;
        private readonly int _x;
        private readonly int _z;
        private IChunkObject[]? _objects;
        private long? _from;
        private long _revision;
        private int _received;
        private bool _closed;

        public ChunkTransfer(Guid requestId, ChunkReplica target, WorldManifest world, int x, int z)
        {
            if (requestId == Guid.Empty)
                throw new ArgumentException("Missing request ID.", nameof(requestId));

            _requestId = requestId;
            _target = target;
            _world = world;
            _x = x;
            _z = z;
        }

        // Null means another page is required. A gap invalidates the entire response.
        public ChunkApplyResult? Accept(Guid requestId, long? fromRevision, long revision,
            int offset, int total, IReadOnlyList<IChunkObject> page)
        {
            if (_closed || requestId != _requestId)
                return ChunkApplyResult.Ignored;

            if (total < 0 || total > WorldManifest.MaxChunkObjects || offset != _received ||
                page == null || page.Count > MaxPageObjects || page.Count > total - offset ||
                (page.Count == 0 && total > 0) || (_objects != null &&
                (total != _objects.Length || revision != _revision || fromRevision != _from)))
            {
                _closed = true;
                return ChunkApplyResult.NeedsSnapshot;
            }

            if (_objects == null)
            {
                _objects = new IChunkObject[total];
                _revision = revision;
                _from = fromRevision;
            }

            for (int i = 0; i < page.Count; i++)
                _objects[_received++] = page[i];
            if (_received < total)
                return null;

            _closed = true;
            return _target.Apply(_world, _x, _z, _from, _revision, _objects);
        }
    }
}
