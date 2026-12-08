using System.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>Server-validated main powers for the current player loadout.</summary>
public sealed class PlayerPowerAbilities : NetworkBehaviour
{
    [SerializeField] private MatchRules rules;
    [SerializeField, Min(1)] private int rocketDamage = 100;
    [SerializeField, Min(0f)] private float rocketImpulse = 16f;
    [SerializeField, Min(0f)] private float grapplePullAcceleration = 55f;
    [SerializeField, Min(0f)] private float grappleMaxPullSpeed = 25f;
    [SerializeField, Min(0f)] private float grappleDrainSeconds = 4f;
    [SerializeField, Min(0.1f)] private float grappleStopRadius = 1.25f;

    private readonly NetworkVariable<bool> stimActive = new(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<float> stimExpiry = new(0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<float> stimReadyAt = new(0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> rocketAvailable = new(true, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> grappleActive = new(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> grappleFlying = new(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<Vector3> grapplePoint = new(Vector3.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<float> grappleCharge = new(1f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<double> grappleRechargeAt = new(0d, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private int observedRound = -1;
    private float serverGrappleCharge = 1f;
    private float displayChargeAtLastSync = 1f;
    private float displayChargeSyncTime;
    private Camera playerCamera;
    private LocalBuyMenu buyMenu;
    private PlayerMeleeCombat meleeCombat;
    private bool previousGrappleHeld;
    private bool grappleRequestPending;
    private bool grappleFlyingServer;
    private Coroutine grappleFlightRoutine;

    private Canvas abilityCanvas;
    private GameObject cooldownBar;
    private Image cooldownFill;
    private Text abilityLabel;
    private Image stimVignette;
    private Texture2D stimVignetteTexture;
    private Sprite stimVignetteSprite;
    private GameObject hookVisual;
    private GameObject tetherVisual;
    private Vector3 hookStart;
    private Vector3 hookEnd;
    private float hookLaunchedAt;
    private float hookTravelTime;
    private bool hookDidHit;
    private GameObject rocketVisual;
    private Vector3 rocketStart;
    private Vector3 rocketEnd;
    private float rocketLaunchedAt;
    private float rocketTravelTime;

    private float RocketRadius => rules != null ? rules.rocketBlastRadius : 5f;
    private float StimDuration => rules != null ? rules.stimDurationSeconds : 10f;
    private float StimCooldown => rules != null ? rules.stimCooldownSeconds : 20f;
    private float GrappleMaxRange => rules != null ? rules.grappleMaxRange : 25f;
    private float GrappleRechargeRate => rules != null ? rules.grappleRechargePerSecond : 0.35f;
    public bool IsStimActive => stimActive.Value;
    public float StimSpeedMultiplier => rules != null ? rules.stimSpeedMultiplier : 1.2f;
    public bool RocketAvailable => rocketAvailable.Value;
    public float StimCooldownRemaining => Mathf.Max(0f, stimReadyAt.Value - ServerNow);
    public bool IsGrappling => grappleActive.Value;
    public float GrappleCharge => grappleCharge.Value;
    private float ServerNow => NetworkManager.Singleton != null ? (float)NetworkManager.Singleton.ServerTime.Time : Time.time;
    private bool IsLocalPowerOwner
    {
        get
        {
            NetworkManager manager = NetworkManager.Singleton;
            return IsOwner || (manager != null && manager.IsClient && IsSpawned && OwnerClientId == manager.LocalClientId);
        }
    }
    private bool IsStunned => meleeCombat != null && meleeCombat.IsStunned;

    private void Awake()
    {
        playerCamera = GetComponentInChildren<Camera>(true);
        buyMenu = GetComponent<LocalBuyMenu>();
        meleeCombat = GetComponent<PlayerMeleeCombat>();
    }

    public override void OnNetworkSpawn()
    {
        if (buyMenu == null) buyMenu = GetComponent<LocalBuyMenu>();
        grappleActive.OnValueChanged += OnGrappleActiveChanged;
        grappleCharge.OnValueChanged += OnGrappleChargeChanged;
        displayChargeAtLastSync = grappleCharge.Value;
        displayChargeSyncTime = Time.unscaledTime;
        if (IsServer)
        {
            rocketAvailable.Value = true;
            serverGrappleCharge = 1f;
            grappleCharge.Value = 1f;
            observedRound = MatchDirector.Instance != null ? MatchDirector.Instance.Round : 1;
        }
        if (IsLocalPowerOwner) CreateAbilityHud();
    }

    public override void OnNetworkDespawn()
    {
        grappleActive.OnValueChanged -= OnGrappleActiveChanged;
        grappleCharge.OnValueChanged -= OnGrappleChargeChanged;
        DestroyGrappleVisuals();
        if (rocketVisual != null) Destroy(rocketVisual);
        rocketVisual = null;
        if (abilityCanvas != null) Destroy(abilityCanvas.gameObject);
        if (stimVignetteSprite != null) Destroy(stimVignetteSprite);
        if (stimVignetteTexture != null) Destroy(stimVignetteTexture);
    }

    private void Update()
    {
        UpdateOwnerPowerInput();
        UpdateGrappleVisuals();
        UpdateRocketVisual();
        if (IsLocalPowerOwner)
        {
            if (abilityCanvas == null) CreateAbilityHud();
            RefreshAbilityHud();
            UpdateStimVignette();
        }
        if (!IsServer) return;

        if (MatchDirector.Instance != null && observedRound != MatchDirector.Instance.Round)
        {
            observedRound = MatchDirector.Instance.Round;
            rocketAvailable.Value = true;
            stimActive.Value = false;
            stimExpiry.Value = 0f;
            stimReadyAt.Value = 0f;
            serverGrappleCharge = 1f;
            grappleCharge.Value = 1f;
            grappleActive.Value = false;
            grappleFlying.Value = false;
            grappleFlyingServer = false;
            if (grappleFlightRoutine != null) StopCoroutine(grappleFlightRoutine);
            grappleFlightRoutine = null;
            grappleRechargeAt.Value = 0d;
        }

        float dt = Time.deltaTime;
        float now = ServerNow;
        if (stimActive.Value && now >= stimExpiry.Value)
        {
            stimActive.Value = false;
            stimReadyAt.Value = now + StimCooldown;
        }

        if (grappleActive.Value && Vector3.Distance(transform.position, grapplePoint.Value) <= grappleStopRadius)
        {
            grappleActive.Value = false;
            grappleRechargeAt.Value = NetworkManager.Singleton.ServerTime.Time + 3d;
        }

        if (grappleActive.Value)
        {
            serverGrappleCharge = Mathf.Max(0f, serverGrappleCharge - dt / Mathf.Max(0.1f, grappleDrainSeconds));
            if (serverGrappleCharge <= 0f)
            {
                grappleActive.Value = false;
                grappleRechargeAt.Value = NetworkManager.Singleton.ServerTime.Time + 3d;
            }
            ReplicateGrappleCharge();
        }
        else if (serverGrappleCharge < 1f && NetworkManager.Singleton.ServerTime.Time >= grappleRechargeAt.Value)
        {
            serverGrappleCharge = Mathf.Min(1f, serverGrappleCharge + GrappleRechargeRate * dt);
            ReplicateGrappleCharge();
        }
    }

    private void UpdateOwnerPowerInput()
    {
        if (!IsLocalPowerOwner || !IsSpawned || IsStunned) return;
        Keyboard keyboard = Keyboard.current;
        bool grappleSelected = buyMenu != null && buyMenu.MainPower == "Grapple";
        bool held = grappleSelected && keyboard != null && keyboard.qKey.isPressed;

        if (held && !previousGrappleHeld && grappleCharge.Value > 0.001f)
        {
            if (playerCamera == null) playerCamera = GetComponentInChildren<Camera>(true);
            Vector3 origin = playerCamera != null ? playerCamera.transform.position : transform.position + Vector3.up * 1.4f;
            Vector3 forward = playerCamera != null ? playerCamera.transform.forward : transform.forward;
            GrappleServerRpc(origin, forward.normalized);
            grappleRequestPending = true;
        }
        else if (!held && previousGrappleHeld && grappleRequestPending)
        {
            ReleaseGrappleServerRpc();
            grappleRequestPending = false;
        }
        previousGrappleHeld = held;
    }

    /// <summary>Called from the existing Q handler. Grapple is polled here so it can use press-and-hold semantics.</summary>
    public void RequestSelectedPower(Vector3 origin, Vector3 aimDirection)
    {
        if (!IsSpawned || !IsOwner || buyMenu == null) return;
        switch (buyMenu.MainPower)
        {
            case "Grapple":
                // Q press/release is handled continuously by UpdateOwnerPowerInput.
                break;
            case "Stim": StimServerRpc(); break;
            case "Rocket": RequestRocket(aimDirection); break;
        }
    }

    public void RequestStim()
    {
        if (IsSpawned && IsOwner) StimServerRpc();
    }

    public void RequestRocket(Vector3 aimDirection)
    {
        if (IsSpawned && IsOwner && aimDirection.sqrMagnitude > 0.001f) RocketServerRpc(aimDirection.normalized);
    }

    /// <summary>Owner movement controller applies a strong pull while the server-replicated grapple is active.</summary>
    public void ApplyGrapplePull(ref Vector3 velocity, float deltaTime)
    {
        if (!IsOwner || !grappleActive.Value || Vector3.Distance(transform.position, grapplePoint.Value) <= grappleStopRadius) return;
        // Bias the pull upward slightly so a level wall anchor generates a
        // lift arc instead of dragging the capsule along the ground plane.
        Vector3 toward = grapplePoint.Value + Vector3.up * 1.25f - transform.position;
        if (toward.sqrMagnitude < 0.16f)
        {
            velocity.y = Mathf.Max(velocity.y, 2f);
            return;
        }

        velocity += toward.normalized * grapplePullAcceleration * deltaTime;
        Vector3 horizontal = new Vector3(velocity.x, 0f, velocity.z);
        if (horizontal.magnitude > grappleMaxPullSpeed)
        {
            horizontal = horizontal.normalized * grappleMaxPullSpeed;
            velocity.x = horizontal.x;
            velocity.z = horizontal.z;
        }
    }

    [ServerRpc(RequireOwnership = true)]
    private void GrappleServerRpc(Vector3 requestedOrigin, Vector3 direction, ServerRpcParams rpc = default)
    {
        if (rpc.Receive.SenderClientId != OwnerClientId || IsStunned || !HasSelectedPower("Grapple") || GetHealth() <= 0 ||
            MatchDirector.Instance == null || MatchDirector.Instance.Phase != MatchPhase.Combat ||
            grappleActive.Value || grappleFlyingServer || serverGrappleCharge <= 0.001f) return;

        Vector3 expectedOrigin = playerCamera != null ? playerCamera.transform.position : transform.position + Vector3.up * 1.2f;
        if (Vector3.Distance(expectedOrigin, requestedOrigin) > 1.5f) return;
        Vector3 origin = requestedOrigin;
        direction = direction.sqrMagnitude > 0.001f ? direction.normalized : transform.forward;
        float maxRange = GrappleMaxRange;
        RaycastHit hit;
        bool didHit = FindGrappleSurface(origin, direction, maxRange, out hit);
        Vector3 endpoint = didHit ? hit.point : origin + direction * maxRange;

        grapplePoint.Value = endpoint;
        grappleFlyingServer = didHit;
        grappleFlying.Value = didHit;
        GrappleVisualClientRpc(origin, endpoint, didHit);
        if (didHit)
        {
            float travelTime = Mathf.Max(0.06f, Vector3.Distance(origin, endpoint) / 45f);
            grappleFlightRoutine = StartCoroutine(ActivateGrappleAfterHookArrives(endpoint, travelTime));
        }
        grappleRequestPending = false;
    }

    private IEnumerator ActivateGrappleAfterHookArrives(Vector3 endpoint, float travelTime)
    {
        yield return new WaitForSeconds(travelTime);
        grappleFlightRoutine = null;
        if (!IsServer || !IsSpawned || !grappleFlyingServer) yield break;
        grappleFlyingServer = false;
        grappleFlying.Value = false;
        grapplePoint.Value = endpoint;
        grappleActive.Value = true;
    }

    private bool FindGrappleSurface(Vector3 origin, Vector3 direction, float maxDistance, out RaycastHit result)
    {
        RaycastHit[] hits = Physics.RaycastAll(origin, direction, maxDistance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
        foreach (RaycastHit hit in hits)
        {
            if (hit.collider == null || hit.collider.transform == transform || hit.collider.transform.IsChildOf(transform)) continue;
            if (hit.collider.GetComponentInParent<PlayerCombat>() != null) continue;
            result = hit;
            return true;
        }
        result = default;
        return false;
    }

    [ServerRpc(RequireOwnership = true)]
    private void ReleaseGrappleServerRpc(ServerRpcParams rpc = default)
    {
        if (rpc.Receive.SenderClientId != OwnerClientId) return;
        if (grappleFlyingServer)
        {
            grappleFlyingServer = false;
            grappleFlying.Value = false;
            if (grappleFlightRoutine != null) StopCoroutine(grappleFlightRoutine);
            grappleFlightRoutine = null;
            GrappleCancelClientRpc();
            return;
        }
        if (!grappleActive.Value) return;
        grappleActive.Value = false;
        grappleRechargeAt.Value = NetworkManager.Singleton.ServerTime.Time + 3d;
    }

    [ServerRpc(RequireOwnership = true)]
    private void StimServerRpc(ServerRpcParams rpc = default)
    {
        if (rpc.Receive.SenderClientId != OwnerClientId || IsStunned || stimActive.Value || !HasSelectedPower("Stim") ||
            MatchDirector.Instance == null || MatchDirector.Instance.Phase != MatchPhase.Combat) return;
        float now = ServerNow;
        if (now < stimReadyAt.Value || GetHealth() <= 0) return;
        stimActive.Value = true;
        stimExpiry.Value = now + StimDuration;
    }

    [ServerRpc(RequireOwnership = true)]
    private void RocketServerRpc(Vector3 requestedAim, ServerRpcParams rpc = default)
    {
        if (rpc.Receive.SenderClientId != OwnerClientId || IsStunned || !rocketAvailable.Value || !HasSelectedPower("Rocket") || GetHealth() <= 0 ||
            MatchDirector.Instance == null || MatchDirector.Instance.Phase != MatchPhase.Combat) return;
        Vector3 aim = requestedAim.sqrMagnitude > 0.001f ? requestedAim.normalized : transform.forward;
        Vector3 origin = playerCamera != null ? playerCamera.transform.position + aim * 0.55f : transform.position + Vector3.up * 1.2f + aim * 0.55f;
        const float maxRocketRange = 60f;
        const float rocketTravelSpeed = 38f;
        Vector3 impactPoint = origin + aim * maxRocketRange;
        float impactDistance = maxRocketRange;
        foreach (RaycastHit hit in Physics.RaycastAll(origin, aim, maxRocketRange, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider == null || hit.collider.transform == transform || hit.collider.transform.IsChildOf(transform)) continue;
            if (hit.distance < impactDistance)
            {
                impactDistance = hit.distance;
                impactPoint = hit.point;
            }
        }

        float flightTime = Mathf.Max(0.05f, impactDistance / rocketTravelSpeed);
        PlayerTeamVisual attacker = GetComponent<PlayerTeamVisual>();
        int team = attacker != null ? attacker.TeamId : 0;
        rocketAvailable.Value = false;
        RocketProjectileClientRpc(origin, impactPoint, flightTime);
        RocketJumpClientRpc(aim);
        StartCoroutine(DetonateRocketAfterFlight(impactPoint, flightTime, team));
    }

    private IEnumerator DetonateRocketAfterFlight(Vector3 impactPoint, float flightTime, int attackingTeam)
    {
        yield return new WaitForSeconds(flightTime);
        if (!IsServer || !IsSpawned) yield break;

        Collider[] hits = Physics.OverlapSphere(impactPoint, RocketRadius);
        System.Collections.Generic.HashSet<PlayerCombat> damaged = new();
        bool killedEnemy = false;
        foreach (Collider hit in hits)
        {
            PlayerCombat target = hit.GetComponentInParent<PlayerCombat>();
            if (target == null || target == GetComponent<PlayerCombat>() || !damaged.Add(target)) continue;
            PlayerTeamVisual victim = target.GetComponent<PlayerTeamVisual>();
            if (attackingTeam != 0 && victim != null && victim.TeamId == attackingTeam) continue;
            if (target.Health <= 0) continue;
            target.ApplyDamageServer(rocketDamage, attackingTeam, OwnerClientId);
            if (target.Health <= 0) killedEnemy = true;
        }

        rocketAvailable.Value = killedEnemy;
        if (killedEnemy && buyMenu != null) buyMenu.AwardKill();
        RocketImpactClientRpc(impactPoint);
    }

    [ClientRpc]
    private void RocketJumpClientRpc(Vector3 aim)
    {
        if (!IsOwner) return;
        CapsuleCollider capsule = GetComponent<CapsuleCollider>();
        Vector3 origin = capsule != null
            ? transform.position + capsule.center
            : transform.position;
        float groundDistance = capsule != null ? capsule.height * 0.5f + 0.12f : 1.12f;
        bool grounded = false;
        foreach (RaycastHit hit in Physics.RaycastAll(origin, Vector3.down, groundDistance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider != null && hit.collider.transform != transform && !hit.collider.transform.IsChildOf(transform))
            {
                grounded = true;
                break;
            }
        }
        if (grounded) return;

        Rigidbody body = GetComponent<Rigidbody>();
        if (body != null) body.AddForce(-aim.normalized * (rules != null ? rules.rocketJumpImpulse : rocketImpulse), ForceMode.VelocityChange);
    }

    [ClientRpc]
    private void RocketProjectileClientRpc(Vector3 start, Vector3 end, float flightTime)
    {
        if (rocketVisual != null) Destroy(rocketVisual);
        rocketVisual = CreateCylinder("Rocket Projectile", new Color(1f, 0.38f, 0.08f, 1f));
        rocketStart = start;
        rocketEnd = end;
        rocketLaunchedAt = Time.time;
        rocketTravelTime = Mathf.Max(0.05f, flightTime);
    }

    [ClientRpc]
    private void RocketImpactClientRpc(Vector3 point)
    {
        if (rocketVisual != null) Destroy(rocketVisual);
        rocketVisual = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        rocketVisual.name = "Rocket Impact";
        Collider collider = rocketVisual.GetComponent<Collider>();
        if (collider != null) Destroy(collider);
        rocketVisual.transform.position = point;
        rocketVisual.transform.localScale = Vector3.one * RocketRadius * 0.25f;
        Renderer renderer = rocketVisual.GetComponent<Renderer>();
        renderer.material.color = new Color(1f, 0.24f, 0.04f, 0.72f);
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        StartCoroutine(DestroyRocketImpactAfter(0.18f));
    }

    private IEnumerator DestroyRocketImpactAfter(float delay)
    {
        yield return new WaitForSeconds(delay);
        if (rocketVisual != null && rocketVisual.name == "Rocket Impact")
        {
            Destroy(rocketVisual);
            rocketVisual = null;
        }
    }

    private void UpdateRocketVisual()
    {
        if (rocketVisual == null || rocketVisual.name != "Rocket Projectile") return;
        float t = Mathf.Clamp01((Time.time - rocketLaunchedAt) / rocketTravelTime);
        Vector3 center = Vector3.Lerp(rocketStart, rocketEnd, t);
        Vector3 direction = (rocketEnd - rocketStart).normalized;
        SetCylinderSegment(rocketVisual.transform, center - direction * 0.24f, center + direction * 0.24f, 0.065f);
    }

    [ClientRpc]
    private void GrappleVisualClientRpc(Vector3 start, Vector3 end, bool didHit)
    {
        DestroyGrappleVisuals();
        hookVisual = CreateCylinder("Grapple Hook", new Color(0.25f, 0.85f, 1f, 1f));
        tetherVisual = CreateCylinder("Grapple Tether", new Color(0.25f, 0.85f, 1f, 0.8f));
        tetherVisual.SetActive(false);
        hookStart = start;
        hookEnd = end;
        hookLaunchedAt = Time.time;
        hookTravelTime = Mathf.Max(0.06f, Vector3.Distance(start, end) / 45f);
        hookDidHit = didHit;
    }

    [ClientRpc]
    private void GrappleCancelClientRpc()
    {
        DestroyGrappleVisuals();
        hookDidHit = false;
    }

    private void UpdateGrappleVisuals()
    {
        if (hookVisual == null) return;
        float t = Mathf.Clamp01((Time.time - hookLaunchedAt) / hookTravelTime);
        Vector3 point = Vector3.Lerp(hookStart, hookEnd, t);
        SetCylinderSegment(hookVisual.transform, point - (hookEnd - hookStart).normalized * 0.16f, point + (hookEnd - hookStart).normalized * 0.16f, 0.045f);
        if (!hookDidHit && Vector3.Distance(hookStart, point) >= Vector3.Distance(hookStart, hookEnd) - 0.01f)
        {
            DestroyGrappleVisuals();
            hookDidHit = false;
            return;
        }

        if (!hookDidHit) return;
        if (!grappleFlying.Value && !grappleActive.Value)
        {
            DestroyGrappleVisuals();
            hookDidHit = false;
            return;
        }
        if (!grappleActive.Value) return;

        tetherVisual.SetActive(true);
        CapsuleCollider capsule = GetComponent<CapsuleCollider>();
        Vector3 playerAnchor = capsule != null ? transform.TransformPoint(capsule.center) : transform.position + Vector3.up * 0.9f;
        SetCylinderSegment(tetherVisual.transform, playerAnchor, hookEnd, 0.018f);
    }

    private void OnGrappleActiveChanged(bool wasActive, bool isActive)
    {
        displayChargeAtLastSync = grappleCharge.Value;
        displayChargeSyncTime = Time.unscaledTime;
        if (!isActive && !hookDidHit) DestroyGrappleVisuals();
    }

    private void OnGrappleChargeChanged(float previous, float current)
    {
        displayChargeAtLastSync = current;
        displayChargeSyncTime = Time.unscaledTime;
    }

    private static GameObject CreateCylinder(string objectName, Color color)
    {
        GameObject cylinder = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        cylinder.name = objectName;
        Collider collider = cylinder.GetComponent<Collider>();
        if (collider != null) Destroy(collider);
        Renderer renderer = cylinder.GetComponent<Renderer>();
        renderer.material.color = color;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        return cylinder;
    }

    private static void SetCylinderSegment(Transform cylinder, Vector3 a, Vector3 b, float radius)
    {
        Vector3 delta = b - a;
        float length = delta.magnitude;
        cylinder.position = (a + b) * 0.5f;
        if (length > 0.0001f) cylinder.rotation = Quaternion.FromToRotation(Vector3.up, delta / length);
        cylinder.localScale = new Vector3(radius, Mathf.Max(0.001f, length * 0.5f), radius);
    }

    private void DestroyGrappleVisuals()
    {
        if (hookVisual != null) Destroy(hookVisual);
        if (tetherVisual != null) Destroy(tetherVisual);
        hookVisual = null;
        tetherVisual = null;
    }

    private void ReplicateGrappleCharge()
    {
        grappleCharge.Value = serverGrappleCharge;
    }

    private bool HasSelectedPower(string power)
    {
        if (buyMenu == null) buyMenu = GetComponent<LocalBuyMenu>();
        return buyMenu != null && buyMenu.MainPower == power;
    }

    private int GetHealth()
    {
        PlayerCombat combat = GetComponent<PlayerCombat>();
        return combat != null ? combat.Health : 100;
    }

    private void CreateAbilityHud()
    {
        if (abilityCanvas != null) return;
        GameObject root = new("Ability HUD", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
        abilityCanvas = root.GetComponent<Canvas>();
        abilityCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
        abilityCanvas.sortingOrder = 102;
        CanvasScaler scaler = root.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        GameObject vignetteObject = new("Stim Vignette", typeof(RectTransform), typeof(Image));
        vignetteObject.transform.SetParent(root.transform, false);
        RectTransform vignetteRect = vignetteObject.GetComponent<RectTransform>();
        vignetteRect.anchorMin = Vector2.zero;
        vignetteRect.anchorMax = Vector2.one;
        vignetteRect.offsetMin = Vector2.zero;
        vignetteRect.offsetMax = Vector2.zero;
        stimVignette = vignetteObject.GetComponent<Image>();
        stimVignette.sprite = CreateStimVignetteSprite();
        stimVignette.color = Color.white;
        stimVignette.raycastTarget = false;
        stimVignette.enabled = false;

        GameObject bar = new("Ability Cooldown Bar", typeof(RectTransform), typeof(Image));
        bar.transform.SetParent(root.transform, false);
        cooldownBar = bar;
        RectTransform barRect = bar.GetComponent<RectTransform>();
        barRect.anchorMin = barRect.anchorMax = new Vector2(0.5f, 0.5f);
        barRect.anchoredPosition = new Vector2(0f, -43f);
        barRect.sizeDelta = new Vector2(180f, 15f);
        bar.GetComponent<Image>().color = Color.white;
        Outline outline = bar.AddComponent<Outline>();
        outline.effectColor = Color.black;
        outline.effectDistance = Vector2.one;

        GameObject fill = new("Ability Fill", typeof(RectTransform), typeof(Image));
        fill.transform.SetParent(bar.transform, false);
        RectTransform fillRect = fill.GetComponent<RectTransform>();
        fillRect.anchorMin = Vector2.zero;
        fillRect.anchorMax = Vector2.one;
        fillRect.offsetMin = Vector2.zero;
        fillRect.offsetMax = Vector2.zero;
        cooldownFill = fill.GetComponent<Image>();
        cooldownFill.color = new Color(0.12f, 0.88f, 0.28f, 1f);
        cooldownFill.type = Image.Type.Simple;

        GameObject textObject = new("Ability Status", typeof(RectTransform), typeof(Text));
        textObject.transform.SetParent(root.transform, false);
        RectTransform textRect = textObject.GetComponent<RectTransform>();
        textRect.anchorMin = textRect.anchorMax = new Vector2(0.5f, 0.5f);
        textRect.anchoredPosition = new Vector2(0f, -64f);
        textRect.sizeDelta = new Vector2(240f, 25f);
        abilityLabel = textObject.GetComponent<Text>();
        abilityLabel.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        abilityLabel.fontSize = 16;
        abilityLabel.alignment = TextAnchor.MiddleCenter;
        abilityLabel.color = Color.white;
        abilityLabel.raycastTarget = false;
    }

    private Sprite CreateStimVignetteSprite()
    {
        const int size = 128;
        stimVignetteTexture = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = "Stim Vignette Texture",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            hideFlags = HideFlags.DontSave
        };
        Color32[] pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float px = (x + 0.5f) / size * 2f - 1f;
                float py = (y + 0.5f) / size * 2f - 1f;
                float distance = Mathf.Sqrt(px * px + py * py) / 1.4142f;
                float edge = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.48f, 0.98f, distance));
                byte alpha = (byte)Mathf.RoundToInt(edge * 190f);
                pixels[y * size + x] = new Color32(30, 255, 75, alpha);
            }
        }
        stimVignetteTexture.SetPixels32(pixels);
        stimVignetteTexture.Apply(false, true);
        stimVignetteSprite = Sprite.Create(stimVignetteTexture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
        stimVignetteSprite.name = "Stim Vignette";
        stimVignetteSprite.hideFlags = HideFlags.DontSave;
        return stimVignetteSprite;
    }

    private void UpdateStimVignette()
    {
        if (stimVignette == null) return;
        bool active = stimActive.Value;
        stimVignette.enabled = active;
        if (!active) return;
        float pulse = 0.52f + 0.28f * (0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 6f));
        stimVignette.color = new Color(1f, 1f, 1f, pulse);
    }

    private void RefreshAbilityHud()
    {
        if (abilityCanvas == null || cooldownBar == null || cooldownFill == null || abilityLabel == null) return;
        string power = buyMenu != null ? buyMenu.MainPower : null;
        bool show = power == "Grapple" || power == "Stim" || power == "Rocket";
        abilityCanvas.enabled = show;
        if (!show) return;

        if (power == "Grapple")
        {
            cooldownBar.SetActive(true);
            abilityLabel.enabled = false;
            float charge = grappleCharge.Value;
            if (grappleActive.Value)
                charge = Mathf.Max(0f, displayChargeAtLastSync - (Time.unscaledTime - displayChargeSyncTime) / Mathf.Max(0.1f, grappleDrainSeconds));
            charge = Mathf.Clamp01(charge);
            RectTransform fillRect = cooldownFill.rectTransform;
            fillRect.anchorMax = new Vector2(charge, 1f);
            fillRect.offsetMax = Vector2.zero;
            cooldownFill.color = charge <= 0.25f ? Color.red : charge <= 0.5f ? new Color(1f, 0.55f, 0.05f, 1f) : new Color(0.12f, 0.88f, 0.28f, 1f);
        }
        else if (power == "Stim")
        {
            cooldownBar.SetActive(false);
            abilityLabel.enabled = true;
            float remaining = StimCooldownRemaining;
            abilityLabel.text = stimActive.Value ? "STIM ACTIVE" : remaining <= 0f ? "STIM READY" : $"STIM ON COOLDOWN: {Mathf.CeilToInt(remaining)}s";
        }
        else
        {
            cooldownBar.SetActive(false);
            abilityLabel.enabled = true;
            abilityLabel.text = rocketAvailable.Value ? "ROCKET  1 / 1" : "ROCKET  0 / 1";
        }
    }
}
