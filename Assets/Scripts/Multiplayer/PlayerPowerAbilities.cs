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

    private readonly NetworkVariable<bool> stimActive = new(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<float> stimExpiry = new(0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<float> stimReadyAt = new(0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> rocketAvailable = new(true, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> grappleActive = new(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<Vector3> grapplePoint = new(Vector3.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<float> grappleCharge = new(1f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<double> grappleRechargeAt = new(0d, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private int observedRound = -1;
    private float serverGrappleCharge = 1f;
    private float nextChargeReplication;
    private Camera playerCamera;
    private LocalBuyMenu buyMenu;
    private bool previousGrappleHeld;
    private bool grappleRequestPending;

    private Canvas abilityCanvas;
    private Image cooldownFill;
    private Text abilityLabel;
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
    private float StimDuration => rules != null ? rules.stimDurationSeconds : 3f;
    private float StimCooldown => rules != null ? rules.stimCooldownSeconds : 20f;
    private float GrappleMaxRange => rules != null ? rules.grappleMaxRange : 25f;
    private float GrappleRechargeRate => rules != null ? rules.grappleRechargePerSecond : 0.75f;
    public bool IsStimActive => stimActive.Value;
    public float StimSpeedMultiplier => rules != null ? rules.stimSpeedMultiplier : 1.2f;
    public bool RocketAvailable => rocketAvailable.Value;
    public float StimCooldownRemaining => Mathf.Max(0f, stimReadyAt.Value - ServerNow);
    public bool IsGrappling => grappleActive.Value;
    public float GrappleCharge => grappleCharge.Value;
    private float ServerNow => NetworkManager.Singleton != null ? (float)NetworkManager.Singleton.ServerTime.Time : Time.time;

    private void Awake()
    {
        playerCamera = GetComponentInChildren<Camera>(true);
        buyMenu = GetComponent<LocalBuyMenu>();
    }

    public override void OnNetworkSpawn()
    {
        if (buyMenu == null) buyMenu = GetComponent<LocalBuyMenu>();
        grappleActive.OnValueChanged += OnGrappleActiveChanged;
        if (IsServer)
        {
            rocketAvailable.Value = true;
            serverGrappleCharge = 1f;
            grappleCharge.Value = 1f;
            observedRound = MatchDirector.Instance != null ? MatchDirector.Instance.Round : 1;
        }
        if (IsOwner) CreateAbilityHud();
    }

    public override void OnNetworkDespawn()
    {
        grappleActive.OnValueChanged -= OnGrappleActiveChanged;
        DestroyGrappleVisuals();
        if (rocketVisual != null) Destroy(rocketVisual);
        rocketVisual = null;
        if (abilityCanvas != null) Destroy(abilityCanvas.gameObject);
    }

    private void Update()
    {
        UpdateOwnerPowerInput();
        UpdateGrappleVisuals();
        UpdateRocketVisual();
        if (IsOwner) RefreshAbilityHud();
        if (!IsServer) return;

        if (MatchDirector.Instance != null && observedRound != MatchDirector.Instance.Round)
        {
            observedRound = MatchDirector.Instance.Round;
            rocketAvailable.Value = true;
            stimActive.Value = false;
            serverGrappleCharge = 1f;
            grappleCharge.Value = 1f;
            grappleActive.Value = false;
            grappleRechargeAt.Value = 0d;
        }

        float dt = Time.deltaTime;
        float now = ServerNow;
        if (stimActive.Value && now >= stimExpiry.Value) stimActive.Value = false;

        if (grappleActive.Value)
        {
            serverGrappleCharge = Mathf.Max(0f, serverGrappleCharge - dt / Mathf.Max(0.1f, grappleDrainSeconds));
            if (serverGrappleCharge <= 0f)
            {
                grappleActive.Value = false;
                grappleRechargeAt.Value = NetworkManager.Singleton.ServerTime.Time + 3d;
                nextChargeReplication = 0f;
            }
            ReplicateGrappleCharge(false);
        }
        else if (serverGrappleCharge < 1f && NetworkManager.Singleton.ServerTime.Time >= grappleRechargeAt.Value)
        {
            serverGrappleCharge = Mathf.Min(1f, serverGrappleCharge + GrappleRechargeRate * dt);
            ReplicateGrappleCharge(false);
        }
    }

    private void UpdateOwnerPowerInput()
    {
        if (!IsOwner || !IsSpawned) return;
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
        if (!IsOwner || !grappleActive.Value) return;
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
        if (rpc.Receive.SenderClientId != OwnerClientId || !HasSelectedPower("Grapple") || GetHealth() <= 0 ||
            MatchDirector.Instance == null || MatchDirector.Instance.Phase != MatchPhase.Combat ||
            grappleActive.Value || serverGrappleCharge <= 0.001f) return;

        Vector3 origin = transform.position + Vector3.up * 1.2f;
        if (Vector3.Distance(origin, requestedOrigin) > 2.5f) origin = transform.position + Vector3.up * 1.2f;
        direction = direction.sqrMagnitude > 0.001f ? direction.normalized : transform.forward;
        float maxRange = GrappleMaxRange;
        RaycastHit hit;
        bool didHit = FindGrappleSurface(origin, direction, maxRange, out hit);
        Vector3 endpoint = didHit ? hit.point : origin + direction * maxRange;

        grapplePoint.Value = endpoint;
        grappleActive.Value = didHit;
        if (didHit) GrappleVisualClientRpc(origin, endpoint, true);
        else GrappleVisualClientRpc(origin, endpoint, false);
        grappleRequestPending = false;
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
        if (!grappleActive.Value) return;
        grappleActive.Value = false;
        grappleRechargeAt.Value = NetworkManager.Singleton.ServerTime.Time + 3d;
    }

    [ServerRpc(RequireOwnership = true)]
    private void StimServerRpc(ServerRpcParams rpc = default)
    {
        if (rpc.Receive.SenderClientId != OwnerClientId || stimActive.Value || !HasSelectedPower("Stim") ||
            MatchDirector.Instance == null || MatchDirector.Instance.Phase != MatchPhase.Combat) return;
        float now = ServerNow;
        if (now < stimReadyAt.Value || GetHealth() <= 0) return;
        stimActive.Value = true;
        stimExpiry.Value = now + StimDuration;
        stimReadyAt.Value = now + StimCooldown;
    }

    [ServerRpc(RequireOwnership = true)]
    private void RocketServerRpc(Vector3 requestedAim, ServerRpcParams rpc = default)
    {
        if (rpc.Receive.SenderClientId != OwnerClientId || !rocketAvailable.Value || !HasSelectedPower("Rocket") || GetHealth() <= 0 ||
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
            target.ApplyDamageServer(rocketDamage, attackingTeam);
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
        hookStart = start;
        hookEnd = end;
        hookLaunchedAt = Time.time;
        hookTravelTime = Mathf.Max(0.06f, Vector3.Distance(start, end) / 45f);
        hookDidHit = didHit;
    }

    private void UpdateGrappleVisuals()
    {
        if (hookVisual == null) return;
        float t = Mathf.Clamp01((Time.time - hookLaunchedAt) / hookTravelTime);
        Vector3 point = Vector3.Lerp(hookStart, hookEnd, t);
        SetCylinderSegment(hookVisual.transform, point - (hookEnd - hookStart).normalized * 0.16f, point + (hookEnd - hookStart).normalized * 0.16f, 0.045f);
        if (!hookDidHit && t >= 1f)
        {
            DestroyGrappleVisuals();
            return;
        }

        if (!hookDidHit || !grappleActive.Value)
        {
            if (t >= 1f && !grappleActive.Value) DestroyGrappleVisuals();
            return;
        }

        Vector3 playerAnchor = transform.position + Vector3.up * 1.2f;
        SetCylinderSegment(tetherVisual.transform, playerAnchor, hookEnd, 0.018f);
    }

    private void OnGrappleActiveChanged(bool wasActive, bool isActive)
    {
        if (!isActive && !hookDidHit) DestroyGrappleVisuals();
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

    private void ReplicateGrappleCharge(bool force)
    {
        if (!force && Time.time < nextChargeReplication && serverGrappleCharge > 0f && serverGrappleCharge < 1f) return;
        grappleCharge.Value = serverGrappleCharge;
        nextChargeReplication = Time.time + 0.08f;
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

        GameObject bar = new("Ability Cooldown Bar", typeof(RectTransform), typeof(Image));
        bar.transform.SetParent(root.transform, false);
        RectTransform barRect = bar.GetComponent<RectTransform>();
        barRect.anchorMin = barRect.anchorMax = new Vector2(0.5f, 0.5f);
        barRect.anchoredPosition = new Vector2(0f, -43f);
        barRect.sizeDelta = new Vector2(180f, 15f);
        bar.GetComponent<Image>().color = new Color(0.04f, 0.06f, 0.08f, 0.8f);

        GameObject fill = new("Ability Fill", typeof(RectTransform), typeof(Image));
        fill.transform.SetParent(bar.transform, false);
        RectTransform fillRect = fill.GetComponent<RectTransform>();
        fillRect.anchorMin = Vector2.zero;
        fillRect.anchorMax = Vector2.one;
        fillRect.offsetMin = Vector2.zero;
        fillRect.offsetMax = Vector2.zero;
        cooldownFill = fill.GetComponent<Image>();
        cooldownFill.color = new Color(0.2f, 0.85f, 0.95f, 0.95f);
        cooldownFill.type = Image.Type.Filled;
        cooldownFill.fillMethod = Image.FillMethod.Horizontal;
        cooldownFill.fillOrigin = (int)Image.OriginHorizontal.Left;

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

    private void RefreshAbilityHud()
    {
        if (abilityCanvas == null || cooldownFill == null || abilityLabel == null) return;
        string power = buyMenu != null ? buyMenu.MainPower : null;
        bool show = power == "Grapple" || power == "Stim" || power == "Rocket";
        abilityCanvas.enabled = show;
        if (!show) return;

        if (power == "Grapple")
        {
            cooldownFill.gameObject.SetActive(true);
            cooldownFill.fillAmount = Mathf.Clamp01(grappleCharge.Value);
            abilityLabel.text = grappleActive.Value ? "GRAPPLE" : grappleCharge.Value >= 0.999f ? "GRAPPLE READY" : "GRAPPLE RECHARGING";
        }
        else if (power == "Stim")
        {
            cooldownFill.gameObject.SetActive(true);
            float remaining = StimCooldownRemaining;
            cooldownFill.fillAmount = remaining <= 0f ? 1f : Mathf.Clamp01(1f - remaining / Mathf.Max(0.1f, StimCooldown));
            abilityLabel.text = stimActive.Value ? $"STIM ACTIVE · {remaining:0.0}s" : remaining <= 0f ? "STIM READY" : $"STIM {remaining:0.0}s";
        }
        else
        {
            cooldownFill.gameObject.SetActive(false);
            abilityLabel.text = rocketAvailable.Value ? "ROCKET  1 / 1" : "ROCKET  0 / 1";
        }
    }
}
