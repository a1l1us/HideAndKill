# Match systems integration notes

## Existing architecture

This project is Unity C# with Netcode for GameObjects. `RigidPlayerController` simulates Rigidbody movement only on the owning client, and the player prefab uses owner-authoritative `NetworkTransform`. `PlayerCombat` already validates fire/reload requests via owner `ServerRpc`s and stores health/ammo in server-written `NetworkVariable`s. `PlayerInputHandler` clones the Input Action asset. No round, lever, currency, power, or buy-menu systems were present at audit time.

## Implemented prototype and safe boundary

The prototype now includes a local phase/timer HUD (`MatchDirector`), a raycast lever interaction (`LeverObjective`), and a local buy menu/economy attached to each player's `PlayerCombat` (`LocalBuyMenu`). These deliberately follow the current owner-authoritative model; clients can disagree and the systems are not cheat resistant. Do not move Rigidbody simulation to the server without a separate controller prediction/reconciliation redesign.

## Tunables and decisions

`MatchRules` is the central ScriptableObject for the requested numeric values. Create and assign an asset before wiring a director. Defaults: max 5 charges, 1 free at round start (included within the maximum), each movement action costs 1, 0.35s action cooldown, one charge regenerates per 8 seconds after spending; Buy 30s, Combat 120s, lever unlock at 90s remaining, steal 30s, first to 7 rounds. First-round cash is $800, later starting cash $2500, win/loss $3000/$1900, kill $200. Armor (30% reduction, $600) and smoke (8 seconds, $250) are proposals. Grapple/Stim/Rocket defaults are exposed in the same asset.

## Remaining implementation work

- `RigidPlayerController` and both `Assets/Resources/Player.prefab` and `Assets/PlayerStuff/Player.prefab`: add ability input sampling and owner-side movement hooks without replacing current movement/state logic.
- `PlayerInputHandler` and `Assets/PlayerInputs.inputactions`: add action mappings for dash, downward dash, ability, interact, and buy menu.
- The current director is local and does not freeze movement/shooting, reset map spawns, or replicate phase/score state. Add three `LeverObjective` scene objects with distinct indices 0, 1, and 2; team ownership currently comes from the local player's `PlayerTeamVisual`.
- Stamina, double-jump charge spending, dash/down dash, grapple, stim, rocket, flashbang/grenade effects, armor mitigation, smoke, round rewards, kill rewards, and buy carry-over still need gameplay implementation.
- Input currently uses keyboard B and number keys for buy selection/purchases. Main Power values are stored as a selection only; powers are not activated yet.
- For future networking, continue to use existing owner authority unless a separate architecture change is approved. Server validation would still be required for competitive/economy integrity.

## Assumptions and open questions

- Engine/network stack were inferred from the repository: Unity C# and NGO.
- Proposed extra purchases are armor and smoke; prices and behavior values are provisional.
- Main Power choices and purchase catalog need product/design approval. The pasted spec does not define the powers available in the buy menu.
- Round reset needs map spawn points and objective locations. `thingy.unity` currently has no player or lever objects, so locations and prefab references cannot be wired without level design data.
- Mid-round disconnect: keep the round running with remaining players; no win is awarded solely for a disconnect. This should be reviewed for ranked play.
- Carry-over proposal: unspent cash carries; consumables do not; armor persists only for the current round.
- Exact-timer interactions are resolved on the server using request receipt time; two requests in the same server frame are serialized in NGO receive order.

## Test plan

After scene/prefab wiring: host plus two clients; check buy freeze and simultaneous transition; combat timer and lever unlock cue; valid/invalid lever distance and phase; steal reveal and expiry; simultaneous lever request and deadline boundary; win tally and round reset; purchase timing and insufficient funds; charge cap, free round-start charge, cooldown and regeneration; double jump/dashes; grapple detach/range/drain; stim duration/cooldown; rocket enemy blast, self-jump and self-kill; flash LOS/distance/team rules; grenade falloff; armor/smoke limits; disconnect behavior and HUD consistency on all clients.
