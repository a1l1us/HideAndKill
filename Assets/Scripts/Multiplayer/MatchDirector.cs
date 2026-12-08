using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

public enum MatchPhase : byte { WaitingForPlayers, Buy, Combat, WinState, MatchOver, RoundIntermission, Tiebreaker }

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
    private Text leverStatus;
    private Canvas canvas;
    private Image winPanel;
    private Text winText;
    private bool shutdownRequested;
    private int nextPlayerNumber = 1;
    public MatchPhase Phase => phase.Value;
    public int Round => round.Value;
    public int TeamOneWins => teamOneWins.Value;
    public int TeamTwoWins => teamTwoWins.Value;
    public bool IsTiebreaker => teamOneWins.Value == 5 && teamTwoWins.Value == 5;
    public int WinningTeam => winningTeam.Value;
    public int StealLeverIndex => stealLever.Value;
    public float SecondsLeft => IsSpawned ? Mathf.Max(0, (float)(deadline.Value - NetworkManager.ServerTime.Time)) : 0;
    public bool CanAct => Phase == MatchPhase.Combat || Phase == MatchPhase.Tiebreaker || Phase == MatchPhase.WinState;
    public bool CanUseAbilities => CanAct;
    private float BuyDuration => rules != null ? rules.buyPhaseSeconds : 30;
    private float CombatDuration => rules != null ? rules.combatPhaseSeconds : 120;
    private float RoundIntermissionDuration => rules != null ? rules.roundIntermissionSeconds : 3f;
    private int teamOneLossStreak;
    private int teamTwoLossStreak;

    public int AssignPlayerNumberServer()
    {
        if (!IsServer) return 0;
        return nextPlayerNumber++;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void InstallBootstrap()
    {
        // MainMenuBootstrap creates a persistent NetworkManager. Map_v1 does not
        // scene-local manager, which can steal the Singleton/ownership and leave
        // the host without the replicated director HUD. Keep the active session.
        NetworkManager activeManager = NetworkManager.Singleton;
        foreach (NetworkManager candidate in Object.FindObjectsByType<NetworkManager>(FindObjectsSortMode.None))
            if (activeManager != null && candidate != activeManager) Object.Destroy(candidate.gameObject);
        UIManager legacyMenu = Object.FindFirstObjectByType<UIManager>();
        if (legacyMenu != null && SceneManager.GetActiveScene().name == "Map_v1") Object.Destroy(legacyMenu.gameObject);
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
        if (IsServer && ShouldEnterTiebreaker)
            EnterTiebreaker();
        if (IsServer && (phase.Value == MatchPhase.Combat || phase.Value == MatchPhase.Tiebreaker)) CheckTeamElimination();
        if (IsServer && NetworkManager.ServerTime.Time >= deadline.Value)
        {
            switch (phase.Value)
            {
                case MatchPhase.Buy: EnterCombat(); break;
                case MatchPhase.Combat: FinishRound(0); break;
                case MatchPhase.Tiebreaker: FinishRound(0); break;
                case MatchPhase.WinState: FinishRound(winningTeam.Value); break;
                case MatchPhase.RoundIntermission: BeginBuyPhase(); break;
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

    private void BeginBuyPhase()
    {
        phase.Value = MatchPhase.Buy;
        deadline.Value = NetworkManager.ServerTime.Time + BuyDuration;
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
    private bool ShouldEnterTiebreaker => phase.Value == MatchPhase.Combat &&
        NetworkManager.ServerTime.Time >= deadline.Value - (rules != null ? rules.leverOpenAtRemainingSeconds : 30);

    private void EnterTiebreaker()
    {
        if (!IsServer || phase.Value != MatchPhase.Combat) return;
        phase.Value = MatchPhase.Tiebreaker;
        foreach (LeverObjective lever in FindObjectsByType<LeverObjective>(FindObjectsSortMode.None))
            lever.ServerSetOpen(true);
    }
    public void ServerStartWinState(int team, int initialLeverIndex)
    {
        if (!IsServer || phase.Value != MatchPhase.Tiebreaker || (team != 1 && team != 2)) return;
        winningTeam.Value = team; phase.Value = MatchPhase.WinState;
        deadline.Value = NetworkManager.ServerTime.Time + (rules != null ? rules.stealWindowSeconds : 30);
        LeverObjective[] levers = FindObjectsByType<LeverObjective>(FindObjectsSortMode.None);
        System.Collections.Generic.List<int> stealChoices = new();
        foreach (LeverObjective lever in levers)
            if (lever.IsOpen && lever.LeverIndex != initialLeverIndex) stealChoices.Add(lever.LeverIndex);
        stealLever.Value = stealChoices.Count > 0 ? stealChoices[Random.Range(0, stealChoices.Count)] : -1;
        foreach (LeverObjective lever in levers) lever.ServerSetStealTarget(lever.LeverIndex == stealLever.Value);
    }
    public void ServerStealWinState(int team, int leverIndex)
    {
        if (!IsServer || phase.Value != MatchPhase.WinState || team == winningTeam.Value || leverIndex != stealLever.Value) return;
        winningTeam.Value = team;
        stealLever.Value = -1;
        foreach (LeverObjective lever in FindObjectsByType<LeverObjective>(FindObjectsSortMode.None)) lever.ServerSetStealTarget(false);
        RefreshHud();
    }
    private void FinishRound(int winner)
    {
        if (!IsServer || phase.Value == MatchPhase.MatchOver || phase.Value == MatchPhase.RoundIntermission) return;
        AwardRoundPayouts(winner);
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
        round.Value++;
        phase.Value = MatchPhase.RoundIntermission;
        deadline.Value = NetworkManager.ServerTime.Time + RoundIntermissionDuration;
        stealLever.Value = -1;
        foreach (PlayerCombat player in FindObjectsByType<PlayerCombat>(FindObjectsSortMode.None)) player.ResetForRoundServer();
        foreach (LeverObjective lever in FindObjectsByType<LeverObjective>(FindObjectsSortMode.None)) lever.ServerReset();
        foreach (CoinPickup coin in FindObjectsByType<CoinPickup>(FindObjectsSortMode.None)) coin.ServerDespawn();
    }

    private void AwardRoundPayouts(int winner)
    {
        if (winner == PlayerTeamVisual.TeamOne)
        {
            teamOneLossStreak = Mathf.Max(0, teamOneLossStreak - 1);
            teamTwoLossStreak = Mathf.Min(2, teamTwoLossStreak + 1);
        }
        else if (winner == PlayerTeamVisual.TeamTwo)
        {
            teamTwoLossStreak = Mathf.Max(0, teamTwoLossStreak - 1);
            teamOneLossStreak = Mathf.Min(2, teamOneLossStreak + 1);
        }

        int winReward = rules != null ? rules.roundWinReward : 3000;
        int lossReward = rules != null ? rules.roundLossReward : 1900;
        int drawReward = rules != null ? rules.roundDrawReward : 1900;
        int firstLossBonus = rules != null ? rules.firstRoundLossBonus : 300;
        int secondLossBonus = rules != null ? rules.secondRoundLossBonus : 600;

        foreach (PlayerCombat player in FindObjectsByType<PlayerCombat>(FindObjectsSortMode.None))
        {
            PlayerTeamVisual team = player.GetComponent<PlayerTeamVisual>();
            LocalBuyMenu economy = player.GetComponent<LocalBuyMenu>();
            if (team == null || economy == null || (team.TeamId != PlayerTeamVisual.TeamOne && team.TeamId != PlayerTeamVisual.TeamTwo)) continue;

            int payout;
            if (winner == 0)
            {
                payout = drawReward;
            }
            else if (team.TeamId == winner)
            {
                payout = winReward;
            }
            else
            {
                int streak = team.TeamId == PlayerTeamVisual.TeamOne ? teamOneLossStreak : teamTwoLossStreak;
                int lossBonus = streak >= 2 ? secondLossBonus : streak == 1 ? firstLossBonus : 0;
                payout = lossReward + lossBonus;
            }

            economy.AwardCashServer(payout);
        }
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

        GameObject objectiveObject=new GameObject("Lever Objective Status",typeof(RectTransform),typeof(Text));objectiveObject.transform.SetParent(root.transform,false);RectTransform objectiveRect=objectiveObject.GetComponent<RectTransform>();objectiveRect.anchorMin=new Vector2(.5f,0);objectiveRect.anchorMax=new Vector2(.5f,0);objectiveRect.pivot=new Vector2(.5f,0);objectiveRect.anchoredPosition=new Vector2(0,24);objectiveRect.sizeDelta=new Vector2(1000,138);leverStatus=objectiveObject.GetComponent<Text>();leverStatus.font=Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");leverStatus.fontSize=18;leverStatus.lineSpacing=1.15f;leverStatus.alignment=TextAnchor.MiddleCenter;leverStatus.color=Color.white;leverStatus.raycastTarget=false;
    }
    private void RefreshHud()
    {
        if(hud!=null)
        {
            string state = phase.Value == MatchPhase.WinState ? $" | TEAM {winningTeam.Value} HAS WIN STATE" : string.Empty;
            string tie = IsTiebreaker ? " | TIEBREAKER" : string.Empty;
            hud.text=$"{phase.Value} {Mathf.CeilToInt(SecondsLeft)}s{state} | Round {round.Value} | {teamOneWins.Value}-{teamTwoWins.Value}{tie}";
        }
        if (leverStatus != null)
        {
            LeverObjective[] levers = FindObjectsByType<LeverObjective>(FindObjectsSortMode.None);
            bool showLevers = (phase.Value == MatchPhase.Tiebreaker || phase.Value == MatchPhase.WinState) && System.Array.Exists(levers, lever => lever.IsOpen);
            leverStatus.enabled = showLevers;
            if (showLevers)
            {
                System.Array.Sort(levers, (a, b) => a.LeverIndex.CompareTo(b.LeverIndex));
                int localTeam = GetLocalTeamId();
                System.Text.StringBuilder status = new();
                status.AppendLine("OBJECTIVES  |  Press E to flick; hold E for 5s to defuse the steal target");
                foreach (LeverObjective lever in levers)
                {
                    string state = !lever.IsFlicked ? "NOT FLICKED FOR YOUR TEAM" :
                        lever.FlickedTeam == localTeam ? "FLICKED FOR YOUR TEAM" : $"FLICKED FOR TEAM {lever.FlickedTeam}";
                    status.Append($"LEVER {lever.LeverIndex + 1}: AVAILABLE  |  {state}");
                    if (lever.IsStealTarget) status.Append("  |  STEAL TARGET");
                    status.AppendLine();
                }
                leverStatus.text = status.ToString();
            }
        }
        if (winPanel != null)
        {
            bool show = phase.Value == MatchPhase.MatchOver;
            winPanel.enabled = show;
            if (hud != null) hud.enabled = !show;
            if (show && winText != null) winText.text = $"TEAM {winningTeam.Value} WINS!\n\nFinal Score  {teamOneWins.Value}  -  {teamTwoWins.Value}\n\nClosing match...";
        }
    }

    private static int GetLocalTeamId()
    {
        Camera camera = Camera.main;
        PlayerTeamVisual player = camera != null ? camera.GetComponentInParent<PlayerTeamVisual>() : null;
        return player != null ? player.TeamId : 0;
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
    private bool configurationErrorLogged;
    private void Update()
    {
        if (spawned) return;
        if (MatchDirector.Instance != null)
        {
            spawned = true;
            Destroy(gameObject);
            return;
        }
        NetworkManager manager = NetworkManager.Singleton;
        // Remove any old scene manager after the persistent menu-created
        // session manager has initialized. This runs after scene Awake ordering.
        if (manager != null && SceneManager.GetActiveScene().name == "Map_v1")
        {
            foreach (NetworkManager candidate in Object.FindObjectsByType<NetworkManager>(FindObjectsSortMode.None))
                if (candidate != manager) Object.Destroy(candidate.gameObject);
            UIManager legacyMenu = Object.FindFirstObjectByType<UIManager>();
            if (legacyMenu != null) Object.Destroy(legacyMenu.gameObject);
        }
        if (manager == null || !manager.IsListening || !manager.IsServer) return;

        MatchDirector director = Object.FindAnyObjectByType<MatchDirector>();
        if (director == null) return; // The network scene transition may still be loading Map_v1.
        NetworkObject networkObject = director.GetComponent<NetworkObject>();
        if (networkObject == null)
        {
            if (!configurationErrorLogged)
            {
                Debug.LogError("The gameplay scene needs a scene-placed MatchDirector with a NetworkObject.", this);
                configurationErrorLogged = true;
            }
            return;
        }
        if (!networkObject.IsSpawned) networkObject.Spawn();
        if (!networkObject.IsSpawned) return;

        spawned = true;
        Destroy(gameObject);
    }
}
