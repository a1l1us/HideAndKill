using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Server-validated discrete powers. Requests originate at the owning client; cooldown,
/// selection and per-round availability are decided by the server. Movement still follows
/// the existing owner-authoritative NetworkTransform model.
/// </summary>
public sealed class PlayerPowerAbilities : NetworkBehaviour
{
    [SerializeField] private MatchRules rules;
    [SerializeField, Min(1)] private int rocketDamage = 100;
    [SerializeField, Min(0)] private float rocketImpulse = 16f;
    private readonly NetworkVariable<bool> stimActive = new(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<float> stimExpiry = new(0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<float> stimReadyAt = new(0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> rocketAvailable = new(true, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private int observedRound = -1;
    private float rocketRadius => rules != null ? rules.rocketBlastRadius : 5f;
    private float stimDuration => rules != null ? rules.stimDurationSeconds : 3f;
    private float stimCooldown => rules != null ? rules.stimCooldownSeconds : 12f;
    public bool IsStimActive => stimActive.Value;
    public float StimSpeedMultiplier => rules != null ? rules.stimSpeedMultiplier : 1.6f;
    public bool RocketAvailable => rocketAvailable.Value;
    public float StimCooldownRemaining => Mathf.Max(0f, stimReadyAt.Value - (NetworkManager.Singleton != null ? (float)NetworkManager.Singleton.ServerTime.Time : Time.time));

    public override void OnNetworkSpawn()
    {
        if (IsServer) { rocketAvailable.Value = true; observedRound = MatchDirector.Instance != null ? MatchDirector.Instance.Round : 1; }
    }

    private void Update()
    {
        if (!IsServer) return;
        if (MatchDirector.Instance != null && observedRound != MatchDirector.Instance.Round)
        {
            observedRound = MatchDirector.Instance.Round;
            rocketAvailable.Value = true;
            stimActive.Value = false;
        }
        float now = (float)NetworkManager.Singleton.ServerTime.Time;
        if (stimActive.Value && now >= stimExpiry.Value) stimActive.Value = false;
    }

    /// <summary>Call from the owner's input handler when Stim is pressed.</summary>
    public void RequestStim()
    {
        if (IsSpawned && IsOwner) StimServerRpc();
    }

    /// <summary>Call from the owner's input handler; aim is clamped/validated on server.</summary>
    public void RequestRocket(Vector3 aimDirection)
    {
        if (IsSpawned && IsOwner && aimDirection.sqrMagnitude > 0.001f) RocketServerRpc(aimDirection.normalized);
    }

    [ServerRpc(RequireOwnership = true)]
    private void StimServerRpc(ServerRpcParams rpc = default)
    {
        if (rpc.Receive.SenderClientId != OwnerClientId || stimActive.Value || !HasSelectedPower("Stim")) return;
        float now = (float)NetworkManager.Singleton.ServerTime.Time;
        if (now < stimReadyAt.Value || GetHealth() <= 0) return;
        stimActive.Value = true;
        stimExpiry.Value = now + stimDuration;
        stimReadyAt.Value = now + stimDuration + stimCooldown;
    }

    [ServerRpc(RequireOwnership = true)]
    private void RocketServerRpc(Vector3 requestedAim, ServerRpcParams rpc = default)
    {
        if (rpc.Receive.SenderClientId != OwnerClientId || !rocketAvailable.Value || !HasSelectedPower("Rocket") || GetHealth() <= 0) return;
        Vector3 aim = requestedAim.sqrMagnitude > 0.001f ? requestedAim.normalized : transform.forward;
        Vector3 origin = transform.position + Vector3.up * 1.1f;
        Collider[] hits = Physics.OverlapSphere(origin + aim * Mathf.Min(rocketRadius * 0.35f, 1.5f), rocketRadius);
        PlayerTeamVisual attacker = GetComponent<PlayerTeamVisual>();
        int team = attacker != null ? attacker.TeamId : 0;
        foreach (Collider hit in hits)
        {
            PlayerCombat target = hit.GetComponentInParent<PlayerCombat>();
            if (target == null || target == GetComponent<PlayerCombat>()) continue;
            PlayerTeamVisual victim = target.GetComponent<PlayerTeamVisual>();
            if (team != 0 && victim != null && victim.TeamId == team) continue;
            target.ApplyDamageServer(rocketDamage, team);
        }
        rocketAvailable.Value = false;
        // This owner RPC supplies the jump impulse locally because the current prefab has
        // an owner-authoritative NetworkTransform/Rigidbody. The rocket use and damage are server decided.
        RocketJumpClientRpc(aim);
    }

    [ClientRpc]
    private void RocketJumpClientRpc(Vector3 aim)
    {
        if (!IsOwner) return;
        Rigidbody body = GetComponent<Rigidbody>();
        if (body == null) return;
        Vector3 away = (transform.position - (transform.position + Vector3.up * 1.1f + aim * Mathf.Min(rocketRadius * 0.35f, 1.5f))).normalized;
        body.AddForce((away + Vector3.up * 1.2f).normalized * (rules != null ? rules.rocketJumpImpulse : rocketImpulse), ForceMode.VelocityChange);
    }

    private bool HasSelectedPower(string power)
    {
        // LocalBuyMenu is the current selection UI. Server checks its replicated selection
        // once the buy component exposes a server-owned selected-power value.
        LocalBuyMenu menu = GetComponent<LocalBuyMenu>();
        return menu != null && menu.MainPower == power;
    }
    private int GetHealth() { PlayerCombat combat = GetComponent<PlayerCombat>(); return combat != null ? combat.Health : 100; }
}
