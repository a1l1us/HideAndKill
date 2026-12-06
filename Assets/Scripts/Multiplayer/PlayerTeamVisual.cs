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
    private Transform teamModelRoot;
    private int displayedTeam = -1;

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
        ApplyTeamModel();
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
        ApplyTeamModel();
        ApplyTeamColor();
    }

    private void ApplyTeamModel()
    {
        if (teamId.Value == 0 || displayedTeam == teamId.Value) return;
        Transform anchor = transform.Find("Player_model");
        if (anchor == null) anchor = transform;

        // Hide the prototype primitive body while preserving the controller,
        // capsule, camera and input hierarchy.
        foreach (Renderer r in anchor.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
        if (teamModelRoot != null) Destroy(teamModelRoot.gameObject);

        string resource = teamId.Value == TeamOne ? "Team1Model" : "Team2Model";
        GameObject modelPrefab = Resources.Load<GameObject>(resource);
        if (modelPrefab == null)
        {
            Debug.LogError($"Missing Resources/{resource}.prefab team model.", this);
            return;
        }
        GameObject model = Instantiate(modelPrefab, anchor, false);
        model.name = resource;
        model.transform.localPosition = Vector3.zero;
        model.transform.localRotation = Quaternion.identity;
        model.transform.localScale = Vector3.one;
        // Model meshes are authored with their feet near local y=0, but the
        // Player_model anchor is elevated relative to the Rigidbody origin.
        // Align the mesh's lowest point with the capsule's actual bottom.
        CapsuleCollider capsule = GetComponent<CapsuleCollider>();
        if (capsule != null)
        {
            Renderer[] modelRenderers = model.GetComponentsInChildren<Renderer>(true);
            if (modelRenderers.Length > 0)
            {
                float meshBottom = float.PositiveInfinity;
                foreach (Renderer renderer in modelRenderers) meshBottom = Mathf.Min(meshBottom, renderer.bounds.min.y);
                float colliderBottom = capsule.bounds.min.y;
                model.transform.position += Vector3.up * (colliderBottom - meshBottom);
            }
        }
        teamModelRoot = model.transform;
        displayedTeam = teamId.Value;
        if (IsOwner)
            foreach (Renderer renderer in model.GetComponentsInChildren<Renderer>(true)) renderer.enabled = false;
        if (!IsOwner)
        {
            TeamOutline outline = model.GetComponent<TeamOutline>();
            if (outline == null) outline = model.AddComponent<TeamOutline>();
            outline.Build(teamId.Value == TeamOne ? new Color(0.1f, 1f, 0.2f, 1f) : new Color(1f, 0.12f, 0.1f, 1f));
        }
        playerRenderers = GetComponentsInChildren<Renderer>(true);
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

