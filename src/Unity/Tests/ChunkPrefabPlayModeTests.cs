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
