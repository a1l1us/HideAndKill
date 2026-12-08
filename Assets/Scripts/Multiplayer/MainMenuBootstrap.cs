using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>Builds the lightweight main menu and starts the NGO session.</summary>
public sealed class MainMenuBootstrap : MonoBehaviour
{
    [SerializeField] private GameObject playerPrefab;
    [SerializeField] private string gameplaySceneName = "Map_v1";
    [SerializeField] private ushort port = 7777;

    private NetworkManager networkManager;
    private UnityTransport transport;
    private Text addressText;
    private Text statusText;
    private Font menuFont;
    private string hostAddress = "127.0.0.1";
    private bool addressFocused;
    private Keyboard subscribedKeyboard;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void CreateMenuBootstrap()
    {
        if (SceneManager.GetActiveScene().name != "MainMenu") return;
        if (FindFirstObjectByType<MainMenuBootstrap>() != null) return;

        new GameObject("MainMenuBootstrap").AddComponent<MainMenuBootstrap>();
    }
    private void Awake()
    {
        Application.runInBackground = true;
        menuFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (menuFont == null) menuFont = Font.CreateDynamicFontFromOSFont("Arial", 18);
        CreateNetworkManager();
        BuildMenu();
    }

    private void Update()
    {
        if (!addressFocused || Keyboard.current == null) return;

        if (Keyboard.current.backspaceKey.wasPressedThisFrame && hostAddress.Length > 0)
        {
            hostAddress = hostAddress.Substring(0, hostAddress.Length - 1);
            RefreshAddressText();
        }
        if (Keyboard.current.enterKey.wasPressedThisFrame) SetAddressFocused(false);
    }

    private void OnDestroy()
    {
        SetAddressFocused(false);
        if (networkManager != null)
        {
            networkManager.OnClientConnectedCallback -= OnClientConnected;
            networkManager.OnClientDisconnectCallback -= OnClientDisconnected;
        }
    }

    private void CreateNetworkManager()
    {
        networkManager = NetworkManager.Singleton;
        if (networkManager != null)
        {
            transport = networkManager.GetComponent<UnityTransport>();
            if (transport == null)
            {
                Debug.LogError("The existing NetworkManager needs a UnityTransport component.", networkManager);
                return;
            }
        }
        else
        {
            GameObject sessionObject = new GameObject("Network Session");
            DontDestroyOnLoad(sessionObject);
            transport = sessionObject.AddComponent<UnityTransport>();
            GameObject runtimePlayerPrefab = playerPrefab != null ? playerPrefab : Resources.Load<GameObject>("Player");
            if (runtimePlayerPrefab == null)
            {
                Debug.LogError("Could not load the Player prefab from Assets/Resources/Player.prefab.");
                return;
            }
            networkManager = sessionObject.AddComponent<NetworkManager>();
            networkManager.NetworkConfig = new NetworkConfig
            {
                NetworkTransport = transport,
                PlayerPrefab = runtimePlayerPrefab,
                EnableSceneManagement = true,
                AutoSpawnPlayerPrefabClientSide = true,
                TickRate = 60
            };
        }

        if (networkManager != null)
        {
            GameObject dartPrefab = Resources.Load<GameObject>("Dart");
            if (dartPrefab != null) networkManager.AddNetworkPrefab(dartPrefab);
            else Debug.LogError("Dart prefab was not found at Assets/Resources/Dart.prefab.");
            GameObject bulletPickupPrefab = Resources.Load<GameObject>("BulletPickup");
            if (bulletPickupPrefab != null) networkManager.AddNetworkPrefab(bulletPickupPrefab);
            else Debug.LogError("Bullet pickup prefab was not found at Assets/Resources/BulletPickup.prefab.");
            GameObject leverPrefab = Resources.Load<GameObject>("LeverObjective");
            if (leverPrefab != null) networkManager.AddNetworkPrefab(leverPrefab);
            else Debug.LogError("Lever prefab was not found at Assets/Resources/LeverObjective.prefab.");
            GameObject flashbangPrefab = Resources.Load<GameObject>("FlashbangProjectile");
            if (flashbangPrefab != null) networkManager.AddNetworkPrefab(flashbangPrefab);
            else Debug.LogError("Flashbang prefab was not found at Assets/Resources/FlashbangProjectile.prefab.");
            GameObject grenadePrefab = Resources.Load<GameObject>("GrenadeProjectile");
            if (grenadePrefab != null) networkManager.AddNetworkPrefab(grenadePrefab);
            else Debug.LogError("Grenade prefab was not found at Assets/Resources/GrenadeProjectile.prefab.");
            GameObject coinPrefab = Resources.Load<GameObject>("Coin");
            if (coinPrefab != null) networkManager.AddNetworkPrefab(coinPrefab);
            else Debug.LogError("Coin prefab was not found at Assets/Resources/Coin.prefab.");
            GameObject worldCoinPrefab = Resources.Load<GameObject>("WorldCoin");
            if (worldCoinPrefab != null) networkManager.AddNetworkPrefab(worldCoinPrefab);
            else Debug.LogError("World coin prefab was not found at Assets/Resources/WorldCoin.prefab.");
            networkManager.OnClientConnectedCallback += OnClientConnected;
            networkManager.OnClientDisconnectCallback += OnClientDisconnected;
        }
    }

