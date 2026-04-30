using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
#endif
using UnityEngine.UI;

public sealed class ZhenXianTrialGame : MonoBehaviour
{
    private const int GridWidth = 40;
    private const int GridHeight = 30;
    private const int InitiativeThreshold = 100;
    private const int ZocExtraCost = 2;
    private const float TileSize = 1f;

    private enum GamePhase
    {
        MainMenu,
        Settings,
        Deploy,
        Battle,
        Victory,
        Defeat
    }

    private enum UnitTeam
    {
        Player,
        Enemy
    }

    private enum UnitClass
    {
        Infantry,
        Archer,
        Cavalry
    }

    private sealed class UnitArchetype
    {
        public UnitClass UnitClass;
        public string DisplayName;
        public int MaxHp;
        public int Attack;
        public int Defense;
        public int Morale;
        public int Agility;
        public int ActionPoints;
    }

    private sealed class UnitRuntimeState
    {
        public string Name;
        public UnitTeam Team;
        public UnitArchetype Archetype;
        public int CurrentHp;
        public int ActionValue;
        public int RemainingAp;
        public Vector2Int Coord;
        public GameObject View;
        public Renderer Renderer;

        public bool IsAlive => CurrentHp > 0;
    }

    private sealed class TileState
    {
        public Vector2Int Coord;
        public bool IsBlocked;
        public UnitRuntimeState Occupant;
        public Renderer Renderer;
    }

    private sealed class AStarPath
    {
        public List<Vector2Int> Nodes;
        public int TotalCost;
    }

    private sealed class EnemyMovePlan
    {
        public Vector2Int Destination;
        public int SpentAp;
        public int TotalPathCost;
        public UnitRuntimeState Target;
        public bool CanAttackAfterMove;
    }

    private readonly Dictionary<Vector2Int, TileState> tiles = new Dictionary<Vector2Int, TileState>();
    private readonly List<UnitRuntimeState> units = new List<UnitRuntimeState>();
    private readonly List<string> combatLog = new List<string>();
    private readonly HashSet<Vector2Int> deployArea = new HashSet<Vector2Int>();
    private readonly HashSet<Vector2Int> attackTiles = new HashSet<Vector2Int>();
    private readonly Dictionary<Vector2Int, int> moveCosts = new Dictionary<Vector2Int, int>();

    private readonly Vector2Int[] fourDirections =
    {
        Vector2Int.up,
        Vector2Int.down,
        Vector2Int.left,
        Vector2Int.right
    };

    private GamePhase phase;
    private Camera mainCamera;
    private Transform mapRoot;
    private Transform unitRoot;
    private Canvas canvas;
    private Font uiFont;
    private GameObject mainMenuPanel;
    private GameObject settingsPanel;
    private GameObject battleHudPanel;
    private GameObject resultPanel;
    private GameObject startBattleButtonObject;
    private Button waitButton;
    private Text phaseText;
    private Text unitInfoText;
    private Text queueText;
    private Text logText;
    private Text resolutionValueText;
    private Slider volumeSlider;
    private GameObject activeMarker;
    private GameObject selectedMarker;

    private Material tileDefaultMaterial;
    private Material tileDeployMaterial;
    private Material tileMoveMaterial;
    private Material tileAttackMaterial;
    private Material tileZocMaterial;
    private Material tileSelectedMaterial;
    private Material tileBlockedMaterial;
    private Material playerInfantryMaterial;
    private Material playerArcherMaterial;
    private Material playerCavalryMaterial;
    private Material enemyInfantryMaterial;
    private Material enemyArcherMaterial;
    private Material enemyCavalryMaterial;
    private Material activeMarkerMaterial;
    private Material selectedMarkerMaterial;
    private Material gridLineMaterial;

    private UnitRuntimeState activeUnit;
    private UnitRuntimeState selectedUnit;
    private bool inputLocked;
    private bool isPreviewingMove;
    private bool hasConfirmedMove;
    private int previewMoveCost;
    private Vector2Int turnStartCoord;
    private Vector2Int previewOriginCoord;
    private int resolutionIndex;
    private readonly List<Vector2Int> supportedResolutions = new List<Vector2Int>
    {
        new Vector2Int(1280, 720),
        new Vector2Int(1366, 768),
        new Vector2Int(1600, 900),
        new Vector2Int(1920, 1080),
        new Vector2Int(2560, 1440)
    };

    private void Awake()
    {
        UnityEngine.Random.InitState(20260430);
        uiFont = CreateUiFont();
        EnsureCamera();
        EnsureLighting();
        EnsureEventSystem();
        BuildMaterials();
        BuildUi();
        ApplySavedSettings();
        ShowMainMenu();
    }

    private void Update()
    {
        if (phase != GamePhase.Deploy && phase != GamePhase.Battle)
        {
            return;
        }

        if (inputLocked || !WasPrimaryPressed())
        {
            return;
        }

        if (IsPointerOverUi())
        {
            return;
        }

        Ray ray = mainCamera.ScreenPointToRay(GetPointerPosition());
        if (!Physics.Raycast(ray, out RaycastHit hit, 200f))
        {
            return;
        }

        TacticalUnitView unitView = hit.collider.GetComponentInParent<TacticalUnitView>();
        UnitRuntimeState clickedUnit = unitView != null ? unitView.UnitObject as UnitRuntimeState : null;
        if (clickedUnit != null)
        {
            HandleUnitClick(clickedUnit);
            return;
        }

        TileView tileView = hit.collider.GetComponent<TileView>();
        if (tileView != null)
        {
            HandleTileClick(tileView.Coord);
        }
    }

    private void LateUpdate()
    {
        if (inputLocked || phase != GamePhase.Battle || activeUnit == null || activeUnit.Team != UnitTeam.Player)
        {
            return;
        }

        if (isPreviewingMove && WasSecondaryPressed() && !IsPointerOverUi())
        {
            CancelPreviewMove();
        }
    }

    private void EnsureCamera()
    {
        mainCamera = Camera.main;
        if (mainCamera == null)
        {
            GameObject cameraObject = new GameObject("Main Camera");
            mainCamera = cameraObject.AddComponent<Camera>();
            cameraObject.tag = "MainCamera";
            cameraObject.AddComponent<AudioListener>();
        }

        mainCamera.orthographic = true;
        mainCamera.orthographicSize = 18f;
        mainCamera.transform.position = new Vector3(0f, 28f, -22f);
        mainCamera.transform.LookAt(new Vector3(0f, 0f, 0f));
        mainCamera.clearFlags = CameraClearFlags.Skybox;
    }

    private void EnsureLighting()
    {
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(0.52f, 0.56f, 0.60f);
        RenderSettings.ambientEquatorColor = new Color(0.34f, 0.36f, 0.38f);
        RenderSettings.ambientGroundColor = new Color(0.20f, 0.20f, 0.20f);
        RenderSettings.ambientIntensity = 1.0f;

        Light sun = FindFirstObjectByType<Light>();
        if (sun == null)
        {
            GameObject lightObject = new GameObject("Runtime Directional Light");
            sun = lightObject.AddComponent<Light>();
        }

        sun.type = LightType.Directional;
        sun.intensity = 1.35f;
        sun.color = new Color(1.0f, 0.94f, 0.84f);
        sun.transform.rotation = Quaternion.Euler(48f, -35f, 18f);
    }

    private void EnsureEventSystem()
    {
        EventSystem eventSystem = FindFirstObjectByType<EventSystem>();
        GameObject eventSystemObject;
        if (eventSystem != null)
        {
            eventSystemObject = eventSystem.gameObject;
        }
        else
        {
            eventSystemObject = new GameObject("EventSystem");
            eventSystemObject.AddComponent<EventSystem>();
        }

#if ENABLE_INPUT_SYSTEM
        foreach (StandaloneInputModule legacyModule in eventSystemObject.GetComponents<StandaloneInputModule>())
        {
            Destroy(legacyModule);
        }

        InputSystemUIInputModule inputSystemModule = eventSystemObject.GetComponent<InputSystemUIInputModule>();
        if (inputSystemModule == null)
        {
            inputSystemModule = eventSystemObject.AddComponent<InputSystemUIInputModule>();
        }

        inputSystemModule.AssignDefaultActions();
#else
        if (eventSystemObject.GetComponent<StandaloneInputModule>() == null)
        {
            eventSystemObject.AddComponent<StandaloneInputModule>();
        }
#endif
    }

