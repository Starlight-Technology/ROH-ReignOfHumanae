#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;

using Assets.Scripts.World;

using NUnit.Framework;

using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

using Object = UnityEngine.Object;

public sealed class ChunkPrefabPlayModeTests
{
    [UnityTest]
    public IEnumerator AdjacentChunksLoadAndReleaseIndependentColliders()
    {
        Assert.IsTrue(Application.isPlaying);
        string path = AssetDatabase.GenerateUniqueAssetPath("Assets/ROHTestPiece.prefab");
        GameObject source = new GameObject("TestPiece");
        GameObject parent = new GameObject("ChunkRoot");
        var collider = source.AddComponent<BoxCollider>();
        collider.size = new Vector3(2, 2, 2);
        collider.center = Vector3.up;
        var prefab = PrefabUtility.SaveAsPrefabAsset(source, path);
        source.SetActive(false);
        try
        {
            Assert.IsNotNull(prefab);
            var catalog = new Dictionary<string, GameObject> { ["piece"] = prefab };
            var left = UnityChunkPrefabs.Create(-1, 0, 256, catalog, parent.transform);
            var right = UnityChunkPrefabs.Create(0, 0, 256, catalog, parent.transform);
            var first = new ChunkPiece(Guid.NewGuid(), "piece", 255, 0, 2);
            var second = new ChunkPiece(Guid.NewGuid(), "piece", 1, 0, 2);
            Assert.IsTrue(left.SetView(1, new[] { first }));
            Assert.IsTrue(right.SetView(1, new[] { second }));
            Assert.AreEqual(1, left.Process(1));
            Assert.AreEqual(1, right.Process(1));
            Assert.AreEqual(2, parent.transform.childCount);
            Physics.SyncTransforms();
            Assert.IsTrue(Physics.CheckSphere(new Vector3(-1, 1, 2), 0.1f));
            Assert.IsTrue(Physics.CheckSphere(new Vector3(1, 1, 2), 0.1f));
            Assert.IsFalse(left.SetView(1, new[] { first }));
            left.BeginUnload();
            Assert.AreEqual(1, left.Process(1));
            yield return null;
            Assert.AreEqual(1, parent.transform.childCount);
            Assert.IsFalse(Physics.CheckSphere(new Vector3(-1, 1, 2), 0.1f));
            Assert.IsTrue(Physics.CheckSphere(new Vector3(1, 1, 2), 0.1f));
            right.BeginUnload();
            Assert.AreEqual(1, right.Process(1));
            yield return null;
            Assert.AreEqual(0, parent.transform.childCount);
        }
        finally
        {
            Object.Destroy(parent);
            Object.Destroy(source);
            if (prefab)
                AssetDatabase.DeleteAsset(path);
        }
    }

    [UnityTest]
    public IEnumerator StreamerUnloadsDistantChunkBeforeSpawningReplacement()
    {
        Assert.IsTrue(Application.isPlaying);
        string path = AssetDatabase.GenerateUniqueAssetPath("Assets/ROHTestStreamPiece.prefab");
        GameObject source = new GameObject("TestStreamPiece");
        GameObject parent = new GameObject("StreamRoot");
        var collider = source.AddComponent<BoxCollider>();
        collider.size = new Vector3(2, 2, 2);
        collider.center = Vector3.up;
        var prefab = PrefabUtility.SaveAsPrefabAsset(source, path);
        source.SetActive(false);
        try
        {
            Assert.IsNotNull(prefab);
            var catalog = new Dictionary<string, GameObject> { ["piece"] = prefab };
            var streamer = new ChunkStreamer<GameObject>(key =>
                UnityChunkPrefabs.Create(key.X, key.Z, 256, catalog, parent.transform));
            var left = new ChunkCoord(0, 0);
            var right = new ChunkCoord(1, 0);
            Assert.IsTrue(streamer.SetInterest(new[] { left }));
            Assert.IsTrue(streamer.SetView(left, 1, new[]
            {
                new ChunkPiece(Guid.NewGuid(), "piece", 1, 0, 2)
            }));
            Assert.AreEqual(1, streamer.Process(1));
            Physics.SyncTransforms();
            Assert.IsTrue(Physics.CheckSphere(new Vector3(1, 1, 2), 0.1f));
            Assert.IsFalse(Physics.CheckSphere(new Vector3(257, 1, 2), 0.1f));

            Assert.IsTrue(streamer.SetInterest(new[] { right }));
            Assert.IsTrue(streamer.SetView(right, 1, new[]
            {
                new ChunkPiece(Guid.NewGuid(), "piece", 1, 0, 2)
            }));
            Assert.AreEqual(1, streamer.Process(1));
            yield return null;
            Assert.IsFalse(Physics.CheckSphere(new Vector3(1, 1, 2), 0.1f));
            Assert.IsFalse(Physics.CheckSphere(new Vector3(257, 1, 2), 0.1f));

            Assert.AreEqual(1, streamer.Process(1));
            Physics.SyncTransforms();
            Assert.IsTrue(Physics.CheckSphere(new Vector3(257, 1, 2), 0.1f));

            Assert.IsTrue(streamer.SetInterest(Array.Empty<ChunkCoord>()));
            Assert.AreEqual(1, streamer.Process(1));
            yield return null;
            Assert.IsFalse(Physics.CheckSphere(new Vector3(257, 1, 2), 0.1f));
            Assert.AreEqual(0, parent.transform.childCount);
        }
        finally
        {
            Object.Destroy(parent);
            Object.Destroy(source);
            if (prefab)
                AssetDatabase.DeleteAsset(path);
        }
    }

