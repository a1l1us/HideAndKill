using Unity.Netcode;
using UnityEngine;

/// <summary>A networked map coin that awards money to any player who collects it.</summary>
[RequireComponent(typeof(NetworkObject), typeof(SphereCollider), typeof(Rigidbody))]
public sealed class WorldCoinPickup : NetworkBehaviour
{
    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static readonly int MetallicId = Shader.PropertyToID("_Metallic");
    private static readonly int SmoothnessId = Shader.PropertyToID("_Smoothness");
    private static readonly int GlossinessId = Shader.PropertyToID("_Glossiness");
    private static readonly Color Gold = new(1f, 0.68f, 0.08f, 1f);

    private int cashReward = 500;
    private WorldCoinSpawnPoint spawnPoint;
    private bool collected;
    private Renderer coinRenderer;
    private MaterialPropertyBlock propertyBlock;

    private void Awake()
    {
        coinRenderer = GetComponentInChildren<Renderer>(true);
        propertyBlock = new MaterialPropertyBlock();
        SphereCollider sphere = GetComponent<SphereCollider>();
        sphere.isTrigger = true;
        Rigidbody body = GetComponent<Rigidbody>();
        body.isKinematic = true;
        body.useGravity = false;
        ApplyGoldAppearance();
    }

    public void ConfigureServer(WorldCoinSpawnPoint owner, int reward)
    {
        spawnPoint = owner;
        cashReward = Mathf.Max(0, reward);
    }

    public override void OnNetworkSpawn()
    {
        ApplyGoldAppearance();
    }

    private void OnTriggerEnter(Collider other)
    {
        if (!IsServer || collected) return;
        PlayerCombat player = other.GetComponentInParent<PlayerCombat>();
        if (player == null || player.Health <= 0) return;
        PlayerTeamVisual team = player.GetComponent<PlayerTeamVisual>();
        if (team == null || (team.TeamId != PlayerTeamVisual.TeamOne && team.TeamId != PlayerTeamVisual.TeamTwo)) return;

        collected = true;
        LocalBuyMenu economy = player.GetComponent<LocalBuyMenu>();
        if (economy != null && cashReward > 0) economy.AwardCashServer(cashReward);
        if (spawnPoint != null) spawnPoint.ServerOnCoinCollected(this);
        if (NetworkObject != null && NetworkObject.IsSpawned) NetworkObject.Despawn(true);
        else Destroy(gameObject);
    }

    private void ApplyGoldAppearance()
    {
        if (coinRenderer == null) coinRenderer = GetComponentInChildren<Renderer>(true);
        if (coinRenderer == null) return;
        if (propertyBlock == null) propertyBlock = new MaterialPropertyBlock();

        coinRenderer.GetPropertyBlock(propertyBlock);
        propertyBlock.SetColor(BaseColorId, Gold);
        propertyBlock.SetColor(ColorId, Gold);
        propertyBlock.SetFloat(MetallicId, 1f);
        propertyBlock.SetFloat(SmoothnessId, 0.96f);
        propertyBlock.SetFloat(GlossinessId, 0.96f);
        coinRenderer.SetPropertyBlock(propertyBlock);
    }
}