    private Font CreateUiFont()
    {
        Font font = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei", "SimHei", "Arial" }, 18);
        if (font != null)
        {
            return font;
        }

        return Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
    }

    private void BuildMaterials()
    {
        tileDefaultMaterial = MakeMaterial("Tile Default", new Color(0.48f, 0.53f, 0.46f));
        tileDeployMaterial = MakeMaterial("Deploy Tile", new Color(0.17f, 0.48f, 0.38f));
        tileMoveMaterial = MakeMaterial("Move Tile", new Color(0.30f, 0.78f, 0.34f));
        tileAttackMaterial = MakeMaterial("Attack Tile", new Color(0.86f, 0.22f, 0.22f));
        tileZocMaterial = MakeMaterial("ZOC Tile", new Color(0.95f, 0.57f, 0.16f));
        tileSelectedMaterial = MakeMaterial("Selected Tile", new Color(1f, 0.86f, 0.24f));
        tileBlockedMaterial = MakeMaterial("Blocked Tile", new Color(0.28f, 0.28f, 0.30f));
        playerInfantryMaterial = MakeMaterial("Player Infantry", new Color(0.10f, 0.32f, 0.86f));
        playerArcherMaterial = MakeMaterial("Player Archer", new Color(0.12f, 0.72f, 0.82f));
        playerCavalryMaterial = MakeMaterial("Player Cavalry", new Color(0.70f, 0.54f, 0.95f));
        enemyInfantryMaterial = MakeMaterial("Enemy Infantry", new Color(0.78f, 0.22f, 0.18f));
        enemyArcherMaterial = MakeMaterial("Enemy Archer", new Color(0.92f, 0.46f, 0.20f));
        enemyCavalryMaterial = MakeMaterial("Enemy Cavalry", new Color(0.86f, 0.24f, 0.54f));
        activeMarkerMaterial = MakeMaterial("Active Marker", new Color(1f, 0.90f, 0.25f, 0.75f));
        selectedMarkerMaterial = MakeMaterial("Selected Marker", new Color(0.20f, 0.82f, 1f, 0.65f));
        gridLineMaterial = MakeMaterial("Grid Line", new Color(0.16f, 0.18f, 0.17f));
    }

    private Material MakeMaterial(string materialName, Color color)
    {
        Material fallback = Resources.GetBuiltinResource<Material>("Default-Material.mat");
        Shader shader = fallback != null ? fallback.shader : null;

        if (shader == null)
        {
            shader = Shader.Find("Universal Render Pipeline/Lit");
        }

        if (shader == null)
        {
            shader = Shader.Find("Universal Render Pipeline/Simple Lit");
        }

        if (shader == null)
        {
            shader = Shader.Find("Universal Render Pipeline/Unlit");
        }

        if (shader == null)
        {
            shader = Shader.Find("Standard");
        }

        Material material;
        if (shader != null)
        {
            material = new Material(shader);
        }
        else
        {
            Shader fallbackShader = Shader.Find("Sprites/Default");
            if (fallback != null)
            {
                material = new Material(fallback);
            }
            else if (fallbackShader != null)
            {
                material = new Material(fallbackShader);
            }
            else
            {
                Debug.LogError($"Cannot create material '{materialName}' because no compatible runtime shader was found.");
                return null;
            }
        }

        material.name = materialName;
        ApplyMaterialColor(material, color);
        return material;
    }

    private void ApplyMaterialColor(Material material, Color color)
    {
        if (material == null)
        {
            return;
        }

        if (material.HasProperty("_BaseColor"))
        {
            material.SetColor("_BaseColor", color);
        }
        else if (material.HasProperty("_Color"))
        {
            material.SetColor("_Color", color);
        }
        else
        {
            material.color = color;
        }
    }

    private void BuildUi()
    {
        GameObject canvasObject = new GameObject("Runtime UI");
        canvas = canvasObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvasObject.AddComponent<GraphicRaycaster>();
        CanvasScaler scaler = canvasObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        mainMenuPanel = CreateFullPanel("Main Menu", new Color(0.05f, 0.07f, 0.09f, 0.96f));
        Text title = CreateText("Title", mainMenuPanel.transform, "阵线试炼", 54, TextAnchor.MiddleCenter);
        SetAnchored(title.rectTransform, new Vector2(0.5f, 0.72f), new Vector2(640f, 90f), Vector2.zero);
        Text subtitle = CreateText("Subtitle", mainMenuPanel.transform, "速度排队制战棋 Demo", 24, TextAnchor.MiddleCenter);
        SetAnchored(subtitle.rectTransform, new Vector2(0.5f, 0.64f), new Vector2(640f, 50f), Vector2.zero);
        CreateButton("Start Game", mainMenuPanel.transform, "开始游戏", new Vector2(0.5f, 0.50f), new Vector2(280f, 58f), StartNewGame);
        CreateButton("Open Settings", mainMenuPanel.transform, "游戏设置", new Vector2(0.5f, 0.41f), new Vector2(280f, 58f), ShowSettings);
        CreateButton("Quit Game", mainMenuPanel.transform, "退出游戏", new Vector2(0.5f, 0.32f), new Vector2(280f, 58f), QuitGame);

        settingsPanel = CreateFullPanel("Settings", new Color(0.05f, 0.07f, 0.09f, 0.96f));
        Text settingsTitle = CreateText("Settings Title", settingsPanel.transform, "游戏设置", 42, TextAnchor.MiddleCenter);
        SetAnchored(settingsTitle.rectTransform, new Vector2(0.5f, 0.76f), new Vector2(520f, 72f), Vector2.zero);
        Text volumeLabel = CreateText("Volume Label", settingsPanel.transform, "主音量", 24, TextAnchor.MiddleLeft);
        SetAnchored(volumeLabel.rectTransform, new Vector2(0.5f, 0.60f), new Vector2(520f, 40f), new Vector2(-40f, 0f));
        volumeSlider = CreateSlider(settingsPanel.transform, new Vector2(0.5f, 0.54f), new Vector2(520f, 38f));
        volumeSlider.onValueChanged.AddListener(SetVolume);
        Text resolutionLabel = CreateText("Resolution Label", settingsPanel.transform, "分辨率", 24, TextAnchor.MiddleLeft);
        SetAnchored(resolutionLabel.rectTransform, new Vector2(0.5f, 0.44f), new Vector2(520f, 40f), new Vector2(-40f, 0f));
        CreateButton("Previous Resolution", settingsPanel.transform, "上一档", new Vector2(0.39f, 0.36f), new Vector2(150f, 52f), PreviousResolution);
        resolutionValueText = CreateText("Resolution Value", settingsPanel.transform, string.Empty, 24, TextAnchor.MiddleCenter);
        SetAnchored(resolutionValueText.rectTransform, new Vector2(0.5f, 0.36f), new Vector2(260f, 52f), Vector2.zero);
        CreateButton("Next Resolution", settingsPanel.transform, "下一档", new Vector2(0.61f, 0.36f), new Vector2(150f, 52f), NextResolution);
        CreateButton("Back", settingsPanel.transform, "返回", new Vector2(0.5f, 0.23f), new Vector2(220f, 56f), ShowMainMenu);

        battleHudPanel = CreateFullPanel("Battle HUD", new Color(0f, 0f, 0f, 0f), false);
        phaseText = CreateText("Phase Text", battleHudPanel.transform, string.Empty, 26, TextAnchor.MiddleLeft);
        SetStretch(phaseText.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(24f, -74f), new Vector2(-420f, -18f));

        unitInfoText = CreateTextBox("Unit Info", battleHudPanel.transform, string.Empty, 20, TextAnchor.UpperLeft, new Color(0.04f, 0.05f, 0.06f, 0.72f), new Vector2(1f, 0.50f), new Vector2(1f, 1f), new Vector2(-352f, -330f), new Vector2(-24f, -94f));
        queueText = CreateTextBox("Queue", battleHudPanel.transform, string.Empty, 18, TextAnchor.UpperLeft, new Color(0.04f, 0.05f, 0.06f, 0.62f), new Vector2(1f, 0.28f), new Vector2(1f, 0.50f), new Vector2(-352f, 8f), new Vector2(-24f, -8f));
        logText = CreateTextBox("Battle Log", battleHudPanel.transform, string.Empty, 18, TextAnchor.LowerLeft, new Color(0.04f, 0.05f, 0.06f, 0.72f), new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(24f, 22f), new Vector2(-392f, 194f));

        Button startBattleButton = CreateButton("Start Battle", battleHudPanel.transform, "开始战斗", new Vector2(1f, 0f), new Vector2(220f, 62f), StartBattlePhase);
        startBattleButtonObject = startBattleButton.gameObject;
        SetAnchored(startBattleButton.GetComponent<RectTransform>(), new Vector2(1f, 0f), new Vector2(220f, 62f), new Vector2(-142f, 62f));
        waitButton = CreateButton("Wait", battleHudPanel.transform, "待机", new Vector2(1f, 0f), new Vector2(180f, 58f), PlayerWait);
        SetAnchored(waitButton.GetComponent<RectTransform>(), new Vector2(1f, 0f), new Vector2(180f, 58f), new Vector2(-142f, 148f));

        battleHudPanel.SetActive(false);

        resultPanel = CreateFullPanel("Result", new Color(0.04f, 0.05f, 0.06f, 0.90f));
        resultPanel.SetActive(false);
    }

