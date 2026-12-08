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
    [Min(0)] public int leverOpenAtRemainingSeconds = 30;
    [Min(1)] public int stealWindowSeconds = 30;
    [Min(0)] public int roundDrawReward = 1900;
    [Min(0)] public int firstRoundLossBonus = 300;
    [Min(0)] public int secondRoundLossBonus = 600;
    [Min(1)] public int roundsToWin = 6;
    [Min(0)] public float roundIntermissionSeconds = 3f;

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
    [Min(0)] public float grappleRechargePerSecond = 0.35f;
    [Min(0)] public float stimDurationSeconds = 10f;
    [Min(0)] public float stimCooldownSeconds = 20f;
    [Min(1)] public float stimSpeedMultiplier = 1.2f;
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

    [Header("Proposed item values")]
    [Min(0)] public int armorDamageReductionPercent = 30;
}
