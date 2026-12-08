using Unity.Netcode;
using UnityEngine;

/// <summary>Server-simulated dart. Its NetworkTransform replicates the flight to every client.</summary>
[RequireComponent(typeof(Rigidbody), typeof(Collider), typeof(NetworkObject))]
public sealed class DartProjectile : NetworkBehaviour
{
    [Header("Flight")]
    [SerializeField, Min(0f)] private float flightSpeed = 50f;
    [SerializeField, Min(0f)] private float slowFallAcceleration = 2.8f;
    [SerializeField, Range(0.1f, 30f)] private float lifetime = 8f;
    [SerializeField, Min(0)] private int damage = 10;

    private Rigidbody body;
    private NetworkObject networkObject;
    private ulong shooterClientId;
    private int shooterTeam;
    private float spawnedAt;
    private bool launched;
    private bool consumed;
    private Material runtimeMaterial;

    private void Awake()
    {
        body = GetComponent<Rigidbody>();
        networkObject = GetComponent<NetworkObject>();
        body.useGravity = false;
        body.linearDamping = 0f;
        body.interpolation = RigidbodyInterpolation.Interpolate;
        body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        ApplyDartMaterial();
    }

    public void Launch(ulong ownerClientId, int teamId, Vector3 direction)
    {
        shooterClientId = ownerClientId;
        shooterTeam = teamId;
        spawnedAt = Time.time;
        launched = true;
        body.linearVelocity = direction.normalized * flightSpeed;
        AlignToVelocity(direction);
    }

    public override void OnNetworkSpawn()
    {
        if (!IsServer) body.isKinematic = true;
        if (IsServer && !launched) spawnedAt = Time.time;
    }

    private void FixedUpdate()
    {
        if (!IsServer || consumed || !launched) return;
        body.AddForce(Vector3.down * slowFallAcceleration, ForceMode.Acceleration);
        AlignToVelocity(body.linearVelocity);
    }

    private void Update()
    {
        if (IsServer && !consumed && Time.time - spawnedAt >= lifetime) DespawnDart();
    }

    private void OnCollisionEnter(Collision collision)
    {
        if (!IsServer || consumed) return;

        PlayerCombat hitPlayer = collision.collider.GetComponentInParent<PlayerCombat>();
        if (hitPlayer != null && hitPlayer.OwnerClientId == shooterClientId) return;

        consumed = true;
        if (hitPlayer != null)
        {
            bool armorBroken;
            bool killed;
            bool validEnemyHit = hitPlayer.ApplyShotServer(shooterTeam, shooterClientId, out armorBroken, out killed);
            if (validEnemyHit && (armorBroken || killed) && NetworkManager.Singleton.ConnectedClients.TryGetValue(shooterClientId, out NetworkClient shooterClient) && shooterClient.PlayerObject != null)
            {
                PlayerCombat shooter = shooterClient.PlayerObject.GetComponent<PlayerCombat>();
                if (shooter != null) shooter.RestoreBulletServer();
                if (killed)
                {
                    LocalBuyMenu economy = shooterClient.PlayerObject.GetComponent<LocalBuyMenu>();
                    if (economy != null) economy.AwardKill(400);
                }
            }
        }
        DespawnDart();
    }

    private void DespawnDart()
    {
        consumed = true;
        if (networkObject != null && networkObject.IsSpawned) networkObject.Despawn(true);
        else Destroy(gameObject);
    }

    private void AlignToVelocity(Vector3 velocity)
    {
        if (velocity.sqrMagnitude < 0.0001f) return;
        transform.rotation = Quaternion.LookRotation(velocity.normalized, Vector3.up) * Quaternion.Euler(90f, 0f, 0f);
    }

    private void ApplyDartMaterial()
    {
        Renderer meshRenderer = GetComponent<Renderer>();
        if (meshRenderer == null) return;
        Shader shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null) shader = Shader.Find("Standard");
        if (shader == null) return;

        runtimeMaterial = new Material(shader);
        if (runtimeMaterial.HasProperty("_BaseColor")) runtimeMaterial.SetColor("_BaseColor", new Color(0.85f, 0.72f, 0.25f));
        if (runtimeMaterial.HasProperty("_Color")) runtimeMaterial.SetColor("_Color", new Color(0.85f, 0.72f, 0.25f));
        meshRenderer.material = runtimeMaterial;
    }

    private void OnDestroy()
    {
        if (runtimeMaterial != null) Destroy(runtimeMaterial);
    }
}
