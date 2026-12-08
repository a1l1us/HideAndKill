using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

/// <summary>Server-checked melee swings and parries for a networked player.</summary>
public sealed class PlayerMeleeCombat : NetworkBehaviour
{
    [Header("Melee swing")]
    [SerializeField, Min(0.1f)] private float meleeWidth = 1.25f;
    [SerializeField, Min(0.1f)] private float meleeLength = 2.1f;
    [SerializeField, Min(0.1f)] private float meleeHeight = 1.7f;
    [SerializeField, Min(0.05f)] private float meleeSweepSeconds = 0.24f;
    [SerializeField, Range(10f, 170f)] private float meleeSweepAngle = 85f;
    [SerializeField, Min(0.05f)] private float wiperWidth = 0.16f;
    [SerializeField, Min(0.02f)] private float wiperThickness = 0.08f;
    [SerializeField, Min(0f)] private float meleeCooldownSeconds = 0.75f;
    [SerializeField, Range(0.1f, 1f)] private float meleeSlowMultiplier = 0.4f;
    [SerializeField, Min(0f)] private float meleeSlowDeceleration = 28f;

    [Header("Parry and stun")]
    [SerializeField, Min(0.1f)] private float parryRadius = 1.1f;
    [SerializeField, Min(0.1f)] private float parryHeight = 2f;
    [SerializeField, Min(0.05f)] private float parryDurationSeconds = 0.3f;
    [SerializeField, Min(0.1f)] private float stunDurationSeconds = 1f;

