using Unity.Netcode;
using UnityEngine;
using System.Collections.Generic;

/// <summary>Replicates a player's team and colors each player relative to the local viewer.</summary>
public sealed class PlayerTeamVisual : NetworkBehaviour
{
    public const int TeamOne = 1;
    public const int TeamTwo = 2;

    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static readonly Color OwnTeamColor = new Color(0.18f, 0.9f, 0.35f, 1f);
    private static readonly Color OpposingTeamColor = new Color(0.95f, 0.16f, 0.16f, 1f);
    private static readonly int MoveSpeedId = Animator.StringToHash("MoveSpeed");

    private readonly NetworkVariable<int> teamId = new NetworkVariable<int>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private Renderer[] playerRenderers;
    private MaterialPropertyBlock propertyBlock;
    private Transform teamModelRoot;
    private int displayedTeam = -1;
    private Transform spine1Bone, spine2Bone, neckBone, headBone;
    private Quaternion neckBaseRotation, headBaseRotation;
    private Transform[] authoredArmBones;
    private Quaternion[] authoredArmRotations;
    private Animator modelAnimator;
    private Vector3 previousPosition;
    private bool spawnPlacementApplied;
    private int observedSpawnRound = -1;
    private bool visuallyDead;
    private readonly Dictionary<Renderer, bool> preDeathRendererVisibility = new();

    public int TeamId => teamId.Value;

    private void Update()
    {
        // Recheck each frame because listen-host ownership can become valid
        // just after NetworkBehaviour.OnNetworkSpawn runs.
        SetFirstPersonWeaponVisible(IsOwner);
        if (!IsOwner || teamId.Value == 0 ||
            UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "MainMenu") return;

        int currentRound = MatchDirector.Instance != null ? MatchDirector.Instance.Round : 1;
        if (currentRound != observedSpawnRound)
        {
            observedSpawnRound = currentRound;
            spawnPlacementApplied = false;
        }
        if (spawnPlacementApplied) return;

        if (PlayerSpawnPoint.TryPlacePlayer(transform, teamId.Value, OwnerClientId))
        {
            spawnPlacementApplied = true;
            return;
        }

        // Keep a safe split spawn when a map has not been fitted with markers yet.
        Vector3 fallback = transform.position;
        fallback.x += teamId.Value == TeamOne ? -1.5f : 1.5f;
        transform.position = fallback;
        spawnPlacementApplied = true;
    }

    private void Awake()
    {
        playerRenderers = GetComponentsInChildren<Renderer>(true);
        propertyBlock = new MaterialPropertyBlock();
    }

    public override void OnNetworkSpawn()
    {
        teamId.OnValueChanged += OnTeamChanged;
        if (IsServer)
        {
            teamId.Value = OwnerClientId == NetworkManager.ServerClientId ? TeamOne : TeamTwo;
        }
        ApplyTeamModel();
        ApplyTeamColor();
        SetFirstPersonWeaponVisible(IsOwner);

        spawnPlacementApplied = false;
    }

    public override void OnNetworkDespawn()
    {
        teamId.OnValueChanged -= OnTeamChanged;
    }

    public void SetDeadVisual(bool dead)
    {
        if (dead)
        {
            visuallyDead = true;
            foreach (Renderer renderer in GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null) continue;
                if (!preDeathRendererVisibility.ContainsKey(renderer)) preDeathRendererVisibility[renderer] = renderer.enabled;
                renderer.enabled = false;
            }
            return;
        }