    private void BuildMenu()
    {
        if (Camera.main == null)
        {
            GameObject cameraObject = new GameObject("Main Menu Camera", typeof(Camera), typeof(AudioListener));
            cameraObject.tag = "MainCamera";
            Camera menuCamera = cameraObject.GetComponent<Camera>();
            menuCamera.clearFlags = CameraClearFlags.SolidColor;
            menuCamera.backgroundColor = new Color(0.035f, 0.055f, 0.085f, 1f);
        }
        GameObject eventSystemObject = new GameObject("EventSystem");
        eventSystemObject.AddComponent<EventSystem>();
        eventSystemObject.AddComponent<InputSystemUIInputModule>().AssignDefaultActions();

        GameObject canvasObject = new GameObject("Main Menu Canvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        Canvas canvas = canvasObject.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 10;
        CanvasScaler scaler = canvasObject.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1600, 900);
        scaler.matchWidthOrHeight = 0.5f;

        Image backdrop = CreateImage("Backdrop", canvasObject.transform, new Color(0.035f, 0.055f, 0.085f, 0.96f));
        Stretch(backdrop.rectTransform);

        RectTransform card = CreateRect("Menu Card", canvasObject.transform, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(600, 660));
        Image cardImage = card.gameObject.AddComponent<Image>();
        cardImage.color = new Color(0.075f, 0.11f, 0.16f, 0.98f);

        CreateLabel("Title", card, "HIDE & KILL", new Vector2(0, 255), new Vector2(520, 80), 46, FontStyle.Bold, new Color(0.94f, 0.97f, 1f));
        CreateLabel("Subtitle", card, "BEST GAME EVER!", new Vector2(0, 205), new Vector2(500, 38), 20, FontStyle.Normal, new Color(0.66f, 0.75f, 0.84f));

        CreateButton(card, "Host Game", new Vector2(0, 115), new Color(0.15f, 0.48f, 0.36f), StartHost);
        CreateButton(card, "Create Server", new Vector2(0, 35), new Color(0.17f, 0.31f, 0.48f), StartServer);

        CreateLabel("Address Label", card, "Host IPv4 address", new Vector2(0, -58), new Vector2(500, 28), 17, FontStyle.Normal, new Color(0.78f, 0.84f, 0.9f));
        CreateAddressInput(card, new Vector2(0, -105));
        CreateButton(card, "Join as Client", new Vector2(0, -185), new Color(0.55f, 0.32f, 0.18f), StartClient);
        statusText = CreateLabel("Status", card, "Ready", new Vector2(0, -270), new Vector2(520, 45), 16, FontStyle.Normal, new Color(0.7f, 0.83f, 0.9f));
    }

    private void StartHost()
    {
        if (!PrepareNetwork("127.0.0.1", true)) return;
        if (!networkManager.StartHost())
        {
            SetStatus("Could not start the host. Check the Console for details.");
            return;
        }

        SetStatus("Hosting. Loading the game...");
        LoadGameplayScene();
    }

    private void StartServer()
    {
        if (!PrepareNetwork("127.0.0.1", true)) return;
        if (!networkManager.StartServer())
        {
            SetStatus("Could not start the server. Check the Console for details.");
            return;
        }

        SetStatus("Server started. Loading the game...");
        LoadGameplayScene();
    }

    private void StartClient()
    {
        if (string.IsNullOrWhiteSpace(hostAddress))
        {
            SetStatus("Enter the host's IP address first.");
            return;
        }
        if (!PrepareNetwork(hostAddress.Trim(), false)) return;
        if (!networkManager.StartClient())
        {
            SetStatus("Could not start the client. Check the host address and Console.");
            return;
        }

        SetStatus("Connecting to " + hostAddress + "...");
    }

    private bool PrepareNetwork(string address, bool listenForOtherDevices)
    {
        if (networkManager == null || transport == null)
        {
            SetStatus("Network setup failed. Check the Console for details.");
            return false;
        }
        if (networkManager.IsListening)
        {
            SetStatus("A network session is already running.");
            return false;
        }
        transport.SetConnectionData(address, port, listenForOtherDevices ? "0.0.0.0" : null);
        return true;
    }

    private void LoadGameplayScene()
    {
        if (networkManager.SceneManager == null)
        {
            SetStatus("Network scene loading is unavailable.");
            return;
        }

        SceneEventProgressStatus result = networkManager.SceneManager.LoadScene(gameplaySceneName, LoadSceneMode.Single);
        if (result != SceneEventProgressStatus.Started)
        {
            SetStatus("Could not load '" + gameplaySceneName + "' (" + result + "). Check Build Settings.");
        }
    }