    [UnityTest]
    public IEnumerator ClientSessionAppliesPagedSnapshotAndDeltaToUnityLoaders()
    {
        Assert.IsTrue(Application.isPlaying);
        string path = AssetDatabase.GenerateUniqueAssetPath("Assets/ROHTestSessionPiece.prefab");
        GameObject source = new GameObject("TestSessionPiece");
        GameObject parent = new GameObject("SessionRoot");
        var collider = source.AddComponent<BoxCollider>();
        collider.size = new Vector3(2, 2, 2);
        collider.center = Vector3.up;
        var prefab = PrefabUtility.SaveAsPrefabAsset(source, path);
        source.SetActive(false);
        try
        {
            Assert.IsNotNull(prefab);
            var catalog = new Dictionary<string, GameObject> { ["piece"] = prefab };
            var world = new ChunkWorldInfo("world", 1, 1, 42, 256, 1);
            var streamer = new ChunkStreamer<GameObject>(key =>
                UnityChunkPrefabs.Create(key.X, key.Z, 256, catalog, parent.transform));
            var session = new ChunkClientSession<GameObject>(world, streamer);
            var chunk = new ChunkCoord(0, 0);
            Assert.IsTrue(session.SetPosition(0, 0, 0).Length == 1);
            Assert.IsTrue(session.TryCreateSyncRequest(chunk, false, out var snapshot));
            var first = new ChunkPiece(Guid.NewGuid(), "piece", 10, 0, 10);
            var second = new ChunkPiece(Guid.NewGuid(), "piece", 30, 0, 10);
            Assert.AreEqual(ChunkClientOutcome.Downloading, session.AcceptPage(
                new ChunkPageData(snapshot.RequestId, ChunkUpdateStatus.Snapshot, null, 1, 0, 2, new[] { first })));
            Assert.AreEqual(ChunkClientOutcome.Applied, session.AcceptPage(
                new ChunkPageData(snapshot.RequestId, ChunkUpdateStatus.Snapshot, null, 1, 1, 2, new[] { second })));
            Assert.AreEqual(1, session.Process(1));
            Assert.AreEqual(1, session.Process(1));
            Physics.SyncTransforms();
            Assert.IsTrue(Physics.CheckSphere(new Vector3(10, 1, 10), 0.1f));
            Assert.IsTrue(Physics.CheckSphere(new Vector3(30, 1, 10), 0.1f));

            Assert.IsTrue(session.TryCreateSyncRequest(chunk, false, out var delta));
            Assert.AreEqual(1, delta.KnownRevision);
            var third = new ChunkPiece(Guid.NewGuid(), "piece", 50, 0, 10);
            Assert.AreEqual(ChunkClientOutcome.Applied, session.AcceptPage(
                new ChunkPageData(delta.RequestId, ChunkUpdateStatus.Delta, 1, 2, 0, 1, new[] { third })));
            Assert.AreEqual(1, session.Process(1));
            Physics.SyncTransforms();
            Assert.IsTrue(Physics.CheckSphere(new Vector3(50, 1, 10), 0.1f));

            Assert.IsTrue(session.SetInterest(Array.Empty<ChunkCoord>()).Length == 0);
            Assert.AreEqual(3, session.Process(10));
            yield return null;
            Assert.AreEqual(0, parent.transform.childCount);
        }
        finally
        {
            Object.Destroy(parent);
            Object.Destroy(source);
            if (prefab)
                AssetDatabase.DeleteAsset(path);
        }
    }

