using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

public enum ThrowableKind : byte { Flashbang, Grenade }

/// <summary>Server-simulated flashbang or lethal grenade projectile.</summary>
[RequireComponent(typeof(NetworkObject), typeof(Rigidbody), typeof(Collider))]
public sealed class ThrowableProjectile : NetworkBehaviour
{
    [SerializeField] private ThrowableKind kind;
    [SerializeField, Min(0.1f)] private float fuseSeconds = 3f;
    [SerializeField, Min(0f)] private float throwSpeed = 9f;
    [SerializeField, Min(0f)] private float upwardSpeed = 2f;
    [SerializeField, Min(0.1f)] private float grenadeRadius = 4f;
    [SerializeField, Min(0.1f)] private float flashRange = 18f;
    [SerializeField, Range(0f, 1f)] private float minimumFlashAlpha = 0.18f;
    [SerializeField, Range(0f, 1f)] private float maximumFlashAlpha = 0.92f;
    [SerializeField, Min(0f)] private float minimumBlindTime = 0.25f;
    [SerializeField, Min(0f)] private float maximumBlindTime = 2.5f;
    [SerializeField, Min(0f)] private float fadeSeconds = 1.25f;

    private Rigidbody body;
    private NetworkObject networkObject;
    private float detonateAt;
    private bool launched;
    private bool detonated;
    private ulong throwerClientId;
    private Material runtimeMaterial;

    private void Awake()
    {
        body = GetComponent<Rigidbody>();
        networkObject = GetComponent<NetworkObject>();
        body.useGravity = true;
        body.interpolation = RigidbodyInterpolation.Interpolate;
        body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        ApplyMaterial();
    }

    public void Launch(Vector3 direction, ulong throwerClientId)
    {
        this.throwerClientId = throwerClientId;
        if (direction.sqrMagnitude < 0.001f) direction = transform.forward;
        direction.Normalize();
        body.linearVelocity = direction * throwSpeed + Vector3.up * upwardSpeed;
        transform.rotation = Quaternion.FromToRotation(Vector3.up, body.linearVelocity.normalized);
        launched = true;

        if (NetworkManager.Singleton != null && NetworkManager.Singleton.ConnectedClients.TryGetValue(throwerClientId, out NetworkClient thrower) && thrower.PlayerObject != null)
        {
            foreach (Collider playerCollider in thrower.PlayerObject.GetComponentsInChildren<Collider>(true))
                foreach (Collider throwableCollider in GetComponentsInChildren<Collider>(true))
                    Physics.IgnoreCollision(playerCollider, throwableCollider, true);
        }
    }

    public override void OnNetworkSpawn()
    {
        if (!IsServer) body.isKinematic = true;
        if (IsServer)
        {
            if (!launched) body.linearVelocity = transform.forward * throwSpeed + Vector3.up * upwardSpeed;
            detonateAt = Time.time + fuseSeconds;
        }
    }

    private void Update()
    {
        if (!IsServer || !launched || detonated || Time.time < detonateAt) return;
        DetonateServer();
    }

    private void FixedUpdate()
    {
        if (!IsServer || !launched || detonated || body.linearVelocity.sqrMagnitude < 0.01f) return;
        transform.rotation = Quaternion.FromToRotation(Vector3.up, body.linearVelocity.normalized);
    }

    private void DetonateServer()
    {
        detonated = true;
        foreach (Collider collider in GetComponentsInChildren<Collider>(true)) collider.enabled = false;
        foreach (Renderer renderer in GetComponentsInChildren<Renderer>(true)) renderer.enabled = false;
        body.isKinematic = true;

        if (kind == ThrowableKind.Flashbang)
            FlashDetonationClientRpc(transform.position, flashRange, minimumFlashAlpha, maximumFlashAlpha, minimumBlindTime, maximumBlindTime, fadeSeconds);
        else
            KillPlayersInRadius();

        if (networkObject != null && networkObject.IsSpawned) networkObject.Despawn(true);
        else Destroy(gameObject);
    }

    private void KillPlayersInRadius()
    {
        HashSet<PlayerCombat> affectedPlayers = new HashSet<PlayerCombat>();
        PlayerTeamVisual attackerVisual = null;
        LocalBuyMenu attackerEconomy = null;
        int attackerTeam = 0;
        if (NetworkManager.Singleton != null && NetworkManager.Singleton.ConnectedClients.TryGetValue(throwerClientId, out NetworkClient attackerClient) && attackerClient.PlayerObject != null)
        {
            attackerVisual = attackerClient.PlayerObject.GetComponent<PlayerTeamVisual>();
            attackerEconomy = attackerClient.PlayerObject.GetComponent<LocalBuyMenu>();
            attackerTeam = attackerVisual != null ? attackerVisual.TeamId : 0;
        }

        foreach (Collider hit in Physics.OverlapSphere(transform.position, grenadeRadius, Physics.AllLayers, QueryTriggerInteraction.Ignore))
        {
            PlayerCombat player = hit.GetComponentInParent<PlayerCombat>();
            if (player == null || !affectedPlayers.Add(player) || player.Health <= 0) continue;

            PlayerTeamVisual victimVisual = player.GetComponent<PlayerTeamVisual>();
            int victimTeam = victimVisual != null ? victimVisual.TeamId : 0;
            // Team id zero deliberately remains neutral/unknown, preserving
            // grenade damage from an orphaned projectile without inventing a team kill.
            player.ApplyDamageServer(int.MaxValue, 0);
            if (player.Health > 0 || attackerEconomy == null || attackerTeam == 0 || victimTeam == 0) continue;

            if (victimTeam == attackerTeam) attackerEconomy.ApplyTeamKillPenaltyServer(100);
            else attackerEconomy.AwardKill(300);
        }
    }

