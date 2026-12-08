using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Adds the multiplayer gameplay objects to the art-only Map_v1 scene. Attach this
/// to the Map_v1 environment root so placement can be derived from its geometry.
/// Spawn markers are local scene helpers; levers and ammo pickups are server spawned.
/// </summary>
[DisallowMultipleComponent]
public sealed class MapV1GameplaySetup : MonoBehaviour
{
    [Header("Resources prefab names")]
    [SerializeField] private string teamOneSpawnResource = "PlayerSpawn_TeamOne";
    [SerializeField] private string teamTwoSpawnResource = "PlayerSpawn_TeamTwo";
    [SerializeField] private string leverResource = "LeverObjective";
    [SerializeField] private string bulletPickupResource = "BulletPickup";

    [Header("Gameplay placement")]
    [SerializeField, Min(0f)] private float spawnInsetFraction = 0.12f;
    [SerializeField, Min(0f)] private float spawnPairSpreadFraction = 0.055f;
    [SerializeField, Min(0f)] private float leverSpreadFraction = 0.22f;
    [SerializeField, Min(0f)] private float pickupHeight = 0.4f;
    [SerializeField, Min(0f)] private float leverHeight = 0.5f;
    [SerializeField, Min(0f)] private float ammoRespawnCooldownSeconds = 20f;
    [SerializeField, Range(0, 12)] private int worldCoinSpawnPointCount = 5;

    private static readonly HashSet<int> SetUpScenes = new();
    private readonly List<AmmoPoint> ammoPoints = new();
    private Bounds mapBounds;
    private int sceneHandle;
    private bool boundsReady;
    private bool localSpawnMarkersCreated;
    private bool serverObjectsCreated;
    private double nextAmmoCheckAt;

    private sealed class AmmoPoint
    {
        public Vector3 Position;
        public NetworkObject ActivePickup;
        public double RespawnAt;
        public bool HasSpawned;
    }

    private void Awake()
    {
        sceneHandle = gameObject.scene.handle;
        if (!SetUpScenes.Add(sceneHandle))
        {
            Debug.LogWarning("Duplicate MapV1GameplaySetup ignored in scene " + gameObject.scene.name + ".", this);
            enabled = false;
            return;
        }

        boundsReady = TryGetMapBounds(out mapBounds);
        if (!boundsReady)
            Debug.LogWarning("Map_v1 gameplay setup could not find renderer bounds; using the environment root as a placement fallback.", this);
    }

    private void OnDestroy()
    {
        if (sceneHandle != 0) SetUpScenes.Remove(sceneHandle);
    }

    private void Start()
    {
        // Create markers before PlayerTeamVisual's first Update can choose its
        // fallback location for the owning player.
        if (enabled && !localSpawnMarkersCreated)
        {
            CreateLocalSpawnMarkers();
            localSpawnMarkersCreated = true;
        }
    }

    private void Update()
    {
        if (!enabled) return;
        if (!localSpawnMarkersCreated)
        {
            CreateLocalSpawnMarkers();
            localSpawnMarkersCreated = true;
        }

        NetworkManager manager = NetworkManager.Singleton;
        if (manager == null || !manager.IsListening || !manager.IsServer) return;

        if (!serverObjectsCreated)
        {
            CreateServerGameplayObjects();
            serverObjectsCreated = true;
            nextAmmoCheckAt = Time.unscaledTimeAsDouble;
        }

        if (Time.unscaledTimeAsDouble >= nextAmmoCheckAt)
        {
            UpdateAmmoPickups();
            nextAmmoCheckAt = Time.unscaledTimeAsDouble + 0.25d;
        }
    }

