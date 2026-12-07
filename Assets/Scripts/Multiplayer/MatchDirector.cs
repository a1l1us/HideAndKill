using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

public enum MatchPhase : byte { WaitingForPlayers, Buy, Combat, WinState, MatchOver }

/// <summary>Server owns the round clock and score; clients only render replicated state.</summary>
[RequireComponent(typeof(NetworkObject))]
public sealed class MatchDirector : NetworkBehaviour
{
    public static MatchDirector Instance { get; private set; }
    [SerializeField] private MatchRules rules;
    private readonly NetworkVariable<MatchPhase> phase = new(MatchPhase.WaitingForPlayers, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<double> deadline = new(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> round = new(1, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> teamOneWins = new(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> teamTwoWins = new(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> winningTeam = new(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> stealLever = new(-1, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private Text hud;
    private Canvas canvas;
    private Image winPanel;
    private Text winText;
    private bool shutdownRequested;
    public MatchPhase Phase => phase.Value;
    public int Round => round.Value;
    public int WinningTeam => winningTeam.Value;
    public int StealLeverIndex => stealLever.Value;
    public float SecondsLeft => IsSpawned ? Mathf.Max(0, (float)(deadline.Value - NetworkManager.ServerTime.Time)) : 0;
    public bool CanAct => Phase == MatchPhase.Combat || Phase == MatchPhase.WinState;
    private float BuyDuration => rules != null ? rules.buyPhaseSeconds : 30;
    private float CombatDuration => rules != null ? rules.combatPhaseSeconds : 120;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void InstallBootstrap()
    {
        // MainMenuBootstrap creates a persistent NetworkManager. Map1 also had a
        // scene-local manager, which can steal the Singleton/ownership and leave
        // the host without the replicated director HUD. Keep the active session.
        NetworkManager activeManager = NetworkManager.Singleton;
        foreach (NetworkManager candidate in Object.FindObjectsByType<NetworkManager>(FindObjectsSortMode.None))
            if (activeManager != null && candidate != activeManager) Object.Destroy(candidate.gameObject);
        UIManager legacyMenu = Object.FindFirstObjectByType<UIManager>();
        if (legacyMenu != null && SceneManager.GetActiveScene().name == "Map1") Object.Destroy(legacyMenu.gameObject);
        if (Object.FindFirstObjectByType<MatchDirectorBootstrap>() == null)
            new GameObject("Match Director Bootstrap").AddComponent<MatchDirectorBootstrap>();
    }

    public override void OnNetworkSpawn()
    {
        Instance = this;
        phase.OnValueChanged += OnStateChanged; deadline.OnValueChanged += OnDeadlineChanged;
        round.OnValueChanged += OnRoundChanged; teamOneWins.OnValueChanged += OnScoreChanged; teamTwoWins.OnValueChanged += OnScoreChanged;
        stealLever.OnValueChanged += OnStealLeverChanged;
        if (IsServer) { phase.Value = MatchPhase.WaitingForPlayers; deadline.Value = 0; round.Value = 1; }
        // Host is both server and client. Building for either side also covers
        // listen servers whose NGO spawn callback arrives before client setup.
        if (IsClient || IsServer) BuildHud(); RefreshHud();
    }
    public override void OnNetworkDespawn()
    {
        if (Instance == this) Instance = null;
        phase.OnValueChanged -= OnStateChanged; deadline.OnValueChanged -= OnDeadlineChanged; round.OnValueChanged -= OnRoundChanged;
        teamOneWins.OnValueChanged -= OnScoreChanged; teamTwoWins.OnValueChanged -= OnScoreChanged; stealLever.OnValueChanged -= OnStealLeverChanged;
        if (canvas != null && phase.Value != MatchPhase.MatchOver) Destroy(canvas.gameObject);
    }
    private void Update()
    {
        if ((IsClient || IsServer) && canvas == null) BuildHud();
        // The host/server counts as one player. Do not consume buy time until a second
        // client has completed NGO connection and appears in ConnectedClients.
        if (IsServer && phase.Value == MatchPhase.WaitingForPlayers && NetworkManager.ConnectedClients.Count >= 2)
        {
            phase.Value = MatchPhase.Buy;
            deadline.Value = NetworkManager.ServerTime.Time + BuyDuration;
        }
        if (IsServer && LeverCanOpen)
            foreach (LeverObjective lever in FindObjectsByType<LeverObjective>(FindObjectsSortMode.None)) lever.ServerSetOpen(true);
        if (IsServer && phase.Value == MatchPhase.Combat) CheckTeamElimination();
        if (IsServer && NetworkManager.ServerTime.Time >= deadline.Value)
        {
            switch (phase.Value)
            {
                case MatchPhase.Buy: EnterCombat(); break;
                case MatchPhase.Combat: FinishRound(0); break;
                case MatchPhase.WinState: FinishRound(winningTeam.Value); break;
                case MatchPhase.MatchOver: EndNetworkSession(); break;
            }
        }
        if (IsClient) RefreshHud();
    }
    private void EnterCombat()
    {
        phase.Value = MatchPhase.Combat; deadline.Value = NetworkManager.ServerTime.Time + CombatDuration;
        foreach (LeverObjective lever in FindObjectsByType<LeverObjective>(FindObjectsSortMode.None)) lever.ServerSetOpen(false);
    }

    private void CheckTeamElimination()
    {
        int teamOnePlayers = 0, teamTwoPlayers = 0;
        int teamOneAlive = 0, teamTwoAlive = 0;
        foreach (PlayerCombat player in FindObjectsByType<PlayerCombat>(FindObjectsSortMode.None))
        {
            PlayerTeamVisual visual = player.GetComponent<PlayerTeamVisual>();
            if (visual == null) continue;
            if (visual.TeamId == PlayerTeamVisual.TeamOne)
            {
                teamOnePlayers++;
                if (player.Health > 0) teamOneAlive++;
            }
            else if (visual.TeamId == PlayerTeamVisual.TeamTwo)
            {
                teamTwoPlayers++;
                if (player.Health > 0) teamTwoAlive++;
            }
        }

        // Do not award an elimination result until both teams are represented.
        if (teamOnePlayers == 0 || teamTwoPlayers == 0) return;
        if (teamOneAlive == 0 && teamTwoAlive == 0) FinishRound(0);
        else if (teamOneAlive == 0) FinishRound(PlayerTeamVisual.TeamTwo);
        else if (teamTwoAlive == 0) FinishRound(PlayerTeamVisual.TeamOne);
    }
    public bool LeverCanOpen => IsServer && phase.Value == MatchPhase.Combat &&
        NetworkManager.ServerTime.Time >= deadline.Value - (rules != null ? rules.leverOpenAtRemainingSeconds : 90);
    public void ServerStartWinState(int team)
    {
        if (!IsServer || phase.Value != MatchPhase.Combat || (team != 1 && team != 2)) return;
        winningTeam.Value = team; phase.Value = MatchPhase.WinState;
        deadline.Value = NetworkManager.ServerTime.Time + (rules != null ? rules.stealWindowSeconds : 30);
        stealLever.Value = Random.Range(0, 3);
        foreach (LeverObjective lever in FindObjectsByType<LeverObjective>(FindObjectsSortMode.None)) lever.ServerSetStealTarget(lever.LeverIndex == stealLever.Value);
    }
    public void ServerStealWinState(int team, int leverIndex)
    {
        if (!IsServer || phase.Value != MatchPhase.WinState || team == winningTeam.Value || leverIndex != stealLever.Value) return;
        winningTeam.Value = team; FinishRound(team);
    }
    private void FinishRound(int winner)
    {
        if (winner == 1) teamOneWins.Value++;
        if (winner == 2) teamTwoWins.Value++;
        winningTeam.Value = winner;
        int toWin = rules != null ? rules.roundsToWin : 6;
        if (teamOneWins.Value >= toWin || teamTwoWins.Value >= toWin)
        {
            phase.Value = MatchPhase.MatchOver;
            deadline.Value = NetworkManager.ServerTime.Time + 8d;
            RefreshHud();
            return;
        }
        round.Value++; phase.Value = MatchPhase.Buy; deadline.Value = NetworkManager.ServerTime.Time + BuyDuration; stealLever.Value = -1;
        foreach (PlayerCombat player in FindObjectsByType<PlayerCombat>(FindObjectsSortMode.None)) player.ResetForRoundServer();
        foreach (LeverObjective lever in FindObjectsByType<LeverObjective>(FindObjectsSortMode.None)) lever.ServerReset();
    }
    private void OnStateChanged(MatchPhase oldValue, MatchPhase newValue)=>RefreshHud();
    private void OnDeadlineChanged(double oldValue,double newValue)=>RefreshHud();
    private void OnRoundChanged(int oldValue,int newValue)=>RefreshHud();
    private void OnScoreChanged(int oldValue,int newValue)=>RefreshHud();
    private void OnStealLeverChanged(int oldValue,int newValue){foreach(LeverObjective l in FindObjectsByType<LeverObjective>(FindObjectsSortMode.None))l.RefreshPresentation();}
    private void BuildHud()
    {
        GameObject root=new GameObject("Match HUD",typeof(Canvas),typeof(CanvasScaler));canvas=root.GetComponent<Canvas>();canvas.renderMode=RenderMode.ScreenSpaceOverlay;canvas.sortingOrder=90;root.GetComponent<CanvasScaler>().uiScaleMode=CanvasScaler.ScaleMode.ScaleWithScreenSize;root.GetComponent<CanvasScaler>().referenceResolution=new Vector2(1920,1080);root.GetComponent<CanvasScaler>().matchWidthOrHeight=.5f;
        GameObject go=new GameObject("Phase Timer",typeof(RectTransform),typeof(Text));go.transform.SetParent(root.transform,false);RectTransform rect=go.GetComponent<RectTransform>();rect.anchorMin=rect.anchorMax=new Vector2(.5f,1);rect.pivot=new Vector2(.5f,1);rect.anchoredPosition=new Vector2(0,-18);rect.sizeDelta=new Vector2(550,42);hud=go.GetComponent<Text>();hud.font=Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");hud.fontSize=24;hud.alignment=TextAnchor.MiddleCenter;hud.color=Color.white;

        GameObject panelObject=new GameObject("Match Winner Overlay",typeof(RectTransform),typeof(Image));panelObject.transform.SetParent(root.transform,false);RectTransform panelRect=panelObject.GetComponent<RectTransform>();panelRect.anchorMin=Vector2.zero;panelRect.anchorMax=Vector2.one;panelRect.offsetMin=Vector2.zero;panelRect.offsetMax=Vector2.zero;winPanel=panelObject.GetComponent<Image>();winPanel.color=new Color(.015f,.02f,.035f,.92f);winPanel.enabled=false;winPanel.raycastTarget=false;
        GameObject textObject=new GameObject("Match Winner",typeof(RectTransform),typeof(Text));textObject.transform.SetParent(panelObject.transform,false);RectTransform textRect=textObject.GetComponent<RectTransform>();textRect.anchorMin=textRect.anchorMax=new Vector2(.5f,.5f);textRect.sizeDelta=new Vector2(1000,260);winText=textObject.GetComponent<Text>();winText.font=Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");winText.fontSize=48;winText.alignment=TextAnchor.MiddleCenter;winText.color=Color.white;winText.raycastTarget=false;
    }
    private void RefreshHud()
    {
        if(hud!=null)hud.text=$"{phase.Value} {Mathf.CeilToInt(SecondsLeft)}s | Round {round.Value} | {teamOneWins.Value}-{teamTwoWins.Value}";
        if (winPanel != null)
        {
            bool show = phase.Value == MatchPhase.MatchOver;
            winPanel.enabled = show;
            if (hud != null) hud.enabled = !show;
            if (show && winText != null) winText.text = $"TEAM {winningTeam.Value} WINS!\n\nFinal Score  {teamOneWins.Value}  -  {teamTwoWins.Value}\n\nClosing match...";
        }
    }

    private void EndNetworkSession()
    {
        if (shutdownRequested) return;
        shutdownRequested = true;
        if (canvas != null) DontDestroyOnLoad(canvas.gameObject);
        if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)
            NetworkManager.Singleton.Shutdown();
    }
}

/// <summary>Spawns the scene-independent director once the host/server starts.</summary>
internal sealed class MatchDirectorBootstrap : MonoBehaviour
{
    private bool spawned;
    private void Update()
    {
        if (spawned || MatchDirector.Instance != null) return;
        NetworkManager manager = NetworkManager.Singleton;
        // Remove the old manager embedded in Map1 after the persistent menu-created
        // session manager has initialized. This runs after scene Awake ordering.
        if (manager != null && SceneManager.GetActiveScene().name == "Map1")
        {
            foreach (NetworkManager candidate in Object.FindObjectsByType<NetworkManager>(FindObjectsSortMode.None))
                if (candidate != manager) Object.Destroy(candidate.gameObject);
            UIManager legacyMenu = Object.FindFirstObjectByType<UIManager>();
            if (legacyMenu != null) Object.Destroy(legacyMenu.gameObject);
        }
        if (manager == null || !manager.IsListening || !manager.IsServer) return;
        GameObject go = new GameObject("Match Director");
        go.AddComponent<NetworkObject>();
        MatchDirector director = go.AddComponent<MatchDirector>();
        go.GetComponent<NetworkObject>().Spawn();
        spawned = true;
        Destroy(gameObject);
    }
}
