using System;
using System.Collections.Generic;

using UnityEngine;

using Object = UnityEngine.Object;

namespace Assets.Scripts.World
{
    // The host supplies reviewed prefab assets for the active catalog. No runtime path lookup.
    public static class UnityChunkPrefabs
    {
        public static ChunkPrefabLoader<GameObject> Create(int x, int z, int size,
            IReadOnlyDictionary<string, GameObject> catalog, Transform parent)
        {
            if (!parent || parent.lossyScale != Vector3.one)
                throw new ArgumentException("Expected a unit-scale chunk parent.", nameof(parent));

            foreach (var pair in catalog)
            {
                var prefab = pair.Value;
                if (!prefab || prefab.scene.IsValid() || !prefab.activeSelf || !HasSolidCollider(prefab))
                    throw new ArgumentException("Expected active prefab assets with solid colliders.", nameof(catalog));
            }

            return new ChunkPrefabLoader<GameObject>(x, z, size, catalog,
                (prefab, worldX, y, worldZ) =>
                {
                    if (!parent || !prefab)
                        throw new InvalidOperationException("Missing chunk parent or prefab.");
                    var position = new Vector3((float)worldX, (float)y, (float)worldZ);
                    return Object.Instantiate(prefab, position, Quaternion.identity, parent);
                },
                instance =>
                {
                    if (!instance)
                        return;
                    instance.SetActive(false);
                    Object.Destroy(instance);
                });
        }

        private static bool HasSolidCollider(GameObject prefab)
        {
            foreach (var collider in prefab.GetComponentsInChildren<Collider>(true))
            {
                if (!collider.enabled || collider.isTrigger)
                    continue;
                var node = collider.transform;
                while (node != prefab.transform && node.gameObject.activeSelf)
                    node = node.parent;
                if (node == prefab.transform)
                    return true;
            }
            return false;
        }
    }
}