    private void CreateLocalSpawnMarkers()
    {
        GameObject teamOnePrefab = Resources.Load<GameObject>(teamOneSpawnResource);
        GameObject teamTwoPrefab = Resources.Load<GameObject>(teamTwoSpawnResource);
        if (teamOnePrefab == null || teamTwoPrefab == null)
            Debug.LogError("Map_v1 needs spawn prefabs in Resources named " + teamOneSpawnResource + " and " + teamTwoSpawnResource + ".", this);

        float xInset = Mathf.Max(2f, mapBounds.size.x * spawnInsetFraction);
        float spreadX = Mathf.Max(1.5f, mapBounds.size.x * spawnPairSpreadFraction);
        float zCenter = mapBounds.center.z;
        float zSpread = Mathf.Max(1.5f, mapBounds.size.z * spawnPairSpreadFraction);
        Vector3 teamOneCenter = new(mapBounds.min.x + xInset, 0f, zCenter);
        Vector3 teamTwoCenter = new(mapBounds.max.x - xInset, 0f, zCenter);

        CreateSpawnMarker(teamOnePrefab, PlayerSpawnTeam.TeamOne, teamOneCenter + Vector3.forward * zSpread, teamTwoCenter);
        CreateSpawnMarker(teamOnePrefab, PlayerSpawnTeam.TeamOne, teamOneCenter - Vector3.forward * zSpread, teamTwoCenter);
        CreateSpawnMarker(teamTwoPrefab, PlayerSpawnTeam.TeamTwo, teamTwoCenter + Vector3.forward * zSpread, teamOneCenter);
        CreateSpawnMarker(teamTwoPrefab, PlayerSpawnTeam.TeamTwo, teamTwoCenter - Vector3.forward * zSpread, teamOneCenter);
    }

    private void CreateSpawnMarker(GameObject prefab, PlayerSpawnTeam team, Vector3 requestedPosition, Vector3 lookAt)
    {
        if (!TryFindWalkablePosition(new Vector2(requestedPosition.x, requestedPosition.z), out Vector3 groundPosition))
        {
            Debug.LogWarning("Map_v1 could not find walkable ground for a " + team + " spawn marker near " + requestedPosition + ".", this);
            return;
        }

        Quaternion rotation = Quaternion.LookRotation(new Vector3(lookAt.x - groundPosition.x, 0f, lookAt.z - groundPosition.z), Vector3.up);
        GameObject marker = prefab != null
            ? Instantiate(prefab, groundPosition, rotation)
            : new GameObject(team + " Runtime Spawn Marker");
        marker.name = team + " Spawn Point";
        if (prefab == null) marker.transform.SetPositionAndRotation(groundPosition, rotation);
        PlayerSpawnPoint spawnPoint = marker.GetComponent<PlayerSpawnPoint>();
        if (spawnPoint == null) spawnPoint = marker.AddComponent<PlayerSpawnPoint>();
        spawnPoint.Team = team;
        marker.transform.position = groundPosition;
        marker.transform.rotation = rotation;
        foreach (Collider markerCollider in marker.GetComponentsInChildren<Collider>(true))
            markerCollider.enabled = false;
    }

    private void CreateServerGameplayObjects()
    {
        CreateLevers();
        CreateAmmoPositions();
        CreateWorldCoinSpawnPoints();
    }

