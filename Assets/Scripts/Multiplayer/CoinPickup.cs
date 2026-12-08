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
    private static readonly int MetallicId = Shader.PropertyToID("_Metallic");
    private static readonly int SmoothnessId = Shader.PropertyToID("_Smoothness");
    private static readonly int GlossinessId = Shader.PropertyToID("_Glossiness");
    private static readonly Color RewardColor = new(0.08f, 0.95f, 0.24f, 1f);
    private static readonly Color DenyColor = new(0.78f, 0.84f, 0.92f, 1f);
    private Renderer coinRenderer;
    private MaterialPropertyBlock propertyBlock;
    private int lastLocalTeamId = int.MinValue;

    public int DroppedForTeam => droppedForTeam.Value;

    private void Awake()
    {
        coinRenderer = GetComponentInChildren<Renderer>(true);
        propertyBlock = new MaterialPropertyBlock();
        SphereCollider sphere = GetComponent<SphereCollider>();
        sphere.isTrigger = true;
        RefreshViewerColor();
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
        droppedForTeam.OnValueChanged += OnDroppedForTeamChanged;
        RefreshViewerColor();
    }

    public override void OnNetworkDespawn()
    {
        droppedForTeam.OnValueChanged -= OnDroppedForTeamChanged;
    }

    private void Update()
    {
        if (!IsClient) return;
        int localTeam = GetLocalTeamId();
        if (localTeam == lastLocalTeamId) return;
        lastLocalTeamId = localTeam;
        RefreshViewerColor();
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

    private void OnDroppedForTeamChanged(int previousTeam, int newTeam)
    {
        RefreshViewerColor();
    }

    private void RefreshViewerColor()
    {
        if (coinRenderer == null) coinRenderer = GetComponentInChildren<Renderer>(true);
        if (coinRenderer == null) return;
        if (propertyBlock == null) propertyBlock = new MaterialPropertyBlock();
        int localTeam = GetLocalTeamId();
        bool paysLocalTeam = localTeam != 0 && droppedForTeam.Value != 0 && localTeam != droppedForTeam.Value;
        Color color = paysLocalTeam ? RewardColor : DenyColor;
        coinRenderer.GetPropertyBlock(propertyBlock);
        propertyBlock.SetColor(BaseColorId, color);
        propertyBlock.SetColor(ColorId, color);
        propertyBlock.SetFloat(MetallicId, 1f);
        propertyBlock.SetFloat(SmoothnessId, 0.96f);
        propertyBlock.SetFloat(GlossinessId, 0.96f);
        coinRenderer.SetPropertyBlock(propertyBlock);
    }

    private static int GetLocalTeamId()
    {
        Camera camera = Camera.main;
        PlayerTeamVisual localPlayer = camera != null ? camera.GetComponentInParent<PlayerTeamVisual>() : null;
        return localPlayer != null ? localPlayer.TeamId : 0;
    }
}
