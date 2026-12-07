using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>Owner input and server inventory checks for flashbangs and grenades.</summary>
public sealed class PlayerThrowableAbilities : NetworkBehaviour
{
    [SerializeField, Min(0f)] private float throwForwardOffset = 0.55f;
    [SerializeField, Min(0f)] private float throwHeightOffset = 0.05f;

    private Camera playerCamera;
    private LocalBuyMenu inventory;
    private PlayerCombat combat;

    private void Awake()
    {
        playerCamera = GetComponentInChildren<Camera>(true);
        inventory = GetComponent<LocalBuyMenu>();
        combat = GetComponent<PlayerCombat>();
    }

    private void Update()
    {
        if (!IsSpawned || !IsOwner || playerCamera == null) return;
        Keyboard keyboard = Keyboard.current;
        if (keyboard == null) return;

        if (keyboard.zKey.wasPressedThisFrame && inventory != null && inventory.Flashbangs > 0)
            ThrowFlashbangServerRpc(playerCamera.transform.position, playerCamera.transform.forward);
        if (keyboard.xKey.wasPressedThisFrame && inventory != null && inventory.Grenades > 0)
            ThrowGrenadeServerRpc(playerCamera.transform.position, playerCamera.transform.forward);
    }

    [ServerRpc(RequireOwnership = true)]
    private void ThrowFlashbangServerRpc(Vector3 requestedOrigin, Vector3 direction)
    {
        if (!CanThrow(requestedOrigin, direction) || inventory == null) return;
        if (Resources.Load<GameObject>("FlashbangProjectile") == null)
        {
            Debug.LogError("Missing Resources/FlashbangProjectile.prefab.", this);
            return;
        }
        if (!inventory.TryConsumeFlashbangServer()) return;
        SpawnThrowable("FlashbangProjectile", requestedOrigin, direction);
    }

    [ServerRpc(RequireOwnership = true)]
    private void ThrowGrenadeServerRpc(Vector3 requestedOrigin, Vector3 direction)
    {
        if (!CanThrow(requestedOrigin, direction) || inventory == null) return;
        if (Resources.Load<GameObject>("GrenadeProjectile") == null)
        {
            Debug.LogError("Missing Resources/GrenadeProjectile.prefab.", this);
            return;
        }
        if (!inventory.TryConsumeGrenadeServer()) return;
        SpawnThrowable("GrenadeProjectile", requestedOrigin, direction);
    }

    private bool CanThrow(Vector3 requestedOrigin, Vector3 direction)
    {
        if (!IsServer || combat == null || combat.Health <= 0 || direction.sqrMagnitude < 0.001f) return false;
        if (MatchDirector.Instance != null && MatchDirector.Instance.Phase != MatchPhase.Combat) return false;
        // Bound the owner-provided camera origin to prevent arbitrary remote spawns.
        return (requestedOrigin - transform.position).sqrMagnitude <= 9f;
    }

    private void SpawnThrowable(string resourceName, Vector3 cameraPosition, Vector3 direction)
    {
        GameObject prefab = Resources.Load<GameObject>(resourceName);
        if (prefab == null)
        {
            Debug.LogError($"Missing Resources/{resourceName}.prefab.", this);
            return;
        }

        direction.Normalize();
        Vector3 origin = cameraPosition + direction * throwForwardOffset + Vector3.up * throwHeightOffset;
        Quaternion rotation = Quaternion.LookRotation(direction, Vector3.up);
        GameObject thrownObject = Instantiate(prefab, origin, rotation);
        ThrowableProjectile projectile = thrownObject.GetComponent<ThrowableProjectile>();
        NetworkObject networkObject = thrownObject.GetComponent<NetworkObject>();
        if (projectile == null || networkObject == null)
        {
            Debug.LogError($"Resources/{resourceName}.prefab needs ThrowableProjectile and NetworkObject components.", thrownObject);
            Destroy(thrownObject);
            return;
        }

        projectile.Launch(direction, OwnerClientId);
        networkObject.Spawn(true);
    }
}
