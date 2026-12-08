using Unity.Netcode;
using UnityEngine;

/// <summary>Place in the map to keep one money coin available, respawning it after collection.</summary>
[DisallowMultipleComponent]
public sealed class WorldCoinSpawnPoint : MonoBehaviour
{
    [SerializeField, Min(0)] private int cashReward = 500;
    [SerializeField, Min(0f)] private float respawnCooldownSeconds = 30f;
    [SerializeField] private Vector3 coinOffset = new(0f, 0.35f, 0f);

    private GameObject coinPrefab;
    private NetworkObject activeCoin;
    private double respawnAt;
    private bool initialSpawnPending = true;

    private void Awake()
    {
        coinPrefab = Resources.Load<GameObject>("WorldCoin");
        if (coinPrefab == null)
            Debug.LogError("World coin prefab was not found at Assets/Resources/WorldCoin.prefab.", this);
    }

    private void Update()
    {
        NetworkManager manager = NetworkManager.Singleton;
        if (manager == null || !manager.IsListening || !manager.IsServer || coinPrefab == null) return;

        if (initialSpawnPending)
        {
            initialSpawnPending = false;
            SpawnCoinServer();
            return;
        }

        if (activeCoin == null && respawnAt > 0d && manager.ServerTime.Time >= respawnAt)
            SpawnCoinServer();
    }

    public void ServerOnCoinCollected(WorldCoinPickup coin)
    {
        NetworkManager manager = NetworkManager.Singleton;
        if (manager == null || !manager.IsServer || coin == null) return;
        if (activeCoin == coin.NetworkObject) activeCoin = null;
        respawnAt = manager.ServerTime.Time + respawnCooldownSeconds;
    }

    private void SpawnCoinServer()
    {
        NetworkManager manager = NetworkManager.Singleton;
        if (manager == null || !manager.IsListening || !manager.IsServer || activeCoin != null) return;

        GameObject instance = Instantiate(coinPrefab, transform.position + coinOffset, transform.rotation);
        WorldCoinPickup pickup = instance.GetComponent<WorldCoinPickup>();
        NetworkObject networkObject = instance.GetComponent<NetworkObject>();
        if (pickup == null || networkObject == null)
        {
            Debug.LogError("WorldCoin prefab needs WorldCoinPickup and NetworkObject components.", instance);
            Destroy(instance);
            return;
        }

        pickup.ConfigureServer(this, cashReward);
        networkObject.Spawn(true);
        activeCoin = networkObject;
        respawnAt = 0d;
    }

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(1f, 0.72f, 0.08f, 1f);
        Gizmos.DrawWireSphere(transform.position + coinOffset, 0.5f);
    }
}
