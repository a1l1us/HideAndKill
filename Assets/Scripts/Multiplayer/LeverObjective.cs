using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>A small networked lever objective. Put three indexed instances in each map.</summary>
[RequireComponent(typeof(NetworkObject), typeof(Collider), typeof(Renderer))]
public sealed class LeverObjective : NetworkBehaviour
{
    [Range(0, 2)] public int LeverIndex;
    [SerializeField, Min(0.5f)] private float interactionRange = 3f;

    private readonly NetworkVariable<bool> isOpen = new(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> flickedTeam = new(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> stealTarget = new(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static readonly Color UnclaimedColor = new(0.95f, 0.12f, 0.12f, 1f);
    private static readonly Color ClaimedColor = new(0.12f, 0.9f, 0.28f, 1f);
    private Renderer[] leverRenderers;
    private MaterialPropertyBlock propertyBlock;

    public bool IsOpen => isOpen.Value;
    public bool IsFlicked => flickedTeam.Value != 0;
    public int FlickedTeam => flickedTeam.Value;
    public bool IsStealTarget => stealTarget.Value;

    private void Awake()
    {
        leverRenderers = GetComponentsInChildren<Renderer>(true);
        propertyBlock = new MaterialPropertyBlock();
        RefreshPresentation();
    }

    public override void OnNetworkSpawn()
    {
        isOpen.OnValueChanged += OnPresentationChanged;
        flickedTeam.OnValueChanged += OnFlickedTeamChanged;
        stealTarget.OnValueChanged += OnPresentationChanged;
        RefreshPresentation();
    }

    public override void OnNetworkDespawn()
    {
        isOpen.OnValueChanged -= OnPresentationChanged;
        flickedTeam.OnValueChanged -= OnFlickedTeamChanged;
        stealTarget.OnValueChanged -= OnPresentationChanged;
    }

    private void Update()
    {
        if (!IsOwnerPlayerLocal() || !isOpen.Value) return;
        Keyboard keyboard = Keyboard.current;
        if (keyboard == null || !keyboard.eKey.wasPressedThisFrame) return;

        Camera cam = Camera.main;
        if (cam == null) return;
        if (!Physics.Raycast(cam.transform.position, cam.transform.forward, out RaycastHit hit, interactionRange) ||
            (hit.collider.transform != transform && !hit.collider.transform.IsChildOf(transform))) return;

        RequestFlickServerRpc();
    }

    private bool IsOwnerPlayerLocal()
    {
        if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsClient) return false;
        Camera cam = Camera.main;
        NetworkObject player = cam != null ? cam.GetComponentInParent<NetworkObject>() : null;
        return player != null && player.IsOwner;
    }

    [ServerRpc(RequireOwnership = false)]
    private void RequestFlickServerRpc(ServerRpcParams rpc = default)
    {
        if (!NetworkManager.Singleton.ConnectedClients.TryGetValue(rpc.Receive.SenderClientId, out NetworkClient client) || client.PlayerObject == null) return;
        if (!isOpen.Value || flickedTeam.Value != 0 || Vector3.Distance(client.PlayerObject.transform.position, transform.position) > interactionRange + 1f) return;

        MatchDirector director = MatchDirector.Instance;
        PlayerTeamVisual team = client.PlayerObject.GetComponent<PlayerTeamVisual>();
        if (director == null || team == null) return;

        if (director.Phase == MatchPhase.Combat)
        {
            if (director.SecondsLeft <= 0f) return;
            flickedTeam.Value = team.TeamId;
            director.ServerStartWinState(team.TeamId, LeverIndex);
        }
        else if (director.Phase == MatchPhase.WinState && team.TeamId != director.WinningTeam && stealTarget.Value)
        {
            flickedTeam.Value = team.TeamId;
            director.ServerStealWinState(team.TeamId, LeverIndex);
        }
    }

    public void ServerSetOpen(bool value)
    {
        if (IsServer) isOpen.Value = value;
    }

    public void ServerSetStealTarget(bool value)
    {
        if (IsServer) stealTarget.Value = value;
    }

    public void ServerReset()
    {
        if (!IsServer) return;
        isOpen.Value = false;
        flickedTeam.Value = 0;
        stealTarget.Value = false;
    }

    public void RefreshPresentation()
    {
        if (leverRenderers == null || leverRenderers.Length == 0)
            leverRenderers = GetComponentsInChildren<Renderer>(true);
        if (propertyBlock == null) propertyBlock = new MaterialPropertyBlock();

        int localTeam = GetLocalTeamId();
        Color color = flickedTeam.Value != 0 && flickedTeam.Value == localTeam ? ClaimedColor : UnclaimedColor;
        foreach (Renderer leverRenderer in leverRenderers)
        {
            if (leverRenderer == null) continue;
            leverRenderer.GetPropertyBlock(propertyBlock);
            propertyBlock.SetColor(BaseColorId, color);
            propertyBlock.SetColor(ColorId, color);
            leverRenderer.SetPropertyBlock(propertyBlock);
        }
    }

    private static int GetLocalTeamId()
    {
        Camera cam = Camera.main;
        PlayerTeamVisual player = cam != null ? cam.GetComponentInParent<PlayerTeamVisual>() : null;
        return player != null ? player.TeamId : 0;
    }

    private void OnPresentationChanged(bool previous, bool current) => RefreshPresentation();

    private void OnFlickedTeamChanged(int previous, int current) => RefreshPresentation();
}