    [UnityTest]
    public IEnumerator TwoClientsConvergeOnNegativeChunkHouseAndWallAndRecoverOnReconnect()
    {
        Assert.IsTrue(Application.isPlaying);
        string housePath = AssetDatabase.GenerateUniqueAssetPath("Assets/ROHTestHouse.prefab");
        string wallPath = AssetDatabase.GenerateUniqueAssetPath("Assets/ROHTestWall.prefab");
        var houseSrc = new GameObject("TestHouse");
        var wallSrc = new GameObject("TestWall");
        var rootA = new GameObject("ClientARoot");
        var rootB = new GameObject("ClientBRoot");

        var houseCol = houseSrc.AddComponent<BoxCollider>();
        houseCol.size = new Vector3(4, 3, 4);
        houseCol.center = new Vector3(0, 1.5f, 0);
        var wallCol = wallSrc.AddComponent<BoxCollider>();
        wallCol.size = new Vector3(2, 2, 1);
        wallCol.center = new Vector3(0, 1f, 0);

        var housePrefab = PrefabUtility.SaveAsPrefabAsset(houseSrc, housePath);
        var wallPrefab = PrefabUtility.SaveAsPrefabAsset(wallSrc, wallPath);
        houseSrc.SetActive(false);
        wallSrc.SetActive(false);

        try
        {
            Assert.IsNotNull(housePrefab);
            Assert.IsNotNull(wallPrefab);

            var catalog = new Dictionary<string, GameObject>
            {
                ["house_basic"] = housePrefab,
                ["wall_modular"] = wallPrefab
            };
            var world = new ChunkWorldInfo("roh-alpha", 1, 1, 42, 256, 1);
            var chunk = new ChunkCoord(0, -1); // world X [0..256), Z [-256..0)

            var sessionA = new ChunkClientSession<GameObject>(world, new ChunkStreamer<GameObject>(key =>
                UnityChunkPrefabs.Create(key.X, key.Z, 256, catalog, rootA.transform)));
            var sessionB = new ChunkClientSession<GameObject>(world, new ChunkStreamer<GameObject>(key =>
                UnityChunkPrefabs.Create(key.X, key.Z, 256, catalog, rootB.transform)));

            // Both players stand in chunk (0, -1) near (8, 0, -8).
            Assert.AreEqual(1, sessionA.SetPosition(8, -8, 0).Length);
            Assert.AreEqual(1, sessionB.SetPosition(8, -8, 0).Length);

            // Rev 1: house_basic at local (8, 0, 248) -> world (8, 0, -8).
            var house = new ChunkPiece(Guid.NewGuid(), "house_basic", 8, 0, 248);
            Assert.IsTrue(sessionA.TryCreateSyncRequest(chunk, false, out var reqA1));
            Assert.IsTrue(sessionB.TryCreateSyncRequest(chunk, false, out var reqB1));
            Assert.IsTrue(sessionA.HasPendingRequestFor(chunk));
            Assert.AreEqual(ChunkClientOutcome.Applied, sessionA.AcceptPage(
                new ChunkPageData(reqA1.RequestId, ChunkUpdateStatus.Snapshot, null, 1, 0, 1, new[] { house })));
            Assert.AreEqual(ChunkClientOutcome.Applied, sessionB.AcceptPage(
                new ChunkPageData(reqB1.RequestId, ChunkUpdateStatus.Snapshot, null, 1, 0, 1, new[] { house })));
            Assert.IsFalse(sessionA.HasPendingRequestFor(chunk));

            Assert.AreEqual(1, sessionA.Process(4));
            Assert.AreEqual(1, sessionB.Process(4));
            Assert.AreEqual(1, rootA.transform.childCount);
            Assert.AreEqual(1, rootB.transform.childCount);

            // Rev 2: incremental delta adds wall_modular at local (14, 0, 248) -> world (14, 0, -8).
            var wall = new ChunkPiece(Guid.NewGuid(), "wall_modular", 14, 0, 248);
            Assert.IsTrue(sessionA.TryCreateSyncRequest(chunk, false, out var reqA2));
            Assert.IsTrue(sessionB.TryCreateSyncRequest(chunk, false, out var reqB2));
            Assert.AreEqual(1, reqA2.KnownRevision);
            Assert.AreEqual(1, reqB2.KnownRevision);
            Assert.AreEqual(ChunkClientOutcome.Applied, sessionA.AcceptPage(
                new ChunkPageData(reqA2.RequestId, ChunkUpdateStatus.Delta, 1, 2, 0, 1, new[] { wall })));
            Assert.AreEqual(ChunkClientOutcome.Applied, sessionB.AcceptPage(
                new ChunkPageData(reqB2.RequestId, ChunkUpdateStatus.Delta, 1, 2, 0, 1, new[] { wall })));

            Assert.AreEqual(1, sessionA.Process(4));
            Assert.AreEqual(1, sessionB.Process(4));
            Physics.SyncTransforms();

            Assert.AreEqual(2, rootA.transform.childCount);
            Assert.AreEqual(2, rootB.transform.childCount);
            Assert.AreEqual(new Vector3(8f, 0f, -8f), rootA.transform.GetChild(0).position);
            Assert.AreEqual(new Vector3(14f, 0f, -8f), rootA.transform.GetChild(1).position);
            Assert.AreEqual(rootA.transform.GetChild(0).position, rootB.transform.GetChild(0).position);
            Assert.AreEqual(rootA.transform.GetChild(1).position, rootB.transform.GetChild(1).position);
            Assert.IsTrue(Physics.CheckSphere(new Vector3(8f, 1.5f, -8f), 0.1f));
            Assert.IsTrue(Physics.CheckSphere(new Vector3(14f, 1f, -8f), 0.1f));

            // Client B disconnects -> drains completely -> reconnects with fresh snapshot.
            sessionB.Disconnect();
            Assert.AreEqual(2, sessionB.Process(10));
            yield return null;
            Assert.AreEqual(0, rootB.transform.childCount);

            Assert.AreEqual(1, sessionB.SetPosition(8, -8, 0).Length);
            Assert.IsTrue(sessionB.TryCreateSyncRequest(chunk, true, out var reqBReconnect));
            Assert.IsNull(reqBReconnect.KnownRevision);
            Assert.AreEqual(ChunkClientOutcome.Applied, sessionB.AcceptPage(
                new ChunkPageData(reqBReconnect.RequestId, ChunkUpdateStatus.Snapshot, null, 2, 0, 2, new[] { house, wall })));
            Assert.AreEqual(2, sessionB.Process(10));
            Assert.AreEqual(2, rootB.transform.childCount);

            // Both clients leave the region -> zero leaked instances or colliders.
            sessionA.SetInterest(Array.Empty<ChunkCoord>());
            sessionB.SetInterest(Array.Empty<ChunkCoord>());
            Assert.AreEqual(2, sessionA.Process(10));
            Assert.AreEqual(2, sessionB.Process(10));
            yield return null;
            Assert.AreEqual(0, rootA.transform.childCount);
            Assert.AreEqual(0, rootB.transform.childCount);
            Assert.IsFalse(Physics.CheckSphere(new Vector3(8f, 1.5f, -8f), 0.1f));
            Assert.IsFalse(Physics.CheckSphere(new Vector3(14f, 1f, -8f), 0.1f));
        }
        finally
        {
            Object.Destroy(rootA);
            Object.Destroy(rootB);
            Object.Destroy(houseSrc);
            Object.Destroy(wallSrc);
            if (housePrefab) AssetDatabase.DeleteAsset(housePath);
            if (wallPrefab) AssetDatabase.DeleteAsset(wallPath);
        }
    }

    [Test]
    public void RejectsSceneObjectsAndTriggerOnlyPrefabs()
    {
        string path = AssetDatabase.GenerateUniqueAssetPath("Assets/ROHTestTrigger.prefab");
        var source = new GameObject("TriggerOnly");
        source.AddComponent<BoxCollider>().isTrigger = true;
        var prefab = PrefabUtility.SaveAsPrefabAsset(source, path);
        try
        {
            Assert.IsNotNull(prefab);
            foreach (var candidate in new[] { source, prefab })
            {
                var catalog = new Dictionary<string, GameObject> { ["piece"] = candidate };
                Assert.Throws<ArgumentException>(() => UnityChunkPrefabs.Create(0, 0, 256, catalog, source.transform));
            }
        }
        finally
        {
            Object.Destroy(source);
            if (prefab)
                AssetDatabase.DeleteAsset(path);
        }
    }
}
#endif