    private GameObject CreateFullPanel(string name, Color color, bool raycastTarget = true)
    {
        GameObject panel = new GameObject(name);
        panel.transform.SetParent(canvas.transform, false);
        Image image = panel.AddComponent<Image>();
        image.color = color;
        image.raycastTarget = raycastTarget;
        RectTransform rect = panel.GetComponent<RectTransform>();
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
        return panel;
    }

    private Text CreateText(string name, Transform parent, string text, int fontSize, TextAnchor alignment)
    {
        GameObject textObject = new GameObject(name);
        textObject.transform.SetParent(parent, false);
        Text uiText = textObject.AddComponent<Text>();
        uiText.text = text;
        uiText.font = uiFont;
        uiText.fontSize = fontSize;
        uiText.alignment = alignment;
        uiText.color = Color.white;
        uiText.horizontalOverflow = HorizontalWrapMode.Wrap;
        uiText.verticalOverflow = VerticalWrapMode.Overflow;
        return uiText;
    }

    private Text CreateTextBox(string name, Transform parent, string text, int fontSize, TextAnchor alignment, Color backgroundColor, Vector2 anchorMin, Vector2 anchorMax, Vector2 offsetMin, Vector2 offsetMax)
    {
        GameObject boxObject = new GameObject(name);
        boxObject.transform.SetParent(parent, false);
        Image background = boxObject.AddComponent<Image>();
        background.color = backgroundColor;
        SetStretch(boxObject.GetComponent<RectTransform>(), anchorMin, anchorMax, offsetMin, offsetMax);

        Text body = CreateText("Text", boxObject.transform, text, fontSize, alignment);
        SetStretch(body.rectTransform, Vector2.zero, Vector2.one, new Vector2(14f, 10f), new Vector2(-14f, -10f));
        return body;
    }

    private Button CreateButton(string name, Transform parent, string label, Vector2 anchor, Vector2 size, UnityEngine.Events.UnityAction onClick)
    {
        GameObject buttonObject = new GameObject(name);
        buttonObject.transform.SetParent(parent, false);
        Image image = buttonObject.AddComponent<Image>();
        image.color = new Color(0.18f, 0.24f, 0.30f, 0.95f);
        Button button = buttonObject.AddComponent<Button>();
        ColorBlock colors = button.colors;
        colors.normalColor = new Color(0.18f, 0.24f, 0.30f, 0.95f);
        colors.highlightedColor = new Color(0.28f, 0.38f, 0.48f, 0.95f);
        colors.pressedColor = new Color(0.12f, 0.18f, 0.24f, 0.95f);
        button.colors = colors;
        button.onClick.AddListener(onClick);

        Text buttonText = CreateText("Text", buttonObject.transform, label, 24, TextAnchor.MiddleCenter);
        SetStretch(buttonText.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
        SetAnchored(buttonObject.GetComponent<RectTransform>(), anchor, size, Vector2.zero);
        return button;
    }

    private Slider CreateSlider(Transform parent, Vector2 anchor, Vector2 size)
    {
        GameObject sliderObject = new GameObject("Volume Slider");
        sliderObject.transform.SetParent(parent, false);
        Slider slider = sliderObject.AddComponent<Slider>();
        RectTransform rect = sliderObject.GetComponent<RectTransform>();
        SetAnchored(rect, anchor, size, Vector2.zero);

        GameObject background = new GameObject("Background");
        background.transform.SetParent(sliderObject.transform, false);
        Image backgroundImage = background.AddComponent<Image>();
        backgroundImage.color = new Color(0.16f, 0.18f, 0.20f, 1f);
        SetStretch(background.GetComponent<RectTransform>(), Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);

        GameObject fillArea = new GameObject("Fill Area");
        fillArea.transform.SetParent(sliderObject.transform, false);
        RectTransform fillAreaRect = fillArea.AddComponent<RectTransform>();
        SetStretch(fillAreaRect, Vector2.zero, Vector2.one, new Vector2(8f, 8f), new Vector2(-8f, -8f));

        GameObject fill = new GameObject("Fill");
        fill.transform.SetParent(fillArea.transform, false);
        Image fillImage = fill.AddComponent<Image>();
        fillImage.color = new Color(0.23f, 0.64f, 0.96f, 1f);
        SetStretch(fill.GetComponent<RectTransform>(), Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);

        GameObject handleArea = new GameObject("Handle Slide Area");
        handleArea.transform.SetParent(sliderObject.transform, false);
        RectTransform handleAreaRect = handleArea.AddComponent<RectTransform>();
        SetStretch(handleAreaRect, Vector2.zero, Vector2.one, new Vector2(12f, 0f), new Vector2(-12f, 0f));

        GameObject handle = new GameObject("Handle");
        handle.transform.SetParent(handleArea.transform, false);
        Image handleImage = handle.AddComponent<Image>();
        handleImage.color = Color.white;
        RectTransform handleRect = handle.GetComponent<RectTransform>();
        handleRect.sizeDelta = new Vector2(24f, 36f);

        slider.fillRect = fill.GetComponent<RectTransform>();
        slider.handleRect = handleRect;
        slider.targetGraphic = handleImage;
        slider.direction = Slider.Direction.LeftToRight;
        slider.minValue = 0f;
        slider.maxValue = 1f;
        return slider;
    }

    private void SetAnchored(RectTransform rect, Vector2 anchor, Vector2 size, Vector2 position)
    {
        rect.anchorMin = anchor;
        rect.anchorMax = anchor;
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = size;
        rect.anchoredPosition = position;
    }

    private void SetStretch(RectTransform rect, Vector2 anchorMin, Vector2 anchorMax, Vector2 offsetMin, Vector2 offsetMax)
    {
        rect.anchorMin = anchorMin;
        rect.anchorMax = anchorMax;
        rect.offsetMin = offsetMin;
        rect.offsetMax = offsetMax;
    }

    private void ApplySavedSettings()
    {
        float volume = PlayerPrefs.GetFloat("settings.masterVolume", 0.75f);
        AudioListener.volume = volume;
        if (volumeSlider != null)
        {
            volumeSlider.SetValueWithoutNotify(volume);
        }

        resolutionIndex = Mathf.Clamp(PlayerPrefs.GetInt("settings.resolutionIndex", FindClosestResolutionIndex()), 0, supportedResolutions.Count - 1);
        ApplyResolution();
        UpdateResolutionText();
    }

    private int FindClosestResolutionIndex()
    {
        int bestIndex = 0;
        int bestDistance = int.MaxValue;
        for (int i = 0; i < supportedResolutions.Count; i++)
        {
            Vector2Int resolution = supportedResolutions[i];
            int distance = Mathf.Abs(resolution.x - Screen.width) + Mathf.Abs(resolution.y - Screen.height);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                bestIndex = i;
            }
        }

        return bestIndex;
    }

    private void SetVolume(float value)
    {
        AudioListener.volume = value;
        PlayerPrefs.SetFloat("settings.masterVolume", value);
        PlayerPrefs.Save();
    }

    private void PreviousResolution()
    {
        resolutionIndex = (resolutionIndex - 1 + supportedResolutions.Count) % supportedResolutions.Count;
        ApplyResolution();
        SaveResolution();
    }

