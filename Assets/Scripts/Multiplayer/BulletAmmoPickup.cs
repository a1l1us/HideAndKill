using Unity.Netcode;
using UnityEngine;

/// <summary>Networked ammo cache. The server grants one shot to the first empty player touching it.</summary>
[RequireComponent(typeof(NetworkObject), typeof(Collider))]
public sealed class BulletAmmoPickup : NetworkBehaviour
{
    [SerializeField, Min(0f)] private float lifetime = 30f;
    private NetworkObject networkObject;
    private float spawnedAt;
    private bool collected;

    private void Awake()
    {
        networkObject = GetComponent<NetworkObject>();
        Collider pickupCollider = GetComponent<Collider>();
        pickupCollider.isTrigger = true;
    }

    public override void OnNetworkSpawn()
    {
        spawnedAt = Time.time;
        if (!IsServer) return;
        // A physics trigger requires a Rigidbody on one participant; this one is stationary.
        if (GetComponent<Rigidbody>() == null)
        {
            Rigidbody body = gameObject.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
        }
    }

    private void Update()
    {
        if (IsServer && lifetime > 0f && Time.time - spawnedAt >= lifetime) Despawn();
    }

    private void OnTriggerEnter(Collider other)
    {
        if (!IsServer || collected) return;
        PlayerCombat player = other.GetComponentInParent<PlayerCombat>();
        if (player == null || !player.TryCollectBulletServer()) return;
        collected = true;
        Despawn();
    }

    private void Despawn()
    {
        if (networkObject != null && networkObject.IsSpawned) networkObject.Despawn(true);
        else if (IsServer) Destroy(gameObject);
    }
}
