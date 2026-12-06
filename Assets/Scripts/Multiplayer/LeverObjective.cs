using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>Networked objective. Add NetworkObject and configure a unique index on three scene instances.</summary>
[RequireComponent(typeof(NetworkObject))]
public sealed class LeverObjective : NetworkBehaviour
{
    [Range(0,2)] public int LeverIndex;
    [SerializeField,Min(0.5f)] private float interactionRange=3f;
    private readonly NetworkVariable<bool> isOpen=new(false,NetworkVariableReadPermission.Everyone,NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> flicked=new(false,NetworkVariableReadPermission.Everyone,NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<bool> stealTarget=new(false,NetworkVariableReadPermission.Everyone,NetworkVariableWritePermission.Server);
    public bool IsOpen=>isOpen.Value;
    private void Update()
    {
        if(!IsOwnerPlayerLocal())return;
        Keyboard keyboard=Keyboard.current;
        if(!isOpen.Value||flicked.Value||keyboard==null||!keyboard.eKey.wasPressedThisFrame)return;
        Camera cam=Camera.main;if(cam==null)return;
        if(!Physics.Raycast(cam.transform.position,cam.transform.forward,out RaycastHit hit,interactionRange)|| (hit.collider.transform!=transform&&!hit.collider.transform.IsChildOf(transform)))return;
        RequestFlickServerRpc();
    }
    private bool IsOwnerPlayerLocal()
    {
        if(NetworkManager.Singleton==null||!NetworkManager.Singleton.IsClient)return false;
        Camera cam=Camera.main;return cam!=null&&cam.GetComponentInParent<NetworkObject>()!=null&&cam.GetComponentInParent<NetworkObject>().IsOwner;
    }
    [ServerRpc(RequireOwnership=false)]
    private void RequestFlickServerRpc(ServerRpcParams rpc=default)
    {
        ulong client=rpc.Receive.SenderClientId;
        if(!NetworkManager.Singleton.ConnectedClients.TryGetValue(client,out NetworkClient nc)||nc.PlayerObject==null)return;
        if(!isOpen.Value||flicked.Value||Vector3.Distance(nc.PlayerObject.transform.position,transform.position)>interactionRange+1f)return;
        MatchDirector director=MatchDirector.Instance;if(director==null)return;
        PlayerTeamVisual team=nc.PlayerObject.GetComponent<PlayerTeamVisual>();if(team==null)return;
        double now=NetworkManager.ServerTime.Time;
        if(director.Phase==MatchPhase.Combat)
        {
            if(director.SecondsLeft<=0)return;
            flicked.Value=true;director.ServerStartWinState(team.TeamId);
        }
        else if(director.Phase==MatchPhase.WinState&&team.TeamId!=director.WinningTeam&&stealTarget.Value)
        {
            flicked.Value=true;director.ServerStealWinState(team.TeamId,LeverIndex);
        }
    }
    public void ServerSetOpen(bool value){if(!IsServer)return;isOpen.Value=value;}
    public void ServerSetStealTarget(bool value){if(!IsServer)return;stealTarget.Value=value;}
    public void ServerReset(){if(!IsServer)return;isOpen.Value=false;flicked.Value=false;stealTarget.Value=false;}
    public void RefreshPresentation(){}
}
