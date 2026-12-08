using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

/// <summary>Server-authoritative health, ammunition, aim pitch, and dart spawning for a player.</summary>
public sealed class PlayerCombat : NetworkBehaviour
{
    [Header("Health")]
    [SerializeField, Min(1)] private int maxHealth = 100;

    [Header("Ammunition")]
    [SerializeField, Min(1)] private int magazineSize = 1;
    [SerializeField, Min(0)] private int startingReserveAmmo = 0;
    [SerializeField, Min(0f)] private float fireInterval = 0.25f;

    [Header("Dart spawn")]
    [SerializeField, Min(0f)] private float spawnForwardOffset = 0.72f;
    [SerializeField, Min(0f)] private float spawnHeightOffset = 0.48f;

    private readonly NetworkVariable<int> health = new NetworkVariable<int>(100, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> magazineAmmo = new NetworkVariable<int>(12, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> reserveAmmo = new NetworkVariable<int>(60, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> reloading = new NetworkVariable<bool>(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<float> cameraPitch = new NetworkVariable<float>(0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private readonly NetworkVariable<float> cameraRoll = new NetworkVariable<float>(0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private readonly NetworkVariable<int> playerNumber = new NetworkVariable<int>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> kills = new NetworkVariable<int>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> deaths = new NetworkVariable<int>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private Camera playerCamera;
    private GameObject hudObject;
    private Text healthText;
    private Text ammoText;
    private float nextFireTime;

    public int Health => health.Value;
    public int MaxHealth => maxHealth;
    public int AmmoInMagazine => magazineAmmo.Value;
    public int ReserveAmmo => reserveAmmo.Value;
    public bool IsReloading => reloading.Value;
    public float AimPitch => cameraPitch.Value;
    public int PlayerNumber => playerNumber.Value;
    public int Kills => kills.Value;
    public int Deaths => deaths.Value;

    private void Awake()
    {
        playerCamera = GetComponentInChildren<Camera>(true);
        if (GetComponent<LocalBuyMenu>() == null) gameObject.AddComponent<LocalBuyMenu>();
        if (GetComponent<PlayerThrowableAbilities>() == null) gameObject.AddComponent<PlayerThrowableAbilities>();
        if (GetComponent<PlayerMeleeCombat>() == null) gameObject.AddComponent<PlayerMeleeCombat>();
    }

    public override void OnNetworkSpawn()
    {
        health.OnValueChanged += OnHealthChanged;
        magazineAmmo.OnValueChanged += OnIntegerChanged;
        reserveAmmo.OnValueChanged += OnIntegerChanged;
        reloading.OnValueChanged += OnReloadChanged;
        cameraPitch.OnValueChanged += OnCameraAimChanged;
        cameraRoll.OnValueChanged += OnCameraAimChanged;

        if (IsServer)
        {
            health.Value = maxHealth;
            magazineAmmo.Value = 1;
            reserveAmmo.Value = 0;
            RegisterPlayerNumberServer();
        }

        PlayerTeamVisual teamVisual = GetComponent<PlayerTeamVisual>();
        if (teamVisual != null) teamVisual.SetDeadVisual(health.Value <= 0);

        if (IsOwner)
        {
            CreateHud();
            if (GetComponent<PlayerLocalMatchHud>() == null) gameObject.AddComponent<PlayerLocalMatchHud>();
        }
        ApplyCameraAim();
        RefreshHud();
    }

    public override void OnNetworkDespawn()
    {
        health.OnValueChanged -= OnHealthChanged;
        magazineAmmo.OnValueChanged -= OnIntegerChanged;
        reserveAmmo.OnValueChanged -= OnIntegerChanged;
        reloading.OnValueChanged -= OnReloadChanged;
        cameraPitch.OnValueChanged -= OnCameraAimChanged;
        cameraRoll.OnValueChanged -= OnCameraAimChanged;
        if (hudObject != null) Destroy(hudObject);
    }

    private void Update()
    {
        // Ownership can become available a frame after NGO spawn on listen hosts.
        if (IsOwner && hudObject == null) CreateHud();
        if (IsOwner && GetComponent<PlayerLocalMatchHud>() == null) gameObject.AddComponent<PlayerLocalMatchHud>();
        if (IsServer && playerNumber.Value == 0) RegisterPlayerNumberServer();
    }

    private void RegisterPlayerNumberServer()
    {
        if (!IsServer || playerNumber.Value != 0 || MatchDirector.Instance == null) return;
        playerNumber.Value = MatchDirector.Instance.AssignPlayerNumberServer();
    }

    /// <summary>Called by the owning movement controller once per frame.</summary>
    public void SetCameraAim(float pitch, float roll)
    {
        if (!IsSpawned || !IsOwner) return;

        cameraPitch.Value = Mathf.Clamp(pitch, -89f, 89f);
        cameraRoll.Value = Mathf.Clamp(roll, -45f, 45f);
    }

    public void RequestFire(Vector3 aimDirection)
    {
        if (!IsSpawned || !IsOwner || aimDirection.sqrMagnitude < 0.001f) return;
        FireServerRpc(aimDirection.normalized);
    }

    public void RequestReload()
    {
        // The one-shot weapon has no reload action. Ammunition is restored by
        // scoring a kill, breaking armor, or collecting an ammo pickup.
    }

    [ServerRpc(RequireOwnership = true)]
    private void FireServerRpc(Vector3 aimDirection)
    {
        if (MatchDirector.Instance != null && MatchDirector.Instance.Phase != MatchPhase.Combat) return;
        PlayerMeleeCombat melee = GetComponent<PlayerMeleeCombat>();
        if (melee != null && melee.IsStunned) return;
        if (health.Value <= 0 || magazineAmmo.Value <= 0 || Time.time < nextFireTime) return;

        GameObject dartPrefab = Resources.Load<GameObject>("Dart");
        if (dartPrefab == null)
        {
            Debug.LogError("Dart prefab was not found at Assets/Resources/Dart.prefab.", this);
            return;
        }

        aimDirection.Normalize();
        Vector3 origin = transform.position + Vector3.up * spawnHeightOffset + aimDirection * spawnForwardOffset;
        Quaternion rotation = Quaternion.LookRotation(aimDirection, Vector3.up) * Quaternion.Euler(90f, 0f, 0f);
        GameObject dartObject = Instantiate(dartPrefab, origin, rotation);
        DartProjectile dart = dartObject.GetComponent<DartProjectile>();
        NetworkObject dartNetworkObject = dartObject.GetComponent<NetworkObject>();
        if (dart == null || dartNetworkObject == null)
        {
            Debug.LogError("The Dart prefab needs both DartProjectile and NetworkObject components.", dartObject);
            Destroy(dartObject);
            return;
        }

        PlayerTeamVisual teamVisual = GetComponent<PlayerTeamVisual>();
        dart.Launch(OwnerClientId, teamVisual != null ? teamVisual.TeamId : 0, aimDirection);
        dartNetworkObject.Spawn(true);
        magazineAmmo.Value = 0;
        nextFireTime = Time.time + fireInterval;
    }

    [ServerRpc(RequireOwnership = true)] private void ReloadServerRpc() { }

    public void RestoreBulletServer()
    {
        if (!IsServer || health.Value <= 0) return;
        magazineAmmo.Value = 1;
    }

    /// <summary>Restores the one-shot loadout and health at the start of a new round.</summary>
    public void ResetForRoundServer()
    {
        if (!IsServer) return;
        health.Value = maxHealth;
        magazineAmmo.Value = 1;
        reserveAmmo.Value = 0;
        reloading.Value = false;
        nextFireTime = 0f;
    }

    public bool TryCollectBulletServer()
    {
        if (!IsServer || health.Value <= 0 || magazineAmmo.Value >= 1) return false;
        magazineAmmo.Value = 1;
        return true;
    }

    /// <summary>Resolves a dart impact. Armor absorbs one shot; otherwise the hit is lethal.</summary>
    public bool ApplyShotServer(int attackingTeam, ulong attackerClientId, out bool armorBroken, out bool killed)
    {
        armorBroken = false;
        killed = false;
        if (!IsServer || health.Value <= 0) return false;
        PlayerTeamVisual teamVisual = GetComponent<PlayerTeamVisual>();
        if (teamVisual != null && teamVisual.TeamId == attackingTeam) return false;
        LocalBuyMenu loadout = GetComponent<LocalBuyMenu>();
        if (loadout != null && loadout.AbsorbShotServer())
        {
            armorBroken = true;
            return true;
        }
        health.Value = 0;
        killed = true;
        RecordDeathServer(attackerClientId);
        return true;
    }

    /// <summary>Damage is applied only on the server and only to an opposing team.</summary>
    public void ApplyDamageServer(int damage, int attackingTeam, ulong attackerClientId = ulong.MaxValue)
    {
        if (!IsServer || damage <= 0 || health.Value <= 0) return;

        PlayerTeamVisual teamVisual = GetComponent<PlayerTeamVisual>();
        if (teamVisual != null && teamVisual.TeamId == attackingTeam) return;
        int previousHealth = health.Value;
        health.Value = Mathf.Max(0, health.Value - damage);
        if (previousHealth > 0 && health.Value == 0) RecordDeathServer(attackerClientId);
    }

    private void RecordDeathServer(ulong attackerClientId)
    {
        if (!IsServer) return;
        deaths.Value++;
        SpawnDeathCoinServer();
        if (attackerClientId == ulong.MaxValue || attackerClientId == OwnerClientId || NetworkManager == null) return;
        if (NetworkManager.ConnectedClients.TryGetValue(attackerClientId, out NetworkClient attacker) && attacker.PlayerObject != null)
        {
            PlayerCombat attackerCombat = attacker.PlayerObject.GetComponent<PlayerCombat>();
            if (attackerCombat != null) attackerCombat.kills.Value++;
        }
    }

    private void SpawnDeathCoinServer()
    {
        GameObject coinPrefab = Resources.Load<GameObject>("Coin");
        if (coinPrefab == null)
        {
            Debug.LogError("Death coin prefab was not found at Assets/Resources/Coin.prefab.", this);
            return;
        }
        PlayerTeamVisual team = GetComponent<PlayerTeamVisual>();
        if (team == null || team.TeamId == 0) return;

        CapsuleCollider capsule = GetComponent<CapsuleCollider>();
        float halfHeight = capsule != null ? capsule.height * Mathf.Abs(transform.lossyScale.y) * 0.5f : 1f;
        Vector3 coinPosition = transform.position + Vector3.down * Mathf.Max(0f, halfHeight - 0.3f);
        GameObject coinObject = Instantiate(coinPrefab, coinPosition, Quaternion.identity);
        CoinPickup coin = coinObject.GetComponent<CoinPickup>();
        NetworkObject coinNetworkObject = coinObject.GetComponent<NetworkObject>();
        if (coin == null || coinNetworkObject == null)
        {
            Debug.LogError("The Coin prefab needs CoinPickup and NetworkObject components.", coinObject);
            Destroy(coinObject);
            return;
        }
        coin.ConfigureServer(team.TeamId);
        coinNetworkObject.Spawn(true);
    }

    private void OnCameraAimChanged(float previousValue, float newValue)
    {
        ApplyCameraAim();
    }

    private void ApplyCameraAim()
    {
        if (IsOwner || playerCamera == null) return;
        playerCamera.transform.localRotation = Quaternion.Euler(cameraPitch.Value, 0f, cameraRoll.Value);
    }

    private void OnIntegerChanged(int previousValue, int newValue) => RefreshHud();
    private void OnHealthChanged(int previousValue, int newValue)
    {
        RefreshHud();
        PlayerTeamVisual team = GetComponent<PlayerTeamVisual>();
        if (team != null) team.SetDeadVisual(newValue <= 0);
    }
    private void OnReloadChanged(bool previousValue, bool newValue) => RefreshHud();

    private void CreateHud()
    {
        hudObject = new GameObject("Player HUD", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        Canvas canvas = hudObject.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 100;
        CanvasScaler scaler = hudObject.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        RectTransform panel = CreateRect("Status Panel", hudObject.transform, new Vector2(0f, 1f), new Vector2(20f, -20f), new Vector2(300f, 94f), new Vector2(0f, 1f));
        Image background = panel.gameObject.AddComponent<Image>();
        background.color = new Color(0.025f, 0.04f, 0.06f, 0.78f);

        healthText = CreateHudText("Health", panel, new Vector2(12f, -8f), new Vector2(276f, 36f), 25, TextAnchor.MiddleLeft);
        ammoText = CreateHudText("Ammo", panel, new Vector2(12f, -49f), new Vector2(276f, 34f), 21, TextAnchor.MiddleLeft);
        Text crosshair = CreateHudText("Crosshair", hudObject.transform, Vector2.zero, new Vector2(30f, 30f), 24, TextAnchor.MiddleCenter);
        RectTransform crosshairRect = crosshair.rectTransform;
        crosshairRect.anchorMin = new Vector2(0.5f, 0.5f);
        crosshairRect.anchorMax = new Vector2(0.5f, 0.5f);
        crosshairRect.pivot = new Vector2(0.5f, 0.5f);
        crosshair.text = "+";
        crosshair.color = new Color(1f, 1f, 1f, 0.9f);
        RefreshHud();
    }

    private void RefreshHud()
    {
        if (healthText != null)
        {
            healthText.text = $"HP  {Health} / {MaxHealth}";
            healthText.color = Health <= MaxHealth * 0.3f ? new Color(1f, 0.42f, 0.35f) : Color.white;
        }

        if (ammoText != null)
        {
            ammoText.text = IsReloading ? $"Reloading…   {ReserveAmmo} reserve" : $"Darts  {AmmoInMagazine} / {ReserveAmmo}";
        }
    }

    private static Text CreateHudText(string objectName, Transform parent, Vector2 position, Vector2 size, int fontSize, TextAnchor alignment)
    {
        GameObject textObject = new GameObject(objectName, typeof(RectTransform), typeof(Text));
        RectTransform rect = textObject.GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = position;
        rect.sizeDelta = size;

        Text text = textObject.GetComponent<Text>();
        text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (text.font == null) text.font = Font.CreateDynamicFontFromOSFont("Arial", fontSize);
        text.fontSize = fontSize;
        text.color = Color.white;
        text.alignment = alignment;
        text.raycastTarget = false;
        return text;
    }

    private static RectTransform CreateRect(string objectName, Transform parent, Vector2 anchor, Vector2 position, Vector2 size, Vector2 pivot)
    {
        GameObject child = new GameObject(objectName, typeof(RectTransform));
        RectTransform rect = child.GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = anchor;
        rect.anchorMax = anchor;
        rect.pivot = pivot;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        return rect;
    }
}