        visuallyDead = false;
        foreach (KeyValuePair<Renderer, bool> entry in preDeathRendererVisibility)
            if (entry.Key != null) entry.Key.enabled = entry.Value;
        preDeathRendererVisibility.Clear();
        SetFirstPersonWeaponVisible(IsOwner);
        ApplyTeamColor();
    }

    private void OnTeamChanged(int previousValue, int newValue)
    {
        ApplyTeamModel();
        ApplyTeamColor();
    }

    private void LateUpdate()
    {
        if (IsOwner || teamModelRoot == null) return;

        if (modelAnimator != null)
        {
            Vector3 frameMovement = transform.position - previousPosition;
            frameMovement.y = 0f;
            float speed = Time.deltaTime > 0f ? frameMovement.magnitude / Time.deltaTime : 0f;
            modelAnimator.SetFloat(MoveSpeedId, speed);
            previousPosition = transform.position;
        }

        PlayerCombat combat = GetComponent<PlayerCombat>();
        if (combat == null) return;
        float pitch = Mathf.Clamp(combat.AimPitch, -75f, 75f);
        // Animator evaluation has already applied the current idle/run pose.
        // Add aim pitch on top so it never cancels the animated bone pose.
        if (spine1Bone != null) spine1Bone.localRotation *= Quaternion.Euler(pitch * 0.22f, 0f, 0f);
        if (spine2Bone != null) spine2Bone.localRotation *= Quaternion.Euler(pitch * 0.36f, 0f, 0f);
        // Head animation is masked out so it keeps its authored idle pose;
        // rebuild its aim rotation from the cached base to avoid accumulating
        // pitch every rendered frame.
        if (neckBone != null) neckBone.localRotation = neckBaseRotation * Quaternion.Euler(pitch * 0.20f, 0f, 0f);
        if (headBone != null) headBone.localRotation = headBaseRotation * Quaternion.Euler(pitch * 0.22f, 0f, 0f);
        if (authoredArmBones != null)
            for (int i = 0; i < authoredArmBones.Length; i++)
                if (authoredArmBones[i] != null) authoredArmBones[i].localRotation = authoredArmRotations[i];
    }

    private void ApplyTeamModel()
    {
        if (teamId.Value == 0 || displayedTeam == teamId.Value) return;
        Transform anchor = transform.Find("Player_model");
        if (anchor == null) anchor = transform;

        // Hide the prototype primitive body while preserving the controller,
        // capsule, camera and input hierarchy.
        foreach (Renderer r in anchor.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
        if (teamModelRoot != null) Destroy(teamModelRoot.gameObject);

        string resource = teamId.Value == TeamOne ? "Team1Model" : "Team2Model";
        GameObject modelPrefab = Resources.Load<GameObject>(resource);
        if (modelPrefab == null)
        {
            Debug.LogError($"Missing Resources/{resource}.prefab team model.", this);
            return;
        }
        GameObject model = Instantiate(modelPrefab, anchor, false);
        model.name = resource;
        model.transform.localPosition = new Vector3(0f, -0.97f, 0f);
        model.transform.localRotation = Quaternion.identity;
        model.transform.localScale = Vector3.one;
        teamModelRoot = model.transform;
        modelAnimator = model.GetComponentInChildren<Animator>(true);
        if (modelAnimator != null)
        {
            modelAnimator.applyRootMotion = false;
            modelAnimator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        }
        previousPosition = transform.position;
        displayedTeam = teamId.Value;
        spine1Bone = model.transform.Find("Male_01_V02/Armature/Hips/Spine/Spine1") ?? model.transform.Find("Female_01_V01/Armature/Hips/Spine/Spine1");
        spine2Bone = model.transform.Find("Male_01_V02/Armature/Hips/Spine/Spine1/Spine2") ?? model.transform.Find("Female_01_V01/Armature/Hips/Spine/Spine1/Spine2");
        neckBone = model.transform.Find("Male_01_V02/Armature/Hips/Spine/Spine1/Spine2/Neck") ?? model.transform.Find("Female_01_V01/Armature/Hips/Spine/Spine1/Spine2/Neck");
        headBone = model.transform.Find("Male_01_V02/Armature/Hips/Spine/Spine1/Spine2/Neck/Head") ?? model.transform.Find("Female_01_V01/Armature/Hips/Spine/Spine1/Spine2/Neck/Head");
        if (neckBone != null) neckBaseRotation = neckBone.localRotation;
        if (headBone != null) headBaseRotation = headBone.localRotation;
        CacheAuthoredArms(model);
        if (IsOwner)
            foreach (Renderer renderer in model.GetComponentsInChildren<Renderer>(true)) renderer.enabled = false;
        playerRenderers = GetComponentsInChildren<Renderer>(true);
        if (visuallyDead) SetDeadVisual(true);
    }

    private void CacheAuthoredArms(GameObject model)
    {
        Transform leftShoulder = model.transform.Find("Male_01_V02/Armature/Hips/Spine/Spine1/Spine2/LeftShoulder") ?? model.transform.Find("Female_01_V01/Armature/Hips/Spine/Spine1/Spine2/LeftShoulder");
        Transform rightShoulder = model.transform.Find("Male_01_V02/Armature/Hips/Spine/Spine1/Spine2/RightShoulder") ?? model.transform.Find("Female_01_V01/Armature/Hips/Spine/Spine1/Spine2/RightShoulder");
        System.Collections.Generic.List<Transform> bones = new();
        if (leftShoulder != null) bones.AddRange(leftShoulder.GetComponentsInChildren<Transform>(true));
        if (rightShoulder != null) bones.AddRange(rightShoulder.GetComponentsInChildren<Transform>(true));
        authoredArmBones = bones.ToArray();
        authoredArmRotations = new Quaternion[authoredArmBones.Length];
        for (int i = 0; i < authoredArmBones.Length; i++) authoredArmRotations[i] = authoredArmBones[i].localRotation;
    }

    private void SetFirstPersonWeaponVisible(bool visible)
    {
        visible &= !visuallyDead;
        Transform weapon = transform.Find("Main Camera/Dartgun_mdl");
        if (weapon == null) return;
        foreach (Renderer renderer in weapon.GetComponentsInChildren<Renderer>(true))
            renderer.enabled = visible;
    }

    private void ApplyTeamColor()
    {
        if (teamId.Value == 0 || playerRenderers == null) return;

        NetworkManager manager = NetworkManager.Singleton;
        int localTeam = manager == null || !manager.IsClient || manager.IsServer ? TeamOne : TeamTwo;
        Color color = teamId.Value == localTeam ? OwnTeamColor : OpposingTeamColor;

        foreach (Renderer playerRenderer in playerRenderers)
        {
            if (playerRenderer == null) continue;
            playerRenderer.GetPropertyBlock(propertyBlock);
            Material sharedMaterial = playerRenderer.sharedMaterial;
            if (sharedMaterial != null && sharedMaterial.HasProperty(BaseColorId)) propertyBlock.SetColor(BaseColorId, color);
            if (sharedMaterial != null && sharedMaterial.HasProperty(ColorId)) propertyBlock.SetColor(ColorId, color);
            playerRenderer.SetPropertyBlock(propertyBlock);
        }
    }
}