    private void NextResolution()
    {
        resolutionIndex = (resolutionIndex + 1) % supportedResolutions.Count;
        ApplyResolution();
        SaveResolution();
    }

    private void ApplyResolution()
    {
        Vector2Int resolution = supportedResolutions[resolutionIndex];
        Screen.SetResolution(resolution.x, resolution.y, FullScreenMode.Windowed);
    }

    private void SaveResolution()
    {
        UpdateResolutionText();
        PlayerPrefs.SetInt("settings.resolutionIndex", resolutionIndex);
        PlayerPrefs.Save();
    }

    private void UpdateResolutionText()
    {
        if (resolutionValueText == null)
        {
            return;
        }

        Vector2Int resolution = supportedResolutions[resolutionIndex];
        resolutionValueText.text = $"{resolution.x} x {resolution.y}";
    }

    private void ShowMainMenu()
    {
        phase = GamePhase.MainMenu;
        mainMenuPanel.SetActive(true);
        settingsPanel.SetActive(false);
        battleHudPanel.SetActive(false);
        resultPanel.SetActive(false);
        DestroyWorld();
    }

    private void ShowSettings()
    {
        phase = GamePhase.Settings;
        mainMenuPanel.SetActive(false);
        settingsPanel.SetActive(true);
        battleHudPanel.SetActive(false);
        resultPanel.SetActive(false);
    }

    private void QuitGame()
    {
#if UNITY_EDITOR
        Debug.Log("退出游戏");
#else
        Application.Quit();
#endif
    }

    private void StartNewGame()
    {
        UnityEngine.Random.InitState(Environment.TickCount);
        DestroyWorld();
        combatLog.Clear();
        phase = GamePhase.Deploy;
        inputLocked = false;
        activeUnit = null;
        selectedUnit = null;

        mainMenuPanel.SetActive(false);
        settingsPanel.SetActive(false);
        resultPanel.SetActive(false);
        battleHudPanel.SetActive(true);
        startBattleButtonObject.SetActive(true);
        waitButton.gameObject.SetActive(false);

        mapRoot = new GameObject("Tactical Map").transform;
        unitRoot = new GameObject("Units").transform;
        BuildMap();
        SpawnAllUnits();
        CreateMarkers();
        AddLog("部署阶段：调整己方站位后开始战斗。");
        phaseText.text = "部署阶段";
        UpdateUnitInfo(null);
        UpdateQueueText();
        RefreshHighlights();
    }

    private void DestroyWorld()
    {
        if (mapRoot != null)
        {
            Destroy(mapRoot.gameObject);
        }

        if (unitRoot != null)
        {
            Destroy(unitRoot.gameObject);
        }

        if (activeMarker != null)
        {
            Destroy(activeMarker);
        }

        if (selectedMarker != null)
        {
            Destroy(selectedMarker);
        }

        mapRoot = null;
        unitRoot = null;
        activeMarker = null;
        selectedMarker = null;
        tiles.Clear();
        units.Clear();
        deployArea.Clear();
        attackTiles.Clear();
        moveCosts.Clear();
    }

    private void BuildMap()
    {
        for (int x = 0; x < GridWidth; x++)
        {
            for (int y = 0; y < GridHeight; y++)
            {
                Vector2Int coord = new Vector2Int(x, y);
                GameObject tileObject = GameObject.CreatePrimitive(PrimitiveType.Cube);
                tileObject.name = $"Tile {x},{y}";
                tileObject.transform.SetParent(mapRoot, false);
                tileObject.transform.position = GridToWorld(coord);
                tileObject.transform.localScale = new Vector3(0.96f, 0.06f, 0.96f);
                TileView tileView = tileObject.AddComponent<TileView>();
                tileView.Coord = coord;

                TileState tileState = new TileState
                {
                    Coord = coord,
                    IsBlocked = IsObstacle(coord),
                    Renderer = tileObject.GetComponent<Renderer>()
                };

                if (tileState.IsBlocked)
                {
                    tileObject.transform.localScale = new Vector3(0.96f, 0.42f, 0.96f);
                    tileObject.transform.position = GridToWorld(coord) + new Vector3(0f, 0.18f, 0f);
                    tileState.Renderer.sharedMaterial = tileBlockedMaterial;
                }
                else
                {
                    tileState.Renderer.sharedMaterial = tileDefaultMaterial;
                }

                tiles.Add(coord, tileState);

                if (x >= 1 && x <= 7 && y >= 8 && y <= 18)
                {
                    deployArea.Add(coord);
                }
            }
        }

        CreateGridLines();
    }

    private void CreateGridLines()
    {
        float left = -GridWidth * 0.5f * TileSize;
        float right = GridWidth * 0.5f * TileSize;
        float bottom = -GridHeight * 0.5f * TileSize;
        float top = GridHeight * 0.5f * TileSize;

        for (int x = 0; x <= GridWidth; x++)
        {
            float worldX = left + x * TileSize;
            CreateGridLine($"Grid Vertical {x}", new Vector3(worldX, 0.095f, (bottom + top) * 0.5f), new Vector3(0.025f, 0.025f, GridHeight * TileSize));
        }

        for (int y = 0; y <= GridHeight; y++)
        {
            float worldZ = bottom + y * TileSize;
            CreateGridLine($"Grid Horizontal {y}", new Vector3((left + right) * 0.5f, 0.10f, worldZ), new Vector3(GridWidth * TileSize, 0.025f, 0.025f));
        }
    }

    private void CreateGridLine(string lineName, Vector3 position, Vector3 scale)
    {
        GameObject lineObject = GameObject.CreatePrimitive(PrimitiveType.Cube);
        lineObject.name = lineName;
        lineObject.transform.SetParent(mapRoot, false);
        lineObject.transform.position = position;
        lineObject.transform.localScale = scale;
        Renderer renderer = lineObject.GetComponent<Renderer>();
        if (gridLineMaterial != null)
        {
            renderer.sharedMaterial = gridLineMaterial;
        }

        Collider collider = lineObject.GetComponent<Collider>();
        if (collider != null)
        {
            Destroy(collider);
        }
    }

    private bool IsObstacle(Vector2Int coord)
    {
        bool firstWall = coord.x == 18 && coord.y >= 6 && coord.y <= 22 && coord.y != 14 && coord.y != 15;
        bool secondWall = coord.x == 23 && coord.y >= 9 && coord.y <= 25 && coord.y != 17 && coord.y != 18;
        bool centerRock = coord.x >= 20 && coord.x <= 21 && coord.y >= 4 && coord.y <= 7;
        return firstWall || secondWall || centerRock;
    }

    private void SpawnAllUnits()
    {
        SpawnUnit("步兵甲", UnitTeam.Player, UnitClass.Infantry, new Vector2Int(2, 11));
        SpawnUnit("步兵乙", UnitTeam.Player, UnitClass.Infantry, new Vector2Int(3, 15));
        SpawnUnit("弓兵", UnitTeam.Player, UnitClass.Archer, new Vector2Int(2, 14));
        SpawnUnit("骑兵", UnitTeam.Player, UnitClass.Cavalry, new Vector2Int(4, 12));

        SpawnUnit("敌步兵甲", UnitTeam.Enemy, UnitClass.Infantry, new Vector2Int(32, 13));
        SpawnUnit("敌步兵乙", UnitTeam.Enemy, UnitClass.Infantry, new Vector2Int(33, 17));
        SpawnUnit("敌弓兵甲", UnitTeam.Enemy, UnitClass.Archer, new Vector2Int(35, 12));
        SpawnUnit("敌弓兵乙", UnitTeam.Enemy, UnitClass.Archer, new Vector2Int(35, 19));
        SpawnUnit("敌骑兵", UnitTeam.Enemy, UnitClass.Cavalry, new Vector2Int(31, 16));
    }

    private void SpawnUnit(string unitName, UnitTeam team, UnitClass unitClass, Vector2Int coord)
    {
        UnitArchetype archetype = CreateArchetype(team, unitClass);
        UnitRuntimeState unit = new UnitRuntimeState
        {
            Name = unitName,
            Team = team,
            Archetype = archetype,
            CurrentHp = archetype.MaxHp,
            Coord = coord,
            ActionValue = team == UnitTeam.Player ? 20 : 0
        };

        GameObject unitObject = GameObject.CreatePrimitive(GetPrimitive(unitClass));
        unitObject.name = unitName;
        unitObject.transform.SetParent(unitRoot, false);
        unitObject.transform.position = UnitWorldPosition(coord, unitClass);
        unitObject.transform.localScale = UnitScale(unitClass);
        Renderer renderer = unitObject.GetComponent<Renderer>();
        renderer.sharedMaterial = UnitMaterial(team, unitClass);
        TacticalUnitView view = unitObject.AddComponent<TacticalUnitView>();
        view.UnitObject = unit;

        unit.View = unitObject;
        unit.Renderer = renderer;
        units.Add(unit);
        tiles[coord].Occupant = unit;
    }

