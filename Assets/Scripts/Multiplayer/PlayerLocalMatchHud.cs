using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>Owner-only scoreboard and death spectating controls.</summary>
public sealed class PlayerLocalMatchHud : MonoBehaviour
{
    private PlayerCombat ownerCombat;
    private PlayerTeamVisual ownerTeam;
    private Camera ownerCamera;
    private Camera activeSpectatorCamera;
    private Camera overviewCamera;
    private bool wasDead;
    private int spectatorIndex;
    private readonly List<PlayerCombat> teammates = new();

    private void Awake()
    {
        ownerCombat = GetComponent<PlayerCombat>();
        ownerTeam = GetComponent<PlayerTeamVisual>();
        ownerCamera = GetComponentInChildren<Camera>(true);
    }

    private void Update()
    {
        if (ownerCombat == null || !ownerCombat.IsSpawned || !ownerCombat.IsOwner) return;
        bool dead = ownerCombat.Health <= 0;
        if (dead != wasDead)
        {
            wasDead = dead;
            if (dead) BeginSpectating();
            else StopSpectating();
        }
        if (!dead) return;

        RebuildTeammates();
        Mouse mouse = Mouse.current;
        if (mouse != null)
        {
            if (mouse.rightButton.wasPressedThisFrame) CycleSpectator(1);
            else if (mouse.leftButton.wasPressedThisFrame) CycleSpectator(-1);
        }
    }

    private void BeginSpectating()
    {
        if (ownerCamera != null) SetCamera(ownerCamera, false);
        if (overviewCamera == null)
        {
            GameObject cameraObject = new GameObject("Local Spectator Overview Camera");
            overviewCamera = cameraObject.AddComponent<Camera>();
            overviewCamera.transform.SetParent(transform, false);
            overviewCamera.orthographic = true;
            overviewCamera.orthographicSize = 32f;
            overviewCamera.nearClipPlane = 0.1f;
            overviewCamera.farClipPlane = 500f;
            overviewCamera.tag = "MainCamera";
            AudioListener listener = cameraObject.AddComponent<AudioListener>();
            listener.enabled = false;
            PositionOverviewCamera();
        }
        overviewCamera.enabled = true;
        RebuildTeammates();
        if (teammates.Count > 0) SelectSpectator(0);
        else SelectOverview();
    }

    private void StopSpectating()
    {
        if (activeSpectatorCamera != null && activeSpectatorCamera != ownerCamera)
            SetCamera(activeSpectatorCamera, false);
        activeSpectatorCamera = null;
        if (overviewCamera != null) overviewCamera.enabled = false;
        if (ownerCamera != null) SetCamera(ownerCamera, true);
    }

    private void RebuildTeammates()
    {
        teammates.Clear();
        if (ownerTeam == null) return;
        foreach (PlayerCombat candidate in FindObjectsByType<PlayerCombat>(FindObjectsSortMode.None))
        {
            if (candidate == ownerCombat || candidate.Health <= 0) continue;
            PlayerTeamVisual team = candidate.GetComponent<PlayerTeamVisual>();
            if (team != null && team.TeamId == ownerTeam.TeamId) teammates.Add(candidate);
        }
        teammates.Sort((a, b) => a.PlayerNumber.CompareTo(b.PlayerNumber));

        if (teammates.Count == 0) SelectOverview();
        else if (activeSpectatorCamera == null || activeSpectatorCamera == overviewCamera ||
                 !teammates.Exists(player => player.GetComponentInChildren<Camera>(true) == activeSpectatorCamera))
            SelectSpectator(0);
    }

    private void CycleSpectator(int direction)
    {
        RebuildTeammates();
        if (teammates.Count == 0) return;
        spectatorIndex = (spectatorIndex + direction + teammates.Count) % teammates.Count;
        SelectSpectator(spectatorIndex);
    }