    private void OnClientConnected(ulong clientId)
    {
        if (networkManager != null && clientId == networkManager.LocalClientId)
        {
            SetStatus("Connected. Waiting for the host to load the game...");
        }
    }

    private void OnClientDisconnected(ulong clientId)
    {
        if (networkManager != null && clientId == networkManager.LocalClientId)
        {
            SetStatus("Disconnected from the session.");
        }
    }

    private void SetStatus(string message)
    {
        if (statusText != null) statusText.text = message;
        Debug.Log(message);
    }

    private void CreateAddressInput(Transform parent, Vector2 position)
    {
        RectTransform rect = CreateRect("Host Address", parent, new Vector2(0.5f, 0.5f), position, new Vector2(440, 52));
        Image background = rect.gameObject.AddComponent<Image>();
        background.color = new Color(0.035f, 0.055f, 0.08f, 1f);

        EventTrigger trigger = rect.gameObject.AddComponent<EventTrigger>();
        EventTrigger.Entry clickEntry = new EventTrigger.Entry { eventID = EventTriggerType.PointerClick };
        clickEntry.callback.AddListener(_ => SetAddressFocused(true));
        trigger.triggers.Add(clickEntry);

        addressText = CreateLabel("Address Value", rect, hostAddress, Vector2.zero, new Vector2(420, 48), 20, FontStyle.Normal, Color.white);
        Stretch(addressText.rectTransform, new Vector2(12, 5), new Vector2(-12, -5));
        addressText.alignment = TextAnchor.MiddleLeft;
        RefreshAddressText();
    }

    private void SetAddressFocused(bool focused)
    {
        if (subscribedKeyboard != null) subscribedKeyboard.onTextInput -= OnAddressTextInput;
        subscribedKeyboard = null;
        addressFocused = focused;

        if (focused && Keyboard.current != null)
        {
            subscribedKeyboard = Keyboard.current;
            subscribedKeyboard.onTextInput += OnAddressTextInput;
        }
        RefreshAddressText();
    }

    private void OnAddressTextInput(char character)
    {
        if (character == '\b')
        {
            if (hostAddress.Length > 0) hostAddress = hostAddress.Substring(0, hostAddress.Length - 1);
        }
        else if ((character >= '0' && character <= '9') || character == '.')
        {
            if (hostAddress.Length < 15) hostAddress += character;
        }
        RefreshAddressText();
    }

    private void RefreshAddressText()
    {
        if (addressText != null) addressText.text = hostAddress + (addressFocused ? "|" : string.Empty);
    }

    private Text CreateLabel(string objectName, Transform parent, string value, Vector2 position, Vector2 size, int fontSize, FontStyle style, Color color)
    {
        RectTransform rect = CreateRect(objectName, parent, new Vector2(0.5f, 0.5f), position, size);
        Text text = rect.gameObject.AddComponent<Text>();
        text.text = value;
        text.font = menuFont;
        text.fontSize = fontSize;
        text.fontStyle = style;
        text.color = color;
        text.alignment = TextAnchor.MiddleCenter;
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        text.verticalOverflow = VerticalWrapMode.Truncate;
        text.raycastTarget = false;
        return text;
    }

    private void CreateButton(Transform parent, string label, Vector2 position, Color color, UnityEngine.Events.UnityAction action)
    {
        RectTransform rect = CreateRect(label, parent, new Vector2(0.5f, 0.5f), position, new Vector2(440, 58));
        Image image = rect.gameObject.AddComponent<Image>();
        image.color = color;
        Button button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        ColorBlock colors = button.colors;
        colors.highlightedColor = Color.Lerp(color, Color.white, 0.18f);
        colors.pressedColor = Color.Lerp(color, Color.black, 0.18f);
        button.colors = colors;
        button.onClick.AddListener(action);

        Text text = CreateLabel("Label", rect, label, Vector2.zero, new Vector2(420, 54), 21, FontStyle.Bold, Color.white);
        Stretch(text.rectTransform);
    }

    private Image CreateImage(string objectName, Transform parent, Color color)
    {
        RectTransform rect = CreateRect(objectName, parent, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
        Image image = rect.gameObject.AddComponent<Image>();
        image.color = color;
        return image;
    }

    private static RectTransform CreateRect(string objectName, Transform parent, Vector2 anchor, Vector2 position, Vector2 size)
    {
        GameObject gameObject = new GameObject(objectName, typeof(RectTransform));
        RectTransform rect = gameObject.GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = anchor;
        rect.anchorMax = anchor;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        return rect;
    }

    private static void Stretch(RectTransform rect, Vector2? insetMin = null, Vector2? insetMax = null)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.anchoredPosition = Vector2.zero;
        rect.sizeDelta = Vector2.zero;
        rect.offsetMin = insetMin ?? Vector2.zero;
        rect.offsetMax = insetMax ?? Vector2.zero;
    }
}