    private UnitArchetype CreateArchetype(UnitTeam team, UnitClass unitClass)
    {
        UnitArchetype archetype = new UnitArchetype
        {
            UnitClass = unitClass
        };

        switch (unitClass)
        {
            case UnitClass.Infantry:
                archetype.DisplayName = "步兵";
                archetype.MaxHp = 46;
                archetype.Attack = 13;
                archetype.Defense = 9;
                archetype.Morale = 44;
                archetype.Agility = 28;
                archetype.ActionPoints = 4;
                break;
            case UnitClass.Archer:
                archetype.DisplayName = "弓兵";
                archetype.MaxHp = 30;
                archetype.Attack = 15;
                archetype.Defense = 5;
                archetype.Morale = 66;
                archetype.Agility = 35;
                archetype.ActionPoints = 4;
                break;
            case UnitClass.Cavalry:
                archetype.DisplayName = "骑兵";
                archetype.MaxHp = 38;
                archetype.Attack = 16;
                archetype.Defense = 7;
                archetype.Morale = 50;
                archetype.Agility = 43;
                archetype.ActionPoints = 6;
                break;
        }

        if (team == UnitTeam.Enemy)
        {
            archetype.MaxHp = Mathf.Max(18, archetype.MaxHp - 5);
            archetype.Attack = Mathf.Max(8, archetype.Attack - 2);
            archetype.Defense = Mathf.Max(3, archetype.Defense - 1);
            archetype.Morale = Mathf.Max(20, archetype.Morale - 6);
            archetype.Agility = Mathf.Max(20, archetype.Agility - 4);
        }

        return archetype;
    }

    private PrimitiveType GetPrimitive(UnitClass unitClass)
    {
        switch (unitClass)
        {
            case UnitClass.Archer:
                return PrimitiveType.Sphere;
            case UnitClass.Cavalry:
                return PrimitiveType.Capsule;
            default:
                return PrimitiveType.Cube;
        }
    }

    private Vector3 UnitScale(UnitClass unitClass)
    {
        switch (unitClass)
        {
            case UnitClass.Archer:
                return new Vector3(0.74f, 0.74f, 0.74f);
            case UnitClass.Cavalry:
                return new Vector3(0.58f, 0.90f, 0.58f);
            default:
                return new Vector3(0.78f, 0.90f, 0.78f);
        }
    }

    private Material UnitMaterial(UnitTeam team, UnitClass unitClass)
    {
        if (team == UnitTeam.Player)
        {
            switch (unitClass)
            {
                case UnitClass.Archer:
                    return playerArcherMaterial;
                case UnitClass.Cavalry:
                    return playerCavalryMaterial;
                default:
                    return playerInfantryMaterial;
            }
        }

        switch (unitClass)
        {
            case UnitClass.Archer:
                return enemyArcherMaterial;
            case UnitClass.Cavalry:
                return enemyCavalryMaterial;
            default:
                return enemyInfantryMaterial;
        }
    }

    private void CreateMarkers()
    {
        activeMarker = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        activeMarker.name = "Active Unit Marker";
        activeMarker.transform.localScale = new Vector3(0.86f, 0.02f, 0.86f);
        activeMarker.GetComponent<Renderer>().sharedMaterial = activeMarkerMaterial;
        Destroy(activeMarker.GetComponent<Collider>());
        activeMarker.SetActive(false);

        selectedMarker = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        selectedMarker.name = "Selected Unit Marker";
        selectedMarker.transform.localScale = new Vector3(1.05f, 0.018f, 1.05f);
        selectedMarker.GetComponent<Renderer>().sharedMaterial = selectedMarkerMaterial;
        Destroy(selectedMarker.GetComponent<Collider>());
        selectedMarker.SetActive(false);
    }

    private Vector3 GridToWorld(Vector2Int coord)
    {
        return new Vector3((coord.x - GridWidth * 0.5f + 0.5f) * TileSize, 0f, (coord.y - GridHeight * 0.5f + 0.5f) * TileSize);
    }

    private Vector3 UnitWorldPosition(Vector2Int coord, UnitClass unitClass)
    {
        float height = unitClass == UnitClass.Cavalry ? 0.92f : 0.58f;
        return GridToWorld(coord) + new Vector3(0f, height, 0f);
    }

    private void HandleUnitClick(UnitRuntimeState unit)
    {
        if (!unit.IsAlive)
        {
            return;
        }

        UpdateUnitInfo(unit);

        if (phase == GamePhase.Deploy)
        {
            if (unit.Team == UnitTeam.Player)
            {
                selectedUnit = unit;
                RefreshHighlights();
            }

            return;
        }

        if (phase != GamePhase.Battle || activeUnit == null || activeUnit.Team != UnitTeam.Player)
        {
            return;
        }

        if (unit.Team == UnitTeam.Enemy && attackTiles.Contains(unit.Coord))
        {
            ConfirmPreviewMove();
            ResolveAttack(activeUnit, unit, true);
            if (phase == GamePhase.Battle)
            {
                EndActiveUnitAction();
            }
            return;
        }

        if (unit == activeUnit)
        {
            selectedUnit = unit;
            RefreshHighlights();
        }
    }

    private void HandleTileClick(Vector2Int coord)
    {
        if (!tiles.TryGetValue(coord, out TileState tile) || tile.IsBlocked)
        {
            return;
        }

        if (phase == GamePhase.Deploy)
        {
            if (selectedUnit != null && selectedUnit.Team == UnitTeam.Player && deployArea.Contains(coord) && tile.Occupant == null)
            {
                MoveUnitInstant(selectedUnit, coord);
                RefreshHighlights();
                UpdateUnitInfo(selectedUnit);
            }

            return;
        }

        if (phase != GamePhase.Battle || activeUnit == null || activeUnit.Team != UnitTeam.Player)
        {
            return;
        }

        if (!hasConfirmedMove && !isPreviewingMove && tile.Occupant == null && moveCosts.TryGetValue(coord, out int cost) && cost <= activeUnit.RemainingAp)
        {
            PreviewMove(coord, cost);
            UpdateUnitInfo(activeUnit);
            UpdateMarkers();
        }
    }

    private void StartBattlePhase()
    {
        if (phase != GamePhase.Deploy)
        {
            return;
        }

        phase = GamePhase.Battle;
        selectedUnit = null;
        ClearPlayerMoveState();
        startBattleButtonObject.SetActive(false);
        waitButton.gameObject.SetActive(true);
        AddLog("战斗开始。");
        AdvanceInitiative();
    }

    private void PlayerWait()
    {
        if (phase != GamePhase.Battle || activeUnit == null || activeUnit.Team != UnitTeam.Player || inputLocked)
        {
            return;
        }

        if (isPreviewingMove)
        {
            ConfirmPreviewMove();
            AddLog($"{activeUnit.Name}确认移动并待机。");
        }
        else
        {
            AddLog($"{activeUnit.Name}待机。");
        }

        EndActiveUnitAction();
    }

    private void AdvanceInitiative()
    {
        if (CheckBattleEnd())
        {
            return;
        }

        ClearActionHighlights();
        activeUnit = null;
        selectedUnit = null;
        inputLocked = true;

        List<UnitRuntimeState> livingUnits = units.Where(u => u.IsAlive).ToList();
        for (int i = 0; i < 1000; i++)
        {
            UnitRuntimeState ready = livingUnits
                .Where(u => u.ActionValue >= InitiativeThreshold)
                .OrderByDescending(u => u.ActionValue)
                .ThenByDescending(u => u.Archetype.Agility)
                .FirstOrDefault();

            if (ready != null)
            {
                BeginUnitTurn(ready);
                return;
            }

            foreach (UnitRuntimeState unit in livingUnits)
            {
                unit.ActionValue += unit.Archetype.Agility;
            }
        }
    }

