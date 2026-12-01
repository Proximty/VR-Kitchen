using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

/// <summary>
/// Beheert de knipperende hulplampjes / markers op de helper UI (Display 2 / top-down tafeldisplay).
/// In 'Volgende Stap Modus' licht alleen de eerstvolgende logische stap op:
/// - Speler pakt rauwe burger -> Fornuis licht op
/// - Burger ligt op fornuis -> Fornuis licht op tot hij gaar is, daarna licht de gare burger op
/// - Speler pakt gare burger / beleg -> Bord (of broodje-stapel) licht op
/// - Handen leeg -> Volgende ontbrekende ingrediënt van de actieve order licht op
/// </summary>
public class KitchenTopDownDisplayManager : MonoBehaviour
{
    public static KitchenTopDownDisplayManager Instance { get; private set; }

    [Header("Display 2 Camera & Canvas")]
    [Tooltip("De camera die van bovenaf op de keuken kijkt (Display 2). Indien leeg, zoekt het script automatisch.")]
    public Camera topDownCamera;

    [Tooltip("Het Canvas dat op Display 2 staat (of het top-down WorldSpace canvas). Indien leeg, zoekt het script automatisch.")]
    public Canvas display2Canvas;

    [Tooltip("Container (RectTransform) waar markers in geplaatst worden. Wordt aangemaakt indien leeg.")]
    public RectTransform markerContainer;

    [Header("Marker Prefab (Optioneel)")]
    [Tooltip("Optionele custom prefab voor een marker. Als dit leeg is, wordt er automatisch een knipperend lampje gegenereerd.")]
    public GameObject uiMarkerPrefab;

    [Header("Knipper / Lampje Instellingen")]
    public float blinkSpeed = 4.0f;
    public float minScale = 0.85f;
    public float maxScale = 1.25f;
    [Range(0.1f, 1f)] public float minAlpha = 0.4f;
    [Range(0.1f, 1f)] public float maxAlpha = 1.0f;

    [Header("Volgende Stap Begeleiding")]
    [Tooltip("Als dit aan staat, licht alleen de volgende stap op Display 2 op (bijv. rauwe burger -> fornuis).")]
    public bool highlightOnlyNextStep = true;

    [Tooltip("Laat niet-actieve markers zwak zichtbaar blijven in plaats van ze te verbergen.")]
    public bool dimInactiveMarkers = false;

    [Range(0.02f, 0.5f)]
    public float inactiveMarkerAlpha = 0.1f;

    [Tooltip("Hoe vaak (in seconden) de volgende stap wordt gecontroleerd.")]
    public float stepRefreshInterval = 0.1f;

    [Header("Groepering & Detectie")]
    [Tooltip("Minimale afstand in meters tussen twee lampjes van hetzelfde type in overzicht-modus.")]
    public float minGroupingDistance = 1.2f;

    [FormerlySerializedAs("autoDetectKnownIngredients")]
    [Tooltip("Detecteert automatisch alle ingrediënten en keukenapparaten die in de keuken-prefab liggen.")]
    public bool autoDetectKitchenObjects = true;

    // Backwards-compatibele alias voor serialized scene files
    public bool autoDetectKnownIngredients
    {
        get => autoDetectKitchenObjects;
        set => autoDetectKitchenObjects = value;
    }

    // Interne tracking voor actieve markers
    private class ActiveMarker
    {
        public Transform targetTransform;
        public GameObject markerGameObject;
        public RectTransform rectTransform;
        public Image mainImage;
        public Image glowImage;
        public Color baseColor;
        public bool isDimmed;
    }

    private struct StepTarget
    {
        public Transform target;
        public string label;
        public Color color;
    }

    private readonly List<ActiveMarker> activeMarkers = new List<ActiveMarker>();
    private readonly List<ActiveMarker> dynamicStepMarkers = new List<ActiveMarker>();

    // Gecachte objecten van de actieve keuken
    private GameObject currentKitchen;
    private readonly List<Transform> stoveTargets = new List<Transform>();
    private readonly List<Collider> cookFoodColliders = new List<Collider>();
    private readonly List<Transform> cuttingBoardTargets = new List<Transform>();
    private readonly List<Transform> fryerTargets = new List<Transform>();
    private readonly List<Transform> fridgeTargets = new List<Transform>();
    private readonly List<Transform> plateTargets = new List<Transform>();
    private readonly List<PlateOrderWatcher> plateWatchers = new List<PlateOrderWatcher>();
    private readonly List<IngredientDataChecker> kitchenIngredients = new List<IngredientDataChecker>();
    private readonly List<XRGrabInteractable> kitchenGrabbables = new List<XRGrabInteractable>();
    private readonly List<Transform> kitchenFriesObjects = new List<Transform>();

    private readonly List<StepTarget> currentStepTargets = new List<StepTarget>();
    private readonly HashSet<Transform> activeStepTransformSet = new HashSet<Transform>();
    private float nextStepCheckTime = 0f;

    private RectTransform canvasRect;
    private Camera generatedTopDownCamera;
    private bool hasLoggedSetup = false;

    private static Sprite cachedCircleSprite = null;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;

