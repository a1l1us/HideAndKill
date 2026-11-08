using Unity.Netcode;
using UnityEngine;

/// <summary>Replicates a player's team and colors each player relative to the local viewer.</summary>
public sealed class PlayerTeamVisual : NetworkBehaviour
{
    public const int TeamOne = 1;
    public const int TeamTwo = 2;

    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static readonly Color OwnTeamColor = new Color(0.18f, 0.9f, 0.35f, 1f);
    private static readonly Color OpposingTeamColor = new Color(0.95f, 0.16f, 0.16f, 1f);

    private readonly NetworkVariable<int> teamId = new NetworkVariable<int>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private Renderer[] playerRenderers;
    private MaterialPropertyBlock propertyBlock;

    public int TeamId => teamId.Value;

    private void Awake()
    {
        playerRenderers = GetComponentsInChildren<Renderer>(true);
        propertyBlock = new MaterialPropertyBlock();
    }

    public override void OnNetworkSpawn()
    {
        teamId.OnValueChanged += OnTeamChanged;
        if (IsServer)
        {
            teamId.Value = OwnerClientId == NetworkManager.ServerClientId ? TeamOne : TeamTwo;
        }
        ApplyTeamColor();

        // Separate the two sides at spawn so they do not begin inside one another.
        if (IsOwner)
        {
            Vector3 spawnPosition = transform.position;
            spawnPosition.x += (NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer) ? -1.5f : 1.5f;
            transform.position = spawnPosition;
        }
    }

    public override void OnNetworkDespawn()
    {
        teamId.OnValueChanged -= OnTeamChanged;
    }

    private void OnTeamChanged(int previousValue, int newValue)
    {
        ApplyTeamColor();
    }

    private void ApplyTeamColor()
    {
        if (teamId.Value == 0 || playerRenderers == null) return;

        NetworkManager manager = NetworkManager.Singleton;
        int localTeam = manager == null || !manager.IsClient || manager.IsServer ? TeamOne : TeamTwo;
        Color color = teamId.Value == localTeam ? OwnTeamColor : OpposingTeamColor;

        foreach (Renderer playerRenderer in playerRenderers)
        {
            if (playerRenderer == null) continue;
            playerRenderer.GetPropertyBlock(propertyBlock);
            Material sharedMaterial = playerRenderer.sharedMaterial;
            if (sharedMaterial != null && sharedMaterial.HasProperty(BaseColorId)) propertyBlock.SetColor(BaseColorId, color);
            if (sharedMaterial != null && sharedMaterial.HasProperty(ColorId)) propertyBlock.SetColor(ColorId, color);
            playerRenderer.SetPropertyBlock(propertyBlock);
        }
    }
}