    private void SelectSpectator(int index)
    {
        if (teammates.Count == 0) { SelectOverview(); return; }
        spectatorIndex = Mathf.Clamp(index, 0, teammates.Count - 1);
        Camera nextCamera = teammates[spectatorIndex].GetComponentInChildren<Camera>(true);
        if (nextCamera == null) { SelectOverview(); return; }
        if (activeSpectatorCamera != null && activeSpectatorCamera != ownerCamera)
            SetCamera(activeSpectatorCamera, false);
        if (overviewCamera != null) overviewCamera.enabled = false;
        SetCamera(nextCamera, true);
        activeSpectatorCamera = nextCamera;
    }

    private void SelectOverview()
    {
        if (activeSpectatorCamera != null && activeSpectatorCamera != ownerCamera)
            SetCamera(activeSpectatorCamera, false);
        activeSpectatorCamera = overviewCamera;
        if (overviewCamera != null)
        {
            PositionOverviewCamera();
            overviewCamera.enabled = true;
        }
    }

    private void PositionOverviewCamera()
    {
        Renderer[] renderers = FindObjectsByType<Renderer>(FindObjectsSortMode.None);
        Bounds bounds = new Bounds(Vector3.zero, new Vector3(60f, 0f, 60f));
        bool found = false;
        foreach (Renderer renderer in renderers)
        {
            if (renderer == null || renderer.GetComponentInParent<PlayerCombat>() != null) continue;
            if (!found) { bounds = renderer.bounds; found = true; }
            else bounds.Encapsulate(renderer.bounds);
        }
        float span = Mathf.Max(bounds.size.x, bounds.size.z, 30f);
        overviewCamera.orthographicSize = Mathf.Clamp(span * 0.62f, 20f, 120f);
        overviewCamera.transform.position = bounds.center + Vector3.up * Mathf.Max(45f, span * 0.9f);
        overviewCamera.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
    }

    private static void SetCamera(Camera camera, bool enabled)
    {
        if (camera == null) return;
        camera.enabled = enabled;
        AudioListener listener = camera.GetComponent<AudioListener>();
        if (listener != null) listener.enabled = false;
    }

    private void OnGUI()
    {
        if (ownerCombat == null || !ownerCombat.IsSpawned || !ownerCombat.IsOwner) return;
        DrawMatchScore();
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && keyboard.tabKey.isPressed) DrawScoreboard();
        if (wasDead) DrawSpectatorStatus();
    }

    private static void DrawMatchScore()
    {
        MatchDirector director = MatchDirector.Instance;
        if (director == null) return;
        string tie = director.IsTiebreaker ? "  |  TIEBREAKER ROUND" : string.Empty;
        GUI.Box(new Rect(16f, 14f, 330f, 36f), $"Round {director.Round}   {director.TeamOneWins} - {director.TeamTwoWins}{tie}");
    }

    private void DrawScoreboard()
    {
        PlayerCombat[] players = FindObjectsByType<PlayerCombat>(FindObjectsSortMode.None);
        System.Array.Sort(players, (a, b) => a.PlayerNumber.CompareTo(b.PlayerNumber));
        float width = 520f;
        float rowHeight = 28f;
        float height = 78f + players.Length * rowHeight;
        Rect panel = new Rect((Screen.width - width) * 0.5f, (Screen.height - height) * 0.5f, width, height);
        GUI.Box(panel, "SCOREBOARD  |  PLAYER    TEAM    KILLS    DEATHS");
        for (int i = 0; i < players.Length; i++)
        {
            PlayerCombat player = players[i];
            PlayerTeamVisual team = player.GetComponent<PlayerTeamVisual>();
            string teamLabel = team != null ? $"TEAM {team.TeamId}" : "TEAM ?";
            string label = $"Player {player.PlayerNumber,-4}  {teamLabel,-8}  {player.Kills,5}  {player.Deaths,6}";
            GUI.Label(new Rect(panel.x + 28f, panel.y + 42f + i * rowHeight, width - 56f, rowHeight), label);
        }
    }

    private void DrawSpectatorStatus()
    {
        string selected = activeSpectatorCamera == overviewCamera ? "MAP OVERVIEW" : "TEAMMATE VIEW";
        GUI.Box(new Rect((Screen.width - 360f) * 0.5f, Screen.height - 92f, 360f, 54f),
            $"SPECTATING: {selected}\nLeft / Right click to switch teammates");
    }
}