    private readonly NetworkVariable<bool> meleeActive = new(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<double> meleeStartedAt = new(0d, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<Vector3> meleeForward = new(Vector3.forward, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<double> parryExpiresAt = new(0d, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<double> stunExpiresAt = new(0d, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private double nextMeleeAt;
    private float predictedParryEndsAt;
    private GameObject meleeVisual;
    private Material meleeMaterial;
    private GameObject parryVisual;
    private Material parryMaterial;
    private GameObject stunHud;
    private Texture2D vignetteTexture;
    private Sprite vignetteSprite;

    private double ServerNow => NetworkManager != null ? NetworkManager.ServerTime.Time : Time.timeAsDouble;
    public bool IsParrying => parryExpiresAt.Value > ServerNow || (IsOwner && predictedParryEndsAt > Time.unscaledTime);
    public bool IsStunned => stunExpiresAt.Value > ServerNow;
    public bool IsMovementLocked => IsStunned;
    public bool IsMeleeSlowing => meleeActive.Value;
    public float MeleeSlowMultiplier => meleeSlowMultiplier;

    public void RequestMelee(Vector3 forward)
    {
        if (!IsSpawned || !IsOwner || IsStunned || IsParrying) return;
        if (forward.sqrMagnitude < 0.001f) forward = transform.forward;
        MeleeServerRpc(forward.normalized);
    }

    public void RequestParry()
    {
        if (!IsSpawned || !IsOwner) return;
        MatchDirector director = MatchDirector.Instance;
        if (director == null || director.Phase != MatchPhase.Combat || IsStunned || IsParrying) return;
        predictedParryEndsAt = Time.unscaledTime + parryDurationSeconds;
        ParryServerRpc();
    }

    public override void OnNetworkSpawn()
    {
        meleeActive.OnValueChanged += OnMeleeStateChanged;
        if (IsServer) nextMeleeAt = 0d;
    }

    public override void OnNetworkDespawn()
    {
        meleeActive.OnValueChanged -= OnMeleeStateChanged;
        DestroyVisuals();
        DestroyStunHud();
    }

    private void Update()
    {
        if (IsServer) ServerUpdateMelee();
        if (IsClient)
        {
            UpdateMeleeVisual();
            UpdateParryVisual();
            if (IsOwner) UpdateStunHud();
        }
    }

    private void ServerUpdateMelee()
    {
        if (!meleeActive.Value) return;
        double now = ServerNow;
        if (now >= meleeStartedAt.Value + meleeSweepSeconds)
        {
            meleeActive.Value = false;
        }
    }

    private void CheckMeleeHitOnceServer(Vector3 forward)
    {
        forward = FlattenDirection(forward, transform.forward);
        Vector3 center = transform.position + Vector3.up * (meleeHeight * 0.5f) + forward * (meleeLength * 0.55f);
        Vector3 halfExtents = new Vector3(meleeWidth * 0.5f, meleeHeight * 0.5f, meleeLength * 0.5f);
        Collider[] overlaps = Physics.OverlapBox(center, halfExtents, Quaternion.LookRotation(forward, Vector3.up), Physics.AllLayers, QueryTriggerInteraction.Ignore);
        HashSet<PlayerCombat> checkedPlayers = new();
        PlayerTeamVisual attackerTeam = GetComponent<PlayerTeamVisual>();
        int teamId = attackerTeam != null ? attackerTeam.TeamId : 0;
        foreach (Collider overlap in overlaps)
        {
            PlayerCombat target = overlap.GetComponentInParent<PlayerCombat>();
            if (target == null || target == GetComponent<PlayerCombat>() || target.Health <= 0 || !checkedPlayers.Add(target)) continue;
            PlayerTeamVisual targetTeam = target.GetComponent<PlayerTeamVisual>();
            if (targetTeam == null || targetTeam.TeamId == teamId) continue;

            PlayerMeleeCombat targetMelee = target.GetComponent<PlayerMeleeCombat>();
            if (targetMelee != null && targetMelee.IsParrying)
            {
                StunServer(stunDurationSeconds);
                meleeActive.Value = false;
                break;
            }

            target.ApplyDamageServer(int.MaxValue, teamId, OwnerClientId);
        }
    }

    [ServerRpc(RequireOwnership = true)]
    private void MeleeServerRpc(Vector3 requestedForward)
    {
        MatchDirector director = MatchDirector.Instance;
        PlayerCombat combat = GetComponent<PlayerCombat>();
        if (!IsServer || director == null || director.Phase != MatchPhase.Combat || combat == null || combat.Health <= 0 ||
            IsStunned || parryExpiresAt.Value > ServerNow || meleeActive.Value || ServerNow < nextMeleeAt) return;

        meleeForward.Value = FlattenDirection(requestedForward, transform.forward);
        meleeStartedAt.Value = ServerNow;
        meleeActive.Value = true;
        nextMeleeAt = ServerNow + meleeCooldownSeconds;
        CheckMeleeHitOnceServer(meleeForward.Value);
    }

    [ServerRpc(RequireOwnership = true)]
    private void ParryServerRpc()
    {
        MatchDirector director = MatchDirector.Instance;
        PlayerCombat combat = GetComponent<PlayerCombat>();
        if (!IsServer || director == null || director.Phase != MatchPhase.Combat || combat == null || combat.Health <= 0 || IsStunned || parryExpiresAt.Value > ServerNow) return;
        parryExpiresAt.Value = ServerNow + parryDurationSeconds;
    }

    private void StunServer(float seconds)
    {
        if (!IsServer) return;
        stunExpiresAt.Value = ServerNow + seconds;
        meleeActive.Value = false;
        parryExpiresAt.Value = 0d;
        predictedParryEndsAt = 0f;
    }

    /// <summary>Applies a strong horizontal slowdown during the short swing window.</summary>
    public void ApplyMeleeSlow(ref Vector3 velocity, float deltaTime)
    {
        if (!IsMeleeSlowing) return;
        Vector3 horizontal = new Vector3(velocity.x, 0f, velocity.z);
        horizontal = Vector3.MoveTowards(horizontal, horizontal * meleeSlowMultiplier, meleeSlowDeceleration * deltaTime);
        velocity.x = horizontal.x;
        velocity.z = horizontal.z;
    }

    private void UpdateMeleeVisual()
    {
        if (!meleeActive.Value)
        {
            if (meleeVisual != null) Destroy(meleeVisual);
            meleeVisual = null;
            DestroyRuntimeMaterial(ref meleeMaterial);
            return;
        }
        if (meleeVisual == null)
        {
            meleeVisual = GameObject.CreatePrimitive(PrimitiveType.Cube);
            meleeVisual.name = "Melee Swing Rectangle";
            Collider collider = meleeVisual.GetComponent<Collider>();
            if (collider != null) Destroy(collider);
            Renderer renderer = meleeVisual.GetComponent<Renderer>();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            meleeMaterial = CreateTintedMaterial(new Color(1f, 0.32f, 0.08f, 0.42f));
            renderer.material = meleeMaterial;
        }
        float progress = Mathf.Clamp01((float)((ServerNow - meleeStartedAt.Value) / meleeSweepSeconds));
        Vector3 forward = FlattenDirection(meleeForward.Value, transform.forward);
        float sweepYaw = Mathf.Lerp(-meleeSweepAngle, meleeSweepAngle, progress);
        Vector3 bladeDirection = Quaternion.AngleAxis(sweepYaw, Vector3.up) * forward;
        Vector3 pivot = transform.position + Vector3.up * 0.2f;
        meleeVisual.transform.SetPositionAndRotation(
            pivot + bladeDirection * (meleeLength * 0.5f),
            Quaternion.LookRotation(bladeDirection, Vector3.up));
        meleeVisual.transform.localScale = new Vector3(wiperWidth, wiperThickness, meleeLength);
    }

    private void UpdateParryVisual()
    {
        if (!IsParrying)
        {
            if (parryVisual != null) Destroy(parryVisual);
            parryVisual = null;
            DestroyRuntimeMaterial(ref parryMaterial);
            return;
        }
        if (parryVisual == null)
        {
            parryVisual = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            parryVisual.name = "Parry Shield";
            Collider collider = parryVisual.GetComponent<Collider>();
            if (collider != null) Destroy(collider);
            Renderer renderer = parryVisual.GetComponent<Renderer>();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            parryMaterial = CreateTintedMaterial(new Color(0.12f, 0.55f, 1f, 0.28f));
            renderer.material = parryMaterial;
        }
        CapsuleCollider capsule = GetComponent<CapsuleCollider>();
        Vector3 center = capsule != null ? transform.TransformPoint(capsule.center) : transform.position + Vector3.up * (parryHeight * 0.5f);
        float height = capsule != null ? capsule.height * Mathf.Abs(transform.lossyScale.y) : parryHeight;
        float bodyRadius = capsule != null ? capsule.radius * Mathf.Max(Mathf.Abs(transform.lossyScale.x), Mathf.Abs(transform.lossyScale.z)) : 0f;
        float radius = Mathf.Max(parryRadius, bodyRadius + 0.2f);
        parryVisual.transform.SetPositionAndRotation(center, Quaternion.identity);
        parryVisual.transform.localScale = new Vector3(radius * 2f, height * 0.5f, radius * 2f);
    }

    private void UpdateStunHud()
    {
        if (IsStunned)
        {
            if (stunHud == null) CreateStunHud();
        }
        else if (stunHud != null)
        {
            DestroyStunHud();
        }
    }

    private void CreateStunHud()
    {
        stunHud = new GameObject("Stun Screen Effect", typeof(Canvas), typeof(CanvasScaler));
        Canvas canvas = stunHud.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 300;
        CanvasScaler scaler = stunHud.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);

        vignetteTexture = new Texture2D(128, 128, TextureFormat.RGBA32, false);
        vignetteTexture.name = "Stun Vignette Texture";
        vignetteTexture.wrapMode = TextureWrapMode.Clamp;
        Color[] pixels = new Color[128 * 128];
        for (int y = 0; y < 128; y++)
        {
            for (int x = 0; x < 128; x++)
            {
                float dx = (x + 0.5f) / 127f * 2f - 1f;
                float dy = (y + 0.5f) / 127f * 2f - 1f;
                float radius = Mathf.Sqrt(dx * dx + dy * dy);
                float alpha = Mathf.SmoothStep(0f, 0.9f, Mathf.InverseLerp(0.48f, 1.05f, radius));
                pixels[y * 128 + x] = new Color(0f, 0f, 0f, alpha);
            }
        }
        vignetteTexture.SetPixels(pixels);
        vignetteTexture.Apply(false, true);
        vignetteSprite = Sprite.Create(vignetteTexture, new Rect(0, 0, 128, 128), new Vector2(0.5f, 0.5f));

        GameObject vignetteObject = new GameObject("Black Vignette", typeof(RectTransform), typeof(Image));
        vignetteObject.transform.SetParent(stunHud.transform, false);
        RectTransform vignetteRect = vignetteObject.GetComponent<RectTransform>();
        vignetteRect.anchorMin = Vector2.zero;
        vignetteRect.anchorMax = Vector2.one;
        vignetteRect.offsetMin = Vector2.zero;
        vignetteRect.offsetMax = Vector2.zero;
        Image vignetteImage = vignetteObject.GetComponent<Image>();
        vignetteImage.sprite = vignetteSprite;
        vignetteImage.color = Color.white;
        vignetteImage.raycastTarget = false;

        GameObject textObject = new GameObject("Stunned Label", typeof(RectTransform), typeof(Text));
        textObject.transform.SetParent(stunHud.transform, false);
        RectTransform textRect = textObject.GetComponent<RectTransform>();
        textRect.anchorMin = textRect.anchorMax = new Vector2(0.5f, 0.5f);
        textRect.anchoredPosition = Vector2.zero;
        textRect.sizeDelta = new Vector2(800f, 160f);
        Text label = textObject.GetComponent<Text>();
        label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        label.fontSize = 72;
        label.fontStyle = FontStyle.Bold;
        label.alignment = TextAnchor.MiddleCenter;
        label.color = Color.white;
        label.text = "STUNNED";
        label.raycastTarget = false;
    }

    private void DestroyStunHud()
    {
        if (stunHud != null) Destroy(stunHud);
        stunHud = null;
        if (vignetteSprite != null) Destroy(vignetteSprite);
        if (vignetteTexture != null) Destroy(vignetteTexture);
        vignetteSprite = null;
        vignetteTexture = null;
    }

    private void OnMeleeStateChanged(bool previous, bool current)
    {
        if (!current && meleeVisual != null) Destroy(meleeVisual);
    }

    private void DestroyVisuals()
    {
        if (meleeVisual != null) Destroy(meleeVisual);
        if (parryVisual != null) Destroy(parryVisual);
        meleeVisual = null;
        parryVisual = null;
        DestroyRuntimeMaterial(ref meleeMaterial);
        DestroyRuntimeMaterial(ref parryMaterial);
    }

    private static Material CreateTintedMaterial(Color color)
    {
        Shader shader = Shader.Find("Sprites/Default");
        if (shader == null) shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null) shader = Shader.Find("Standard");
        if (shader == null) return null;
        Material material = new Material(shader) { color = color };
        if (material.HasProperty("_Mode"))
        {
            material.SetFloat("_Mode", 3f);
            material.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            material.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            material.SetInt("_ZWrite", 0);
            material.EnableKeyword("_ALPHABLEND_ON");
            material.renderQueue = 3000;
        }
        if (material.HasProperty("_Surface")) material.SetFloat("_Surface", 1f);
        return material;
    }

    private static void DestroyRuntimeMaterial(ref Material material)
    {
        if (material != null) Destroy(material);
        material = null;
    }

    private static Vector3 FlattenDirection(Vector3 direction, Vector3 fallback)
    {
        direction.y = 0f;
        if (direction.sqrMagnitude < 0.001f)
        {
            direction = fallback;
            direction.y = 0f;
        }
        return direction.sqrMagnitude > 0.001f ? direction.normalized : Vector3.forward;
    }
}
