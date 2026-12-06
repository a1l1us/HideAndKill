using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

/// <summary>Owner-facing menu. All currency, selection and inventory mutations are server RPCs.</summary>
public sealed class LocalBuyMenu : NetworkBehaviour
{
    private readonly NetworkVariable<int> cash = new(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> flashbangs = new(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> grenades = new(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> armor = new(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> smokes = new(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> mainPower = new(-1, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private Canvas canvas;
    private Text label;
    private int observedRound;
    private bool localOwner;

    public int Cash => cash.Value;
    public int Flashbangs => flashbangs.Value;
    public int Grenades => grenades.Value;
    public int Armor => armor.Value;
    public int Smokes => smokes.Value;
    public string MainPower => mainPower.Value < 0 ? null : new[] { "Grapple", "Stim", "Rocket" }[mainPower.Value];

    public override void OnNetworkSpawn()
    {
        localOwner = IsOwner;
        if (IsServer) cash.Value = MatchDirector.Instance != null && MatchDirector.Instance.Round == 1 ? 800 : 2500;
        if (!localOwner) return;
        MakeUi(); Refresh();
    }

    private void Start()
    {
        // Supports editor/offline movement scenes; network sessions use OnNetworkSpawn.
        if (!IsSpawned && NetworkManager.Singleton == null) { localOwner = true; cash.Value = 800; MakeUi(); Refresh(); }
    }

    private void Update()
    {
        if (!localOwner) return;
        MatchDirector director = MatchDirector.Instance;
        if (IsSpawned && IsServer && director != null && observedRound != director.Round)
        {
            observedRound = director.Round; flashbangs.Value = 0; grenades.Value = 0; armor.Value = 0; smokes.Value = 0; mainPower.Value = -1;
        }
        bool buyPhase = director != null && director.Phase == MatchPhase.Buy;
        if (canvas != null) canvas.enabled = buyPhase && Input.GetKey(KeyCode.B);
        if (!buyPhase || !Input.anyKeyDown) { Refresh(); return; }
        if (Input.GetKeyDown(KeyCode.Alpha1)) RequestPurchaseServerRpc(0);
        else if (Input.GetKeyDown(KeyCode.Alpha2)) RequestPurchaseServerRpc(1);
        else if (Input.GetKeyDown(KeyCode.Alpha3)) RequestPurchaseServerRpc(2);
        else if (Input.GetKeyDown(KeyCode.Alpha4)) RequestPurchaseServerRpc(3);
        else if (Input.GetKeyDown(KeyCode.Alpha5)) RequestPurchaseServerRpc(4);
        else if (Input.GetKeyDown(KeyCode.Alpha6)) RequestPurchaseServerRpc(5);
        else if (Input.GetKeyDown(KeyCode.Alpha7)) RequestPurchaseServerRpc(6);
        Refresh();
    }

    [ServerRpc(RequireOwnership = true)]
    private void RequestPurchaseServerRpc(int item)
    {
        if (MatchDirector.Instance == null || MatchDirector.Instance.Phase != MatchPhase.Buy) return;
        int price = Price(item);
        if (item < 0 || item > 6) return;
        if (item <= 2) { mainPower.Value = item; return; } // one free power selection each buy phase
        if (cash.Value < price) return;
        switch (item)
        {
            case 3: if (flashbangs.Value >= 2) return; cash.Value -= price; flashbangs.Value++; break;
            case 4: if (grenades.Value >= 1) return; cash.Value -= price; grenades.Value++; break;
            case 5: if (armor.Value >= 100) return; cash.Value -= price; armor.Value = 100; break;
            case 6: if (smokes.Value >= 1) return; cash.Value -= price; smokes.Value++; break;
        }
    }

    // Rewards are server-only entry points for round and kill systems.
    public void AwardRoundResult(bool won) { if (IsServer) cash.Value += won ? 3000 : 1900; }
    public void AwardKill() { if (IsServer) cash.Value += 200; }

    private static int Price(int item) => item switch { 3 => 200, 4 => 300, 5 => 600, 6 => 250, _ => 0 };
    private void MakeUi()
    {
        if (canvas != null) return;
        GameObject root = new("Buy Menu", typeof(Canvas), typeof(CanvasScaler)); canvas = root.GetComponent<Canvas>(); canvas.renderMode = RenderMode.ScreenSpaceOverlay; canvas.sortingOrder = 110;
        root.GetComponent<CanvasScaler>().uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        GameObject go = new("Instructions", typeof(RectTransform), typeof(Text)); go.transform.SetParent(root.transform, false);
        RectTransform rect = go.GetComponent<RectTransform>(); rect.anchorMin = rect.anchorMax = new Vector2(.5f,.5f); rect.sizeDelta = new Vector2(700,300);
        label = go.GetComponent<Text>(); label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); label.fontSize = 22; label.alignment = TextAnchor.MiddleCenter; label.color = Color.white;
    }
    private void Refresh() { if (label != null) label.text = $"BUY MENU (hold B)\n1 Grapple  2 Stim  3 Rocket — free, select every round\n4 Flashbang $200 (max 2)  5 Grenade $300 (max 1)\n6 Armor $600 (one)  7 Smoke $250 (one)\nCash ${cash.Value} | Power {MainPower ?? "unselected"} | Items {flashbangs.Value}/{grenades.Value}/{armor.Value}/{smokes.Value}"; }
    public override void OnNetworkDespawn() { if (canvas != null) Destroy(canvas.gameObject); }
    private void OnDestroy() { if (canvas != null) Destroy(canvas.gameObject); }
}