    private void BeginUnitTurn(UnitRuntimeState unit)
    {
        activeUnit = unit;
        selectedUnit = unit;
        activeUnit.RemainingAp = activeUnit.Archetype.ActionPoints;
        turnStartCoord = activeUnit.Coord;
        previewOriginCoord = activeUnit.Coord;
        previewMoveCost = 0;
        isPreviewingMove = false;
        hasConfirmedMove = false;
        phaseText.text = unit.Team == UnitTeam.Player ? $"我方行动：{unit.Name}" : $"敌方行动：{unit.Name}";
        AddLog($"{unit.Name}获得行动。");
        UpdateQueueText();
        UpdateUnitInfo(unit);
        UpdateMarkers();

        if (unit.Team == UnitTeam.Player)
        {
            inputLocked = false;
            RebuildPlayerActionHighlights();
        }
        else
        {
            StartCoroutine(EnemyTurnRoutine(unit));
        }
    }

    private IEnumerator EnemyTurnRoutine(UnitRuntimeState unit)
    {
        inputLocked = true;
        yield return new WaitForSeconds(0.35f);

        if (!unit.IsAlive || phase != GamePhase.Battle)
        {
            EndActiveUnitAction();
            yield break;
        }

        UnitRuntimeState target = ChooseAttackTarget(unit);
        if (target == null)
        {
            EnemyMovePlan movePlan = ChooseEnemyMovePlan(unit);
            if (movePlan != null && movePlan.Destination != unit.Coord)
            {
                MoveUnitInstant(unit, movePlan.Destination);
                unit.RemainingAp -= movePlan.SpentAp;
                AddLog($"{unit.Name}沿最优路径推进。");
                UpdateMarkers();
                yield return new WaitForSeconds(0.28f);
            }

            target = ChooseAttackTarget(unit);
        }

        if (target != null)
        {
            ResolveAttack(unit, target, true);
            yield return new WaitForSeconds(0.42f);
        }
        else
        {
            AddLog($"{unit.Name}待机。");
        }

        if (phase == GamePhase.Battle)
        {
            EndActiveUnitAction();
        }
    }

    private UnitRuntimeState ChooseAttackTarget(UnitRuntimeState unit)
    {
        List<UnitRuntimeState> candidates = units
            .Where(target => target.IsAlive && target.Team != unit.Team && IsInAttackRange(unit, target.Coord))
            .ToList();

        if (candidates.Count == 0)
        {
            return null;
        }

        return candidates
            .OrderByDescending(target => EstimateDamage(unit, target) >= target.CurrentHp)
            .ThenBy(target => target.CurrentHp)
            .ThenBy(target => Manhattan(unit.Coord, target.Coord))
            .First();
    }

    private EnemyMovePlan ChooseEnemyMovePlan(UnitRuntimeState unit)
    {
        EnemyMovePlan bestPlan = null;
        int bestScore = int.MinValue;

        foreach (UnitRuntimeState target in units.Where(target => target.IsAlive && target.Team != unit.Team))
        {
            foreach (Vector2Int attackOrigin in GetAttackOriginsForTarget(unit, target.Coord))
            {
                AStarPath path = FindPathAStar(unit, unit.Coord, attackOrigin);
                if (path == null)
                {
                    continue;
                }

                EnemyMovePlan plan = BuildEnemyMovePlan(unit, target, path);
                int score = ScoreEnemyMovePlan(unit, plan);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestPlan = plan;
                }
            }
        }