    private void CreateLevers()
    {
        GameObject leverPrefab = Resources.Load<GameObject>(leverResource);
        if (leverPrefab == null)
        {
            Debug.LogError("Map_v1 could not load the networked lever prefab Resources/" + leverResource + ".prefab.", this);
            return;
        }

        Vector3 center = mapBounds.center;
        float spread = Mathf.Max(4f, mapBounds.size.x * leverSpreadFraction);
        for (int index = 0; index < 3; index++)
        {
            float normalized = index - 1f;
            Vector2 candidate = new(center.x + normalized * spread, center.z);
            if (!TryFindWalkablePosition(candidate, out Vector3 groundPosition))
            {
                Debug.LogWarning("Map_v1 could not find walkable ground for lever " + (index + 1) + ".", this);
                continue;
            }

            Quaternion rotation = Quaternion.LookRotation(Vector3.forward, Vector3.up);
            GameObject leverObject = Instantiate(leverPrefab, groundPosition + Vector3.up * leverHeight, rotation);
            leverObject.name = "Lever " + (index + 1);
            LeverObjective lever = leverObject.GetComponent<LeverObjective>();
            NetworkObject networkObject = leverObject.GetComponent<NetworkObject>();
            if (lever == null || networkObject == null)
            {
                Debug.LogError("The Map_v1 lever prefab needs LeverObjective and NetworkObject components.", leverObject);
                Destroy(leverObject);
                continue;
            }

            lever.ConfigureIndex(index);
            networkObject.Spawn(true);
            // Reassert after spawn so the authoritative value is sent as a delta
            // even if NGO serialized its initial state before OnNetworkSpawn.
            lever.ConfigureIndex(index);
        }
    }

    private void CreateAmmoPositions()
    {
        float xInset = Mathf.Max(4f, mapBounds.size.x * 0.22f);
        float zInset = Mathf.Max(4f, mapBounds.size.z * 0.22f);
        Vector2[] candidates =
        {
            new(mapBounds.min.x + xInset, mapBounds.min.z + zInset),
            new(mapBounds.min.x + xInset, mapBounds.max.z - zInset),
            new(mapBounds.center.x, mapBounds.min.z + zInset),
            new(mapBounds.center.x, mapBounds.max.z - zInset),
            new(mapBounds.max.x - xInset, mapBounds.min.z + zInset),
            new(mapBounds.max.x - xInset, mapBounds.max.z - zInset)
        };

        foreach (Vector2 candidate in candidates)
        {
            if (!TryFindWalkablePosition(candidate, out Vector3 groundPosition))
            {
                Debug.LogWarning("Map_v1 could not find walkable ground for an ammo pickup near " + candidate + ".", this);
                continue;
            }
            ammoPoints.Add(new AmmoPoint { Position = groundPosition + Vector3.up * pickupHeight });
        }
    }

    private void CreateWorldCoinSpawnPoints()
    {
        int placed = 0;
        int attempts = Mathf.Max(20, worldCoinSpawnPointCount * 12);
        float xInset = Mathf.Max(2f, mapBounds.size.x * 0.08f);
        float zInset = Mathf.Max(2f, mapBounds.size.z * 0.08f);
        for (int attempt = 0; attempt < attempts && placed < worldCoinSpawnPointCount; attempt++)
        {
            float x = Random.Range(mapBounds.min.x + xInset, mapBounds.max.x - xInset);
            float z = Random.Range(mapBounds.min.z + zInset, mapBounds.max.z - zInset);
            if (!TryFindWalkablePosition(new Vector2(x, z), out Vector3 groundPosition)) continue;

            GameObject spawnObject = new GameObject("World Coin Spawn Point " + (placed + 1));
            spawnObject.transform.SetPositionAndRotation(groundPosition, Quaternion.identity);
            spawnObject.AddComponent<WorldCoinSpawnPoint>();
            placed++;
        }

        if (placed < worldCoinSpawnPointCount)
            Debug.LogWarning("Map_v1 placed " + placed + " of " + worldCoinSpawnPointCount + " world coin spawn points because walkable ground could not be found at more random map positions.", this);
    }