        // Activeer Display 2 als die fysiek aangesloten is
        if (Display.displays.Length > 1 && !Display.displays[1].active)
        {
            Display.displays[1].Activate();
        }
    }

    private void Start()
    {
        SetupDisplayAndCamera();

        // Koppel direct aan KitchenManager events
        if (KitchenManager.Instance != null)
        {
            KitchenManager.Instance.OnKitchenChanged += HandleKitchenChanged;
            if (KitchenManager.Instance.CurrentKitchenInstance != null)
            {
                HandleKitchenChanged(KitchenManager.Instance.CurrentKitchenInstance);
            }
        }
        else
        {
            // Alleen als er geen KitchenManager is, zoek naar een keuken in de scene
            FindAndHighlightActiveKitchen();
        }
    }

    private void OnDestroy()
    {
        if (KitchenManager.Instance != null)
        {
            KitchenManager.Instance.OnKitchenChanged -= HandleKitchenChanged;
        }
        ClearAllMarkers();

        if (generatedTopDownCamera != null)
        {
            Destroy(generatedTopDownCamera.gameObject);
        }
    }

    /// <summary>
    /// Initialiseert Canvas en Camera voor de UI.
    /// </summary>
    public void SetupDisplayAndCamera(Vector3? kitchenCenter = null)
    {
        // 1. Zoek of valideer Canvas
        if (display2Canvas == null)
        {
            Canvas[] allCanvases = FindObjectsByType<Canvas>();
            foreach (Canvas c in allCanvases)
            {
                if (c.targetDisplay == 1 || c.renderMode == RenderMode.WorldSpace)
                {
                    display2Canvas = c;
                    break;
                }
            }
        }

        if (display2Canvas != null)
        {
            canvasRect = display2Canvas.GetComponent<RectTransform>();

            if (markerContainer == null)
            {
                Transform existing = display2Canvas.transform.Find("MarkerContainer");
                if (existing != null)
                {
                    markerContainer = existing.GetComponent<RectTransform>();
                }
                else
                {
                    GameObject containerObj = new GameObject("MarkerContainer", typeof(RectTransform));
                    containerObj.transform.SetParent(display2Canvas.transform, false);
                    markerContainer = containerObj.GetComponent<RectTransform>();
                    markerContainer.anchorMin = Vector2.zero;
                    markerContainer.anchorMax = Vector2.one;
                    markerContainer.offsetMin = Vector2.zero;
                    markerContainer.offsetMax = Vector2.zero;
                }
            }
        }

        // 2. Zoek of valideer de Top-Down Camera voor Display 2
        if (topDownCamera == null)
        {
            Camera[] allCams = Camera.allCameras;

            // Zoek camera die specifiek Display 2 (index 1) rendert
            foreach (Camera cam in allCams)
            {
                if (cam.targetDisplay == 1)
                {
                    topDownCamera = cam;
                    break;
                }
            }

            // Zoek anders naar een camera met "top" in de naam
            if (topDownCamera == null)
            {
                foreach (Camera cam in allCams)
                {
                    if (cam.name.ToLower().Contains("top"))
                    {
                        topDownCamera = cam;
                        break;
                    }
                }
            }

            // Alleen als er echt geen Display 2 camera is, maak een fallback orthographic camera
            if (topDownCamera == null)
            {
                if (generatedTopDownCamera == null)
                {
                    GameObject camObj = new GameObject("_GeneratedTopDownCamera");
                    generatedTopDownCamera = camObj.AddComponent<Camera>();
                    generatedTopDownCamera.orthographic = true;
                    generatedTopDownCamera.orthographicSize = 4.5f;
                    generatedTopDownCamera.nearClipPlane = 0.1f;
                    generatedTopDownCamera.farClipPlane = 50f;
                    generatedTopDownCamera.clearFlags = CameraClearFlags.Depth;
                    generatedTopDownCamera.targetDisplay = 1;
                    generatedTopDownCamera.enabled = true;
                }

                Vector3 center = kitchenCenter ?? (KitchenManager.Instance?.spawnPoint != null ? KitchenManager.Instance.spawnPoint.position : transform.position);
                generatedTopDownCamera.transform.position = new Vector3(center.x, center.y + 8f, center.z);
                generatedTopDownCamera.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
                topDownCamera = generatedTopDownCamera;
            }
        }

        if (!hasLoggedSetup && display2Canvas != null && topDownCamera != null)
        {
            hasLoggedSetup = true;
            if (display2Canvas.renderMode == RenderMode.WorldSpace && display2Canvas.worldCamera == null)
            {
                display2Canvas.worldCamera = topDownCamera;
            }
            Debug.Log($"[KitchenTopDownDisplayManager] Setup gereed: Canvas='{display2Canvas.name}' (Mode: {display2Canvas.renderMode}), Camera='{topDownCamera.name}' (Display: {topDownCamera.targetDisplay})");
        }
    }

    /// <summary>
    /// Zoekt in de actieve scene naar een aanwezige keuken en plaatst direct lampjes.
    /// </summary>
    public void FindAndHighlightActiveKitchen()
    {
        GameObject activeKitchen = null;
        if (KitchenManager.Instance != null)
        {
            activeKitchen = KitchenManager.Instance.CurrentKitchenInstance;
            if (activeKitchen == null) return;
        }
        else
        {
            // Zoek in actieve scene naar actieve keukenobjecten
            GameObject[] rootObjects = UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetRootGameObjects();
            foreach (var go in rootObjects)
            {
                if (go.activeInHierarchy && go.name.ToLower().Contains("kitchen prefab"))
                {
                    activeKitchen = go;
                    break;
                }
            }
        }

        if (activeKitchen != null)
        {
            HandleKitchenChanged(activeKitchen);
        }
    }

    /// <summary>
    /// Wordt aangeroepen wanneer een keuken gespawned, gewisseld of geroteerd wordt.
    /// </summary>
    public void HandleKitchenChanged(GameObject newKitchen)
    {
        ClearAllMarkers();
        ClearCachedKitchenObjects();
        currentKitchen = newKitchen;

        if (newKitchen == null) return;

        SetupDisplayAndCamera(newKitchen.transform.position);

        if (markerContainer == null) return;

        // Positioneer optioneel gegenereerde camera boven deze keuken
        if (generatedTopDownCamera != null)
        {
            generatedTopDownCamera.transform.position = new Vector3(newKitchen.transform.position.x, newKitchen.transform.position.y + 8f, newKitchen.transform.position.z);
        }

        CacheKitchenObjects(newKitchen);

        if (!highlightOnlyNextStep || dimInactiveMarkers)
        {
            // Zoek alle unieke plekken van voorwerpen die in deze keuken-prefab liggen
            List<(Transform targetTransform, string label, Color color)> targets = FindTargetsInKitchen(newKitchen);

            // Maak voor elke unieke plek 1 knipperend lampje aan (zonder tekst)
            foreach (var item in targets)
            {
                CreateMarker(item.targetTransform, item.label, item.color, activeMarkers);
            }
        }

        if (highlightOnlyNextStep)
        {
            nextStepCheckTime = 0f;
            UpdateNextStepHighlights();
        }

        Debug.Log($"[KitchenTopDownDisplayManager] Keuken '{newKitchen.name}' gekoppeld (Volgende stap modus: {highlightOnlyNextStep}).");
    }

    private void ClearCachedKitchenObjects()
    {
        stoveTargets.Clear();
        cookFoodColliders.Clear();
        cuttingBoardTargets.Clear();
        fryerTargets.Clear();
        fridgeTargets.Clear();
        plateTargets.Clear();
        plateWatchers.Clear();
        kitchenIngredients.Clear();
        kitchenGrabbables.Clear();
        kitchenFriesObjects.Clear();
        currentStepTargets.Clear();
        activeStepTransformSet.Clear();
    }

    private void CacheKitchenObjects(GameObject kitchen)
    {
        // 1. Burners / Fornuizen via CookFood
        CookFood[] burners = kitchen.GetComponentsInChildren<CookFood>(true);
        foreach (CookFood burner in burners)
        {
            if (burner == null) continue;

            Collider col = burner.GetComponent<Collider>();
            if (col != null)
            {
                cookFoodColliders.Add(col);
            }

            Transform stoveRoot = FindAncestorByName(burner.transform, kitchen.transform, "stove", "oven");
            Transform target = stoveRoot != null ? stoveRoot : burner.transform;
            if (!stoveTargets.Contains(target))
            {
                stoveTargets.Add(target);
            }
        }

        // 2. Snijplanken via component
        CuttingBoard[] boards = kitchen.GetComponentsInChildren<CuttingBoard>(true);
        foreach (CuttingBoard board in boards)
        {
            if (board != null && !cuttingBoardTargets.Contains(board.transform))
            {
                cuttingBoardTargets.Add(board.transform);
            }
        }

        // 3. Borden via FoodPlate / PlateOrderWatcher (in keuken of vlakbij in de scene)
        FoodPlate[] plates = kitchen.GetComponentsInChildren<FoodPlate>(true);
        foreach (FoodPlate plate in plates)
        {
            if (plate != null && !plateTargets.Contains(plate.transform))
            {
                plateTargets.Add(plate.transform);
            }
        }

        PlateOrderWatcher[] watchers = kitchen.GetComponentsInChildren<PlateOrderWatcher>(true);
        foreach (PlateOrderWatcher watcher in watchers)
        {
            if (watcher == null) continue;
            if (!plateWatchers.Contains(watcher)) plateWatchers.Add(watcher);
            if (!plateTargets.Contains(watcher.transform)) plateTargets.Add(watcher.transform);
        }

        if (plateTargets.Count == 0)
        {
            PlateOrderWatcher[] sceneWatchers = FindObjectsByType<PlateOrderWatcher>();
            foreach (PlateOrderWatcher watcher in sceneWatchers)
            {
                if (watcher == null || !watcher.gameObject.activeInHierarchy) continue;
                if (Vector3.Distance(watcher.transform.position, kitchen.transform.position) <= 15f)
                {
                    if (!plateWatchers.Contains(watcher)) plateWatchers.Add(watcher);
                    if (!plateTargets.Contains(watcher.transform)) plateTargets.Add(watcher.transform);
                }
            }
        }

        // 4. Ingrediënten & grabbables
        IngredientDataChecker[] checkers = kitchen.GetComponentsInChildren<IngredientDataChecker>(true);
        foreach (IngredientDataChecker checker in checkers)
        {
            if (checker != null && !kitchenIngredients.Contains(checker))
            {
                kitchenIngredients.Add(checker);
            }
        }

        XRGrabInteractable[] grabs = kitchen.GetComponentsInChildren<XRGrabInteractable>(true);
        foreach (XRGrabInteractable grab in grabs)
        {
            if (grab != null && !kitchenGrabbables.Contains(grab))
            {
                kitchenGrabbables.Add(grab);
            }
        }

        // 5. Stations op naam (Fornuis, Snijplank, Frituur, Koelkast, Friet)
        Transform[] allTransforms = kitchen.GetComponentsInChildren<Transform>(true);
        foreach (Transform t in allTransforms)
        {
            if (t == null) continue;

            string lower = t.name.ToLower();
            if (lower.Contains("sm_bld") || lower.Contains("floor") || lower.Contains("wall") ||
                lower.Contains("counter_section") || lower.Contains("counter_end") || lower.Contains("counter_corner") ||
                lower.Contains("knife") || lower.Contains("friespile"))
            {
                continue;
            }

            if ((lower.Contains("stove") || lower.Contains("oven")) &&
                !lower.Contains("door") && !lower.Contains("tray") && !lower.Contains("burner"))
            {
                if (!stoveTargets.Contains(t)) stoveTargets.Add(t);
            }
            else if (lower.Contains("chopping") || lower.Contains("cutting") || lower.Contains("snijplank"))
            {
                if (!cuttingBoardTargets.Contains(t)) cuttingBoardTargets.Add(t);
            }
            else if ((lower.Contains("fryer") || lower.Contains("frituur")) && !lower.Contains("fryer_net") && !lower.Contains("grease") && !lower.Contains("mesh"))
            {
                if (!fryerTargets.Contains(t)) fryerTargets.Add(t);
            }
            else if ((lower.Contains("fridge") || lower.Contains("freezer") || lower.Contains("koelkast")) && !lower.Contains("door") && !lower.Contains("glass"))
            {
                if (!fridgeTargets.Contains(t)) fridgeTargets.Add(t);
            }
            else if ((lower.Contains("frie") || lower.Contains("fry")) && !lower.Contains("fryer"))
            {
                if (!kitchenFriesObjects.Contains(t)) kitchenFriesObjects.Add(t);
            }
        }
    }

    private static Transform FindAncestorByName(Transform start, Transform rootLimit, params string[] keywords)
    {
        Transform current = start;
        while (current != null)
        {
            string lower = current.name.ToLower();
            foreach (string kw in keywords)
            {
                if (lower.Contains(kw)) return current;
            }
            if (current == rootLimit) break;
            current = current.parent;
        }
        return null;
    }

    /// <summary>
    /// Bepaalt wat op dit moment moet oplichten op Display 2 en werkt de markers bij.
    /// </summary>
    private void UpdateNextStepHighlights()
    {
        currentStepTargets.Clear();
        activeStepTransformSet.Clear();

        DetermineNextStepTargets(currentStepTargets);

        foreach (var st in currentStepTargets)
        {
            if (st.target != null)
            {
                activeStepTransformSet.Add(st.target);
            }
        }

        if (dimInactiveMarkers)
        {
            // Markeer overzicht-markers als gedimd tenzij ze het actieve doel zijn
            foreach (var m in activeMarkers)
            {
                m.isDimmed = (m.targetTransform == null || !activeStepTransformSet.Contains(m.targetTransform));
            }
        }

        // Synchroniseer dynamicStepMarkers voor alle actieve doelen (die niet al via activeMarkers getoond worden)
        // Verwijder markers waarvan het target niet meer actief is
        for (int i = dynamicStepMarkers.Count - 1; i >= 0; i--)
        {
            ActiveMarker m = dynamicStepMarkers[i];
            if (m.targetTransform == null || !activeStepTransformSet.Contains(m.targetTransform))
            {
                if (m.markerGameObject != null) Destroy(m.markerGameObject);
                dynamicStepMarkers.RemoveAt(i);
            }
        }

        foreach (var st in currentStepTargets)
        {
            if (st.target == null) continue;

            // Als dimInactiveMarkers aan staat en een overview marker al naar dit exacte target wijst, kleur die bij
            bool handledByOverview = false;
            if (dimInactiveMarkers)
            {
                foreach (var om in activeMarkers)
                {
                    if (om.targetTransform == st.target)
                    {
                        om.baseColor = st.color;
                        om.isDimmed = false;
                        handledByOverview = true;
                        break;
                    }
                }
            }

            if (handledByOverview) continue;

            ActiveMarker existing = null;
            foreach (var dm in dynamicStepMarkers)
            {
                if (dm.targetTransform == st.target)
                {
                    existing = dm;
                    break;
                }
            }

            if (existing != null)
            {
                existing.baseColor = st.color;
                existing.isDimmed = false;
            }
            else
            {
                CreateMarker(st.target, st.label, st.color, dynamicStepMarkers);
            }
        }
    }

    private void DetermineNextStepTargets(List<StepTarget> results)
    {
        if (currentKitchen == null) return;

        // 1. Kijk eerst of de speler iets vastheeft in de hand(en)
        List<XRGrabInteractable> heldItems = FindHeldGrabbables();
        if (heldItems.Count > 0)
        {
            foreach (XRGrabInteractable held in heldItems)
            {
                AddStepForHeldItem(held, results);
            }

            if (results.Count > 0) return;
        }

        // 2. Handen zijn leeg: controleer of er een burger op het fornuis ligt te bakken (of klaar is!)
        if (TryGetStoveCookingTarget(out StepTarget stoveOrCookedTarget))
        {
            results.Add(stoveOrCookedTarget);
            return;
        }

        // 3. Kijk naar de actieve order en licht het eerstvolgende ontbrekende ingrediënt op
        if (TryGetNextOrderIngredientTarget(out StepTarget orderTarget))
        {
            results.Add(orderTarget);
            return;
        }
    }

    private List<XRGrabInteractable> FindHeldGrabbables()
    {
        var held = new List<XRGrabInteractable>();

        for (int i = 0; i < kitchenGrabbables.Count; i++)
        {
            XRGrabInteractable grab = kitchenGrabbables[i];
            if (grab != null && grab.gameObject.activeInHierarchy && IsHeldByPlayer(grab))
            {
                held.Add(grab);
            }
        }

        if (held.Count == 0)
        {
            XRGrabInteractable[] allGrabs = FindObjectsByType<XRGrabInteractable>();
            for (int i = 0; i < allGrabs.Length; i++)
            {
                XRGrabInteractable grab = allGrabs[i];
                if (grab != null && grab.gameObject.activeInHierarchy && IsHeldByPlayer(grab) && !held.Contains(grab))
                {
                    held.Add(grab);
                }
            }
        }

        return held;
    }

    private static bool IsHeldByPlayer(XRGrabInteractable grab)
    {
        if (grab == null || !grab.isSelected) return false;

        var interactors = grab.interactorsSelecting;
        for (int i = 0; i < interactors.Count; i++)
        {
            IXRSelectInteractor interactor = interactors[i];
            if (interactor != null && !(interactor is XRSocketInteractor))
            {
                return true;
            }
        }
        return false;
    }

    private void AddStepForHeldItem(XRGrabInteractable held, List<StepTarget> results)
    {
        if (held == null) return;

        IngredientDataChecker checker = held.GetComponent<IngredientDataChecker>();
        string lower = held.gameObject.name.ToLower();
        int ingredientId = (checker != null && checker.ingredientData != null)
            ? checker.ingredientData.Ingedient
            : GuessIngredientIdFromName(lower);
        float edible = (checker != null && checker.ingredientData != null)
            ? checker.ingredientData.edible
            : 100f;
        bool needsCutting = (checker != null && checker.ingredientData != null &&
                             checker.ingredientData.isCutable && !checker.ingredientData.onCuttingBoard);

        // A. Burger vast: rauw -> Fornuis, gaar -> Bord/Broodje, verbrand -> nieuwe rauwe Burger
        if (ingredientId == 2)
        {
            if (edible < 100f)
            {
                Transform stove = GetClosestTransform(stoveTargets, held.transform.position);
                if (stove != null)
                {
                    AddUniqueStepTarget(results, stove, "Fornuis", new Color(1f, 0.45f, 0.1f));
                }
                return;
            }
            else if (edible < 200f)
            {
                AddAssemblyTarget(held.transform, isBottomBun: false, results);
                return;
            }
            else
            {
                Transform freshBurger = FindBestIngredientTransform(2, held.transform.position, preferCooked: false, exclude: new HashSet<GameObject> { held.gameObject });
                if (freshBurger != null)
                {
                    AddUniqueStepTarget(results, freshBurger, "Burger", new Color(0.8f, 0.35f, 0.15f));
                }
                else
                {
                    Transform fridge = GetClosestTransform(fridgeTargets, held.transform.position);
                    if (fridge != null) AddUniqueStepTarget(results, fridge, "Koelkast", new Color(0.6f, 0.85f, 1f));
                }
                return;
            }
        }

        // B. Moet eerst gesneden worden -> Snijplank
        if (needsCutting)
        {
            Transform board = GetClosestTransform(cuttingBoardTargets, held.transform.position);
            if (board != null)
            {
                AddUniqueStepTarget(results, board, "Snijplank", new Color(0.85f, 0.65f, 0.45f));
                return;
            }
        }

        // C. Rauwe friet / frituurmandje -> Frituur
        if ((ingredientId == 7 && edible < 100f) || lower.Contains("fryer_net"))
        {
            Transform fryer = GetClosestTransform(fryerTargets, held.transform.position);
            if (fryer != null)
            {
                AddUniqueStepTarget(results, fryer, "Frituur", new Color(1f, 0.6f, 0.2f));
                return;
            }
        }

        // D. Onderbroodje of ander klaar ingrediënt -> Bord of actieve broodje-stapel
        bool isBottomBun = (ingredientId == 6 && lower.Contains("bottom"));
        AddAssemblyTarget(held.transform, isBottomBun, results);
    }

    private void AddAssemblyTarget(Transform heldTransform, bool isBottomBun, List<StepTarget> results)
    {
        Vector3 refPos = heldTransform != null ? heldTransform.position : GetPlayerReferencePosition();

        // 1. Als er een FoodPlate / PlateOrderWatcher is -> licht het Bord op
        Transform plate = GetClosestTransform(plateTargets, refPos);
        if (plate != null)
        {
            AddUniqueStepTarget(results, plate, "Bord", new Color(0.4f, 0.9f, 1f));
            return;
        }

        // 2. Voor toppings / gare burger / bovenbroodje: zoek een bestaand broodje-stapeltje met open socket
        if (!isBottomBun)
        {
            Transform stackTop = FindActiveBurgerStackTarget(heldTransform, refPos);
            if (stackTop != null)
            {
                AddUniqueStepTarget(results, stackTop, "Stapel", new Color(0.4f, 0.9f, 1f));
                return;
            }
        }

        // 3. Fallback: Snijplank / werkplek
        Transform board = GetClosestTransform(cuttingBoardTargets, refPos);
        if (board != null)
        {
            AddUniqueStepTarget(results, board, "Snijplank", new Color(0.4f, 0.9f, 1f));
        }
    }

    private Transform FindActiveBurgerStackTarget(Transform excludeTransform, Vector3 refPos)
    {
        Transform bestBase = null;
        int bestChainLength = -1;
        float bestDist = float.MaxValue;

        foreach (IngredientDataChecker checker in kitchenIngredients)
        {
            if (checker == null || !checker.gameObject.activeInHierarchy) continue;
            if (checker.transform == excludeTransform) continue;
            if (checker.ingredientData == null || checker.ingredientData.Ingedient != 6) continue;

            // Voorkeur voor BottomBun als basis van de stapel
            string lower = checker.gameObject.name.ToLower();
            if (!lower.Contains("bottom")) continue;

            XRGrabInteractable grab = checker.GetComponent<XRGrabInteractable>();
            if (grab != null && IsHeldByPlayer(grab)) continue;

            Transform topOfChain = WalkSocketChainTop(checker.transform, out int chainLen);
            if (topOfChain == excludeTransform) continue;

            float dist = Vector3.Distance(checker.transform.position, refPos);
            if (chainLen > bestChainLength || (chainLen == bestChainLength && dist < bestDist))
            {
                bestChainLength = chainLen;
                bestDist = dist;
                bestBase = topOfChain;
            }
        }

        return bestBase;
    }

    private static Transform WalkSocketChainTop(Transform baseTransform, out int length)
    {
        length = 1;
        Transform current = baseTransform;
        var visited = new HashSet<Transform> { current };

        while (current != null)
        {
            XRSocketInteractor socket = current.GetComponentInChildren<XRSocketInteractor>();
            if (socket != null && socket.hasSelection && socket.firstInteractableSelected != null)
            {
                Transform next = socket.firstInteractableSelected.transform;
                if (next != null && !visited.Contains(next))
                {
                    visited.Add(next);
                    current = next;
                    length++;
                    continue;
                }
            }
            break;
        }

        return current;
    }

    private bool TryGetStoveCookingTarget(out StepTarget stepTarget)
    {
        stepTarget = default;
        StepTarget? cookingStove = null;

        for (int i = 0; i < kitchenIngredients.Count; i++)
        {
            IngredientDataChecker checker = kitchenIngredients[i];
            if (checker == null || !checker.gameObject.activeInHierarchy || checker.ingredientData == null) continue;
            if (checker.ingredientData.Ingedient != 2) continue;

            XRGrabInteractable grab = checker.GetComponent<XRGrabInteractable>();
            if (grab != null && IsHeldByPlayer(grab)) continue;

            if (!IsObjectOnStove(checker.transform.position)) continue;

            // Als de burger gaar is (>= 100 en < 200): licht de gare burger zelf op zodat de speler hem pakt!
            if (checker.ingredientData.edible >= 100f && checker.ingredientData.edible < 200f)
            {
                stepTarget = new StepTarget
                {
                    target = checker.transform,
                    label = "Burger",
                    color = new Color(0.25f, 1f, 0.35f)
                };
                return true;
            }

            // Als de burger nog rauw op het fornuis ligt te bakken: houd het fornuis opgelicht
            if (checker.ingredientData.edible < 100f && !cookingStove.HasValue)
            {
                Transform stove = GetClosestTransform(stoveTargets, checker.transform.position) ?? checker.transform;
                cookingStove = new StepTarget
                {
                    target = stove,
                    label = "Fornuis",
                    color = new Color(1f, 0.45f, 0.1f)
                };
            }
        }

        if (cookingStove.HasValue)
        {
            stepTarget = cookingStove.Value;
            return true;
        }

        return false;
    }

    private bool IsObjectOnStove(Vector3 worldPos)
    {
        for (int i = 0; i < cookFoodColliders.Count; i++)
        {
            Collider col = cookFoodColliders[i];
            if (col == null || !col.gameObject.activeInHierarchy) continue;

            Bounds expanded = col.bounds;
            expanded.Expand(new Vector3(0.15f, 0.4f, 0.15f));
            if (expanded.Contains(worldPos))
            {
                return true;
            }
        }

        // Fallback op afstand als er geen collider gevonden is
        for (int i = 0; i < stoveTargets.Count; i++)
        {
            Transform stove = stoveTargets[i];
            if (stove == null || !stove.gameObject.activeInHierarchy) continue;

            float xzDist = Vector2.Distance(
                new Vector2(worldPos.x, worldPos.z),
                new Vector2(stove.position.x, stove.position.z));
            if (xzDist <= 0.9f && Mathf.Abs(worldPos.y - stove.position.y) <= 1.6f)
            {
                return true;
            }
        }

        return false;
    }

    private bool TryGetNextOrderIngredientTarget(out StepTarget stepTarget)
    {
        stepTarget = default;

        List<int> required = GetCurrentOrderIngredients();
        var placedObjects = new HashSet<GameObject>();
        var remaining = new List<int>(required);

        // 1. Verwijder ingrediënten die al op het bord liggen
        for (int i = 0; i < plateWatchers.Count; i++)
        {
            PlateOrderWatcher watcher = plateWatchers[i];
            if (watcher == null) continue;

            var onPlate = watcher.CurrentIngredients;
            for (int j = 0; j < onPlate.Count; j++)
            {
                remaining.Remove(onPlate[j]);
            }

            var objs = watcher.ObjectsOnPlate;
            for (int j = 0; j < objs.Count; j++)
            {
                if (objs[j] != null) placedObjects.Add(objs[j]);
            }
        }

        // 2. Verwijder ingrediënten die al in een broodje-socket-stapel zitten
        CollectSocketStackedIngredients(placedObjects, remaining);

        Vector3 playerPos = GetPlayerReferencePosition();

        // 3. Als er nog ontbrekende ingrediënten in de order zijn, licht het eerste beschikbare ingrediënt op
        if (remaining.Count > 0)
        {
            int remainingBuns = 0;
            for (int i = 0; i < remaining.Count; i++)
            {
                if (remaining[i] == 6) remainingBuns++;
            }

            for (int i = 0; i < remaining.Count; i++)
            {
                int neededId = remaining[i];
                bool preferBottom = (neededId == 6 && remainingBuns >= 2);
                bool preferTop = (neededId == 6 && remainingBuns == 1);

                Transform target = FindBestIngredientTransform(
                    neededId,
                    playerPos,
                    preferCooked: (neededId == 2),
                    exclude: placedObjects,
                    preferBottomBun: preferBottom,
                    preferTopBun: preferTop);

                if (target != null)
                {
                    IngredientDataChecker checker = target.GetComponent<IngredientDataChecker>();
                    string label = GetFriendlyIngredientName(target.gameObject.name, checker != null ? checker.ingredientData : null);
                    Color color = GetColorForIngredient(label, checker != null ? checker.ingredientData : null);

                    stepTarget = new StepTarget
                    {
                        target = target,
                        label = label,
                        color = color
                    };
                    return true;
                }
            }
        }

        // 4. Als alle ingrediënten verzameld zijn (of niet als specifiek type gevonden): licht Bord / Stapel op
        Transform plate = GetClosestTransform(plateTargets, playerPos);
        if (plate != null)
        {
            stepTarget = new StepTarget
            {
                target = plate,
                label = "Bord",
                color = new Color(0.4f, 0.9f, 1f)
            };
            return true;
        }

        Transform stack = FindActiveBurgerStackTarget(null, playerPos);
        if (stack != null)
        {
            stepTarget = new StepTarget
            {
                target = stack,
                label = "Stapel",
                color = new Color(0.4f, 0.9f, 1f)
            };
            return true;
        }

        return false;
    }

    private void CollectSocketStackedIngredients(HashSet<GameObject> placedObjects, List<int> remaining)
    {
        foreach (IngredientDataChecker checker in kitchenIngredients)
        {
            if (checker == null || !checker.gameObject.activeInHierarchy || checker.ingredientData == null) continue;
            if (checker.ingredientData.Ingedient != 6) continue;
            if (!checker.gameObject.name.ToLower().Contains("bottom")) continue;

            XRSocketInteractor baseSocket = checker.GetComponentInChildren<XRSocketInteractor>();
            if (baseSocket == null || !baseSocket.hasSelection) continue;

            Transform current = checker.transform;
            var visited = new HashSet<Transform>();
            while (current != null && !visited.Contains(current))
            {
                visited.Add(current);
                if (!placedObjects.Contains(current.gameObject))
                {
                    placedObjects.Add(current.gameObject);
                    IngredientDataChecker itemChecker = current.GetComponent<IngredientDataChecker>();
                    if (itemChecker != null && itemChecker.ingredientData != null)
                    {
                        remaining.Remove(itemChecker.ingredientData.Ingedient);
                    }
                }

                XRSocketInteractor socket = current.GetComponentInChildren<XRSocketInteractor>();
                if (socket != null && socket.hasSelection && socket.firstInteractableSelected != null)
                {
                    current = socket.firstInteractableSelected.transform;
                }
                else
                {
                    break;
                }
            }
        }
    }

    private List<int> GetCurrentOrderIngredients()
    {
        if (OrderStatusBoard.Instance != null && OrderStatusBoard.Instance.CurrentOrder != null &&
            OrderStatusBoard.Instance.CurrentOrder.ingredientIndexes != null &&
            OrderStatusBoard.Instance.CurrentOrder.ingredientIndexes.Count > 0)
        {
            return OrderStatusBoard.Instance.CurrentOrder.ingredientIndexes;
        }

        if (OrderManager.orderManager != null && OrderManager.orderManager.orderIngredients != null)
        {
            return OrderManager.orderManager.orderIngredients;
        }

        return new List<int>();
    }

    private Transform FindBestIngredientTransform(
        int ingredientId,
        Vector3 referencePos,
        bool preferCooked,
        HashSet<GameObject> exclude = null,
        bool preferBottomBun = false,
        bool preferTopBun = false)
    {
        Transform best = null;
        float bestScore = float.MaxValue;

        if (ingredientId == 7 && kitchenFriesObjects.Count > 0)
        {
            for (int i = 0; i < kitchenFriesObjects.Count; i++)
            {
                Transform t = kitchenFriesObjects[i];
                if (t == null || !t.gameObject.activeInHierarchy) continue;
                if (exclude != null && exclude.Contains(t.gameObject)) continue;

                float dist = Vector3.Distance(t.position, referencePos);
                if (dist < bestScore)
                {
                    bestScore = dist;
                    best = t;
                }
            }
        }

        for (int i = 0; i < kitchenIngredients.Count; i++)
        {
            IngredientDataChecker checker = kitchenIngredients[i];
            if (checker == null || !checker.gameObject.activeInHierarchy || checker.ingredientData == null) continue;
            if (checker.ingredientData.Ingedient != ingredientId) continue;
            if (exclude != null && exclude.Contains(checker.gameObject)) continue;
            if (checker.ingredientData.edible >= 200f) continue; // Sla verbrande items over

            float score = Vector3.Distance(checker.transform.position, referencePos);
            string lower = checker.gameObject.name.ToLower();

            if (preferCooked && checker.ingredientData.edible >= 100f)
            {
                score -= 100f;
            }
            if (preferBottomBun && lower.Contains("bottom"))
            {
                score -= 50f;
            }
            if (preferTopBun && lower.Contains("top"))
            {
                score -= 50f;
            }

            if (score < bestScore)
            {
                bestScore = score;
                best = checker.transform;
            }
        }

        return best;
    }

    private Vector3 GetPlayerReferencePosition()
    {
        Camera[] cams = Camera.allCameras;
        for (int i = 0; i < cams.Length; i++)
        {
            Camera cam = cams[i];
            if (cam != null && cam != topDownCamera && cam.targetDisplay == 0)
            {
                return cam.transform.position;
            }
        }

        return currentKitchen != null ? currentKitchen.transform.position : transform.position;
    }

    private static Transform GetClosestTransform(List<Transform> candidates, Vector3 referencePos)
    {
        Transform best = null;
        float bestDist = float.MaxValue;

        for (int i = 0; i < candidates.Count; i++)
        {
            Transform t = candidates[i];
            if (t == null || !t.gameObject.activeInHierarchy) continue;

            float d = Vector3.Distance(t.position, referencePos);
            if (d < bestDist)
            {
                bestDist = d;
                best = t;
            }
        }

        return best;
    }

    private static void AddUniqueStepTarget(List<StepTarget> list, Transform target, string label, Color color)
    {
        if (target == null) return;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].target == target) return;
        }
        list.Add(new StepTarget { target = target, label = label, color = color });
    }

    private static int GuessIngredientIdFromName(string lower)
    {
        if (lower.Contains("ham") || lower.Contains("bacon")) return 0;
        if (lower.Contains("cheese") || lower.Contains("kaas")) return 1;
        if (lower.Contains("burger") || lower.Contains("meat") || lower.Contains("vlees")) return 2;
        if (lower.Contains("lettuce") || lower.Contains("sla")) return 3;
        if (lower.Contains("tomato") || lower.Contains("tomaat")) return 4;
        if (lower.Contains("cucumber") || lower.Contains("pickle") || lower.Contains("komkommer")) return 5;
        if (lower.Contains("bun") || lower.Contains("brood")) return 6;
        if (lower.Contains("frie") || lower.Contains("fry")) return 7;
        return -1;
    }

    /// <summary>
    /// Voegt een doeltarget alleen toe als er nog niet al een lampje van hetzelfde type op die plek (< minGroupingDistance) staat.
    /// Zorgt dat bijv. 6 broodjes op 1 stapel/schaal maar 1 lampje krijgen.
    /// </summary>
    private void TryAddTarget(List<(Transform targetTransform, string label, Color color)> list, Transform target, string label, Color color)
    {
        if (target == null) return;

        Vector3 targetPos = target.position;
        foreach (var existing in list)
        {
            if (existing.targetTransform == null) continue;

            if (existing.label == label)
            {
                float dist = Vector3.Distance(existing.targetTransform.position, targetPos);
                if (dist < minGroupingDistance)
                {
                    // Er staat al een lampje voor dit type op deze plek
                    return;
                }
            }
        }

        list.Add((target, label, color));
    }

    /// <summary>
    /// Scant de keuken-prefab grondig naar alle aanwezige ingrediënten en stations met automatische afstandsgroepering.
    /// </summary>
    private List<(Transform targetTransform, string label, Color color)> FindTargetsInKitchen(GameObject kitchen)
    {
        var result = new List<(Transform targetTransform, string label, Color color)>();
        var foundTransforms = new HashSet<Transform>();

        // 1. Zoek expliciete KitchenMarkerTarget componenten
        KitchenMarkerTarget[] explicitTargets = kitchen.GetComponentsInChildren<KitchenMarkerTarget>(true);
        foreach (var target in explicitTargets)
        {
            if (target != null && target.isHighlighted && !foundTransforms.Contains(target.transform))
            {
                TryAddTarget(result, target.transform, target.labelName, target.markerColor);
                foundTransforms.Add(target.transform);
            }
        }

        if (!autoDetectKitchenObjects) return result;

        // 2. Zoek alle ingrediënten met IngredientDataChecker (de voorwerpen die in de prefab liggen)
        IngredientDataChecker[] checkers = kitchen.GetComponentsInChildren<IngredientDataChecker>(true);
        foreach (var checker in checkers)
        {
            if (checker == null || foundTransforms.Contains(checker.transform)) continue;

            string label = GetFriendlyIngredientName(checker.gameObject.name, checker.ingredientData);
            Color color = GetColorForIngredient(label, checker.ingredientData);

            TryAddTarget(result, checker.transform, label, color);
            foundTransforms.Add(checker.transform);
        }

        // 3. Zoek het bord (FoodPlate)
        FoodPlate[] plates = kitchen.GetComponentsInChildren<FoodPlate>(true);
        foreach (var plate in plates)
        {
            if (plate != null && !foundTransforms.Contains(plate.transform))
            {
                TryAddTarget(result, plate.transform, "Bord", new Color(0.4f, 0.9f, 1f));
                foundTransforms.Add(plate.transform);
            }
        }

        // 4. Zoek apparaten en losse voorwerpen op naam in de prefab
        Transform[] allTransforms = kitchen.GetComponentsInChildren<Transform>(true);
        foreach (Transform t in allTransforms)
        {
            if (t == null || foundTransforms.Contains(t)) continue;

            string lower = t.name.ToLower();

            // Sla muren, vloeren, counters en sub-onderdelen over
            if (lower.Contains("sm_bld") || lower.Contains("floor") || lower.Contains("wall") ||
                lower.Contains("counter_section") || lower.Contains("counter_end") || lower.Contains("counter_corner") ||
                lower.Contains("knife") || lower.Contains("fryer_net") || lower.Contains("friespile"))
            {
                continue;
            }

            if (lower.Contains("stove") || lower.Contains("oven"))
            {
                TryAddTarget(result, t, "Fornuis", new Color(1f, 0.45f, 0.1f));
                foundTransforms.Add(t);
            }
            else if (lower.Contains("chopping") || lower.Contains("cutting") || lower.Contains("snijplank"))
            {
                TryAddTarget(result, t, "Snijplank", new Color(0.85f, 0.65f, 0.45f));
                foundTransforms.Add(t);
            }
            else if (lower.Contains("fryer") || lower.Contains("frituur"))
            {
                TryAddTarget(result, t, "Frituur", new Color(1f, 0.6f, 0.2f));
                foundTransforms.Add(t);
            }
            else if (lower.Contains("fridge") || lower.Contains("freezer") || lower.Contains("koelkast"))
            {
                TryAddTarget(result, t, "Koelkast", new Color(0.6f, 0.85f, 1f));
                foundTransforms.Add(t);
            }
            else if (lower.Contains("burger") || lower.Contains("meat") || lower.Contains("vlees"))
            {
                TryAddTarget(result, t, "Burger", new Color(0.8f, 0.35f, 0.15f));
                foundTransforms.Add(t);
            }
            else if (lower.Contains("cheese") || lower.Contains("kaas"))
            {
                TryAddTarget(result, t, "Kaas", new Color(1f, 0.9f, 0.1f));
                foundTransforms.Add(t);
            }
            else if (lower.Contains("lettuce") || lower.Contains("sla"))
            {
                TryAddTarget(result, t, "Sla", new Color(0.2f, 0.95f, 0.2f));
                foundTransforms.Add(t);
            }
            else if (lower.Contains("bun") || lower.Contains("brood"))
            {
                TryAddTarget(result, t, "Brood", new Color(0.9f, 0.65f, 0.3f));
                foundTransforms.Add(t);
            }
            else if (lower.Contains("tomato") || lower.Contains("tomaat"))
            {
                TryAddTarget(result, t, "Tomaat", new Color(1f, 0.2f, 0.2f));
                foundTransforms.Add(t);
            }
            else if (lower.Contains("cucumber") || lower.Contains("pickle") || lower.Contains("komkommer"))
            {
                TryAddTarget(result, t, "Komkommer", new Color(0.3f, 0.85f, 0.4f));
                foundTransforms.Add(t);
            }
            else if (lower.Contains("ham") || lower.Contains("bacon"))
            {
                TryAddTarget(result, t, "Ham", new Color(0.95f, 0.4f, 0.55f));
                foundTransforms.Add(t);
            }
        }

        return result;
    }

    private string GetFriendlyIngredientName(string rawName, IngredientData data)
    {
        if (data != null)
        {
            switch (data.Ingedient)
            {
                case 0: return "Ham";
                case 1: return "Kaas";
                case 2: return "Burger";
                case 3: return "Sla";
                case 4: return "Tomaat";
                case 5: return "Komkommer";
                case 6: return "Brood";
                case 7: return "Friet";
            }
        }

        string l = rawName.ToLower();
        if (l.Contains("cheese") || l.Contains("kaas")) return "Kaas";
        if (l.Contains("burger") || l.Contains("meat") || l.Contains("vlees")) return "Burger";
        if (l.Contains("lettuce") || l.Contains("sla")) return "Sla";
        if (l.Contains("bun") || l.Contains("brood")) return "Brood";
        if (l.Contains("tomato") || l.Contains("tomaat")) return "Tomaat";
        if (l.Contains("cucumber") || l.Contains("pickle") || l.Contains("komkommer")) return "Komkommer";
        if (l.Contains("ham") || l.Contains("bacon")) return "Ham";
        if (l.Contains("frie") || l.Contains("fry")) return "Friet";

        return rawName.Replace("(Clone)", "").Replace(" Variant", "").Trim();
    }

    private Color GetColorForIngredient(string label, IngredientData data)
    {
        if (data != null)
        {
            switch (data.Ingedient)
            {
                case 0: return new Color(0.95f, 0.4f, 0.55f); // Ham: roze
                case 1: return new Color(1f, 0.9f, 0.1f);      // Kaas: geel
                case 2: return new Color(0.8f, 0.35f, 0.15f); // Burger: bruin
                case 3: return new Color(0.2f, 0.95f, 0.2f);  // Sla: frisgroen
                case 4: return new Color(1f, 0.2f, 0.2f);      // Tomaat: helderrood
                case 5: return new Color(0.3f, 0.85f, 0.4f);  // Komkommer: groen
                case 6: return new Color(0.9f, 0.65f, 0.3f);  // Brood: goudbruin
                case 7: return new Color(1f, 0.8f, 0.2f);      // Friet: goudgeel
            }
        }

        string l = label.ToLower();
        if (l.Contains("kaas") || l.Contains("cheese")) return new Color(1f, 0.9f, 0.1f);
        if (l.Contains("burger") || l.Contains("meat")) return new Color(0.8f, 0.35f, 0.15f);
        if (l.Contains("sla") || l.Contains("lettuce")) return new Color(0.2f, 0.95f, 0.2f);
        if (l.Contains("brood") || l.Contains("bun")) return new Color(0.9f, 0.65f, 0.3f);
        if (l.Contains("tomaat") || l.Contains("tomato")) return new Color(1f, 0.2f, 0.2f);
        if (l.Contains("komkommer") || l.Contains("cucumber")) return new Color(0.3f, 0.85f, 0.4f);
        if (l.Contains("ham")) return new Color(0.95f, 0.4f, 0.55f);
        if (l.Contains("friet") || l.Contains("frie")) return new Color(1f, 0.8f, 0.2f);

        return Color.yellow;
    }

    /// <summary>
    /// Maakt een knipperend lampje UI-element aan in de container.
    /// </summary>
    private void CreateMarker(Transform target, string label, Color color, List<ActiveMarker> targetList)
    {
        GameObject markerObj;
        Image mainImg = null;
        Image glowImg = null;

        if (uiMarkerPrefab != null)
        {
            markerObj = Instantiate(uiMarkerPrefab, markerContainer);
            mainImg = markerObj.GetComponent<Image>() ?? markerObj.GetComponentInChildren<Image>();

            // Verberg eventuele teksten in een custom prefab ("en der mag geen tekst bij")
            Text[] txts = markerObj.GetComponentsInChildren<Text>(true);
            foreach (var t in txts) t.gameObject.SetActive(false);
        }
        else
        {
            markerObj = CreateDefaultLampjeObject(label, color, out mainImg, out glowImg);
            markerObj.transform.SetParent(markerContainer, false);
        }

        RectTransform rTransform = markerObj.GetComponent<RectTransform>();

        targetList.Add(new ActiveMarker
        {
            targetTransform = target,
            markerGameObject = markerObj,
            rectTransform = rTransform,
            mainImage = mainImg,
            glowImage = glowImg,
            baseColor = color,
            isDimmed = false
        });
    }

    private static Sprite GetOrCreateCircleSprite()
    {
        if (cachedCircleSprite != null) return cachedCircleSprite;

        int size = 64;
        Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = "Proc_CircleSprite",
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp
        };

        float center = (size - 1) * 0.5f;
        float radius = size * 0.5f - 1.5f;

        Color[] colors = new Color[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dist = Vector2.Distance(new Vector2(x, y), new Vector2(center, center));
                float alpha = Mathf.Clamp01((radius - dist) / 1.5f);
                colors[y * size + x] = new Color(1f, 1f, 1f, alpha);
            }
        }

        tex.SetPixels(colors);
        tex.Apply();

        cachedCircleSprite = Sprite.Create(tex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f);
        return cachedCircleSprite;
    }

    /// <summary>
    /// Genereert een mooi knipperend rond lampje met gloed (zonder enige tekst).
    /// </summary>
    private GameObject CreateDefaultLampjeObject(string label, Color color, out Image mainImg, out Image glowImg)
    {
        Sprite circleSprite = GetOrCreateCircleSprite();

        // 1. Root object
        GameObject root = new GameObject($"Lampje_{label}", typeof(RectTransform));
        RectTransform rootRt = root.GetComponent<RectTransform>();
        rootRt.sizeDelta = new Vector2(34f, 34f);

        // 2. Glow ring (buitenste pulserende gloed)
        GameObject glowObj = new GameObject("Glow", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        glowObj.transform.SetParent(root.transform, false);
        RectTransform glowRt = glowObj.GetComponent<RectTransform>();
        glowRt.sizeDelta = new Vector2(50f, 50f);
        glowImg = glowObj.GetComponent<Image>();
        if (circleSprite != null) glowImg.sprite = circleSprite;
        glowImg.color = new Color(color.r, color.g, color.b, 0.35f);

        // 3. Hoofd lampje (heldere kern van het lichtje)
        GameObject coreObj = new GameObject("Core", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        coreObj.transform.SetParent(root.transform, false);
        RectTransform coreRt = coreObj.GetComponent<RectTransform>();
        coreRt.sizeDelta = new Vector2(26f, 26f);
        mainImg = coreObj.GetComponent<Image>();
        if (circleSprite != null) mainImg.sprite = circleSprite;
        mainImg.color = color;

        // GEEN tekstlabel aanwezig ("en der mag geen tekst bij")

        return root;
    }

    private void LateUpdate()
    {
        if (display2Canvas == null || canvasRect == null) return;

        // Als er nog geen keuken gekoppeld is, zoek alsnog een actieve keuken
        if (currentKitchen == null)
        {
            FindAndHighlightActiveKitchen();
            if (currentKitchen == null) return;
        }

        if (highlightOnlyNextStep && Time.time >= nextStepCheckTime)
        {
            nextStepCheckTime = Time.time + Mathf.Max(0.02f, stepRefreshInterval);
            UpdateNextStepHighlights();
        }

        // Bereken pulserende knipperwaarde
        float sinPulse = (Mathf.Sin(Time.time * blinkSpeed) + 1.0f) * 0.5f;
        float currentScale = Mathf.Lerp(minScale, maxScale, sinPulse);
        float currentAlpha = Mathf.Lerp(minAlpha, maxAlpha, sinPulse);

        bool isWorldSpace = (display2Canvas.renderMode == RenderMode.WorldSpace);
        Camera camForCanvas = isWorldSpace ? topDownCamera : null;

        float pixelWidth = (topDownCamera != null && topDownCamera.pixelWidth > 0) ? topDownCamera.pixelWidth : Screen.width;
        float pixelHeight = (topDownCamera != null && topDownCamera.pixelHeight > 0) ? topDownCamera.pixelHeight : Screen.height;

        UpdateMarkerList(activeMarkers, sinPulse, currentScale, currentAlpha, camForCanvas, pixelWidth, pixelHeight);
        UpdateMarkerList(dynamicStepMarkers, sinPulse, currentScale, currentAlpha, camForCanvas, pixelWidth, pixelHeight);
    }

    private void UpdateMarkerList(
        List<ActiveMarker> markers,
        float sinPulse,
        float currentScale,
        float currentAlpha,
        Camera camForCanvas,
        float pixelWidth,
        float pixelHeight)
    {
        for (int i = markers.Count - 1; i >= 0; i--)
        {
            ActiveMarker m = markers[i];

            if (m.targetTransform == null || !m.targetTransform.gameObject.activeInHierarchy)
            {
                if (m.markerGameObject != null) m.markerGameObject.SetActive(false);
                continue;
            }

            if (topDownCamera != null)
            {
                Vector3 targetWorldPos = m.targetTransform.position;
                Vector3 screenPoint = topDownCamera.WorldToScreenPoint(targetWorldPos);

                // Controleer of het object zich voor de camera bevindt
                if (screenPoint.z <= 0f)
                {
                    if (m.markerGameObject.activeSelf) m.markerGameObject.SetActive(false);
                    continue;
                }

                // Controleer of het object binnen het zichtbare display van de camera valt
                float margin = 10f;
                bool isInsideScreen = (screenPoint.x >= margin && screenPoint.x <= pixelWidth - margin &&
                                       screenPoint.y >= margin && screenPoint.y <= pixelHeight - margin);

                if (!isInsideScreen)
                {
                    if (m.markerGameObject.activeSelf) m.markerGameObject.SetActive(false);
                    continue;
                }

                if (!m.markerGameObject.activeSelf) m.markerGameObject.SetActive(true);

                // Projecteer het exacte schermpunt direct naar de lokale canvascoördinaten
                if (RectTransformUtility.ScreenPointToLocalPointInRectangle(canvasRect, screenPoint, camForCanvas, out Vector2 localPoint))
                {
                    m.rectTransform.localPosition = new Vector3(localPoint.x, localPoint.y, 0f);
                }
            }
            else
            {
                if (!m.markerGameObject.activeSelf) m.markerGameObject.SetActive(true);
            }

            // Pas knipperen en gloeien toe (of dim als dit niet de actieve stap is)
            float scaleToApply = m.isDimmed ? 0.7f : currentScale;
            float alphaToApply = m.isDimmed ? inactiveMarkerAlpha : currentAlpha;

            m.rectTransform.localScale = new Vector3(scaleToApply, scaleToApply, 1f);

            if (m.mainImage != null)
            {
                Color c = m.baseColor;
                c.a = alphaToApply;
                m.mainImage.color = c;
            }

            if (m.glowImage != null)
            {
                Color gc = m.baseColor;
                gc.a = m.isDimmed ? 0f : alphaToApply * 0.45f;
                m.glowImage.color = gc;
            }
        }
    }

    /// <summary>
    /// Ruimt direct alle aangemaakte markers netjes op.
    /// </summary>
    public void ClearAllMarkers()
    {
        foreach (var m in activeMarkers)
        {
            if (m.markerGameObject != null)
            {
                Destroy(m.markerGameObject);
            }
        }
        activeMarkers.Clear();

        foreach (var m in dynamicStepMarkers)
        {
            if (m.markerGameObject != null)
            {
                Destroy(m.markerGameObject);
            }
        }
        dynamicStepMarkers.Clear();
    }
}
