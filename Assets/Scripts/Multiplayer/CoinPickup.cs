using Unity.Netcode;
using UnityEngine;

/// <summary>A server-owned coin dropped at a player's death location.</summary>
[RequireComponent(typeof(NetworkObject), typeof(SphereCollider))]
public sealed class CoinPickup : NetworkBehaviour
{
    [SerializeField, Min(1)] private int opposingTeamCashReward = 300;
    private readonly NetworkVariable<int> droppedForTeam = new(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> collected = new(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private Renderer coinRenderer;
    private MaterialPropertyBlock propertyBlock;

    public int DroppedForTeam => droppedForTeam.Value;

    private void Awake()
    {
        coinRenderer = GetComponentInChildren<Renderer>(true);
        propertyBlock = new MaterialPropertyBlock();
        SphereCollider sphere = GetComponent<SphereCollider>();
        sphere.isTrigger = true;
        ApplyCoinColor();
    }

    public void ConfigureServer(int teamId)
    {
        if (teamId == PlayerTeamVisual.TeamOne || teamId == PlayerTeamVisual.TeamTwo)
            droppedForTeam.Value = teamId;
    }

    public override void OnNetworkSpawn()
    {
        if (IsServer)
        {
            Rigidbody body = GetComponent<Rigidbody>();
            if (body == null) body = gameObject.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
        }
        if (droppedForTeam.Value != 0) ApplyCoinColor();
    }

    private void OnTriggerEnter(Collider other)
    {
        if (!IsServer || collected.Value) return;
        PlayerCombat player = other.GetComponentInParent<PlayerCombat>();
        if (player == null || player.Health <= 0) return;
        PlayerTeamVisual team = player.GetComponent<PlayerTeamVisual>();
        if (team == null || team.TeamId == 0 || droppedForTeam.Value == 0) return;

        collected.Value = true;
        if (team.TeamId != droppedForTeam.Value)
        {
            LocalBuyMenu economy = player.GetComponent<LocalBuyMenu>();
            if (economy != null) economy.AwardCashServer(opposingTeamCashReward);
        }
        ServerDespawn();
    }

    public void ServerDespawn()
    {
        if (!IsServer) return;
        collected.Value = true;
        if (NetworkObject != null && NetworkObject.IsSpawned) NetworkObject.Despawn(true);
        else Destroy(gameObject);
    }

    private void ApplyCoinColor()
    {
        if (coinRenderer == null) coinRenderer = GetComponentInChildren<Renderer>(true);
        if (coinRenderer == null) return;
        if (propertyBlock == null) propertyBlock = new MaterialPropertyBlock();
        Color color = droppedForTeam.Value == PlayerTeamVisual.TeamOne
            ? new Color(0.34f, 0.68f, 1f, 1f)
            : droppedForTeam.Value == PlayerTeamVisual.TeamTwo
                ? new Color(1f, 0.38f, 0.22f, 1f)
                : new Color(1f, 0.78f, 0.18f, 1f);
        coinRenderer.GetPropertyBlock(propertyBlock);
        propertyBlock.SetColor(BaseColorId, color);
        propertyBlock.SetColor(ColorId, color);
        coinRenderer.SetPropertyBlock(propertyBlock);
    }
}
