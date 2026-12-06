using UnityEngine;

/// <summary>
/// Central tunables for the round/economy/ability systems. Create an asset with
/// Assets > Create > HideAndKill > Match Rules and assign it to MatchDirector.
/// </summary>
[CreateAssetMenu(menuName = "HideAndKill/Match Rules", fileName = "MatchRules")]
public sealed class MatchRules : ScriptableObject
{
    [Header("Round flow (seconds)")]
    [Min(1)] public int buyPhaseSeconds = 30;
    [Min(1)] public int combatPhaseSeconds = 120;
    [Min(0)] public int leverOpenAtRemainingSeconds = 90;
    [Min(1)] public int stealWindowSeconds = 30;
    [Min(1)] public int roundsToWin = 7;

    [Header("Stamina charges")]
    [Range(1, 5)] public int maxCharges = 5;
    [Range(0, 5)] public int roundStartFreeCharges = 1;
    [Min(0)] public int doubleJumpCost = 1;
    [Min(0)] public int dashCost = 1;
    [Min(0)] public int downwardDashCost = 1;
    [Min(0)] public float actionCooldownSeconds = 0.35f;
    [Min(0)] public float chargeRechargeSeconds = 8f;

    [Header("Powers")]
    [Min(0)] public float grappleMaxRange = 25f;
    [Min(0)] public float grappleSeconds = 4f;
    [Min(0)] public float grappleRechargePerSecond = 0.75f;
    [Min(0)] public float stimDurationSeconds = 3f;
    [Min(0)] public float stimCooldownSeconds = 12f;
    [Min(1)] public float stimSpeedMultiplier = 1.6f;
    [Min(0)] public float rocketBlastRadius = 5f;
    [Min(0)] public float rocketJumpImpulse = 16f;

    [Header("Economy")]
    [Min(0)] public int firstRoundStartingCash = 800;
    [Min(0)] public int startingCash = 2500;
    [Min(0)] public int roundWinReward = 3000;
    [Min(0)] public int roundLossReward = 1900;
    [Min(0)] public int killReward = 200;
    [Min(0)] public int flashbangPrice = 200;
    [Min(0)] public int grenadePrice = 300;
    [Min(0)] public int armorPrice = 600;
    [Min(0)] public int smokePrice = 250;

    [Header("Proposed item values")]
    [Min(0)] public int armorDamageReductionPercent = 30;
    [Min(0)] public float smokeDurationSeconds = 8f;
}