        return bestPlan;
    }

    private IEnumerable<Vector2Int> GetAttackOriginsForTarget(UnitRuntimeState unit, Vector2Int targetCoord)
    {
        foreach (Vector2Int offset in GetAttackOffsets(unit.Archetype.UnitClass))
        {
            Vector2Int origin = targetCoord - offset;
            if (CanStandOnForPath(unit, origin))
            {
                yield return origin;
            }
        }
    }

    private EnemyMovePlan BuildEnemyMovePlan(UnitRuntimeState unit, UnitRuntimeState target, AStarPath path)
    {
        Vector2Int destination = unit.Coord;
        int spentAp = 0;

        for (int i = 1; i < path.Nodes.Count; i++)
        {
            int stepCost = GetTraversalCost(unit, path.Nodes[i]);
            if (spentAp + stepCost > unit.RemainingAp)
            {
                break;
            }

            spentAp += stepCost;
            destination = path.Nodes[i];
        }

        return new EnemyMovePlan
        {
            Destination = destination,
            SpentAp = spentAp,
            TotalPathCost = path.TotalCost,
            Target = target,
            CanAttackAfterMove = IsInAttackRangeFromCoord(unit.Archetype.UnitClass, destination, target.Coord)
        };
    }

    private int ScoreEnemyMovePlan(UnitRuntimeState unit, EnemyMovePlan plan)
    {
        int score = 10000 - plan.TotalPathCost * 12 - plan.Target.CurrentHp * 2;
        if (EstimateDamage(unit, plan.Target) >= plan.Target.CurrentHp)
        {
            score += 700;
        }

        if (plan.CanAttackAfterMove)
        {
            score += 500;
        }

        score += plan.SpentAp * 3;
        return score;
    }

    private void EndActiveUnitAction()
    {
        if (activeUnit != null)
        {
            activeUnit.ActionValue = Mathf.Max(0, activeUnit.ActionValue - InitiativeThreshold);
            activeUnit.RemainingAp = 0;
        }

        ClearPlayerMoveState();
        activeUnit = null;
        selectedUnit = null;
        ClearActionHighlights();
        UpdateMarkers();
        UpdateQueueText();

        if (!CheckBattleEnd())
        {
            AdvanceInitiative();
        }
    }

    private void PreviewMove(Vector2Int destination, int cost)
    {
        previewOriginCoord = turnStartCoord;
        previewMoveCost = cost;
        isPreviewingMove = true;
        activeUnit.RemainingAp = activeUnit.Archetype.ActionPoints - cost;
        MoveUnitInstant(activeUnit, destination);
        AddLog($"{activeUnit.Name}预览移动。右键可取消，攻击或待机会确认。");
        RebuildPlayerActionHighlights();
    }

    private void ConfirmPreviewMove()
    {
        if (!isPreviewingMove || activeUnit == null)
        {
            return;
        }

        hasConfirmedMove = true;
        isPreviewingMove = false;
        AddLog($"{activeUnit.Name}确认移动，消耗行动力 {previewMoveCost}。");
        previewMoveCost = 0;
        RebuildPlayerActionHighlights();
    }

    private void CancelPreviewMove()
    {
        if (!isPreviewingMove || activeUnit == null)
        {
            return;
        }

        MoveUnitInstant(activeUnit, previewOriginCoord);
        activeUnit.RemainingAp = activeUnit.Archetype.ActionPoints;
        isPreviewingMove = false;
        previewMoveCost = 0;
        AddLog($"{activeUnit.Name}取消移动。");
        RebuildPlayerActionHighlights();
        UpdateUnitInfo(activeUnit);
        UpdateMarkers();
    }

    private void ClearPlayerMoveState()
    {
        isPreviewingMove = false;
        hasConfirmedMove = false;
        previewMoveCost = 0;
        turnStartCoord = Vector2Int.zero;
        previewOriginCoord = Vector2Int.zero;
    }

    private void ResolveAttack(UnitRuntimeState attacker, UnitRuntimeState defender, bool allowDouble)
    {
        if (attacker == null || defender == null || !attacker.IsAlive || !defender.IsAlive)
        {
            return;
        }

        ApplyHit(attacker, defender, 1f, "攻击");

        if (defender.IsAlive && allowDouble && UnityEngine.Random.value < GetDoubleChance(attacker, defender))
        {
            ApplyHit(attacker, defender, 0.70f, "双击");
        }

        if (defender.IsAlive && attacker.IsAlive && IsInAttackRange(defender, attacker.Coord))
        {
            ApplyHit(defender, attacker, 0.75f, "反击");
        }

        UpdateUnitInfo(attacker.IsAlive ? attacker : defender);
        CheckBattleEnd();
    }

    private void ApplyHit(UnitRuntimeState attacker, UnitRuntimeState defender, float coefficient, string tag)
    {
        bool critical = UnityEngine.Random.value < GetCriticalChance(attacker, defender);
        bool blocked = UnityEngine.Random.value < GetBlockChance(attacker, defender);
        int damage = Mathf.Max(4, Mathf.RoundToInt(attacker.Archetype.Attack * coefficient - defender.Archetype.Defense * 0.55f));
        if (critical)
        {
            damage = Mathf.RoundToInt(damage * 1.55f);
        }

        if (blocked)
        {
            damage = Mathf.Max(2, Mathf.RoundToInt(damage * 0.5f));
        }

        defender.CurrentHp = Mathf.Max(0, defender.CurrentHp - damage);
        string result = $"{tag}：{attacker.Name} 对 {defender.Name} 造成 {damage}";
        if (critical)
        {
            result += " 暴击";
        }

        if (blocked)
        {
            result += " 格挡";
        }

        AddLog(result);

        if (defender.CurrentHp <= 0)
        {
            KillUnit(defender);
        }
    }

    private float GetCriticalChance(UnitRuntimeState attacker, UnitRuntimeState defender)
    {
        return Mathf.Clamp(0.08f + (attacker.Archetype.Morale - defender.Archetype.Morale) * 0.01f, 0.02f, 0.35f);
    }

    private float GetBlockChance(UnitRuntimeState attacker, UnitRuntimeState defender)
    {
        return Mathf.Clamp(0.04f + (defender.Archetype.Agility - attacker.Archetype.Agility) * 0.015f, 0f, 0.30f);
    }

    private float GetDoubleChance(UnitRuntimeState attacker, UnitRuntimeState defender)
    {
        return Mathf.Clamp((attacker.Archetype.Agility - defender.Archetype.Agility) * 0.02f, 0f, 0.30f);
    }

    private int EstimateDamage(UnitRuntimeState attacker, UnitRuntimeState defender)
    {
        return Mathf.Max(4, Mathf.RoundToInt(attacker.Archetype.Attack - defender.Archetype.Defense * 0.55f));
    }

    private void KillUnit(UnitRuntimeState unit)
    {
        AddLog($"{unit.Name}退场。");
        if (tiles.TryGetValue(unit.Coord, out TileState tile) && tile.Occupant == unit)
        {
            tile.Occupant = null;
        }

        if (unit.View != null)
        {
            Destroy(unit.View);
        }
    }

    private bool CheckBattleEnd()
    {
        bool anyPlayer = units.Any(unit => unit.Team == UnitTeam.Player && unit.IsAlive);
        bool anyEnemy = units.Any(unit => unit.Team == UnitTeam.Enemy && unit.IsAlive);
        if (!anyEnemy)
        {
            ShowResult(true);
            return true;
        }

        if (!anyPlayer)
        {
            ShowResult(false);
            return true;
        }

        return false;
    }

    private void ShowResult(bool victory)
    {
        phase = victory ? GamePhase.Victory : GamePhase.Defeat;
        inputLocked = true;
        ClearActionHighlights();
        battleHudPanel.SetActive(false);
        resultPanel.SetActive(true);

        foreach (Transform child in resultPanel.transform)
        {
            Destroy(child.gameObject);
        }

        Text resultTitle = CreateText("Result Title", resultPanel.transform, victory ? "战斗胜利" : "战斗失败", 52, TextAnchor.MiddleCenter);
        SetAnchored(resultTitle.rectTransform, new Vector2(0.5f, 0.62f), new Vector2(640f, 90f), Vector2.zero);
        Text resultReason = CreateText("Result Reason", resultPanel.transform, victory ? "敌军全灭" : "我方全灭", 28, TextAnchor.MiddleCenter);
        SetAnchored(resultReason.rectTransform, new Vector2(0.5f, 0.52f), new Vector2(640f, 60f), Vector2.zero);

        if (!victory)
        {
            CreateButton("Retry", resultPanel.transform, "重新挑战", new Vector2(0.5f, 0.39f), new Vector2(240f, 58f), StartNewGame);
        }

        CreateButton("Exit To Menu", resultPanel.transform, victory ? "退出游戏" : "返回主菜单", new Vector2(0.5f, 0.29f), new Vector2(240f, 58f), victory ? QuitGame : ShowMainMenu);
    }

    private Dictionary<Vector2Int, int> CalculateMoveCosts(UnitRuntimeState unit)
    {
        Dictionary<Vector2Int, int> costs = new Dictionary<Vector2Int, int>();
        Queue<Vector2Int> queue = new Queue<Vector2Int>();
        costs[unit.Coord] = 0;
        queue.Enqueue(unit.Coord);

        while (queue.Count > 0)
        {
            Vector2Int current = queue.Dequeue();
            int currentCost = costs[current];
            foreach (Vector2Int direction in fourDirections)
            {
                Vector2Int next = current + direction;
                if (!tiles.TryGetValue(next, out TileState nextTile) || nextTile.IsBlocked)
                {
                    continue;
                }

                if (nextTile.Occupant != null && nextTile.Occupant != unit)
                {
                    continue;
                }

                int stepCost = GetTraversalCost(unit, next);
                int nextCost = currentCost + stepCost;
                if (nextCost > unit.RemainingAp)
                {
                    continue;
                }

                if (!costs.TryGetValue(next, out int knownCost) || nextCost < knownCost)
                {
                    costs[next] = nextCost;
                    queue.Enqueue(next);
                }
            }
        }

        return costs;
    }

    private AStarPath FindPathAStar(UnitRuntimeState unit, Vector2Int start, Vector2Int goal)
    {
        if (!CanStandOnForPath(unit, goal))
        {
            return null;
        }

        List<Vector2Int> open = new List<Vector2Int> { start };
        HashSet<Vector2Int> closed = new HashSet<Vector2Int>();
        Dictionary<Vector2Int, Vector2Int> cameFrom = new Dictionary<Vector2Int, Vector2Int>();
        Dictionary<Vector2Int, int> gScore = new Dictionary<Vector2Int, int>
        {
            [start] = 0
        };

        while (open.Count > 0)
        {
            Vector2Int current = open
                .OrderBy(coord => gScore[coord] + Manhattan(coord, goal))
                .ThenBy(coord => Manhattan(coord, goal))
                .First();

            if (current == goal)
            {
                return ReconstructAStarPath(cameFrom, current, gScore[current]);
            }

            open.Remove(current);
            closed.Add(current);

            foreach (Vector2Int direction in fourDirections)
            {
                Vector2Int next = current + direction;
                if (closed.Contains(next) || !CanStandOnForPath(unit, next))
                {
                    continue;
                }

                int tentativeScore = gScore[current] + GetTraversalCost(unit, next);
                if (gScore.TryGetValue(next, out int knownScore) && tentativeScore >= knownScore)
                {
                    continue;
                }

                cameFrom[next] = current;
                gScore[next] = tentativeScore;
                if (!open.Contains(next))
                {
                    open.Add(next);
                }
            }
        }

        return null;
    }

    private AStarPath ReconstructAStarPath(Dictionary<Vector2Int, Vector2Int> cameFrom, Vector2Int current, int totalCost)
    {
        List<Vector2Int> nodes = new List<Vector2Int> { current };
        while (cameFrom.TryGetValue(current, out Vector2Int previous))
        {
            current = previous;
            nodes.Add(current);
        }

        nodes.Reverse();
        return new AStarPath
        {
            Nodes = nodes,
            TotalCost = totalCost
        };
    }

    private bool CanStandOnForPath(UnitRuntimeState unit, Vector2Int coord)
    {
        if (!tiles.TryGetValue(coord, out TileState tile) || tile.IsBlocked)
        {
            return false;
        }

        return tile.Occupant == null || tile.Occupant == unit;
    }

    private int GetTraversalCost(UnitRuntimeState unit, Vector2Int coord)
    {
        return 1 + (CountZocThreats(coord, unit.Team) >= 2 ? ZocExtraCost : 0);
    }

    private int CountZocThreats(Vector2Int coord, UnitTeam movingTeam)
    {
        int threats = 0;
        foreach (Vector2Int direction in fourDirections)
        {
            Vector2Int neighbor = coord + direction;
            if (tiles.TryGetValue(neighbor, out TileState tile) && tile.Occupant != null && tile.Occupant.Team != movingTeam && tile.Occupant.IsAlive)
            {
                threats++;
            }
        }

        return threats;
    }

    private HashSet<Vector2Int> GetAttackTiles(Vector2Int origin, UnitClass unitClass)
    {
        HashSet<Vector2Int> result = new HashSet<Vector2Int>();
        foreach (Vector2Int offset in GetAttackOffsets(unitClass))
        {
            Vector2Int coord = origin + offset;
            if (tiles.ContainsKey(coord))
            {
                result.Add(coord);
            }
        }

        return result;
    }

    private bool IsInAttackRange(UnitRuntimeState attacker, Vector2Int targetCoord)
    {
        return IsInAttackRangeFromCoord(attacker.Archetype.UnitClass, attacker.Coord, targetCoord);
    }

    private bool IsInAttackRangeFromCoord(UnitClass unitClass, Vector2Int origin, Vector2Int targetCoord)
    {
        return MatchesAttackPattern(targetCoord - origin, unitClass);
    }

    private IEnumerable<Vector2Int> GetAttackOffsets(UnitClass unitClass)
    {
        for (int x = -2; x <= 2; x++)
        {
            for (int y = -2; y <= 2; y++)
            {
                if (x == 0 && y == 0)
                {
                    continue;
                }

                Vector2Int offset = new Vector2Int(x, y);
                if (MatchesAttackPattern(offset, unitClass))
                {
                    yield return offset;
                }
            }
        }
    }

    private bool MatchesAttackPattern(Vector2Int offset, UnitClass unitClass)
    {
        int ax = Mathf.Abs(offset.x);
        int ay = Mathf.Abs(offset.y);
        switch (unitClass)
        {
            case UnitClass.Infantry:
                return ax <= 1 && ay <= 1 && (ax + ay) > 0;
            case UnitClass.Archer:
                return (ax == 1 && ay == 1) || (ax == 2 && ay == 0) || (ax == 0 && ay == 2);
            case UnitClass.Cavalry:
                return ax + ay == 1;
            default:
                return false;
        }
    }

    private void RebuildPlayerActionHighlights()
    {
        ClearActionHighlights();
        if (activeUnit == null || !activeUnit.IsAlive)
        {
            return;
        }

        if (!isPreviewingMove && !hasConfirmedMove)
        {
            foreach (KeyValuePair<Vector2Int, int> pair in CalculateMoveCosts(activeUnit))
            {
                moveCosts[pair.Key] = pair.Value;
            }
        }

        foreach (Vector2Int coord in GetAttackTiles(activeUnit.Coord, activeUnit.Archetype.UnitClass))
        {
            attackTiles.Add(coord);
        }

        RefreshHighlights();
    }

    private void ClearActionHighlights()
    {
        moveCosts.Clear();
        attackTiles.Clear();
        RefreshHighlights();
    }

    private void RefreshHighlights()
    {
        foreach (TileState tile in tiles.Values)
        {
            Material material = tile.IsBlocked ? tileBlockedMaterial : tileDefaultMaterial;

            if (!tile.IsBlocked && phase == GamePhase.Deploy && deployArea.Contains(tile.Coord))
            {
                material = tileDeployMaterial;
            }

            if (!tile.IsBlocked && moveCosts.ContainsKey(tile.Coord))
            {
                material = CountZocThreats(tile.Coord, activeUnit != null ? activeUnit.Team : UnitTeam.Player) >= 2 ? tileZocMaterial : tileMoveMaterial;
            }

            if (!tile.IsBlocked && attackTiles.Contains(tile.Coord))
            {
                material = tileAttackMaterial;
            }

            if (!tile.IsBlocked && selectedUnit != null && selectedUnit.Coord == tile.Coord)
            {
                material = tileSelectedMaterial;
            }

            tile.Renderer.sharedMaterial = material;
        }

        UpdateMarkers();
    }

    private void UpdateMarkers()
    {
        if (activeMarker != null)
        {
            if (activeUnit != null && activeUnit.IsAlive)
            {
                activeMarker.transform.position = GridToWorld(activeUnit.Coord) + new Vector3(0f, 0.10f, 0f);
                activeMarker.SetActive(true);
            }
            else
            {
                activeMarker.SetActive(false);
            }
        }

        if (selectedMarker != null)
        {
            if (selectedUnit != null && selectedUnit.IsAlive)
            {
                selectedMarker.transform.position = GridToWorld(selectedUnit.Coord) + new Vector3(0f, 0.13f, 0f);
                selectedMarker.SetActive(true);
            }
            else
            {
                selectedMarker.SetActive(false);
            }
        }
    }

    private void MoveUnitInstant(UnitRuntimeState unit, Vector2Int destination)
    {
        if (tiles.TryGetValue(unit.Coord, out TileState oldTile) && oldTile.Occupant == unit)
        {
            oldTile.Occupant = null;
        }

        unit.Coord = destination;
        tiles[destination].Occupant = unit;
        if (unit.View != null)
        {
            unit.View.transform.position = UnitWorldPosition(destination, unit.Archetype.UnitClass);
        }
    }

    private void UpdateUnitInfo(UnitRuntimeState unit)
    {
        if (unitInfoText == null)
        {
            return;
        }

        if (unit == null)
        {
            unitInfoText.text = "单位信息\n\n部署区：左侧绿色区域\n胜利条件：敌军全灭";
            return;
        }

        UnitArchetype data = unit.Archetype;
        string moveState = string.Empty;
        if (unit == activeUnit && unit.Team == UnitTeam.Player && phase == GamePhase.Battle)
        {
            if (isPreviewingMove)
            {
                moveState = $"\n移动预览：消耗 {previewMoveCost}，右键取消";
            }
            else if (!hasConfirmedMove)
            {
                moveState = "\n移动状态：可选择一次移动";
            }
            else
            {
                moveState = "\n移动状态：本回合移动已确认";
            }
        }

        unitInfoText.text =
            $"{unit.Name}  [{(unit.Team == UnitTeam.Player ? "我方" : "敌方")}]\n" +
            $"兵种：{data.DisplayName}\n" +
            $"生命：{unit.CurrentHp}/{data.MaxHp}\n" +
            $"攻击：{data.Attack}  防御：{data.Defense}\n" +
            $"士气：{data.Morale}  敏捷：{data.Agility}\n" +
            $"行动力：{unit.RemainingAp}/{data.ActionPoints}\n" +
            $"行动值：{unit.ActionValue}/{InitiativeThreshold}" +
            moveState;
    }

    private void UpdateQueueText()
    {
        if (queueText == null)
        {
            return;
        }

        IEnumerable<UnitRuntimeState> visibleUnits = units.Where(unit => unit.IsAlive);
        string lines = string.Join("\n", visibleUnits
            .OrderByDescending(unit => unit.ActionValue)
            .ThenByDescending(unit => unit.Archetype.Agility)
            .Take(8)
            .Select(unit => $"{unit.Name}  {unit.ActionValue}/{InitiativeThreshold}"));

        queueText.text = $"行动队列\n{lines}";
    }

    private void AddLog(string message)
    {
        combatLog.Add(message);
        while (combatLog.Count > 8)
        {
            combatLog.RemoveAt(0);
        }

        if (logText != null)
        {
            logText.text = string.Join("\n", combatLog);
        }
    }

    private int Manhattan(Vector2Int a, Vector2Int b)
    {
        return Mathf.Abs(a.x - b.x) + Mathf.Abs(a.y - b.y);
    }

    private bool WasPrimaryPressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame;
#else
        return Input.GetMouseButtonDown(0);
#endif
    }

    private bool WasSecondaryPressed()
    {
#if ENABLE_INPUT_SYSTEM
        return Mouse.current != null && Mouse.current.rightButton.wasPressedThisFrame;
#else
        return Input.GetMouseButtonDown(1);
#endif
    }

    private Vector2 GetPointerPosition()
    {
#if ENABLE_INPUT_SYSTEM
        return Mouse.current != null ? Mouse.current.position.ReadValue() : Vector2.zero;
#else
        return Input.mousePosition;
#endif
    }

    private bool IsPointerOverUi()
    {
        if (EventSystem.current == null || canvas == null)
        {
            return false;
        }

        PointerEventData pointerData = new PointerEventData(EventSystem.current)
        {
            position = GetPointerPosition()
        };
        List<RaycastResult> results = new List<RaycastResult>();
        EventSystem.current.RaycastAll(pointerData, results);
        return results.Count > 0;
    }
}

public sealed class TileView : MonoBehaviour
{
    public Vector2Int Coord;
}

public sealed class TacticalUnitView : MonoBehaviour
{
    public object UnitObject;
}