    private void UpdateAmmoPickups()
    {
        NetworkManager manager = NetworkManager.Singleton;
        if (manager == null || !manager.IsListening || !manager.IsServer) return;

        GameObject pickupPrefab = Resources.Load<GameObject>(bulletPickupResource);
        if (pickupPrefab == null)
        {
            if (ammoPoints.Count > 0) Debug.LogError("Map_v1 could not load the networked ammo prefab Resources/" + bulletPickupResource + ".prefab.", this);
            ammoPoints.Clear();
            return;
        }

        double now = manager.ServerTime.Time;
        foreach (AmmoPoint point in ammoPoints)
        {
            if (point.ActivePickup != null && point.ActivePickup.IsSpawned) continue;
            point.ActivePickup = null;
            if (point.HasSpawned && point.RespawnAt < 0d)
            {
                point.RespawnAt = now + ammoRespawnCooldownSeconds;
                continue;
            }
            if (point.HasSpawned && now < point.RespawnAt) continue;

            GameObject pickup = Instantiate(pickupPrefab, point.Position, Quaternion.identity);
            NetworkObject networkObject = pickup.GetComponent<NetworkObject>();
            if (networkObject == null)
            {
                Debug.LogError("The Map_v1 bullet pickup prefab needs a NetworkObject component.", pickup);
                Destroy(pickup);
                continue;
            }

            networkObject.Spawn(true);
            point.ActivePickup = networkObject;
            point.HasSpawned = true;
            point.RespawnAt = -1d;
        }
    }

    private bool TryGetMapBounds(out Bounds bounds)
    {
        bool found = false;
        bounds = new Bounds(transform.position, Vector3.one * 20f);
        foreach (Renderer renderer in GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null || !renderer.enabled) continue;
            if (!found) { bounds = renderer.bounds; found = true; }
            else bounds.Encapsulate(renderer.bounds);
        }
        if (found)
        {
            // Avoid landscape skybox/particle extents dominating the gameplay footprint.
            bounds.Expand(new Vector3(-Mathf.Min(4f, bounds.size.x * 0.08f), 0f, -Mathf.Min(4f, bounds.size.z * 0.08f)));
            return bounds.size.x > 2f && bounds.size.z > 2f;
        }

        foreach (Collider collider in GetComponentsInChildren<Collider>(true))
        {
            if (collider == null || collider.isTrigger) continue;
            if (!found) { bounds = collider.bounds; found = true; }
            else bounds.Encapsulate(collider.bounds);
        }
        return found && bounds.size.x > 2f && bounds.size.z > 2f;
    }

    private bool TryFindWalkablePosition(Vector2 requested, out Vector3 position)
    {
        requested.x = Mathf.Clamp(requested.x, mapBounds.min.x, mapBounds.max.x);
        requested.y = Mathf.Clamp(requested.y, mapBounds.min.z, mapBounds.max.z);
        float top = mapBounds.max.y + Mathf.Max(20f, mapBounds.size.y * 0.5f);
        float distance = Mathf.Max(150f, mapBounds.size.y + 100f);
        Vector2[] offsets =
        {
            Vector2.zero,
            new(0f, 2f), new(0f, -2f), new(2f, 0f), new(-2f, 0f),
            new(0f, 5f), new(0f, -5f), new(5f, 0f), new(-5f, 0f),
            new(5f, 5f), new(-5f, 5f), new(5f, -5f), new(-5f, -5f)
        };

        foreach (Vector2 offset in offsets)
        {
            float x = Mathf.Clamp(requested.x + offset.x, mapBounds.min.x + 0.25f, mapBounds.max.x - 0.25f);
            float z = Mathf.Clamp(requested.y + offset.y, mapBounds.min.z + 0.25f, mapBounds.max.z - 0.25f);
            RaycastHit[] hits = Physics.RaycastAll(new Vector3(x, top, z), Vector3.down, distance, ~0, QueryTriggerInteraction.Ignore);
            System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            foreach (RaycastHit hit in hits)
            {
                if (hit.collider == null || hit.normal.y < 0.55f ||
                    hit.collider.GetComponentInParent<PlayerCombat>() != null ||
                    hit.collider.GetComponentInParent<LeverObjective>() != null ||
                    hit.collider.GetComponentInParent<BulletAmmoPickup>() != null)
                    continue;
                position = hit.point;
                return true;
            }
        }

        position = new Vector3(requested.x, mapBounds.min.y, requested.y);
        return false;
    }
}
