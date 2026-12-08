using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Serialization;
using UnityEngine.UI;

/// <summary>A small networked lever objective. Put three indexed instances in each map.</summary>
[RequireComponent(typeof(NetworkObject), typeof(Collider), typeof(Renderer))]
public sealed class LeverObjective : NetworkBehaviour
{
    private const float StealHoldSeconds = 5f;
    private const float DefuseHeartbeatSeconds = 0.15f;
    private const float DefuseHeartbeatTimeout = 0.75f;
    [FormerlySerializedAs("LeverIndex"), SerializeField, Range(0, 2)] private int serializedLeverIndex;
    [SerializeField, Min(0.5f)] private float interactionRange = 3f;

    private readonly NetworkVariable<bool> isOpen = new(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> flickedTeam = new(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> leverIndex = new(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> stealTarget = new(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static readonly Color UnclaimedColor = new(0.95f, 0.12f, 0.12f, 1f);
    private static readonly Color ClaimedColor = new(0.12f, 0.9f, 0.28f, 1f);
    private Renderer[] leverRenderers;
    private MaterialPropertyBlock propertyBlock;
    private readonly System.Collections.Generic.Dictionary<ulong, DefuseState> activeDefusers = new();
    private bool localDefusing;
    private float localDefuseStartedAt;
    private float nextHeartbeatAt;
    private GameObject defuseHud;
    private Image defuseFill;

    private sealed class DefuseState
    {
        public double StartedAt;
        public double LastHeartbeat;
    }

    public static bool IsLocalPlayerDefusing { get; private set; }

    public bool IsOpen => isOpen.Value;
    public bool IsFlicked => flickedTeam.Value != 0;
    public int FlickedTeam => flickedTeam.Value;
    public int LeverIndex => leverIndex.Value;
    public bool IsStealTarget => stealTarget.Value;

    private void Awake()
    {
        leverRenderers = GetComponentsInChildren<Renderer>(true);
        propertyBlock = new MaterialPropertyBlock();
        RefreshPresentation();
    }

    public override void OnNetworkSpawn()
    {
        if (IsServer) leverIndex.Value = Mathf.Clamp(serializedLeverIndex, 0, 2);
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
        if (localDefusing) CancelLocalDefuse(false);
        activeDefusers.Clear();
    }

    private void Update()
    {
        if (IsServer) UpdateServerDefusers();
        if (!IsOwnerPlayerLocal())
        {
            if (localDefusing) CancelLocalDefuse(true);
            return;
        }
        UpdateLocalInteraction();
    }

    private void UpdateLocalInteraction()
    {
        Keyboard keyboard = Keyboard.current;
        Camera cam = Camera.main;
        NetworkObject localPlayer = cam != null ? cam.GetComponentInParent<NetworkObject>() : null;
        PlayerTeamVisual localTeam = localPlayer != null ? localPlayer.GetComponent<PlayerTeamVisual>() : null;
        PlayerCombat localCombat = localPlayer != null ? localPlayer.GetComponent<PlayerCombat>() : null;
        MatchDirector director = MatchDirector.Instance;
        bool aimedAtThisLever = cam != null && localPlayer != null && IsLookingAtLever(cam, localPlayer.transform, interactionRange);
        bool isStealAttempt = isOpen.Value && stealTarget.Value && director != null && director.Phase == MatchPhase.WinState &&
                              localTeam != null && localTeam.TeamId != director.WinningTeam && localCombat != null && localCombat.Health > 0;

        if (isStealAttempt)
        {
            bool holdingAndAiming = keyboard != null && keyboard.eKey.isPressed && aimedAtThisLever;
            if (!holdingAndAiming)
            {
                if (localDefusing) CancelLocalDefuse(true);
                return;
            }

            if (!localDefusing)
            {
                localDefusing = true;
                IsLocalPlayerDefusing = true;
                localDefuseStartedAt = Time.unscaledTime;
                nextHeartbeatAt = 0f;
                CreateDefuseHud();
                BeginStealDefuseServerRpc();
            }

            float progress = Mathf.Clamp01((Time.unscaledTime - localDefuseStartedAt) / StealHoldSeconds);
            if (defuseFill != null) defuseFill.fillAmount = progress;
            if (Time.unscaledTime >= nextHeartbeatAt)
            {
                ContinueStealDefuseServerRpc(true);
                nextHeartbeatAt = Time.unscaledTime + DefuseHeartbeatSeconds;
            }
            return;
        }

        if (localDefusing) CancelLocalDefuse(true);
        if (keyboard == null || !keyboard.eKey.wasPressedThisFrame || !aimedAtThisLever || !isOpen.Value) return;
        RequestFlickServerRpc();
    }

    private void CreateDefuseHud()
    {
        if (defuseHud != null) Destroy(defuseHud);
        GameObject root = new GameObject("Lever Defuse Progress", typeof(Canvas), typeof(CanvasScaler));
        defuseHud = root;
        Canvas canvas = root.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 120;
        CanvasScaler scaler = root.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);

        GameObject backgroundObject = new GameObject("Defuse Bar Background", typeof(RectTransform), typeof(Image), typeof(Outline));
        backgroundObject.transform.SetParent(root.transform, false);
        RectTransform backgroundRect = backgroundObject.GetComponent<RectTransform>();
        backgroundRect.anchorMin = backgroundRect.anchorMax = new Vector2(0.5f, 0.5f);
        backgroundRect.anchoredPosition = new Vector2(0f, 55f);
        backgroundRect.sizeDelta = new Vector2(230f, 20f);
        Image background = backgroundObject.GetComponent<Image>();
        background.color = Color.white;
        Outline outline = backgroundObject.GetComponent<Outline>();
        outline.effectColor = Color.black;
        outline.effectDistance = new Vector2(2f, 2f);

        GameObject fillObject = new GameObject("Defuse Progress Fill", typeof(RectTransform), typeof(Image));
        fillObject.transform.SetParent(backgroundObject.transform, false);
        RectTransform fillRect = fillObject.GetComponent<RectTransform>();
        fillRect.anchorMin = Vector2.zero;
        fillRect.anchorMax = Vector2.one;
        fillRect.offsetMin = new Vector2(2f, 2f);
        fillRect.offsetMax = new Vector2(-2f, -2f);
        defuseFill = fillObject.GetComponent<Image>();
        defuseFill.color = new Color(0.12f, 0.88f, 0.28f, 1f);
        defuseFill.type = Image.Type.Filled;
        defuseFill.fillMethod = Image.FillMethod.Horizontal;
        defuseFill.fillOrigin = (int)Image.OriginHorizontal.Left;

        GameObject labelObject = new GameObject("Defusing Label", typeof(RectTransform), typeof(Text));
        labelObject.transform.SetParent(root.transform, false);
        RectTransform labelRect = labelObject.GetComponent<RectTransform>();
        labelRect.anchorMin = labelRect.anchorMax = new Vector2(0.5f, 0.5f);
        labelRect.anchoredPosition = new Vector2(0f, 82f);
        labelRect.sizeDelta = new Vector2(320f, 28f);
        Text label = labelObject.GetComponent<Text>();
        label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        label.fontSize = 18;
        label.alignment = TextAnchor.MiddleCenter;
        label.color = Color.white;
        label.text = "DEFUSING - HOLD E";
        label.raycastTarget = false;
    }

    private void CancelLocalDefuse(bool notifyServer)
    {
        if (!localDefusing) return;
        localDefusing = false;
        IsLocalPlayerDefusing = false;
        if (notifyServer && IsSpawned) ContinueStealDefuseServerRpc(false);
        if (defuseHud != null) Destroy(defuseHud);
        defuseHud = null;
        defuseFill = null;
    }

    private void UpdateServerDefusers()
    {
        if (activeDefusers.Count == 0) return;
        double now = NetworkManager.ServerTime.Time;
        System.Collections.Generic.List<ulong> completed = null;
        System.Collections.Generic.List<ulong> expired = null;
        foreach (var pair in activeDefusers)
        {
            if (now - pair.Value.LastHeartbeat > DefuseHeartbeatTimeout || !CanPlayerDefuse(pair.Key))
            {
                expired ??= new System.Collections.Generic.List<ulong>();
                expired.Add(pair.Key);
                continue;
            }
            if (now - pair.Value.StartedAt >= StealHoldSeconds)
            {
                completed ??= new System.Collections.Generic.List<ulong>();
                completed.Add(pair.Key);
            }
        }
        if (expired != null) foreach (ulong clientId in expired) activeDefusers.Remove(clientId);
        if (completed != null)
        {
            foreach (ulong clientId in completed)
            {
                activeDefusers.Remove(clientId);
                TryStealLeverServer(clientId);
            }
        }
    }

    [ServerRpc(RequireOwnership = false)]
    private void BeginStealDefuseServerRpc(ServerRpcParams rpc = default)
    {
        ulong clientId = rpc.Receive.SenderClientId;
        if (!CanPlayerDefuse(clientId) || activeDefusers.ContainsKey(clientId)) return;
        double now = NetworkManager.ServerTime.Time;
        activeDefusers[clientId] = new DefuseState { StartedAt = now, LastHeartbeat = now };
    }

    [ServerRpc(RequireOwnership = false)]
    private void ContinueStealDefuseServerRpc(bool holding, ServerRpcParams rpc = default)
    {
        ulong clientId = rpc.Receive.SenderClientId;
        if (!holding)
        {
            activeDefusers.Remove(clientId);
            return;
        }
        if (!CanPlayerDefuse(clientId) || !activeDefusers.TryGetValue(clientId, out DefuseState state))
        {
            activeDefusers.Remove(clientId);
            return;
        }
        state.LastHeartbeat = NetworkManager.ServerTime.Time;
    }

    private bool CanPlayerDefuse(ulong clientId)
    {
        if (!IsServer || !isOpen.Value || !stealTarget.Value || NetworkManager == null ||
            !NetworkManager.ConnectedClients.TryGetValue(clientId, out NetworkClient client) || client.PlayerObject == null) return false;
        MatchDirector director = MatchDirector.Instance;
        PlayerTeamVisual team = client.PlayerObject.GetComponent<PlayerTeamVisual>();
        PlayerCombat combat = client.PlayerObject.GetComponent<PlayerCombat>();
        return director != null && director.Phase == MatchPhase.WinState && team != null && team.TeamId != director.WinningTeam &&
               combat != null && combat.Health > 0 &&
               Vector3.Distance(client.PlayerObject.transform.position, transform.position) <= interactionRange + 1f &&
               IsLookingAtLever(client.PlayerObject.GetComponentInChildren<Camera>(true), client.PlayerObject.transform, interactionRange + 0.5f);
    }

    private bool IsLookingAtLever(Camera camera, Transform player, float maxDistance)
    {
        if (camera == null) return false;
        RaycastHit[] hits = Physics.RaycastAll(camera.transform.position, camera.transform.forward, maxDistance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
        foreach (RaycastHit hit in hits)
        {
            if (hit.collider == null || (player != null && (hit.collider.transform == player || hit.collider.transform.IsChildOf(player)))) continue;
            LeverObjective hitLever = hit.collider.GetComponentInParent<LeverObjective>();
            return hitLever == this;
        }
        return false;
    }

    private void TryStealLeverServer(ulong clientId)
    {
        if (!CanPlayerDefuse(clientId)) return;
        NetworkClient client = NetworkManager.ConnectedClients[clientId];
        PlayerTeamVisual team = client.PlayerObject.GetComponent<PlayerTeamVisual>();
        MatchDirector director = MatchDirector.Instance;
        flickedTeam.Value = team.TeamId;
        director.ServerStealWinState(team.TeamId, LeverIndex);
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
        PlayerCombat combat = client.PlayerObject.GetComponent<PlayerCombat>();
        if (!isOpen.Value || flickedTeam.Value != 0 || Vector3.Distance(client.PlayerObject.transform.position, transform.position) > interactionRange + 1f ||
            combat == null || combat.Health <= 0 ||
            !IsLookingAtLever(client.PlayerObject.GetComponentInChildren<Camera>(true), client.PlayerObject.transform, interactionRange + 0.5f)) return;

        MatchDirector director = MatchDirector.Instance;
        PlayerTeamVisual team = client.PlayerObject.GetComponent<PlayerTeamVisual>();
        if (director == null || team == null) return;

        if (director.Phase == MatchPhase.Tiebreaker)
        {
            if (director.SecondsLeft <= 0f) return;
            flickedTeam.Value = team.TeamId;
            director.ServerStartWinState(team.TeamId, LeverIndex);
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

    public void ConfigureIndex(int index)
    {
        serializedLeverIndex = Mathf.Clamp(index, 0, 2);
        if (IsSpawned && IsServer) leverIndex.Value = serializedLeverIndex;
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
