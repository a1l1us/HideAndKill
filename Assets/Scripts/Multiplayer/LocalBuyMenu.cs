using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.InputSystem;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using System.Collections;

/// <summary>Owner-facing menu. All currency, selection and inventory mutations are server RPCs.</summary>
public sealed class LocalBuyMenu : NetworkBehaviour
{
    private readonly NetworkVariable<int> cash = new(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> flashbangs = new(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> grenades = new(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> armor = new(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<int> mainPower = new(-1, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private Canvas canvas;
    private Canvas inventoryCanvas;
    private Text label;
    private Text notice;
    private bool menuOpen;
    private Coroutine noticeRoutine;
    private int observedRound;
    private bool localOwner;
    private readonly Image[] inventorySlots = new Image[4];
    private Image mainPowerIcon;
    private Sprite flashIcon, grenadeIcon, armorIcon, grappleIcon, stimIcon, rocketIcon;

    public int Cash => cash.Value;
    public int Flashbangs => flashbangs.Value;
    public int Grenades => grenades.Value;
    public int Armor => armor.Value;
    public string MainPower => mainPower.Value < 0 ? null : new[] { "Grapple", "Stim", "Rocket" }[mainPower.Value];

    public override void OnNetworkSpawn()
    {
        RefreshLocalOwnership();
        if (IsServer) cash.Value = MatchDirector.Instance != null && MatchDirector.Instance.Round == 1 ? 800 : 2500;
        EnsureLocalUi();
    }

    private void Start()
    {
        // Supports editor/offline movement scenes; network sessions use OnNetworkSpawn.
        if (!IsSpawned && NetworkManager.Singleton == null) { localOwner = true; cash.Value = 800; MakeUi(); MakeInventoryUi(); Refresh(); }
    }

    private void Update()
    {
        // Listen-server player ownership can be assigned a frame after the
        // NetworkBehaviour spawn callback. Re-evaluate ownership so the host
        // gets the same local HUD/menu bootstrap as a remote client.
        if (IsSpawned)
        {
            RefreshLocalOwnership();
            EnsureLocalUi();
        }
        if (!localOwner) return;
        Keyboard keyboard = Keyboard.current;
        if (keyboard == null) return;
        MatchDirector director = MatchDirector.Instance;
        if (IsSpawned && IsServer && director != null && observedRound != director.Round)
        {
            observedRound = director.Round; flashbangs.Value = 0; grenades.Value = 0; armor.Value = 0; mainPower.Value = -1;
        }
        bool buyPhase = director != null && director.Phase == MatchPhase.Buy;
        if (keyboard.bKey.wasPressedThisFrame)
        {
            if (buyPhase) SetMenuOpen(!menuOpen);
            else ShowBuyOverNotice();
        }
        if (menuOpen && keyboard.escapeKey.wasPressedThisFrame) SetMenuOpen(false);
        if (!buyPhase) { if (menuOpen) SetMenuOpen(false); Refresh(); return; }
        Refresh();
    }

    private void RefreshLocalOwnership()
    {
        NetworkManager manager = NetworkManager.Singleton;
        localOwner = IsOwner || (manager != null && manager.IsClient && OwnerClientId == manager.LocalClientId);
    }

    private void EnsureLocalUi()
    {
        if (!localOwner) return;
        MakeUi();
        MakeInventoryUi();
        Refresh();
    }

    [ServerRpc(RequireOwnership = true)]
    private void RequestPurchaseServerRpc(int item)
    {
        if (MatchDirector.Instance == null || MatchDirector.Instance.Phase != MatchPhase.Buy) return;
        int price = Price(item);
        if (item < 0 || item > 5) return;
        if (item <= 2) { mainPower.Value = item; return; } // one free power selection each buy phase
        if (cash.Value < price) return;
        switch (item)
        {
            case 3: if (flashbangs.Value >= 2) return; cash.Value -= price; flashbangs.Value++; break;
            case 4: if (grenades.Value >= 1) return; cash.Value -= price; grenades.Value++; break;
            case 5: if (armor.Value >= 100) return; cash.Value -= price; armor.Value = 100; break;
        }
    }

    // Rewards are server-only entry points for round and kill systems.
    public void AwardRoundResult(bool won) { if (IsServer) cash.Value += won ? 3000 : 1900; }
    /// <summary>Applies a server-confirmed kill reward. The no-argument form preserves legacy power kill rewards.</summary>
    public void AwardKill() => AwardKill(200);
    public void AwardKill(int amount)
    {
        if (IsServer && amount > 0) cash.Value += amount;
    }

    public void AwardCashServer(int amount)
    {
        if (IsServer && amount > 0) cash.Value += amount;
    }

    /// <summary>Applies the penalty for a server-confirmed friendly-fire kill.</summary>
    public void ApplyTeamKillPenaltyServer(int amount = 100)
    {
        if (IsServer && amount > 0) cash.Value = Mathf.Max(0, cash.Value - amount);
    }
    /// <summary>Consumes the one-hit armor on the server. Returns true when this shot was absorbed.</summary>
    public bool AbsorbShotServer()
    {
        if (!IsServer || armor.Value <= 0) return false;
        armor.Value = 0;
        return true;
    }
    public void ResetArmorServer() { if (IsServer) armor.Value = 0; }

    public bool TryConsumeFlashbangServer()
    {
        if (!IsServer || flashbangs.Value <= 0) return false;
        flashbangs.Value--;
        return true;
    }

    public bool TryConsumeGrenadeServer()
    {
        if (!IsServer || grenades.Value <= 0) return false;
        grenades.Value--;
        return true;
    }

    private static int Price(int item) => item switch { 3 => 200, 4 => 300, 5 => 600, _ => 0 };
    private void MakeUi()
    {
        if (canvas != null) return;
        if (EventSystem.current == null)
        {
            GameObject eventSystem = new("Gameplay EventSystem");
            eventSystem.AddComponent<EventSystem>();
            eventSystem.AddComponent<InputSystemUIInputModule>().AssignDefaultActions();
        }
        GameObject root = new("Buy Menu", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster)); canvas = root.GetComponent<Canvas>(); canvas.renderMode = RenderMode.ScreenSpaceOverlay; canvas.sortingOrder = 110;
        CanvasScaler scaler=root.GetComponent<CanvasScaler>();scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;scaler.referenceResolution=new Vector2(1600,900);scaler.matchWidthOrHeight=0.5f;
        GameObject panelObject = new("Buy Panel", typeof(RectTransform), typeof(Image)); panelObject.transform.SetParent(root.transform, false);
        RectTransform panel = panelObject.GetComponent<RectTransform>(); panel.anchorMin = panel.anchorMax = new Vector2(.5f,.5f); panel.sizeDelta = new Vector2(760,520);
        panelObject.GetComponent<Image>().color = new Color(.035f,.055f,.08f,.96f);
        label = CreateText("Wallet", panel, new Vector2(0,205), new Vector2(700,40), 25);
        CreateCard(panel,"Grapple\nMain Power · Free",0,new Vector2(-250,135),"grapple");
        CreateCard(panel,"Stim\nMain Power · Free",1,new Vector2(0,135),"stim");
        CreateCard(panel,"Rocket\nMain Power · Free",2,new Vector2(250,135),"rpg");
        CreateCard(panel,"Flashbang\n$200 · max 2",3,new Vector2(-250,-5),"flashbang");
        CreateCard(panel,"Grenade\n$300 · max 1",4,new Vector2(0,-5),"grenade");
        CreateCard(panel,"Armor\n$600 · one hit",5,new Vector2(250,-5),"kevlar");
        CreateText("Close hint",panel,new Vector2(0,-145),new Vector2(700,35),18).text="Press B or Esc to close";
        GameObject noticeObject = new("Buy Phase Notice",typeof(RectTransform),typeof(Text)); noticeObject.transform.SetParent(root.transform,false);
        RectTransform noticeRect=noticeObject.GetComponent<RectTransform>();noticeRect.anchorMin=noticeRect.anchorMax=new Vector2(.5f,.75f);noticeRect.sizeDelta=new Vector2(500,55);
        notice=noticeObject.GetComponent<Text>();notice.font=Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");notice.fontSize=28;notice.alignment=TextAnchor.MiddleCenter;notice.color=Color.white;notice.enabled=false;
        canvas.enabled=false;
    }
    private void MakeInventoryUi()
    {
        if (inventoryCanvas != null) return;
        flashIcon=Resources.Load<Sprite>("ShopIcons/flashbang"); grenadeIcon=Resources.Load<Sprite>("ShopIcons/grenade"); armorIcon=Resources.Load<Sprite>("ShopIcons/kevlar");
        grappleIcon=Resources.Load<Sprite>("ShopIcons/grapple"); stimIcon=Resources.Load<Sprite>("ShopIcons/stim"); rocketIcon=Resources.Load<Sprite>("ShopIcons/rpg");
        GameObject root=new("Inventory HUD",typeof(Canvas),typeof(CanvasScaler)); inventoryCanvas=root.GetComponent<Canvas>(); inventoryCanvas.renderMode=RenderMode.ScreenSpaceOverlay; inventoryCanvas.sortingOrder=95;
        CanvasScaler scaler=root.GetComponent<CanvasScaler>(); scaler.uiScaleMode=CanvasScaler.ScaleMode.ScaleWithScreenSize; scaler.referenceResolution=new Vector2(1600,900); scaler.matchWidthOrHeight=.5f;
        GameObject bar=new("Inventory Slots",typeof(RectTransform),typeof(Image)); bar.transform.SetParent(root.transform,false);
        RectTransform barRect=bar.GetComponent<RectTransform>(); barRect.anchorMin=barRect.anchorMax=new Vector2(1,0); barRect.pivot=new Vector2(1,0); barRect.anchoredPosition=new Vector2(-24,108); barRect.sizeDelta=new Vector2(320,76);
        bar.GetComponent<Image>().color=new Color(.02f,.03f,.05f,.62f);
        for(int i=0;i<inventorySlots.Length;i++)
        {
            GameObject slot=new("Slot "+(i+1),typeof(RectTransform),typeof(Image));slot.transform.SetParent(bar.transform,false);
            RectTransform r=slot.GetComponent<RectTransform>();r.anchorMin=r.anchorMax=new Vector2(0,0);r.pivot=new Vector2(0,0);r.anchoredPosition=new Vector2(8+i*77,7);r.sizeDelta=new Vector2(68,62);
            slot.GetComponent<Image>().color=new Color(.2f,.24f,.3f,.48f);
            GameObject icon=new("Item Icon",typeof(RectTransform),typeof(Image));icon.transform.SetParent(slot.transform,false);
            RectTransform ir=icon.GetComponent<RectTransform>();ir.anchorMin=Vector2.zero;ir.anchorMax=Vector2.one;ir.offsetMin=new Vector2(7,7);ir.offsetMax=new Vector2(-7,-7);
            inventorySlots[i]=icon.GetComponent<Image>();inventorySlots[i].preserveAspect=true;inventorySlots[i].raycastTarget=false;
        }
        GameObject powerPanel=new("Main Power",typeof(RectTransform),typeof(Image));powerPanel.transform.SetParent(root.transform,false);
        RectTransform pr=powerPanel.GetComponent<RectTransform>();pr.anchorMin=pr.anchorMax=new Vector2(1,0);pr.pivot=new Vector2(1,0);pr.anchoredPosition=new Vector2(-24,22);pr.sizeDelta=new Vector2(76,76);
        powerPanel.GetComponent<Image>().color=new Color(.02f,.03f,.05f,.62f);
        GameObject power=new("Main Power Icon",typeof(RectTransform),typeof(Image));power.transform.SetParent(powerPanel.transform,false);
        RectTransform pRect=power.GetComponent<RectTransform>();pRect.anchorMin=Vector2.zero;pRect.anchorMax=Vector2.one;pRect.offsetMin=new Vector2(7,7);pRect.offsetMax=new Vector2(-7,-7);
        mainPowerIcon=power.GetComponent<Image>();mainPowerIcon.preserveAspect=true;mainPowerIcon.raycastTarget=false;
        RefreshInventory();
    }
    private void RefreshInventory()
    {
        if(inventorySlots[0]==null)return;
        Sprite[] items={flashIcon,flashIcon,grenadeIcon,armor.Value>0?armorIcon:null};
        int[] counts={flashbangs.Value>0?1:0,flashbangs.Value>1?1:0,grenades.Value>0?1:0,armor.Value>0?1:0};
        for(int i=0;i<inventorySlots.Length;i++){inventorySlots[i].sprite=counts[i]>0?items[i]:null;inventorySlots[i].enabled=inventorySlots[i].sprite!=null;}
        mainPowerIcon.sprite=mainPower.Value switch {0=>grappleIcon,1=>stimIcon,2=>rocketIcon,_=>null};
        mainPowerIcon.enabled=mainPowerIcon.sprite!=null;
    }
    private void CreateCard(Transform parent,string title,int item,Vector2 position,string iconName)
    {
        GameObject card=new(title.Replace("\n"," "),typeof(RectTransform),typeof(Image),typeof(Button));card.transform.SetParent(parent,false);
        RectTransform rect=card.GetComponent<RectTransform>();rect.anchorMin=rect.anchorMax=new Vector2(.5f,.5f);rect.anchoredPosition=position;rect.sizeDelta=new Vector2(220,125);
        Image image=card.GetComponent<Image>();image.color=new Color(.12f,.2f,.29f,1);Button button=card.GetComponent<Button>();button.targetGraphic=image;
        ColorBlock colors=button.colors;colors.normalColor=new Color(.12f,.2f,.29f,1);colors.highlightedColor=new Color(.22f,.34f,.46f,1);colors.pressedColor=new Color(.06f,.12f,.19f,1);button.colors=colors;
        button.onClick.AddListener(()=>RequestPurchaseServerRpc(item));
        Text text=CreateText("Item",rect,new Vector2(0,34),new Vector2(210,52),18);text.text=title;
        if(!string.IsNullOrEmpty(iconName))
        {
            GameObject iconObject=new(iconName+" icon",typeof(RectTransform),typeof(Image));iconObject.transform.SetParent(rect,false);
            RectTransform iconRect=iconObject.GetComponent<RectTransform>();iconRect.anchorMin=iconRect.anchorMax=new Vector2(.5f,.5f);iconRect.anchoredPosition=new Vector2(0,-38);iconRect.sizeDelta=new Vector2(58,58);
            Image icon=iconObject.GetComponent<Image>();icon.sprite=Resources.Load<Sprite>("ShopIcons/"+iconName);icon.preserveAspect=true;icon.raycastTarget=false;icon.enabled=icon.sprite!=null;
        }
    }
    private Text CreateText(string name,Transform parent,Vector2 position,Vector2 size,int fontSize)
    {
        GameObject go=new(name,typeof(RectTransform),typeof(Text));go.transform.SetParent(parent,false);RectTransform rect=go.GetComponent<RectTransform>();rect.anchorMin=rect.anchorMax=new Vector2(.5f,.5f);rect.anchoredPosition=position;rect.sizeDelta=size;
        Text t=go.GetComponent<Text>();t.font=Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");t.fontSize=fontSize;t.alignment=TextAnchor.MiddleCenter;t.color=Color.white;t.raycastTarget=false;return t;
    }
    private void SetMenuOpen(bool open)
    {
        menuOpen=open;if(canvas!=null)canvas.enabled=open;
        Cursor.visible=open;Cursor.lockState=open?CursorLockMode.None:CursorLockMode.Locked;
    }
    private void ShowBuyOverNotice()
    {
        if(notice==null)return;
        if(noticeRoutine!=null)StopCoroutine(noticeRoutine);
        noticeRoutine=StartCoroutine(ShowNotice());
    }
    private IEnumerator ShowNotice(){notice.text="Buy Phase is Over";notice.enabled=true;yield return new WaitForSeconds(1.5f);if(notice!=null)notice.enabled=false;noticeRoutine=null;}
    private void Refresh() { if (label != null) label.text = $"BUY PHASE   ·   ${cash.Value}\nPower: {MainPower ?? "select a free main power"}    Items: {flashbangs.Value} flash / {grenades.Value} grenade / {armor.Value} armor"; RefreshInventory(); }
    public override void OnNetworkDespawn() { if (canvas != null) Destroy(canvas.gameObject); if(inventoryCanvas!=null)Destroy(inventoryCanvas.gameObject); }
    private void OnDestroy() { if (canvas != null) Destroy(canvas.gameObject); if(inventoryCanvas!=null)Destroy(inventoryCanvas.gameObject); }
}
