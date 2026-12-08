using UnityEngine;

public enum PlayerSpawnTeam : byte
{
    TeamOne = 1,
    TeamTwo = 2
}

/// <summary>Team-specific map marker used by the owning client to position its player.</summary>
[DisallowMultipleComponent]
public sealed class PlayerSpawnPoint : MonoBehaviour
{
    [SerializeField] private PlayerSpawnTeam team = PlayerSpawnTeam.TeamOne;
    [SerializeField] private bool findGroundBelowMarker = true;
    [SerializeField] private LayerMask groundLayers = ~0;
    [SerializeField, Min(1f)] private float groundProbeHeight = 150f;
    [SerializeField, Min(1f)] private float groundProbeDistance = 300f;
    [SerializeField, Min(0f)] private float footClearance = 0.025f;

    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private Renderer[] renderers;
    private MaterialPropertyBlock propertyBlock;

    public PlayerSpawnTeam Team { get => team; set { team = value; ApplyTeamColor(); } }
    public int TeamId => (int)team;

    private void Awake() => ApplyTeamColor();
    private void OnEnable() => ApplyTeamColor();

    private void OnValidate()
    {
        groundProbeHeight = Mathf.Max(1f, groundProbeHeight);
        groundProbeDistance = Mathf.Max(1f, groundProbeDistance);
        footClearance = Mathf.Max(0f, footClearance);
        ApplyTeamColor();
    }

    /// <summary>Finds a marker for a team and places the player capsule feet on ground below it.</summary>
    public static bool TryPlacePlayer(Transform player, int teamId, ulong clientId)
    {
        if (player == null) return false;
        PlayerSpawnPoint[] allPoints = FindObjectsByType<PlayerSpawnPoint>(FindObjectsSortMode.None);
        System.Collections.Generic.List<PlayerSpawnPoint> options = new();
        foreach (PlayerSpawnPoint point in allPoints)
            if (point != null && point.isActiveAndEnabled && point.TeamId == teamId) options.Add(point);
        if (options.Count == 0) return false;

        options.Sort((a, b) =>
        {
            int x = a.transform.position.x.CompareTo(b.transform.position.x);
            if (x != 0) return x;
            int z = a.transform.position.z.CompareTo(b.transform.position.z);
            return z != 0 ? z : a.transform.position.y.CompareTo(b.transform.position.y);
        });

        // Rotate across markers by client ID so teammates do not all stack at the first one.
        int index = (int)(clientId % (ulong)options.Count);
        PlayerSpawnPoint selected = options[index];
        return selected.PlacePlayerAtMarker(player);
    }

    private bool PlacePlayerAtMarker(Transform player)
    {
        player.rotation = transform.rotation;
        float groundY = GetGroundY();
        CapsuleCollider capsule = player.GetComponent<CapsuleCollider>();
        float footOffset = 0f;
        if (capsule != null && capsule.direction == 1)
        {
            Vector3 scale = player.lossyScale;
            float halfHeight = capsule.height * Mathf.Abs(scale.y) * 0.5f;
            Vector3 scaledCenter = Vector3.Scale(capsule.center, scale);
            float centerOffsetY = (player.rotation * scaledCenter).y;
            footOffset = centerOffsetY - halfHeight;
        }
        else
        {
            Renderer playerRenderer = player.GetComponentInChildren<Renderer>();
            if (playerRenderer != null) footOffset = player.position.y - playerRenderer.bounds.min.y;
        }

        Vector3 spawnPosition = new Vector3(transform.position.x, groundY - footOffset + footClearance, transform.position.z);
        RigidPlayerController controller = player.GetComponent<RigidPlayerController>();
        if (controller != null) controller.ApplySpawnPose(spawnPosition, transform.rotation);
        else player.SetPositionAndRotation(spawnPosition, transform.rotation);
        return true;
    }

    private float GetGroundY()
    {
        if (findGroundBelowMarker)
        {
            Vector3 origin = transform.position + Vector3.up * groundProbeHeight;
            RaycastHit[] hits = Physics.RaycastAll(origin, Vector3.down, groundProbeDistance, groundLayers, QueryTriggerInteraction.Ignore);
            System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            foreach (RaycastHit hit in hits)
            {
                if (hit.collider == null || hit.collider.GetComponentInParent<PlayerSpawnPoint>() != null ||
                    hit.collider.GetComponentInParent<PlayerCombat>() != null) continue;
                return hit.point.y;
            }
        }

        Renderer markerRenderer = GetComponentInChildren<Renderer>();
        return markerRenderer != null ? markerRenderer.bounds.max.y : transform.position.y;
    }

    private void ApplyTeamColor()
    {
        if (renderers == null || renderers.Length == 0) renderers = GetComponentsInChildren<Renderer>(true);
        if (propertyBlock == null) propertyBlock = new MaterialPropertyBlock();
        Color color = team == PlayerSpawnTeam.TeamOne ? new Color(0.18f, 0.48f, 1f, 1f) : new Color(1f, 0.32f, 0.18f, 1f);
        foreach (Renderer renderer in renderers)
        {
            if (renderer == null) continue;
            renderer.GetPropertyBlock(propertyBlock);
            propertyBlock.SetColor(BaseColorId, color);
            propertyBlock.SetColor(ColorId, color);
            renderer.SetPropertyBlock(propertyBlock);
        }
    }

    private void OnDrawGizmos()
    {
        Gizmos.color = team == PlayerSpawnTeam.TeamOne ? new Color(0.18f, 0.48f, 1f, 1f) : new Color(1f, 0.32f, 0.18f, 1f);
        Gizmos.DrawLine(transform.position, transform.position + Vector3.up * 1.25f);
        Gizmos.DrawWireSphere(transform.position + Vector3.up * 1.25f, 0.12f);
    }
}