    [ClientRpc]
    private void FlashDetonationClientRpc(Vector3 position, float range, float minAlpha, float maxAlpha, float minHold, float maxHold, float fade)
    {
        NetworkManager manager = NetworkManager.Singleton;
        NetworkObject localPlayer = manager != null && manager.IsClient ? manager.LocalClient.PlayerObject : null;
        if (localPlayer == null) return;
        Camera camera = localPlayer.GetComponentInChildren<Camera>(true);
        if (camera == null) return;

        Vector3 viewport = camera.WorldToViewportPoint(position);
        if (viewport.z <= 0f || viewport.x < 0f || viewport.x > 1f || viewport.y < 0f || viewport.y > 1f) return;

        Vector3 toCamera = camera.transform.position - position;
        float distance = toCamera.magnitude;
        if (distance > range || !HasLineOfSight(position, toCamera, distance, localPlayer.transform)) return;

        float proximity = 1f - Mathf.Clamp01(distance / range);
        float alpha = Mathf.Lerp(minAlpha, maxAlpha, proximity);
        float hold = Mathf.Lerp(minHold, maxHold, proximity);
        FlashbangScreenEffect effect = localPlayer.GetComponent<FlashbangScreenEffect>();
        if (effect == null) effect = localPlayer.gameObject.AddComponent<FlashbangScreenEffect>();
        effect.Show(alpha, hold, fade);
    }

    private static bool HasLineOfSight(Vector3 origin, Vector3 toCamera, float distance, Transform localPlayer)
    {
        if (distance <= 0.01f) return true;
        RaycastHit[] hits = Physics.RaycastAll(origin + toCamera.normalized * 0.06f, toCamera.normalized, Mathf.Max(0f, distance - 0.08f), Physics.AllLayers, QueryTriggerInteraction.Ignore);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
        foreach (RaycastHit hit in hits)
        {
            if (hit.transform == localPlayer || hit.transform.IsChildOf(localPlayer)) continue;
            return false;
        }
        return true;
    }

    private void ApplyMaterial()
    {
        Renderer renderer = GetComponent<Renderer>();
        if (renderer == null) return;
        Shader shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null) shader = Shader.Find("Standard");
        if (shader == null) return;
        runtimeMaterial = new Material(shader);
        Color color = kind == ThrowableKind.Flashbang ? new Color(0.85f, 0.85f, 0.9f) : new Color(0.12f, 0.15f, 0.18f);
        if (runtimeMaterial.HasProperty("_BaseColor")) runtimeMaterial.SetColor("_BaseColor", color);
        if (runtimeMaterial.HasProperty("_Color")) runtimeMaterial.SetColor("_Color", color);
        renderer.material = runtimeMaterial;
    }

    private void OnDestroy()
    {
        if (runtimeMaterial != null) Destroy(runtimeMaterial);
    }
}

/// <summary>Owner-local white overlay used by flashbangs that are in line of sight.</summary>
public sealed class FlashbangScreenEffect : MonoBehaviour
{
    private Image overlay;
    private Coroutine currentEffect;

    public void Show(float peakAlpha, float holdSeconds, float fadeSeconds)
    {
        EnsureOverlay();
        if (currentEffect != null) StopCoroutine(currentEffect);
        currentEffect = StartCoroutine(FlashRoutine(peakAlpha, holdSeconds, fadeSeconds));
    }

    private void EnsureOverlay()
    {
        if (overlay != null) return;
        GameObject canvasObject = new GameObject("Flashbang Overlay", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
        canvasObject.transform.SetParent(transform, false);
        Canvas canvas = canvasObject.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 1000;
        CanvasScaler scaler = canvasObject.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1600f, 900f);
        scaler.matchWidthOrHeight = 0.5f;

        GameObject imageObject = new GameObject("Whiteout", typeof(RectTransform), typeof(Image));
        imageObject.transform.SetParent(canvasObject.transform, false);
        RectTransform rect = imageObject.GetComponent<RectTransform>();
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
        overlay = imageObject.GetComponent<Image>();
        overlay.color = new Color(1f, 1f, 1f, 0f);
        overlay.raycastTarget = false;
    }

    private IEnumerator FlashRoutine(float peakAlpha, float holdSeconds, float fadeSeconds)
    {
        Color color = overlay.color;
        color.a = Mathf.Clamp01(peakAlpha);
        overlay.color = color;
        yield return new WaitForSeconds(holdSeconds);

        float elapsed = 0f;
        while (elapsed < fadeSeconds)
        {
            elapsed += Time.deltaTime;
            color.a = Mathf.Lerp(peakAlpha, 0f, fadeSeconds > 0f ? elapsed / fadeSeconds : 1f);
            overlay.color = color;
            yield return null;
        }
        color.a = 0f;
        overlay.color = color;
        currentEffect = null;
    }

    private void OnDestroy()
    {
        if (overlay != null) Destroy(overlay.canvas.gameObject);
    }
}
