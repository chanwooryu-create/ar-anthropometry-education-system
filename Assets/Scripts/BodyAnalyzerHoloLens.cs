/*
 * BodyAnalyzerHoloLens.cs
 * ========================
 * HoloLens용 인체측정학 교육 앱의 메인 컨트롤러
 * 
 * [주요 기능]
 * 1. Landmark Tutorial: 인체 랜드마크 위치와 설명 학습
 * 2. Path Tutorial: 측정 경로(Path) 시각화 및 학습
 * 3. Pick Landmark (테스트): 사용자가 직접 랜드마크 위치 지정 후 정확도 평가
 * 4. Draw Path (테스트): 사용자가 직접 경로를 그린 후 길이 정확도 평가
 * 5. WebSocket 통신: 서버(ws://SERVER_ADDRESS:PORT)와 실시간 데이터 동기화
 *    - 교수자/학습자 간 마커 위치 공유
 *    - 튜토리얼 시작 명령 동기화
 * 
 * [데이터 소스]
 * - Resources/Mannequin_Surface.txt에서 Landmark/Path 정보 로드
 * 
 * [의존성]
 * - MRTK3, XR Interaction Toolkit, WebSocketSharp.dll
 */

using MixedReality.Toolkit.UX;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using WebSocketSharp;

public class BodyAnalyzerHoloLens : MonoBehaviour
{
    [Header("References")]
    public GameObject objectToToggle;
    public GameObject pointPrefab;
    public TextMeshPro labelText;
    public TextMeshPro hintText;
    public TextMeshPro resultText;

    [Header("Landmark Marker")]
    public GameObject landmarkMarker;

    [Header("Path Settings")]
    public Material pathMaterial;
    public float pathWidth = 0.01f;

    [Header("Label Prefab")]
    public GameObject landmarkLabelPrefab;

    [Header("Label Offset")]
    public Vector3 labelOffset = new Vector3(0, 0.15f, 0);

    [Header("Camera (for Billboard)")]
    public Camera mainCamera;

    [Header("Pick Landmark UI")]
    public PressableButton[] landmarkPressableButtons;

    [Header("Draw Path UI")]
    public PressableButton[] pathPressableButtons;

    private Renderer mannequinRenderer;

    // ========== WebSocket ==========
    private WebSocket ws;
    private string serverUrl = "ws://SERVER_ADDRESS:PORT";

    // RTT 측정 (논문 4.3 동기화 지연 실험용)
    [Header("Network RTT Measurement")]
    [Tooltip("주기적 ping으로 송신→에코 왕복시간을 CSV에 기록")]
    public bool enableRttPing = true;
    public float pingInterval = 2f;
    private float pingTimer;
    private int pingSeq;
    private string pingClientId;

    // FPS 로깅 (논문 4.4 런타임 성능 실험용)
    [Header("FPS Logging")]
    [Tooltip("초당 평균 FPS를 CSV(FPS_SAMPLE)에 기록")]
    public bool enableFpsLog = true;
    private int fpsFrameCount;
    private float fpsTimer;

    // Thread-safe 플래그 (OnMessage에서 설정 → Update에서 처리)
    private readonly object networkLock = new object();
    private bool receivedStartLandmarkTutorial = false;
    private bool receivedStartPathTutorial = false;
    private bool receivedLandmark = false;
    private Vector3 receivedLandmarkPos;
    private bool receivedLandmarkClick = false;
    private int receivedLandmarkClickIndex = -1;
    private bool receivedLandmarkClose = false;
    private int receivedLandmarkCloseIndex = -1;
    private bool receivedShowAllLM = false;
    private bool receivedHideAllLM = false;
    // Path Tutorial 플래그
    private bool receivedPathClick = false;
    private int receivedPathClickIndex = -1;
    private bool receivedPathClose = false;
    private int receivedPathCloseIndex = -1;
    private bool receivedShowAllPath = false;
    private bool receivedHideAllPath = false;
    // PickLandmark 플래그
    private bool receivedStartPickLandmark = false;
    private bool receivedPickLandmarkSelect = false;
    private int receivedPickLandmarkSelectIndex = -1;
    private bool receivedPickLandmarkConfirm = false;
    private bool receivedPickLandmarkDelete = false;
    private bool receivedPickLandmarkSubmit = false;

    // DrawPath 플래그
    private bool receivedStartDrawPath = false;
    private bool receivedDPSelect = false;
    private int receivedDPSelectIndex = -1;
    private bool receivedDPConfirm = false;
    private int receivedDPConfirmIndex = -1;
    private List<Vector3> receivedDPConfirmPoints = new List<Vector3>();
    private bool receivedDPDelete = false;
    private bool receivedDPSubmit = false;
    private bool receivedDQuit = false;

    private bool isLandmarkTutorialMode = false;
    private bool isPathTutorialMode = false;
    private GameObject[] landmarkObjects;
    private GameObject[] landmarkLabels;
    private GameObject[] pathLineObjects;
    private GameObject[] pathClickAreas;
    private GameObject[] pathLabels;
    private bool[] pathVisible;
    private bool[] pathLabelVisible;

    private bool isPickLandmarkMode = false;
    private int currentPickingIndex = -1;
    private GameObject currentPickedMarker = null;
    private Vector3[] pickedPositions;
    private bool[] isLandmarkPicked;
    private GameObject[] pickedMarkers;

    // Draw Path 관련 변수
    private bool isDrawPathMode = false;
    private int currentDrawPathIndex = -1;
    private List<Vector3> drawnPoints = new List<Vector3>();
    private List<GameObject> drawnPointMarkers = new List<GameObject>();
    private GameObject drawnPathLineObject;
    private LineRenderer drawnPathLR;
    private bool[] isPathDrawn;
    private float[] drawnPathLengths;
    private GameObject[] drawnPathObjects;
    private List<GameObject>[] drawnPathMarkers;  // 각 Path별 마커 저장
    private bool isCurrentlyDragging = false;

    // Draw Path 후처리
    [Header("Draw Path Post-Processing")]
    [Tooltip("Confirm 시 리샘플 간격 (mm)")]
    public float resampleSpacing = 5f;
    [Tooltip("Laplacian 스무딩 반복 횟수")]
    public int smoothIterations = 3;
    private SurfaceGrid surfaceGrid;
    private float[] drawnPathMeanDev;   // 정답 경로 대비 평균 이탈 거리 (mm)
    private float[] drawnPathMaxDev;    // 최대 이탈 거리 (mm)

    // ========== 측정 인터랙션 모드 (논문 4.1: freehand vs 줄자 은유 비교) ==========
    // DP_CONFIRM 방식 코드와 일치: 0=free, 1=pin, 2=plane(girth)
    public enum MeasureMode { Freehand = 0, Pin = 1, Girth = 2 }

    [Header("Measurement Interaction Modes")]
    [Tooltip("모드 토글 버튼 (0=Freehand, 1=Pin & Wrap, 2=Girth Tape) — 토글 시각화용, 비워도 동작")]
    public PressableButton[] modePressableButtons;
    [Tooltip("이 길이(mm) 미만의 입력 세션은 탭(핀 배치)으로 판정")]
    public float pinTapMaxLengthMm = 15f;
    [Tooltip("첫 핀 재탭으로 폐곡선을 만들 때 허용 반경 (mm)")]
    public float pinCloseRadiusMm = 15f;
    [Tooltip("Girth 드래그 중 평면 재계산 최소 높이 변화 (mm)")]
    public float girthPlaneRecomputeMm = 2f;
    [Tooltip("줄자 눈금 밀도 (m당 반복 수, 100 = 1cm 간격)")]
    public float tapeTicksPerMeter = 100f;

    private MeasureMode measureMode = MeasureMode.Freehand;
    private MeshGeodesic meshGeodesic;
    private PlaneCutter planeCutter;
    private int[] drawnPathMethods;     // 항목별 확정 방식 (-1=미할당)

    // Pin & Wrap 상태
    private readonly List<Vector3> pinPoints = new List<Vector3>();
    private readonly List<GameObject> pinMarkers = new List<GameObject>();
    private readonly List<List<Vector3>> pinSegments = new List<List<Vector3>>();
    private bool pinLoopClosed = false;

    // Girth Tape 상태
    private readonly List<Vector3> girthPins = new List<Vector3>();
    private readonly List<GameObject> girthPinMarkers = new List<GameObject>();
    private readonly List<Vector3> girthLoopBuf = new List<Vector3>();
    private bool hasPendingGirth = false;
    private bool girthLoopClosed = false;   // N핀 랩 폐곡선 완성 여부
    private bool lastGirthClosed = false;
    private float lastGirthPlaneY = float.NaN;
    private float lastGirthComputeRT = -1f;

    // 모드 공용 입력 세션 버퍼 (freehand의 drawnPoints와 분리 — 동결 파이프라인 보호)
    private readonly List<Vector3> modeSessionPts = new List<Vector3>();
    private readonly List<float> modeSessionTimes = new List<float>(); // 체류(dwell) 검출용
    private float modeSessionLen = 0f;
    private bool modeSessionStartedGirthDrag = false;

    // 시행 타이밍 (선택→확정 / 첫입력→확정, 초) — 효율 지표
    private float pathSelectTimeRT = -1f;
    private float firstInputTimeRT = -1f;

    // ========== Fiducial 테스트 점 (논문 4.2: 순수 시스템 공간 오차) ==========
    [Header("Fiducial Test Points (논문 4.2)")]
    [Tooltip("물리 십자 마커 위치 (objectToToggle 로컬 mm — 랜드마크·drawnPoints와 동일 좌표계)")]
    public Vector3[] fiducialPoints = new Vector3[0];
    [Tooltip("십자 한 변 크기 (mm)")]
    public float fiducialCrossSizeMm = 40f;
    [Tooltip("메시 가림 방지용 카메라 시선 방향 오프셋 (mm, 0=끔) — 같은 시선 위라 화면상 중심 불변")]
    public float fiducialTowardCameraMm = 10f;
    private readonly List<GameObject> fiducialMarkers = new List<GameObject>();
    private bool fiducialsVisible = false;

    private GameObject eduAnswerObj;  // 교육 항목 정답 표시 오브젝트 (경로+라벨)
    // 겨드랑두께 표시는 v9 데이터 자체가 측면 접선 직선이라 코드 오프셋 불필요 (2026-07-18)

    // PointerClickHandler가 모드별 poke 밴드를 고르기 위해 참조 (0=Freehand,1=Pin,2=Girth)
    public int CurrentMeasureModeCode { get { return (int)measureMode; } }

    private LineRenderer LR;
    private BodyLandmark[] Landmark;
    private BodyPath[] Path;

    void Start()
    {
        if (mainCamera == null)
            mainCamera = Camera.main;

        if (objectToToggle != null)
        {
            mannequinRenderer = objectToToggle.GetComponent<Renderer>();
            if (mannequinRenderer == null)
            {
                Transform meshChild = objectToToggle.transform.Find("Mannequin") ??
                                      objectToToggle.transform.Find("mesh") ??
                                      (objectToToggle.transform.childCount > 0 ? objectToToggle.transform.GetChild(0) : null);
                if (meshChild != null)
                    mannequinRenderer = meshChild.GetComponent<Renderer>();
            }
        }

        TextAsset textAsset = Resources.Load<TextAsset>("Mannequin_Surface");

        if (textAsset != null)
        {
            string[] lines = textAsset.text.Split('\n');
            int i, j;
            int l = 0;
            l++;
            int l_num = int.Parse(lines[l++].Trim());

            Landmark = new BodyLandmark[l_num];

            for (i = 0; i < l_num; i++)
            {
                l++;
                string name, desc, pos;
                name = lines[l++].Trim();
                desc = lines[l++].Trim();
                pos = lines[l++].Trim();
                Landmark[i] = new BodyLandmark(name, desc, pos);
            }

            l++;
            int p_num = int.Parse(lines[l++].Trim());

            Path = new BodyPath[p_num];
            for (i = 0; i < p_num; i++)
            {
                l++;
                string name, desc, len;
                name = lines[l++].Trim();
                desc = lines[l++].Trim();
                len = lines[l++].Trim();
                Path[i] = new BodyPath(name, desc, float.Parse(len));
                l++;
                l_num = int.Parse(lines[l++].Trim());
                Path[i].AllocLandmark(l_num);
                for (j = 0; j < l_num; j++)
                    Path[i].Landmark[j] = lines[l++].Trim();

                l++;
                int pt_num = int.Parse(lines[l++].Trim());
                Path[i].AllocPoint(pt_num);
                for (j = 0; j < pt_num; j++)
                    Path[i].SetPoint(j, lines[l++].Trim());
            }

            landmarkObjects = new GameObject[Landmark.Length];
            landmarkLabels = new GameObject[Landmark.Length];
            pathLineObjects = new GameObject[Path.Length];
            pathClickAreas = new GameObject[Path.Length];
            pathLabels = new GameObject[Path.Length];
            pathVisible = new bool[Path.Length];
            pathLabelVisible = new bool[Path.Length];
            pickedPositions = new Vector3[Landmark.Length];
            isLandmarkPicked = new bool[Landmark.Length];
            pickedMarkers = new GameObject[Landmark.Length];

            isPathDrawn = new bool[Path.Length];
            drawnPathLengths = new float[Path.Length];
            drawnPathObjects = new GameObject[Path.Length];
            drawnPathMarkers = new List<GameObject>[Path.Length];
            for (i = 0; i < Path.Length; i++)
                drawnPathMarkers[i] = new List<GameObject>();

            drawnPathMeanDev = new float[Path.Length];
            drawnPathMaxDev = new float[Path.Length];

            drawnPathMethods = new int[Path.Length];
            for (i = 0; i < Path.Length; i++)
                drawnPathMethods[i] = -1;
        }

        // 표면 재투영용 그리드 구축 (마네킹 메쉬 기준, 1회)
        // 메쉬 소스 폴백: MeshFilter → SkinnedMeshRenderer → MeshCollider
        // (마네킹이 SMR이면 MeshFilter가 없어 그리드가 조용히 비활성화 → poke 표면투영 전멸)
        if (objectToToggle != null)
        {
            Mesh surfMesh = null;
            Transform surfT = null;
            string surfSrc = "NONE";

            // 디바이스 빌드에서 Read/Write Enabled 꺼진 메쉬는 vertices/triangles가 빈 배열
            // → isReadable && vertexCount로 검증하고, 실패 시 다음 소스로 폴백
            MeshFilter mf = mannequinRenderer != null ? mannequinRenderer.GetComponent<MeshFilter>() : null;
            if (mf == null)
                mf = objectToToggle.GetComponentInChildren<MeshFilter>();
            if (mf != null && IsMeshUsable(mf.sharedMesh))
            {
                surfMesh = mf.sharedMesh; surfT = mf.transform; surfSrc = "MeshFilter";
            }

            if (surfMesh == null)
            {
                SkinnedMeshRenderer smr = objectToToggle.GetComponentInChildren<SkinnedMeshRenderer>();
                if (smr != null && IsMeshUsable(smr.sharedMesh))
                {
                    // 정적 마네킹 전제 (bind pose 그대로 사용)
                    surfMesh = smr.sharedMesh; surfT = smr.transform; surfSrc = "SkinnedMeshRenderer";
                }
            }

            if (surfMesh == null)
            {
                MeshCollider mc = objectToToggle.GetComponentInChildren<MeshCollider>();
                if (mc == null) mc = GetComponent<MeshCollider>();
                if (mc != null && IsMeshUsable(mc.sharedMesh))
                {
                    // pinch 레이캐스트가 맞는 그 콜라이더 메쉬 — 시각 메쉬와 동일 형상 전제
                    surfMesh = mc.sharedMesh; surfT = mc.transform; surfSrc = "MeshCollider";
                }
            }

            if (surfMesh != null)
            {
                surfaceGrid = new SurfaceGrid(surfMesh, surfT, objectToToggle.transform);
                // 단위 검증 프로브: 로컬 원점→표면 거리 / 6cm 밴드의 로컬 환산값 (mm 단위면 ~100↑ / ~60)
                float originDist = Vector3.Distance(Vector3.zero, surfaceGrid.ClosestPoint(Vector3.zero, 2000f));
                float bandLocal = objectToToggle.transform
                    .InverseTransformVector(Vector3.right * 0.06f).magnitude;
                Debug.Log("[BodyAnalyzer] SurfaceGrid 소스: " + surfSrc + ", tri=" + (surfMesh.triangles.Length / 3) +
                          ", originDist=" + originDist.ToString("F1") + ", band=" + bandLocal.ToString("F1"));
                ExperimentLogger.Log("SURF_GRID", surfMesh.triangles.Length / 3, surfSrc, originDist, bandLocal);

                // 줄자 모드 기하 코어 (측지선 그래프 + 평면 절단) — 1회 구축
                meshGeodesic = new MeshGeodesic(surfMesh, surfT, objectToToggle.transform);
                planeCutter = new PlaneCutter(surfMesh, surfT, objectToToggle.transform);
                ExperimentLogger.Log("TAPE_INIT", meshGeodesic.VertexCount, "geo_verts",
                    surfMesh.triangles.Length / 3);
            }
            else
            {
                Debug.LogWarning("[BodyAnalyzer] 사용 가능한 마네킹 메쉬 없음 — " +
                    "임포트 설정에서 Read/Write Enabled를 켜야 함 (표면 재투영·poke 투영 비활성화)");
                ExperimentLogger.Log("SURF_GRID", 0, "NONE_CHECK_READWRITE", 0f);
            }
        }

        if (labelText != null) labelText.gameObject.SetActive(false);
        if (hintText != null) hintText.gameObject.SetActive(false);
        if (landmarkMarker != null) landmarkMarker.SetActive(false);

        LR = GetComponent<LineRenderer>();
        if (LR == null)
            LR = gameObject.AddComponent<LineRenderer>();
        LR.startWidth = pathWidth;
        LR.endWidth = pathWidth;
        LR.positionCount = 0;

        if (pathMaterial != null)
            LR.material = pathMaterial;
        else
        {
            LR.material = new Material(Shader.Find("Sprites/Default"));
            LR.startColor = Color.red;
            LR.endColor = Color.red;
        }

        UpdateModeToggles();

        // WebSocket 연결
        InitializeWebSocket();
    }

    // ========== WebSocket Methods ==========

    private void InitializeWebSocket()
    {
        pingClientId = System.Guid.NewGuid().ToString("N").Substring(0, 8);

        ws = new WebSocket(serverUrl);
        ws.OnMessage += OnWebSocketMessage;
        ws.OnOpen += (sender, e) => Debug.Log("[WebSocket] Connected to " + serverUrl);
        ws.OnClose += (sender, e) => Debug.Log("[WebSocket] Disconnected");
        ws.OnError += (sender, e) => Debug.LogError("[WebSocket] Error: " + e.Message);
        ws.ConnectAsync();
    }

    private void OnWebSocketMessage(object sender, MessageEventArgs e)
    {
        Debug.Log("[WebSocket] Received: " + e.Data);

        string[] parts = e.Data.Split(',');
        if (parts.Length < 2 || parts[0] != "CMD") return;

        lock (networkLock)
        {
            switch (parts[1])
            {
                case "PING":
                    // 자신이 보낸 ping의 에코만 RTT로 기록 (WS 스레드 → Unity API 사용 금지)
                    if (parts.Length >= 5 && parts[2] == pingClientId &&
                        long.TryParse(parts[3], out long sentTicks) &&
                        int.TryParse(parts[4], out int seq))
                    {
                        float rttMs = (float)((System.DateTime.UtcNow.Ticks - sentTicks) /
                                              (double)System.TimeSpan.TicksPerMillisecond);
                        ExperimentLogger.Log("NET_RTT", seq, "rtt_ms", rttMs);
                    }
                    break;
                case "STARTLT":
                    receivedStartLandmarkTutorial = true;
                    break;
                case "STARTPT":
                    receivedStartPathTutorial = true;
                    break;
                case "LANDMARK":
                    if (parts.Length >= 5)
                    {
                        receivedLandmarkPos = new Vector3(
                            float.Parse(parts[2]),
                            float.Parse(parts[3]),
                            float.Parse(parts[4]));
                        receivedLandmark = true;
                    }
                    break;
                case "LMCLICK":  // Landmark Tutorial - 라벨 토글
                    if (parts.Length >= 3 && int.TryParse(parts[2], out int lmIdx))
                    {
                        receivedLandmarkClickIndex = lmIdx;
                        receivedLandmarkClick = true;
                    }
                    break;
                case "LMSHOWALL":  // Landmark Tutorial - Show All
                    receivedShowAllLM = true;
                    break;
                case "LMHIDEALL":  // Landmark Tutorial - Hide All
                    receivedHideAllLM = true;
                    break;
                case "LMCLOSE":  // Landmark Tutorial - 라벨 닫기 (토글 아님)
                    if (parts.Length >= 3 && int.TryParse(parts[2], out int closeIdx))
                    {
                        receivedLandmarkCloseIndex = closeIdx;
                        receivedLandmarkClose = true;
                    }
                    break;
                case "PATHCLICK":  // Path Tutorial - 클릭
                    if (parts.Length >= 3 && int.TryParse(parts[2], out int pathIdx))
                    {
                        receivedPathClickIndex = pathIdx;
                        receivedPathClick = true;
                    }
                    break;
                case "PATHSHOWALL":  // Path Tutorial - Show All
                    receivedShowAllPath = true;
                    break;
                case "PATHHIDEALL":  // Path Tutorial - Hide All
                    receivedHideAllPath = true;
                    break;
                case "PATHCLOSE":  // Path Tutorial - 라벨 닫기 (토글 아님)
                    if (parts.Length >= 3 && int.TryParse(parts[2], out int pathCloseIdx))
                    {
                        receivedPathCloseIndex = pathCloseIdx;
                        receivedPathClose = true;
                    }
                    break;
                case "STARTPL":  // PickLandmark - 시작
                    receivedStartPickLandmark = true;
                    break;
                case "PLSELECT":  // PickLandmark - 랜드마크 선택
                    if (parts.Length >= 3 && int.TryParse(parts[2], out int plSelectIdx))
                    {
                        receivedPickLandmarkSelectIndex = plSelectIdx;
                        receivedPickLandmarkSelect = true;
                    }
                    break;
                case "PLCONFIRM":  // PickLandmark - 확정
                    receivedPickLandmarkConfirm = true;
                    break;
                case "PLDELETE":  // PickLandmark - 삭제
                    receivedPickLandmarkDelete = true;
                    break;
                case "PLSUBMIT":  // PickLandmark - 제출
                    receivedPickLandmarkSubmit = true;
                    break;
                // ========== DrawPath ==========
                case "STARTDP":  // DrawPath - 시작
                    receivedStartDrawPath = true;
                    break;
                case "DPSELECT":  // DrawPath - Path 선택
                    if (parts.Length >= 3 && int.TryParse(parts[2], out int dpSelectIdx))
                    {
                        receivedDPSelectIndex = dpSelectIdx;
                        receivedDPSelect = true;
                    }
                    break;
                case "DPCONFIRM":  // DrawPath - 확정 (index + 모든 점)
                    if (parts.Length >= 6 && int.TryParse(parts[2], out int dpConfirmIdx))
                    {
                        receivedDPConfirmIndex = dpConfirmIdx;
                        receivedDPConfirmPoints.Clear();
                        for (int pi = 3; pi + 2 < parts.Length; pi += 3)
                        {
                            if (float.TryParse(parts[pi], out float px) &&
                                float.TryParse(parts[pi + 1], out float py) &&
                                float.TryParse(parts[pi + 2], out float pz))
                            {
                                receivedDPConfirmPoints.Add(new Vector3(px, py, pz));
                            }
                        }
                        receivedDPConfirm = true;
                    }
                    break;
                case "DPDELETE":  // DrawPath - 삭제
                    receivedDPDelete = true;
                    break;
                case "DPSUBMIT":  // DrawPath - 제출
                    receivedDPSubmit = true;
                    break;
                case "DQUIT":  // DrawPath - 종료
                    receivedDQuit = true;
                    break;
            }
        }
    }

    private void ProcessNetworkMessages()
    {
        bool doLandmarkTutorial = false;
        bool doPathTutorial = false;
        bool doLandmark = false;
        Vector3 landmarkPos = Vector3.zero;
        bool doLandmarkClick = false;
        int landmarkClickIdx = -1;
        bool doLandmarkClose = false;
        int landmarkCloseIdx = -1;
        bool doShowAllLM = false;
        bool doHideAllLM = false;
        bool doPathClick = false;
        int pathClickIdx = -1;
        bool doPathClose = false;
        int pathCloseIdx = -1;
        bool doShowAllPath = false;
        bool doHideAllPath = false;
        bool doStartPickLandmark = false;
        bool doPickLandmarkSelect = false;
        int pickLandmarkSelectIdx = -1;
        bool doPickLandmarkConfirm = false;
        bool doPickLandmarkDelete = false;
        bool doPickLandmarkSubmit = false;
        // DrawPath
        bool doStartDrawPath = false;
        bool doDPSelect = false;
        int dpSelectIdx2 = -1;
        bool doDPConfirm = false;
        int dpConfirmIdx2 = -1;
        List<Vector3> dpConfirmPts = null;
        bool doDPDelete = false;
        bool doDPSubmit = false;
        bool doDQuit = false;

        lock (networkLock)
        {
            if (receivedStartLandmarkTutorial)
            {
                receivedStartLandmarkTutorial = false;
                doLandmarkTutorial = true;
            }
            if (receivedStartPathTutorial)
            {
                receivedStartPathTutorial = false;
                doPathTutorial = true;
            }
            if (receivedLandmark)
            {
                receivedLandmark = false;
                doLandmark = true;
                landmarkPos = receivedLandmarkPos;
            }
            if (receivedLandmarkClick)
            {
                receivedLandmarkClick = false;
                doLandmarkClick = true;
                landmarkClickIdx = receivedLandmarkClickIndex;
            }
            if (receivedShowAllLM)
            {
                receivedShowAllLM = false;
                doShowAllLM = true;
            }
            if (receivedHideAllLM)
            {
                receivedHideAllLM = false;
                doHideAllLM = true;
            }
            if (receivedLandmarkClose)
            {
                receivedLandmarkClose = false;
                doLandmarkClose = true;
                landmarkCloseIdx = receivedLandmarkCloseIndex;
            }
            if (receivedPathClick)
            {
                receivedPathClick = false;
                doPathClick = true;
                pathClickIdx = receivedPathClickIndex;
            }
            if (receivedShowAllPath)
            {
                receivedShowAllPath = false;
                doShowAllPath = true;
            }
            if (receivedHideAllPath)
            {
                receivedHideAllPath = false;
                doHideAllPath = true;
            }
            if (receivedPathClose)
            {
                receivedPathClose = false;
                doPathClose = true;
                pathCloseIdx = receivedPathCloseIndex;
            }
            if (receivedStartPickLandmark)
            {
                receivedStartPickLandmark = false;
                doStartPickLandmark = true;
            }
            if (receivedPickLandmarkSelect)
            {
                receivedPickLandmarkSelect = false;
                doPickLandmarkSelect = true;
                pickLandmarkSelectIdx = receivedPickLandmarkSelectIndex;
            }
            if (receivedPickLandmarkConfirm)
            {
                receivedPickLandmarkConfirm = false;
                doPickLandmarkConfirm = true;
            }
            if (receivedPickLandmarkDelete)
            {
                receivedPickLandmarkDelete = false;
                doPickLandmarkDelete = true;
            }
            if (receivedPickLandmarkSubmit)
            {
                receivedPickLandmarkSubmit = false;
                doPickLandmarkSubmit = true;
            }
            // DrawPath
            if (receivedStartDrawPath)
            {
                receivedStartDrawPath = false;
                doStartDrawPath = true;
            }
            if (receivedDPSelect)
            {
                receivedDPSelect = false;
                doDPSelect = true;
                dpSelectIdx2 = receivedDPSelectIndex;
            }
            if (receivedDPConfirm)
            {
                receivedDPConfirm = false;
                doDPConfirm = true;
                dpConfirmIdx2 = receivedDPConfirmIndex;
                dpConfirmPts = new List<Vector3>(receivedDPConfirmPoints);
            }
            if (receivedDPDelete)
            {
                receivedDPDelete = false;
                doDPDelete = true;
            }
            if (receivedDPSubmit)
            {
                receivedDPSubmit = false;
                doDPSubmit = true;
            }
            if (receivedDQuit)
            {
                receivedDQuit = false;
                doDQuit = true;
            }
        }

        // lock 바깥에서 Unity API 호출
        // 메시지 수신 시 실제 액션 수행 (에코 메시지 포함)
        if (doLandmarkTutorial)
            ExecuteLandmarkTutorial();
        if (doPathTutorial)
            ExecutePathTutorial();
        if (doLandmark && isPickLandmarkMode && currentPickingIndex >= 0)
        {
            Vector3 worldPos = objectToToggle.transform.TransformPoint(landmarkPos);
            HandlePickLandmarkClick(worldPos);
        }
        if (doLandmarkClick && isLandmarkTutorialMode)
            ExecuteLandmarkClicked(landmarkClickIdx);
        if (doShowAllLM && isLandmarkTutorialMode)
            ExecuteShowAllLandmarkLabels();
        if (doHideAllLM && isLandmarkTutorialMode)
            ExecuteHideAllLandmarkLabels();
        if (doLandmarkClose && isLandmarkTutorialMode)
            ExecuteCloseLandmarkLabel(landmarkCloseIdx);
        if (doPathClick && isPathTutorialMode)
            ExecutePathClicked(pathClickIdx);
        if (doShowAllPath && isPathTutorialMode)
            ExecuteShowAllPathLabels();
        if (doHideAllPath && isPathTutorialMode)
            ExecuteHideAllPathLabels();
        if (doPathClose && isPathTutorialMode)
            ExecuteClosePathLabel(pathCloseIdx);
        if (doStartPickLandmark)
            ExecuteStartPickLandmark();
        if (doPickLandmarkSelect && isPickLandmarkMode)
            ExecutePickLandmarkSelect(pickLandmarkSelectIdx);
        if (doPickLandmarkConfirm && isPickLandmarkMode)
            ExecuteConfirmPick();
        if (doPickLandmarkDelete && isPickLandmarkMode)
            ExecuteDeletePick();
        if (doPickLandmarkSubmit && isPickLandmarkMode)
            ExecuteSubmitPickLandmark();

        // DrawPath
        if (doStartDrawPath)
            ExecuteStartDrawPath();
        if (doDPSelect)
            ExecuteDrawPathSelect(dpSelectIdx2);
        if (doDPConfirm)
            ExecuteDrawPathConfirm(dpConfirmIdx2, dpConfirmPts);
        if (doDPDelete && isDrawPathMode)
            ExecuteDrawPathDelete();
        if (doDPSubmit && isDrawPathMode)
            ExecuteDrawPathSubmit();
        if (doDQuit)
            ExecuteDrawPathQuit();
    }

    private void SendNetworkMessage(string message)
    {
        if (ws != null && ws.IsAlive)
        {
            ws.Send(message);
            Debug.Log("[WebSocket] Sent: " + message);
        }
    }

    private void OnDestroy()
    {
        if (ws != null)
        {
            ws.Close();
            ws = null;
        }
    }

    // ========== Update (Network) ==========

    private void Update()
    {
        ProcessNetworkMessages();

        // RTT 측정용 ping (에코 수신 시 OnWebSocketMessage에서 왕복시간 기록)
        if (enableRttPing && ws != null && ws.IsAlive)
        {
            pingTimer += Time.deltaTime;
            if (pingTimer >= pingInterval)
            {
                pingTimer = 0f;
                pingSeq++;
                SendNetworkMessage("CMD,PING," + pingClientId + "," +
                    System.DateTime.UtcNow.Ticks + "," + pingSeq);
            }
        }

        // 초당 평균 FPS 기록 (스크린샷 대신 정량 데이터)
        if (enableFpsLog)
        {
            fpsFrameCount++;
            fpsTimer += Time.unscaledDeltaTime;
            if (fpsTimer >= 1f)
            {
                ExperimentLogger.Log("FPS_SAMPLE", 0, "fps", fpsFrameCount / fpsTimer);
                fpsFrameCount = 0;
                fpsTimer = 0f;
            }
        }
    }

    // ========== Show/Hide ==========

    public void Show()
    {
        SetMannequinAlpha(1.0f);
    }

    public void Hide()
    {
        SetMannequinAlpha(0.0f);
    }

    private void SetMannequinAlpha(float alpha)
    {
        if (mannequinRenderer != null)
        {
            Color c = mannequinRenderer.material.color;
            c.a = alpha;
            mannequinRenderer.material.color = c;
        }
        else if (objectToToggle != null)
        {
            Renderer[] renderers = objectToToggle.GetComponentsInChildren<Renderer>();
            foreach (Renderer r in renderers)
            {
                if (!r.gameObject.name.Contains("Path") &&
                    !r.gameObject.name.Contains("Landmark") &&
                    !r.gameObject.name.Contains("Label") &&
                    !r.gameObject.name.Contains("Marker") &&
                    !r.gameObject.name.Contains("Click") &&
                    !r.gameObject.name.Contains("Drawn"))
                {
                    Color c = r.material.color;
                    c.a = alpha;
                    r.material.color = c;
                }
            }
        }
    }

    // ========== Landmark Tutorial ==========

    public void LandmarkTutorial()
    {
        if (isLandmarkTutorialMode)
            EndLandmarkTutorial();
        else
            SendNetworkMessage("CMD,STARTLT");
    }

    private void ExecuteLandmarkTutorial()
    {
        if (isLandmarkTutorialMode) return;
        StartLandmarkTutorial();
    }

    private void StartLandmarkTutorial()
    {
        ClearAll();
        isLandmarkTutorialMode = true;

        for (int i = 0; i < Landmark.Length; i++)
        {
            if (Landmark[i].IsConstruction) continue;  // [구성] 점은 path 생성용 — 튜토리얼 비노출

            Vector3 pos = Landmark[i].Pos;

            GameObject marker = Instantiate(landmarkMarker, objectToToggle.transform);
            marker.transform.localPosition = pos;
            marker.transform.localScale = Vector3.one * 10f;
            marker.name = "TutorialLandmark_" + i;
            marker.SetActive(true);

            AddXRClickEvent(marker, i, true);
            landmarkObjects[i] = marker;

            Vector3 offset = GetLabelOffset(pos);
            GameObject label = CreateLabel(Landmark[i].Name, Landmark[i].Desc, marker.transform, offset, i);
            label.SetActive(false);
            landmarkLabels[i] = label;
        }

        if (hintText != null)
        {
            hintText.text = "Landmark를 터치하면 설명이 나타납니다";
            hintText.gameObject.SetActive(true);
        }
    }

    private void EndLandmarkTutorial()
    {
        isLandmarkTutorialMode = false;

        for (int i = 0; i < landmarkObjects.Length; i++)
        {
            if (landmarkObjects[i] != null) Destroy(landmarkObjects[i]);
            if (landmarkLabels[i] != null) Destroy(landmarkLabels[i]);
            landmarkObjects[i] = null;
            landmarkLabels[i] = null;
        }

        if (hintText != null) hintText.gameObject.SetActive(false);
    }

    public void OnLandmarkClicked(int index)
    {
        if (!isLandmarkTutorialMode) return;
        SendNetworkMessage($"CMD,LMCLICK,{index}");
    }

    private void ExecuteLandmarkClicked(int index)
    {
        if (index < 0 || index >= landmarkLabels.Length) return;
        if (landmarkLabels[index] != null)
        {
            bool isActive = landmarkLabels[index].activeSelf;
            landmarkLabels[index].SetActive(!isActive);
        }
    }

    public void CloseLandmarkLabel(int index)
    {
        if (!isLandmarkTutorialMode) return;
        SendNetworkMessage($"CMD,LMCLOSE,{index}");
    }

    private void ExecuteCloseLandmarkLabel(int index)
    {
        if (index < 0 || index >= landmarkLabels.Length) return;
        if (landmarkLabels[index] != null)
            landmarkLabels[index].SetActive(false);
    }

    public void ShowAllLandmarkLabels()
    {
        if (!isLandmarkTutorialMode) return;
        SendNetworkMessage("CMD,LMSHOWALL");
    }

    private void ExecuteShowAllLandmarkLabels()
    {
        for (int i = 0; i < landmarkLabels.Length; i++)
            if (landmarkLabels[i] != null)
                landmarkLabels[i].SetActive(true);
    }

    public void HideAllLandmarkLabels()
    {
        if (!isLandmarkTutorialMode) return;
        SendNetworkMessage("CMD,LMHIDEALL");
    }

    private void ExecuteHideAllLandmarkLabels()
    {
        for (int i = 0; i < landmarkLabels.Length; i++)
            if (landmarkLabels[i] != null)
                landmarkLabels[i].SetActive(false);
    }

    // ========== Path Tutorial ==========

    public void PathTutorial()
    {
        if (isPathTutorialMode)
            EndPathTutorial();
        else
            SendNetworkMessage("CMD,STARTPT");
    }

    private void ExecutePathTutorial()
    {
        if (isPathTutorialMode) return;
        StartPathTutorial();
    }

    private void StartPathTutorial()
    {
        ClearAll();
        isPathTutorialMode = true;

        for (int i = 0; i < Path.Length; i++)
        {
            GameObject pathObj = new GameObject("TutorialPath_" + i);
            pathObj.transform.SetParent(objectToToggle.transform);
            pathObj.transform.localPosition = Vector3.zero;
            pathObj.transform.localRotation = Quaternion.identity;
            pathObj.transform.localScale = Vector3.one;

            LineRenderer pathLR = pathObj.AddComponent<LineRenderer>();
            pathLR.startWidth = pathWidth;
            pathLR.endWidth = pathWidth;
            pathLR.material = new Material(Shader.Find("Sprites/Default"));
            pathLR.startColor = Color.red;
            pathLR.endColor = Color.red;
            pathLR.useWorldSpace = false;

            pathLR.positionCount = Path[i].Point.Length;
            for (int j = 0; j < Path[i].Point.Length; j++)
                pathLR.SetPosition(j, Path[i].Point[j]);

            pathObj.SetActive(false);
            pathLineObjects[i] = pathObj;

            Vector3 midPoint = Path[i].MidPoint();
            GameObject clickArea = Instantiate(landmarkMarker, objectToToggle.transform);
            clickArea.transform.localPosition = midPoint;
            clickArea.transform.localScale = Vector3.one * 10f;
            clickArea.name = "PathClickArea_" + i;
            clickArea.SetActive(false);

            AddXRClickEvent(clickArea, i, false);
            pathClickAreas[i] = clickArea;

            string pathDesc = Path[i].Desc + "\nLength: " + Path[i].Length.ToString("F1") + "mm"
                + (Path[i].IsEducationOnly ? "\n[교육 항목 — 채점 비대상]" : "");
            Vector3 offset = GetLabelOffset(midPoint);
            GameObject label = CreateLabel(Path[i].Name, pathDesc, clickArea.transform, offset, -1, i);
            label.SetActive(false);
            pathLabels[i] = label;

            pathVisible[i] = false;
            pathLabelVisible[i] = false;
        }

        if (hintText != null)
        {
            hintText.text = "목록에서 Path를 선택하세요";
            hintText.gameObject.SetActive(true);
        }
    }

    private void EndPathTutorial()
    {
        isPathTutorialMode = false;

        for (int i = 0; i < Path.Length; i++)
        {
            if (pathLineObjects[i] != null) Destroy(pathLineObjects[i]);
            if (pathClickAreas[i] != null) Destroy(pathClickAreas[i]);
            if (pathLabels[i] != null) Destroy(pathLabels[i]);
            pathLineObjects[i] = null;
            pathClickAreas[i] = null;
            pathLabels[i] = null;
            pathVisible[i] = false;
            pathLabelVisible[i] = false;
        }

        if (hintText != null) hintText.gameObject.SetActive(false);
    }

    public void OnPathClicked(int index)
    {
        if (!isPathTutorialMode) return;
        SendNetworkMessage($"CMD,PATHCLICK,{index}");
    }

    private void ExecutePathClicked(int index)
    {
        if (index < 0 || index >= Path.Length) return;

        bool newVisible = !pathVisible[index];

        if (pathLineObjects[index] != null)
        {
            pathLineObjects[index].SetActive(newVisible);
            pathVisible[index] = newVisible;
        }
        if (pathClickAreas[index] != null)
            pathClickAreas[index].SetActive(newVisible);
        if (pathLabels[index] != null)
        {
            pathLabels[index].SetActive(newVisible);
            pathLabelVisible[index] = newVisible;
        }

        if (pathPressableButtons != null && index < pathPressableButtons.Length)
            if (pathPressableButtons[index] != null)
                pathPressableButtons[index].ForceSetToggled(newVisible);
    }

    public void ClosePathLabel(int index)
    {
        if (!isPathTutorialMode) return;
        SendNetworkMessage($"CMD,PATHCLOSE,{index}");
    }

    private void ExecuteClosePathLabel(int index)
    {
        if (index < 0 || index >= Path.Length) return;
        if (pathLabels[index] != null)
        {
            pathLabels[index].SetActive(false);
            pathLabelVisible[index] = false;
        }
    }

    public void TogglePath0() { OnPathClicked(0); }
    public void TogglePath1() { OnPathClicked(1); }
    public void TogglePath2() { OnPathClicked(2); }
    public void TogglePath3() { OnPathClicked(3); }
    public void TogglePath4() { OnPathClicked(4); }
    public void TogglePath5() { OnPathClicked(5); }
    public void TogglePath6() { OnPathClicked(6); }
    public void TogglePath7() { OnPathClicked(7); }
    public void TogglePath8() { OnPathClicked(8); }
    public void TogglePath9() { OnPathClicked(9); }
    public void TogglePath10() { OnPathClicked(10); }
    public void TogglePath11() { OnPathClicked(11); }
    public void TogglePath12() { OnPathClicked(12); }
    public void TogglePath13() { OnPathClicked(13); }
    public void TogglePath14() { OnPathClicked(14); }
    public void TogglePath15() { OnPathClicked(15); }
    public void TogglePath16() { OnPathClicked(16); }
    public void TogglePath17() { OnPathClicked(17); }

    public bool IsPathLabelVisible(int index)
    {
        if (index < 0 || index >= pathLabelVisible.Length) return false;
        return pathLabelVisible[index];
    }

    public void ShowAllPathLabels()
    {
        if (!isPathTutorialMode) return;
        SendNetworkMessage("CMD,PATHSHOWALL");
    }

    private void ExecuteShowAllPathLabels()
    {
        for (int i = 0; i < Path.Length; i++)
        {
            if (pathLineObjects[i] != null) { pathLineObjects[i].SetActive(true); pathVisible[i] = true; }
            if (pathClickAreas[i] != null) pathClickAreas[i].SetActive(true);
            if (pathLabels[i] != null) { pathLabels[i].SetActive(true); pathLabelVisible[i] = true; }
        }
    }

    public void HideAllPathLabels()
    {
        if (!isPathTutorialMode) return;
        SendNetworkMessage("CMD,PATHHIDEALL");
    }

    private void ExecuteHideAllPathLabels()
    {
        for (int i = 0; i < Path.Length; i++)
        {
            if (pathLineObjects[i] != null) { pathLineObjects[i].SetActive(false); pathVisible[i] = false; }
            if (pathClickAreas[i] != null) pathClickAreas[i].SetActive(false);
            if (pathLabels[i] != null) { pathLabels[i].SetActive(false); pathLabelVisible[i] = false; }
        }
    }

    // ========== Pick Landmark ==========

    public void PickLandmark()
    {
        if (isPickLandmarkMode)
            EndPickLandmark();
        else
            SendNetworkMessage("CMD,STARTPL");
    }

    private void ExecuteStartPickLandmark()
    {
        if (isPickLandmarkMode) return;
        StartPickLandmark();
    }

    private void StartPickLandmark()
    {
        ClearAll();
        isPickLandmarkMode = true;
        currentPickingIndex = -1;

        for (int i = 0; i < Landmark.Length; i++)
        {
            isLandmarkPicked[i] = false;
            pickedPositions[i] = Vector3.zero;
            if (pickedMarkers[i] != null)
            {
                Destroy(pickedMarkers[i]);
                pickedMarkers[i] = null;
            }
        }

        ResetAllLandmarkButtonToggles();

        if (hintText != null)
        {
            hintText.text = "목록에서 Landmark를 선택하세요";
            hintText.gameObject.SetActive(true);
        }
        if (resultText != null)
            resultText.gameObject.SetActive(false);
    }

    public void EndPickLandmark()
    {
        isPickLandmarkMode = false;
        currentPickingIndex = -1;

        if (currentPickedMarker != null)
        {
            Destroy(currentPickedMarker);
            currentPickedMarker = null;
        }

        for (int i = 0; i < pickedMarkers.Length; i++)
        {
            if (pickedMarkers[i] != null)
            {
                Destroy(pickedMarkers[i]);
                pickedMarkers[i] = null;
            }
        }

        ResetAllLandmarkButtonToggles();
        if (hintText != null) hintText.gameObject.SetActive(false);
    }

    private void ResetAllLandmarkButtonToggles()
    {
        if (landmarkPressableButtons == null) return;
        for (int i = 0; i < landmarkPressableButtons.Length; i++)
            if (landmarkPressableButtons[i] != null)
                landmarkPressableButtons[i].ForceSetToggled(false);
    }

    public void OnPickLandmarkSelected(int index)
    {
        if (!isPickLandmarkMode) return;
        SendNetworkMessage($"CMD,PLSELECT,{index}");
    }

    private void ExecutePickLandmarkSelect(int index)
    {
        if (index < 0 || index >= Landmark.Length) return;
        if (Landmark[index].IsConstruction) return;  // [구성] 점은 픽 대상 아님 (네트워크 경유 방어)
        currentPickingIndex = index;
        if (hintText != null)
        {
            string status = isLandmarkPicked[index] ? " [할당됨]" : "";
            hintText.text = "'" + Landmark[index].Name + "'" + status + "\n마네킹을 터치하세요";
        }
    }

    public void SelectLandmark0() { OnPickLandmarkSelected(0); }
    public void SelectLandmark1() { OnPickLandmarkSelected(1); }
    public void SelectLandmark2() { OnPickLandmarkSelected(2); }
    public void SelectLandmark3() { OnPickLandmarkSelected(3); }
    public void SelectLandmark4() { OnPickLandmarkSelected(4); }
    public void SelectLandmark5() { OnPickLandmarkSelected(5); }
    public void SelectLandmark6() { OnPickLandmarkSelected(6); }
    public void SelectLandmark7() { OnPickLandmarkSelected(7); }
    public void SelectLandmark8() { OnPickLandmarkSelected(8); }
    public void SelectLandmark9() { OnPickLandmarkSelected(9); }
    public void SelectLandmark10() { OnPickLandmarkSelected(10); }
    public void SelectLandmark11() { OnPickLandmarkSelected(11); }
    public void SelectLandmark12() { OnPickLandmarkSelected(12); }
    public void SelectLandmark13() { OnPickLandmarkSelected(13); }
    public void SelectLandmark14() { OnPickLandmarkSelected(14); }
    public void SelectLandmark15() { OnPickLandmarkSelected(15); }
    public void SelectLandmark16() { OnPickLandmarkSelected(16); }
    public void SelectLandmark17() { OnPickLandmarkSelected(17); }
    public void SelectLandmark18() { OnPickLandmarkSelected(18); }
    // 표준 18항목 세트(2026-07-17): 표시 랜드마크 25개 — 파일 순서상 0~24 연속 ([구성] 8개는 25~32, 버튼 없음)
    public void SelectLandmark19() { OnPickLandmarkSelected(19); }
    public void SelectLandmark20() { OnPickLandmarkSelected(20); }
    public void SelectLandmark21() { OnPickLandmarkSelected(21); }
    public void SelectLandmark22() { OnPickLandmarkSelected(22); }
    public void SelectLandmark23() { OnPickLandmarkSelected(23); }
    public void SelectLandmark24() { OnPickLandmarkSelected(24); }

    public bool IsLandmarkPicked(int index)
    {
        if (index < 0 || index >= isLandmarkPicked.Length) return false;
        return isLandmarkPicked[index];
    }

    public void OnPointerClick(Vector3 hitPoint)
    {
        if (isPickLandmarkMode && currentPickingIndex >= 0)
        {
            Vector3 localPos = objectToToggle.transform.InverseTransformPoint(hitPoint);
            SendNetworkMessage($"CMD,LANDMARK,{localPos.x:F2},{localPos.y:F2},{localPos.z:F2}");
        }
    }

    private void HandlePickLandmarkClick(Vector3 hitPoint)
    {
        if (currentPickedMarker != null)
            Destroy(currentPickedMarker);

        currentPickedMarker = Instantiate(landmarkMarker, objectToToggle.transform);
        currentPickedMarker.transform.position = hitPoint;
        currentPickedMarker.transform.localScale = Vector3.one * 10f;
        currentPickedMarker.name = "TempPicked";
        currentPickedMarker.SetActive(true);

        Renderer rend = currentPickedMarker.GetComponent<Renderer>();
        if (rend != null) rend.material.color = Color.cyan;

        pickedPositions[currentPickingIndex] = objectToToggle.transform.InverseTransformPoint(hitPoint);

        if (hintText != null)
            hintText.text = "'" + Landmark[currentPickingIndex].Name + "'\nAssign으로 확정 / Delete로 삭제";
    }

    public void ConfirmPick()
    {
        if (!isPickLandmarkMode || currentPickingIndex < 0 || currentPickedMarker == null)
            return;
        SendNetworkMessage("CMD,PLCONFIRM");
    }

    private void ExecuteConfirmPick()
    {
        if (currentPickingIndex < 0 || currentPickedMarker == null)
            return;

        if (pickedMarkers[currentPickingIndex] != null)
            Destroy(pickedMarkers[currentPickingIndex]);

        currentPickedMarker.name = "PickedLandmark_" + currentPickingIndex;
        Renderer rend = currentPickedMarker.GetComponent<Renderer>();
        if (rend != null) rend.material.color = Color.green;

        pickedMarkers[currentPickingIndex] = currentPickedMarker;
        isLandmarkPicked[currentPickingIndex] = true;

        if (landmarkPressableButtons != null && currentPickingIndex < landmarkPressableButtons.Length)
            if (landmarkPressableButtons[currentPickingIndex] != null)
                landmarkPressableButtons[currentPickingIndex].ForceSetToggled(true);

        currentPickedMarker = null;

        int completedCount = 0;
        for (int i = 0; i < isLandmarkPicked.Length; i++)
            if (isLandmarkPicked[i]) completedCount++;

        if (hintText != null)
            hintText.text = "'" + Landmark[currentPickingIndex].Name + "' 할당 완료!\n(" + completedCount + "/" + Landmark.Length + " 완료)";

        currentPickingIndex = -1;
    }

    public void DeletePick()
    {
        if (!isPickLandmarkMode) return;
        SendNetworkMessage("CMD,PLDELETE");
    }

    private void ExecuteDeletePick()
    {
        if (currentPickedMarker != null)
        {
            Destroy(currentPickedMarker);
            currentPickedMarker = null;
        }

        if (currentPickingIndex >= 0 && isLandmarkPicked[currentPickingIndex])
        {
            if (pickedMarkers[currentPickingIndex] != null)
            {
                Destroy(pickedMarkers[currentPickingIndex]);
                pickedMarkers[currentPickingIndex] = null;
            }
            isLandmarkPicked[currentPickingIndex] = false;
            pickedPositions[currentPickingIndex] = Vector3.zero;

            if (landmarkPressableButtons != null && currentPickingIndex < landmarkPressableButtons.Length)
                if (landmarkPressableButtons[currentPickingIndex] != null)
                    landmarkPressableButtons[currentPickingIndex].ForceSetToggled(false);
        }

        if (currentPickingIndex >= 0 && hintText != null)
            hintText.text = "'" + Landmark[currentPickingIndex].Name + "'\n마네킹을 터치하세요";
    }

    public void SubmitPickLandmark()
    {
        if (!isPickLandmarkMode) return;
        SendNetworkMessage("CMD,PLSUBMIT");
    }

    private void ExecuteSubmitPickLandmark()
    {
        List<float> distances = new List<float>();
        int pickedCount = 0;

        for (int i = 0; i < Landmark.Length; i++)
        {
            if (isLandmarkPicked[i])
            {
                float dist = Vector3.Distance(Landmark[i].Pos, pickedPositions[i]);
                distances.Add(dist);
                pickedCount++;
            }
        }

        if (pickedCount == 0)
        {
            if (resultText != null)
            {
                resultText.text = "할당된 Landmark가 없습니다";
                resultText.gameObject.SetActive(true);
            }
            return;
        }

        float sum = 0, sumSq = 0;
        foreach (float d in distances)
        {
            sum += d;
            sumSq += d * d;
        }
        float avg = sum / pickedCount;
        float stdDev = Mathf.Sqrt(sumSq / pickedCount - avg * avg);

        // CSV 로깅: 랜드마크별 위치 오차 + 요약
        for (int i = 0; i < Landmark.Length; i++)
            if (isLandmarkPicked[i])
                ExperimentLogger.Log("PL_RESULT", i, Landmark[i].Name,
                    Vector3.Distance(Landmark[i].Pos, pickedPositions[i]));
        ExperimentLogger.Log("PL_SUMMARY", pickedCount, "avg_std", avg, stdDev);

        if (hintText != null)
            hintText.gameObject.SetActive(false);

        if (resultText != null)
        {
            resultText.text = "=== Pick Landmark 결과 ===\n" +
                             "(" + pickedCount + "/" + Landmark.Length + " 완료)\n" +
                             "평균 오차: " + avg.ToString("F2") + "mm\n" +
                             "표준편차: " + stdDev.ToString("F2") + "mm";
            resultText.gameObject.SetActive(true);
        }
    }

    public void QuitPickLandmark()
    {
        EndPickLandmark();
    }

    // ========== Draw Path (드래그 방식) ==========

    public bool IsDrawPathMode()
    {
        return isDrawPathMode && currentDrawPathIndex >= 0;
    }

    public void StartDrawPath()
    {
        ClearAll();
        isDrawPathMode = true;
        currentDrawPathIndex = -1;

        for (int i = 0; i < Path.Length; i++)
        {
            isPathDrawn[i] = false;
            drawnPathLengths[i] = 0f;
            drawnPathMethods[i] = -1;
            if (drawnPathObjects[i] != null)
            {
                Destroy(drawnPathObjects[i]);
                drawnPathObjects[i] = null;
            }
            foreach (var marker in drawnPathMarkers[i])
                if (marker != null) Destroy(marker);
            drawnPathMarkers[i].Clear();
        }

        ResetAllPathButtonToggles();
        ClearCurrentDrawing();

        if (hintText != null)
        {
            hintText.text = "목록에서 Path를 선택 후\n마네킹 표면을 드래그하세요";
            hintText.gameObject.SetActive(true);
        }
        if (resultText != null)
            resultText.gameObject.SetActive(false);

        SendNetworkMessage("CMD,STARTDP");
    }

    public void EndDrawPath()
    {
        isDrawPathMode = false;
        currentDrawPathIndex = -1;
        isCurrentlyDragging = false;

        ClearCurrentDrawing();

        for (int i = 0; i < drawnPathObjects.Length; i++)
        {
            if (drawnPathObjects[i] != null)
            {
                Destroy(drawnPathObjects[i]);
                drawnPathObjects[i] = null;
            }
            foreach (var marker in drawnPathMarkers[i])
                if (marker != null) Destroy(marker);
            drawnPathMarkers[i].Clear();
        }

        ResetAllPathButtonToggles();
        if (hintText != null) hintText.gameObject.SetActive(false);
    }

    private void ResetAllPathButtonToggles()
    {
        if (pathPressableButtons == null) return;
        for (int i = 0; i < pathPressableButtons.Length; i++)
            if (pathPressableButtons[i] != null)
                pathPressableButtons[i].ForceSetToggled(false);
    }

    // ── 교육 전용(E) 항목: 그리기 대신 정답 경로·길이 표시 (2026-07-17 D14) ──

    private void ClearEducationAnswer()
    {
        if (eduAnswerObj != null) { Destroy(eduAnswerObj); eduAnswerObj = null; }
    }

    private void ShowEducationAnswer(int index)
    {
        ClearCurrentDrawing();
        currentDrawPathIndex = -1;  // 이후 입력이 어떤 경로에도 배정되지 않게
        ClearEducationAnswer();

        eduAnswerObj = new GameObject("EduAnswer_" + index);
        eduAnswerObj.transform.SetParent(objectToToggle.transform, false);
        eduAnswerObj.transform.localPosition = Vector3.zero;
        eduAnswerObj.transform.localRotation = Quaternion.identity;
        eduAnswerObj.transform.localScale = Vector3.one;

        LineRenderer lr = eduAnswerObj.AddComponent<LineRenderer>();
        lr.startWidth = pathWidth;
        lr.endWidth = pathWidth;
        lr.material = new Material(Shader.Find("Sprites/Default"));
        lr.startColor = Color.cyan;  // 정답 표시 = 청록 (측정 경로 빨강과 구분)
        lr.endColor = Color.cyan;
        lr.useWorldSpace = false;
        lr.positionCount = Path[index].Point.Length;
        for (int j = 0; j < Path[index].Point.Length; j++)
            lr.SetPosition(j, Path[index].Point[j]);

        Vector3 mid = Path[index].MidPoint();
        GameObject anchor = new GameObject("EduAnswerLabelAnchor");
        anchor.transform.SetParent(eduAnswerObj.transform, false);
        anchor.transform.localPosition = mid;
        anchor.transform.localScale = Vector3.one * 10f;  // 튜토리얼 clickArea와 동일 스케일 — 라벨(내부 ×100)이 1/10 크기로 뜨던 버그 수정
        string txt = Path[index].Desc + "\n정답 길이: " + Path[index].Length.ToString("F1") + "mm\n[교육 항목 — 채점 없음]";
        GameObject label = CreateLabel(Path[index].Name, txt, anchor.transform, GetLabelOffset(mid));
        label.SetActive(true);

        if (hintText != null)
            hintText.text = "'" + Path[index].Name + "' [교육] — 정답 경로·길이 표시 (측정·채점 없음)";

        ExperimentLogger.Log("EDU_SHOW", index, Path[index].Name, Path[index].Length);
    }

    public void OnDrawPathSelected(int index)
    {
        if (!isDrawPathMode) return;

        if (Path[index].IsEducationOnly)
        {
            ShowEducationAnswer(index);
            SendNetworkMessage($"CMD,DPSELECT,{index}");
            return;
        }
        ClearEducationAnswer();

        currentDrawPathIndex = index;
        ClearCurrentDrawing();

        // 시행 타이밍: 경로 선택 시점 기록 (효율 지표 — DP_CONFIRM에서 사용)
        pathSelectTimeRT = Time.realtimeSinceStartup;
        firstInputTimeRT = -1f;

        if (hintText != null)
            hintText.text = GetModeHint(index);

        SendNetworkMessage($"CMD,DPSELECT,{index}");
    }

    public void SelectPath0() { OnDrawPathSelected(0); }
    public void SelectPath1() { OnDrawPathSelected(1); }
    public void SelectPath2() { OnDrawPathSelected(2); }
    public void SelectPath3() { OnDrawPathSelected(3); }
    public void SelectPath4() { OnDrawPathSelected(4); }
    public void SelectPath5() { OnDrawPathSelected(5); }
    public void SelectPath6() { OnDrawPathSelected(6); }
    public void SelectPath7() { OnDrawPathSelected(7); }
    public void SelectPath8() { OnDrawPathSelected(8); }
    public void SelectPath9() { OnDrawPathSelected(9); }
    public void SelectPath10() { OnDrawPathSelected(10); }
    public void SelectPath11() { OnDrawPathSelected(11); }
    public void SelectPath12() { OnDrawPathSelected(12); }
    public void SelectPath13() { OnDrawPathSelected(13); }
    public void SelectPath14() { OnDrawPathSelected(14); }
    // 표준 18항목 세트(2026-07-17): 경로 18개 — V 16 + E 2(겨드랑둘레=5, 겨드랑두께=14)
    public void SelectPath15() { OnDrawPathSelected(15); }
    public void SelectPath16() { OnDrawPathSelected(16); }
    public void SelectPath17() { OnDrawPathSelected(17); }

    public bool IsPathDrawn(int index)
    {
        if (index < 0 || index >= isPathDrawn.Length) return false;
        return isPathDrawn[index];
    }

    [Header("Multi-Stroke Filter")]
    [Tooltip("손 뗐을 때 이보다 짧은 스트로크는 우발 접촉으로 보고 버림 (mm)")]
    public float minStrokeLengthMm = 20f;
    [Tooltip("스트로크 최소 점 개수 (미만이면 버림)")]
    public int minStrokePoints = 5;
    private int strokeStartIndex = 0;

    public void OnPointerDragStart(Vector3 hitPoint)
    {
        if (!IsDrawPathMode()) return;

        if (firstInputTimeRT < 0f) firstInputTimeRT = Time.realtimeSinceStartup;
        isCurrentlyDragging = true;

        // Pin/Girth 모드는 별도 세션 버퍼로 처리 (freehand 파이프라인 동결 보호)
        if (measureMode != MeasureMode.Freehand)
        {
            ModeSessionStart(hitPoint);
            return;
        }

        // 다중 획 누적: 여기서 Clear하지 않음 — 초기화는 경로 선택/Delete에서만
        strokeStartIndex = drawnPoints.Count; // 이번 스트로크 시작 위치 기록
        AddDrawnPoint(hitPoint);

        if (hintText != null)
            hintText.text = "'" + Path[currentDrawPathIndex].Name + "'\n드래그 중... (나눠 그리고 Assign)";
    }

    public void OnPointerDrag(Vector3 hitPoint)
    {
        if (!isCurrentlyDragging || !IsDrawPathMode()) return;
        if (measureMode != MeasureMode.Freehand)
        {
            ModeSessionMove(hitPoint);
            return;
        }
        AddDrawnPoint(hitPoint);
    }

    // 방금 끝난 스트로크가 너무 짧으면(우발 접촉·접근 꼬리) 잘라냄. 버렸으면 true
    private bool DiscardStrokeIfTooShort()
    {
        int strokePts = drawnPoints.Count - strokeStartIndex;
        if (strokePts <= 0) return false;

        float strokeLen = 0f;
        for (int i = strokeStartIndex; i < drawnPoints.Count - 1; i++)
            strokeLen += Vector3.Distance(drawnPoints[i], drawnPoints[i + 1]);

        if (strokePts >= minStrokePoints && strokeLen >= minStrokeLengthMm)
            return false;

        drawnPoints.RemoveRange(strokeStartIndex, strokePts);
        UpdateDrawnPathLine(); // 전체 재구성 (스트로크 삭제는 드물어 비용 무시 가능)
        return true;
    }

    public void OnPointerDragEnd()
    {
        if (!isCurrentlyDragging) return;

        isCurrentlyDragging = false;

        if (measureMode != MeasureMode.Freehand)
        {
            if (isDrawPathMode && currentDrawPathIndex >= 0)
                ModeSessionEnd();
            else
            {
                modeSessionPts.Clear();
                modeSessionTimes.Clear();
                modeSessionLen = 0f;
                modeSessionStartedGirthDrag = false;
            }
            return;
        }

        if (isDrawPathMode && currentDrawPathIndex >= 0 && DiscardStrokeIfTooShort())
        {
            if (hintText != null && drawnPoints.Count >= 2)
                hintText.text = "'" + Path[currentDrawPathIndex].Name + "'\n짧은 획은 무시됨 — 이어서 그리세요";
            if (drawnPoints.Count >= 2) return; // 기존 누적분 유지한 채 대기
        }

        if (!isDrawPathMode || currentDrawPathIndex < 0 || drawnPoints.Count < 2)
        {
            if (hintText != null && currentDrawPathIndex >= 0)
                hintText.text = "점이 부족합니다. 다시 드래그하세요";
            return;
        }

        float length = CalculateDrawnPathLength();

        if (hintText != null)
        {
            hintText.text = "'" + Path[currentDrawPathIndex].Name + "'\n" +
                           "그린 길이: " + length.ToString("F1") + "mm\n" +
                           "정답 길이: " + Path[currentDrawPathIndex].Length.ToString("F1") + "mm\n" +
                           "이어 그리기 가능 (둘레는 옆에서 만나게)\n" +
                           "Assign으로 확정 / Delete로 다시 그리기";
        }
    }

    // 메쉬가 스크립트에서 실제로 읽히는지 — Read/Write 꺼진 빌드 메쉬(vertices 빈 배열) 걸러냄
    private static bool IsMeshUsable(Mesh m)
    {
        return m != null && m.isReadable && m.vertexCount > 0;
    }

    // 월드 좌표(손끝) → 밴드 안이면 최근접 표면점(월드) 반환. SurfaceGrid는 objectToToggle 로컬 기준
    public bool TryGetSurfacePoint(Vector3 worldPoint, out Vector3 surfaceWorld, float maxDistMeters)
    {
        surfaceWorld = worldPoint;
        if (surfaceGrid == null || objectToToggle == null) return false;

        Vector3 local = objectToToggle.transform.InverseTransformPoint(worldPoint);
        // m → 로컬 단위 환산: 스케일 가정 없이 벡터 변환으로 처리 (등방 스케일이면 정확)
        float maxRadiusLocal = objectToToggle.transform
            .InverseTransformVector(Vector3.right * maxDistMeters).magnitude;
        if (maxRadiusLocal <= 0f) return false;

        if (!surfaceGrid.TryClosestPoint(local, maxRadiusLocal, out Vector3 nearestLocal))
            return false;
        surfaceWorld = objectToToggle.transform.TransformPoint(nearestLocal);
        return true;
    }

    private void AddDrawnPoint(Vector3 worldPoint)
    {
        Vector3 localPoint = objectToToggle.transform.InverseTransformPoint(worldPoint);
        drawnPoints.Add(localPoint);

        // 성능: 드로잉 중엔 마지막 점만 증분 추가 (전체 재구성은 Confirm 후처리 때 1회)
        AppendDrawnPointToLine(localPoint);
    }

    private void AppendDrawnPointToLine(Vector3 localPoint)
    {
        if (drawnPoints.Count < 2) return;
        if (drawnPathLR == null)
        {
            UpdateDrawnPathLine(); // 최초 1회: 라인 오브젝트 생성 + 전체 구성
            return;
        }
        int n = drawnPoints.Count;
        drawnPathLR.positionCount = n;
        drawnPathLR.SetPosition(n - 1, localPoint);
    }

    private void UpdateDrawnPathLine()
    {
        if (drawnPoints.Count < 2)
        {
            if (drawnPathLineObject != null)
            {
                Destroy(drawnPathLineObject);
                drawnPathLineObject = null;
            }
            return;
        }

        if (drawnPathLineObject == null)
        {
            drawnPathLineObject = new GameObject("DrawnPathLine");
            drawnPathLineObject.transform.SetParent(objectToToggle.transform);
            drawnPathLineObject.transform.localPosition = Vector3.zero;
            drawnPathLineObject.transform.localRotation = Quaternion.identity;
            drawnPathLineObject.transform.localScale = Vector3.one;

            drawnPathLR = drawnPathLineObject.AddComponent<LineRenderer>();
            drawnPathLR.startWidth = pathWidth * 2;
            drawnPathLR.endWidth = pathWidth * 2;
            drawnPathLR.material = new Material(Shader.Find("Sprites/Default"));
            drawnPathLR.startColor = Color.yellow;
            drawnPathLR.endColor = Color.yellow;
            drawnPathLR.useWorldSpace = false;
        }

        drawnPathLR.positionCount = drawnPoints.Count;
        for (int i = 0; i < drawnPoints.Count; i++)
            drawnPathLR.SetPosition(i, drawnPoints[i]);
    }

    private float CalculateDrawnPathLength()
    {
        if (drawnPoints.Count < 2) return 0f;

        float length = 0f;
        for (int i = 0; i < drawnPoints.Count - 1; i++)
            length += Vector3.Distance(drawnPoints[i], drawnPoints[i + 1]);

        return length;
    }

    private void ClearCurrentDrawing()
    {
        drawnPoints.Clear();

        foreach (var marker in drawnPointMarkers)
            if (marker != null) Destroy(marker);
        drawnPointMarkers.Clear();

        if (drawnPathLineObject != null)
        {
            Destroy(drawnPathLineObject);
            drawnPathLineObject = null;
            drawnPathLR = null;
        }

        // 모드 입력 상태 초기화 (핀·둘레·세션)
        ClearPinState();
        ClearGirthState();
        modeSessionPts.Clear();
        modeSessionTimes.Clear();
        modeSessionLen = 0f;
        modeSessionStartedGirthDrag = false;
    }

    public void ConfirmDrawPath()
    {
        if (!isDrawPathMode || currentDrawPathIndex < 0) return;

        if (drawnPoints.Count < 2)
        {
            if (hintText != null)
                hintText.text = "입력이 부족합니다 — 그리거나 핀을 2개 이상 놓으세요";
            return;
        }

        // ---- 후처리 (모드별 분기) ----
        // Freehand: 스무딩 → 균일 리샘플 → 표면 재투영 (동결 파이프라인 그대로)
        // Pin/Girth: 측지선·절단 윤곽은 이미 표면 위 → 균일 리샘플만
        float rawLength = CalculateDrawnPathLength();
        var procSW = System.Diagnostics.Stopwatch.StartNew(); // 후처리 시간 계측 (논문 4.4)
        List<Vector3> processed;
        if (measureMode == MeasureMode.Freehand)
        {
            processed = PathToolkit.Smooth(drawnPoints, smoothIterations, 0.5f);
            processed = PathToolkit.Resample(processed, resampleSpacing);
            if (surfaceGrid != null)
                for (int pi = 0; pi < processed.Count; pi++)
                    processed[pi] = surfaceGrid.ClosestPoint(processed[pi]);
        }
        else
        {
            processed = PathToolkit.Resample(drawnPoints, resampleSpacing);
        }
        procSW.Stop();
        drawnPoints.Clear();
        drawnPoints.AddRange(processed);
        UpdateDrawnPathLine();

        // 형태 오차 (정답 폴리라인 대비 평균/최대 이탈 거리)
        PathToolkit.Deviation(drawnPoints, Path[currentDrawPathIndex].Point, out float meanDev, out float maxDev);
        drawnPathMeanDev[currentDrawPathIndex] = meanDev;
        drawnPathMaxDev[currentDrawPathIndex] = maxDev;

        // 기존 Assign된 Path 삭제
        if (drawnPathObjects[currentDrawPathIndex] != null)
        {
            Destroy(drawnPathObjects[currentDrawPathIndex]);
        }
        foreach (var marker in drawnPathMarkers[currentDrawPathIndex])
            if (marker != null) Destroy(marker);
        drawnPathMarkers[currentDrawPathIndex].Clear();

        float length = CalculateDrawnPathLength();
        drawnPathLengths[currentDrawPathIndex] = length;
        isPathDrawn[currentDrawPathIndex] = true;
        drawnPathMethods[currentDrawPathIndex] = (int)measureMode;

        // 색상 변경 (녹색)
        if (drawnPathLR != null)
        {
            drawnPathLR.startColor = Color.green;
            drawnPathLR.endColor = Color.green;
        }

        // Line 저장
        if (drawnPathLineObject != null)
        {
            drawnPathLineObject.name = "AssignedPath_" + currentDrawPathIndex;
            drawnPathObjects[currentDrawPathIndex] = drawnPathLineObject;
            drawnPathLineObject = null;
            drawnPathLR = null;
        }

        // 핀/둘레 모드 마커를 기존 이관 경로에 합류 (녹색 변경·수명 관리 공유)
        drawnPointMarkers.AddRange(pinMarkers);
        pinMarkers.Clear();
        drawnPointMarkers.AddRange(girthPinMarkers);
        girthPinMarkers.Clear();
        pinPoints.Clear();
        pinSegments.Clear();
        pinLoopClosed = false;
        girthPins.Clear();
        hasPendingGirth = false;
        girthLoopClosed = false;

        // 마커 저장 및 색상 변경
        foreach (var marker in drawnPointMarkers)
        {
            if (marker != null)
            {
                Renderer rend = marker.GetComponent<Renderer>();
                if (rend != null) rend.material.color = Color.green;
                drawnPathMarkers[currentDrawPathIndex].Add(marker);
            }
        }
        drawnPointMarkers.Clear();

        // 버튼 토글
        if (pathPressableButtons != null && currentDrawPathIndex < pathPressableButtons.Length)
            if (pathPressableButtons[currentDrawPathIndex] != null)
                pathPressableButtons[currentDrawPathIndex].ForceSetToggled(true);

        int completedCount = 0;
        for (int i = 0; i < isPathDrawn.Length; i++)
            if (isPathDrawn[i]) completedCount++;

        if (hintText != null)
        {
            hintText.text = "'" + Path[currentDrawPathIndex].Name + "' 할당 완료! [" + ModeName(measureMode) + "]\n" +
                           "길이: " + length.ToString("F1") + "mm / 형태 오차: " + meanDev.ToString("F1") + "mm\n" +
                           "(" + completedCount + "/" + Path.Length + " 완료)";
        }

        // 네트워크 전송 전에 로컬좌표 저장
        int savedIndex = currentDrawPathIndex;
        List<Vector3> savedPoints = new List<Vector3>(drawnPoints);

        // CSV 로깅: raw, 보정, 정답, 평균/최대 이탈, 점 개수
        //          + 방식(0=free,1=pin,2=plane), 선택→확정(s), 첫입력→확정(s)
        float tSel = pathSelectTimeRT >= 0f ? Time.realtimeSinceStartup - pathSelectTimeRT : -1f;
        float tFirst = firstInputTimeRT >= 0f ? Time.realtimeSinceStartup - firstInputTimeRT : -1f;
        ExperimentLogger.Log("DP_CONFIRM", savedIndex, Path[savedIndex].Name,
            rawLength, length, Path[savedIndex].Length, meanDev, maxDev, savedPoints.Count,
            (int)measureMode, tSel, tFirst);
        // 후처리 소요 시간 (ms) — 논문 4.4 슬롯
        ExperimentLogger.Log("DP_PROC", savedIndex, Path[savedIndex].Name,
            (float)procSW.Elapsed.TotalMilliseconds, savedPoints.Count, (int)measureMode);
        pathSelectTimeRT = -1f;
        firstInputTimeRT = -1f;

        drawnPoints.Clear();
        currentDrawPathIndex = -1;

        // 네트워크 전송: index + 모든 점 로컬좌표
        System.Text.StringBuilder sb = new System.Text.StringBuilder();
        sb.Append($"CMD,DPCONFIRM,{savedIndex}");
        foreach (var pt in savedPoints)
            sb.Append($",{pt.x:F4},{pt.y:F4},{pt.z:F4}");
        SendNetworkMessage(sb.ToString());
    }

    public void DeleteDrawPath()
    {
        if (!isDrawPathMode) return;

        // 현재 그리고 있는 것 삭제
        ClearCurrentDrawing();

        // 이미 Assign된 Path 삭제
        if (currentDrawPathIndex >= 0 && isPathDrawn[currentDrawPathIndex])
        {
            if (drawnPathObjects[currentDrawPathIndex] != null)
            {
                Destroy(drawnPathObjects[currentDrawPathIndex]);
                drawnPathObjects[currentDrawPathIndex] = null;
            }
            foreach (var marker in drawnPathMarkers[currentDrawPathIndex])
                if (marker != null) Destroy(marker);
            drawnPathMarkers[currentDrawPathIndex].Clear();

            isPathDrawn[currentDrawPathIndex] = false;
            drawnPathLengths[currentDrawPathIndex] = 0f;

            if (pathPressableButtons != null && currentDrawPathIndex < pathPressableButtons.Length)
                if (pathPressableButtons[currentDrawPathIndex] != null)
                    pathPressableButtons[currentDrawPathIndex].ForceSetToggled(false);
        }

        if (currentDrawPathIndex >= 0 && hintText != null)
            hintText.text = GetModeHint(currentDrawPathIndex);

        SendNetworkMessage("CMD,DPDELETE");
    }

    public void SubmitDrawPath()
    {
        if (!isDrawPathMode) return;

        // 작성 중인 Path가 있다면 자동 Confirm
        if (currentDrawPathIndex >= 0 && drawnPoints.Count >= 2)
        {
            ConfirmDrawPath();
        }

        List<float> differences = new List<float>();
        int drawnCount = 0;
        float devSum = 0f;

        for (int i = 0; i < Path.Length; i++)
        {
            if (isPathDrawn[i])
            {
                float diff = Mathf.Abs(Path[i].Length - drawnPathLengths[i]);
                differences.Add(diff);
                devSum += drawnPathMeanDev[i];
                drawnCount++;

                ExperimentLogger.Log("DP_RESULT", i, Path[i].Name,
                    drawnPathLengths[i], Path[i].Length, diff, drawnPathMeanDev[i], drawnPathMaxDev[i],
                    drawnPathMethods[i]);
            }
        }

        if (drawnCount == 0)
        {
            if (resultText != null)
            {
                resultText.text = "그린 Path가 없습니다";
                resultText.gameObject.SetActive(true);
            }
            return;
        }

        float sum = 0f, sumSq = 0f;
        foreach (float d in differences)
        {
            sum += d;
            sumSq += d * d;
        }
        float avg = sum / drawnCount;
        float stdDev = Mathf.Sqrt(sumSq / drawnCount - avg * avg);

        if (hintText != null)
            hintText.gameObject.SetActive(false);

        float avgDev = devSum / drawnCount;

        if (resultText != null)
        {
            resultText.text = "=== Draw Path 결과 ===\n" +
                             "(" + drawnCount + "/" + Path.Length + " 완료)\n" +
                             "평균 길이 오차: " + avg.ToString("F2") + "mm\n" +
                             "표준편차: " + stdDev.ToString("F2") + "mm\n" +
                             "평균 형태 오차: " + avgDev.ToString("F2") + "mm";
            resultText.gameObject.SetActive(true);
        }

        ExperimentLogger.Log("DP_SUMMARY", drawnCount, "avg_std_dev", avg, stdDev, avgDev);

        SendNetworkMessage("CMD,DPSUBMIT");
    }

    public void QuitDrawPath()
    {
        SendNetworkMessage("CMD,DQUIT");
        EndDrawPath();
    }

    // ========== DrawPath Execute (동기화) ==========

    private void ExecuteStartDrawPath()
    {
        ClearAll();
        isDrawPathMode = true;
        currentDrawPathIndex = -1;

        for (int i = 0; i < Path.Length; i++)
        {
            isPathDrawn[i] = false;
            drawnPathLengths[i] = 0f;
            drawnPathMethods[i] = -1;
            if (drawnPathObjects[i] != null)
            {
                Destroy(drawnPathObjects[i]);
                drawnPathObjects[i] = null;
            }
            foreach (var marker in drawnPathMarkers[i])
                if (marker != null) Destroy(marker);
            drawnPathMarkers[i].Clear();
        }

        ResetAllPathButtonToggles();
        ClearCurrentDrawing();

        if (hintText != null)
        {
            hintText.text = "목록에서 Path를 선택 후\n마네킹 표면을 드래그하세요";
            hintText.gameObject.SetActive(true);
        }
        if (resultText != null)
            resultText.gameObject.SetActive(false);
    }

    private void ExecuteDrawPathSelect(int index)
    {
        if (!isDrawPathMode || index < 0 || index >= Path.Length) return;

        if (Path[index].IsEducationOnly)
        {
            // E 항목 가드 (2026-07-18): 자체 발신 DPSELECT의 서버 에코가 여기로 돌아와
            // currentDrawPathIndex를 복원 → E 항목에 그리기·할당이 되던 버그 수정
            currentDrawPathIndex = -1;
            if (eduAnswerObj == null)  // 원격 발신 선택이면 정답 표시, 자체 에코면 이미 표시됨(중복 생성 방지)
                ShowEducationAnswer(index);
            return;
        }
        ClearEducationAnswer();

        currentDrawPathIndex = index;
        ClearCurrentDrawing();

        if (hintText != null)
            hintText.text = GetModeHint(index);
    }

    private void ExecuteDrawPathConfirm(int index, List<Vector3> localPoints)
    {
        if (!isDrawPathMode || index < 0 || index >= Path.Length) return;
        if (localPoints == null || localPoints.Count < 2) return;

        // 기존 Path 삭제
        if (drawnPathObjects[index] != null)
            Destroy(drawnPathObjects[index]);
        foreach (var marker in drawnPathMarkers[index])
            if (marker != null) Destroy(marker);
        drawnPathMarkers[index].Clear();

        // 길이 계산 (수신된 점은 발신 측에서 이미 후처리됨)
        float length = 0f;
        for (int i = 0; i < localPoints.Count - 1; i++)
            length += Vector3.Distance(localPoints[i], localPoints[i + 1]);

        drawnPathLengths[index] = length;
        isPathDrawn[index] = true;

        // 형태 오차도 동일하게 기록 (원격 클라이언트 포함 모든 기기에서 일관성 유지)
        PathToolkit.Deviation(localPoints, Path[index].Point, out float meanDev, out float maxDev);
        drawnPathMeanDev[index] = meanDev;
        drawnPathMaxDev[index] = maxDev;

        // LineRenderer 생성
        GameObject lineObj = new GameObject("AssignedPath_" + index);
        lineObj.transform.SetParent(objectToToggle.transform);
        lineObj.transform.localPosition = Vector3.zero;
        lineObj.transform.localRotation = Quaternion.identity;
        lineObj.transform.localScale = Vector3.one;

        LineRenderer lr = lineObj.AddComponent<LineRenderer>();
        lr.startWidth = pathWidth * 2;
        lr.endWidth = pathWidth * 2;
        lr.material = new Material(Shader.Find("Sprites/Default"));
        lr.startColor = Color.green;
        lr.endColor = Color.green;
        lr.useWorldSpace = false;
        lr.positionCount = localPoints.Count;
        for (int i = 0; i < localPoints.Count; i++)
            lr.SetPosition(i, localPoints[i]);

        drawnPathObjects[index] = lineObj;

        // 성능: 점마다 마커를 생성하지 않음 (LineRenderer만으로 표시)

        // 버튼 토글
        if (pathPressableButtons != null && index < pathPressableButtons.Length)
            if (pathPressableButtons[index] != null)
                pathPressableButtons[index].ForceSetToggled(true);

        int completedCount = 0;
        for (int i = 0; i < isPathDrawn.Length; i++)
            if (isPathDrawn[i]) completedCount++;

        if (hintText != null)
        {
            hintText.text = "'" + Path[index].Name + "' 할당 완료!\n" +
                           "길이: " + length.ToString("F1") + "mm\n" +
                           "(" + completedCount + "/" + Path.Length + " 완료)";
        }

        // 현재 그리기 초기화
        currentDrawPathIndex = -1;
        ClearCurrentDrawing();
    }

    private void ExecuteDrawPathDelete()
    {
        ClearCurrentDrawing();

        if (currentDrawPathIndex >= 0 && isPathDrawn[currentDrawPathIndex])
        {
            if (drawnPathObjects[currentDrawPathIndex] != null)
            {
                Destroy(drawnPathObjects[currentDrawPathIndex]);
                drawnPathObjects[currentDrawPathIndex] = null;
            }
            foreach (var marker in drawnPathMarkers[currentDrawPathIndex])
                if (marker != null) Destroy(marker);
            drawnPathMarkers[currentDrawPathIndex].Clear();

            isPathDrawn[currentDrawPathIndex] = false;
            drawnPathLengths[currentDrawPathIndex] = 0f;

            if (pathPressableButtons != null && currentDrawPathIndex < pathPressableButtons.Length)
                if (pathPressableButtons[currentDrawPathIndex] != null)
                    pathPressableButtons[currentDrawPathIndex].ForceSetToggled(false);
        }

        if (currentDrawPathIndex >= 0 && hintText != null)
            hintText.text = GetModeHint(currentDrawPathIndex);
    }

    private void ExecuteDrawPathSubmit()
    {
        if (!isDrawPathMode) return;

        List<float> differences = new List<float>();
        int drawnCount = 0;
        float devSum = 0f;

        for (int i = 0; i < Path.Length; i++)
        {
            if (isPathDrawn[i])
            {
                float diff = Mathf.Abs(Path[i].Length - drawnPathLengths[i]);
                differences.Add(diff);
                devSum += drawnPathMeanDev[i];
                drawnCount++;
            }
        }

        if (drawnCount == 0)
        {
            if (resultText != null)
            {
                resultText.text = "그린 Path가 없습니다";
                resultText.gameObject.SetActive(true);
            }
            return;
        }

        float sum = 0f, sumSq = 0f;
        foreach (float d in differences)
        {
            sum += d;
            sumSq += d * d;
        }
        float avg = sum / drawnCount;
        float stdDev = Mathf.Sqrt(sumSq / drawnCount - avg * avg);

        if (hintText != null)
            hintText.gameObject.SetActive(false);

        if (resultText != null)
        {
            resultText.text = "=== Draw Path 결과 ===\n" +
                             "(" + drawnCount + "/" + Path.Length + " 완료)\n" +
                             "평균 길이 오차: " + avg.ToString("F2") + "mm\n" +
                             "표준편차: " + stdDev.ToString("F2") + "mm\n" +
                             "평균 형태 오차: " + (devSum / drawnCount).ToString("F2") + "mm";
            resultText.gameObject.SetActive(true);
        }
    }

    private void ExecuteDrawPathQuit()
    {
        EndDrawPath();
    }

    // ========== 측정 인터랙션 모드 (Freehand / Pin & Wrap / Girth Tape) ==========

    // 씬 버튼 연결용 래퍼 (Draw Path 패널의 모드 토글 3종)
    public void SetModeFreehand() { SetMeasureMode(0); }
    public void SetModePin() { SetMeasureMode(1); }
    public void SetModeGirth() { SetMeasureMode(2); }

    public void SetMeasureMode(int mode)
    {
        MeasureMode m = (MeasureMode)Mathf.Clamp(mode, 0, 2);
        bool changed = m != measureMode;
        measureMode = m;
        UpdateModeToggles();

        if (!isDrawPathMode) return;

        if (changed)
        {
            // 진행 중 입력만 초기화 (Assign된 경로는 유지) — 모드 선택도 학습 요소이므로 로깅
            ClearCurrentDrawing();
            float tSel = pathSelectTimeRT >= 0f ? Time.realtimeSinceStartup - pathSelectTimeRT : -1f;
            ExperimentLogger.Log("DP_MODE", (int)m,
                currentDrawPathIndex >= 0 ? Path[currentDrawPathIndex].Name : "none", tSel);
        }

        if (hintText != null)
        {
            if (currentDrawPathIndex >= 0)
                hintText.text = GetModeHint(currentDrawPathIndex);
            else
                hintText.text = "[" + ModeName(measureMode) + "]\n목록에서 Path를 선택하세요";
        }
    }

    private void UpdateModeToggles()
    {
        if (modePressableButtons == null) return;
        for (int i = 0; i < modePressableButtons.Length; i++)
            if (modePressableButtons[i] != null)
                modePressableButtons[i].ForceSetToggled(i == (int)measureMode);
    }

    private static string ModeName(MeasureMode m)
    {
        switch (m)
        {
            case MeasureMode.Pin: return "Pin & Wrap";
            case MeasureMode.Girth: return "Girth Tape";
            default: return "Freehand";
        }
    }

    private string GetModeHint(int index)
    {
        string status = isPathDrawn[index] ? " [할당됨]" : "";
        string edu = Path[index].IsEducationOnly ? " [교육]" : "";
        string head = "'" + Path[index].Name + "'" + status + edu + " [" + ModeName(measureMode) + "]\n";
        switch (measureMode)
        {
            case MeasureMode.Pin:
                return head + "탭으로 핀 배치 — 첫 핀 재탭=폐곡선\nUndo=핀 취소 / Assign=확정";
            case MeasureMode.Girth:
                return head + "드래그=수평 둘레 / 탭=핀(3개↑, 첫 핀 재탭=닫기)\nAssign=확정 / Undo=취소";
            default:
                return head + "마네킹 표면을 드래그하세요";
        }
    }

    // ----- 모드 공용 입력 세션 (PointerClickHandler → DragStart/Drag/End 경유, 로컬 mm) -----

    private void ModeSessionStart(Vector3 worldPoint)
    {
        modeSessionPts.Clear();
        modeSessionTimes.Clear();
        modeSessionLen = 0f;
        modeSessionStartedGirthDrag = false;
        modeSessionPts.Add(objectToToggle.transform.InverseTransformPoint(worldPoint));
        modeSessionTimes.Add(Time.realtimeSinceStartup);
    }

    private void ModeSessionMove(Vector3 worldPoint)
    {
        if (modeSessionPts.Count == 0)
        {
            ModeSessionStart(worldPoint);
            return;
        }
        Vector3 local = objectToToggle.transform.InverseTransformPoint(worldPoint);
        modeSessionLen += Vector3.Distance(modeSessionPts[modeSessionPts.Count - 1], local);
        modeSessionPts.Add(local);
        modeSessionTimes.Add(Time.realtimeSinceStartup);

        // Girth: 탭 길이를 넘어서면 '드래그'로 판정 → 수평 절단 평면 실시간 추종
        if (measureMode == MeasureMode.Girth && modeSessionLen >= pinTapMaxLengthMm)
        {
            if (!modeSessionStartedGirthDrag)
            {
                modeSessionStartedGirthDrag = true;
                ClearGirthState(); // 3핀 흐름 리셋 (드래그 = 수평 모드)
            }
            bool moved = float.IsNaN(lastGirthPlaneY) ||
                         Mathf.Abs(local.y - lastGirthPlaneY) >= girthPlaneRecomputeMm;
            if (moved && Time.realtimeSinceStartup - lastGirthComputeRT >= 0.05f)
            {
                lastGirthComputeRT = Time.realtimeSinceStartup;
                RecomputeGirth(local, Vector3.up, local);
                lastGirthPlaneY = local.y;
            }
        }
    }

    private void ModeSessionEnd()
    {
        if (modeSessionPts.Count == 0) return;
        bool isTap = modeSessionLen < pinTapMaxLengthMm;
        // 탭=체류(dwell) 지점 추정 (접근 궤적 오염 배제 — poke 핀 정밀도 개선)
        // 드래그=놓은 지점
        Vector3 endPos = isTap ? EstimateTapApex() : modeSessionPts[modeSessionPts.Count - 1];

        if (measureMode == MeasureMode.Pin)
        {
            PlacePin(endPos);
        }
        else if (measureMode == MeasureMode.Girth)
        {
            if (isTap)
            {
                GirthTapPin(endPos);
            }
            else
            {
                // 드래그 종료: 마지막 위치 평면으로 최종 윤곽 → Assign 대기
                if (girthPins.Count > 0)
                    ClearGirthState(); // 한 번에 점프한 짧은 드래그 등에서 3핀 잔재 제거
                RecomputeGirth(endPos, Vector3.up, endPos);
                lastGirthPlaneY = endPos.y;
                hasPendingGirth = drawnPoints.Count >= 3;
                if (hintText != null && hasPendingGirth)
                    hintText.text = "'" + Path[currentDrawPathIndex].Name + "' [Girth Tape]\n둘레: " +
                        CalculateDrawnPathLength().ToString("F1") + "mm" +
                        (lastGirthClosed ? "" : " (열린 단면 — 위치 조정 권장)") +
                        "\nAssign=확정 / 재드래그=다시";
            }
        }
        modeSessionPts.Clear();
        modeSessionTimes.Clear();
        modeSessionLen = 0f;
        modeSessionStartedGirthDrag = false;
    }

    // 탭 위치 추정: 손끝이 가장 오래 머문(dwell) 지점을 시간 간격으로 검출.
    // 세션 점은 5mm 이동 시에만 추가되므로 체류 구간은 '큰 시간 간격'으로 나타남.
    // 명확한 체류가 없으면 마지막 점(접근 진입점보다 목표에 가까움) 사용. 항상 표면 재투영.
    private Vector3 EstimateTapApex()
    {
        int n = modeSessionPts.Count;
        Vector3 apex;
        if (n <= 1)
        {
            apex = modeSessionPts[0];
        }
        else
        {
            int gapIdx = -1;
            float maxGap = 0.15f; // 이보다 긴 간격만 체류로 인정
            for (int i = 0; i < n - 1; i++)
            {
                float gap = modeSessionTimes[i + 1] - modeSessionTimes[i];
                if (gap > maxGap) { maxGap = gap; gapIdx = i; }
            }
            apex = gapIdx >= 0 ? modeSessionPts[gapIdx] : modeSessionPts[n - 1];
        }
        return surfaceGrid != null ? surfaceGrid.ClosestPoint(apex) : apex;
    }

    // ----- Pin & Wrap -----

    private void PlacePin(Vector3 localPin)
    {
        if (meshGeodesic == null)
        {
            if (hintText != null)
                hintText.text = "측지선 그래프 없음 — 메쉬 Read/Write Enabled 확인";
            return;
        }
        if (pinLoopClosed)
        {
            if (hintText != null)
                hintText.text = "'" + Path[currentDrawPathIndex].Name + "' [Pin & Wrap]\n폐곡선 완성됨 — Assign 또는 Undo";
            return;
        }

        // 첫 핀 재탭 → 폐곡선 (핀 3개 이상일 때만 의미 있음)
        if (pinPoints.Count >= 3 && (localPin - pinPoints[0]).magnitude <= pinCloseRadiusMm)
        {
            ClosePinLoop();
            return;
        }
        // 직전 핀과 사실상 같은 위치(더블탭) → 무시
        if (pinPoints.Count >= 1 && (localPin - pinPoints[pinPoints.Count - 1]).magnitude < 3f)
            return;

        pinPoints.Add(localPin);
        pinMarkers.Add(CreateModeMarker(localPin, Color.magenta, "PinMarker_" + pinPoints.Count));
        if (pinPoints.Count >= 2)
            pinSegments.Add(ComputeGeodesicSegment(pinPoints[pinPoints.Count - 2], localPin));

        RebuildPinPolyline();
        ExperimentLogger.Log("PIN_ADD", pinPoints.Count, Path[currentDrawPathIndex].Name,
            localPin.x, localPin.y, localPin.z);

        if (hintText != null)
        {
            string lenTxt = drawnPoints.Count >= 2
                ? "\n누적: " + CalculateDrawnPathLength().ToString("F1") + "mm" : "";
            string closeTxt = pinPoints.Count >= 3 ? " / 첫 핀 재탭=닫기" : "";
            hintText.text = "'" + Path[currentDrawPathIndex].Name + "' [Pin & Wrap]\n핀 " +
                pinPoints.Count + "개" + lenTxt + "\nAssign=확정 / Undo=취소" + closeTxt;
        }
    }

    private void ClosePinLoop()
    {
        pinSegments.Add(ComputeGeodesicSegment(pinPoints[pinPoints.Count - 1], pinPoints[0]));
        pinLoopClosed = true;
        RebuildPinPolyline();
        ExperimentLogger.Log("PIN_CLOSE", pinPoints.Count, Path[currentDrawPathIndex].Name,
            CalculateDrawnPathLength());
        if (hintText != null)
            hintText.text = "'" + Path[currentDrawPathIndex].Name + "' [Pin & Wrap]\n폐곡선 둘레: " +
                CalculateDrawnPathLength().ToString("F1") + "mm\nAssign=확정 / Undo=열기";
    }

    private List<Vector3> ComputeGeodesicSegment(Vector3 a, Vector3 b)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew(); // 인터랙션 지연 서술용 (논문 4.4)
        List<Vector3> raw = new List<Vector3>();
        if (!meshGeodesic.TryFindPath(a, b, raw))
        {
            // 폴백: 직선 → RelaxOnSurface의 재투영으로 표면 근사
            raw.Clear();
            raw.Add(a);
            raw.Add(b);
        }
        List<Vector3> result = TapeMeasureToolkit.RelaxOnSurface(raw, surfaceGrid, resampleSpacing); // 길이 수렴까지 (max 10)
        sw.Stop();
        ExperimentLogger.Log("PIN_PROC", currentDrawPathIndex,
            currentDrawPathIndex >= 0 ? Path[currentDrawPathIndex].Name : "",
            (float)sw.Elapsed.TotalMilliseconds, result.Count);
        return result;
    }

    private void RebuildPinPolyline()
    {
        drawnPoints.Clear();
        if (pinSegments.Count == 0)
        {
            if (pinPoints.Count == 1)
                drawnPoints.Add(pinPoints[0]);
        }
        else
        {
            for (int s = 0; s < pinSegments.Count; s++)
            {
                List<Vector3> seg = pinSegments[s];
                for (int i = (s == 0 ? 0 : 1); i < seg.Count; i++) // 이음점 중복 제거
                    drawnPoints.Add(seg[i]);
            }
        }
        UpdateDrawnPathLine();
        ApplyTapeStyle();
    }

    // ----- Girth Tape -----

    // N핀 평면호(arc) 랩: 핀 3개 이상 → 인접 핀 쌍마다 (두 핀 포함 + 적합 평면에 최대한
    // 평행한) 평면 절단호로 연결. 모든 핀을 정확히 통과. 첫 핀 재탭=폐곡선.
    private void GirthTapPin(Vector3 localPin)
    {
        if (planeCutter == null)
        {
            if (hintText != null)
                hintText.text = "평면 절단기 없음 — 메쉬 Read/Write Enabled 확인";
            return;
        }
        if (girthLoopClosed)
        {
            if (hintText != null)
                hintText.text = "'" + Path[currentDrawPathIndex].Name + "' [Girth Tape]\n폐곡선 완성됨 — Assign 또는 Undo";
            return;
        }

        // 첫 핀 재탭 → 폐곡선
        if (girthPins.Count >= 3 && (localPin - girthPins[0]).magnitude <= pinCloseRadiusMm)
        {
            girthLoopClosed = true;
            RebuildGirthWrap();
            ExperimentLogger.Log("GIRTH_CLOSE", girthPins.Count, Path[currentDrawPathIndex].Name,
                CalculateDrawnPathLength());
            if (hintText != null)
                hintText.text = "'" + Path[currentDrawPathIndex].Name + "' [Girth Tape]\n폐곡선 둘레: " +
                    CalculateDrawnPathLength().ToString("F1") + "mm\nAssign=확정 / Undo=열기";
            return;
        }
        // 직전 핀과 같은 위치(더블탭) → 무시
        if (girthPins.Count >= 1 && (localPin - girthPins[girthPins.Count - 1]).magnitude < 3f)
            return;

        girthPins.Add(localPin);
        girthPinMarkers.Add(CreateModeMarker(localPin, Color.cyan, "GirthPin_" + girthPins.Count));
        ExperimentLogger.Log("GIRTH_PIN", girthPins.Count, Path[currentDrawPathIndex].Name,
            localPin.x, localPin.y, localPin.z);

        RebuildGirthWrap();
        if (hintText != null)
        {
            string lenTxt = drawnPoints.Count >= 2
                ? "\n누적: " + CalculateDrawnPathLength().ToString("F1") + "mm" : "";
            string closeTxt = girthPins.Count >= 3 ? " / 첫 핀 재탭=닫기" : " (3개부터 경로 표시)";
            hintText.text = "'" + Path[currentDrawPathIndex].Name + "' [Girth Tape]\n핀 " +
                girthPins.Count + "개" + lenTxt + "\nUndo=취소" + closeTxt;
        }
    }

    // 핀 순서 기반 랩 재구성. 세그먼트 = 평면호, 실패 시 측지선 폴백
    private void RebuildGirthWrap()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew(); // 인터랙션 지연 서술용 (논문 4.4)
        drawnPoints.Clear();
        if (girthPins.Count < 3)
        {
            UpdateDrawnPathLine();
            hasPendingGirth = false;
            return;
        }

        // 적합 평면 법선 (Newell) — 핀들이 한 평면 위면 그 평면과 일치
        Vector3 c = Vector3.zero;
        for (int i = 0; i < girthPins.Count; i++) c += girthPins[i];
        c /= girthPins.Count;
        Vector3 nrm = Vector3.zero;
        for (int i = 0; i < girthPins.Count; i++)
            nrm += Vector3.Cross(girthPins[i] - c, girthPins[(i + 1) % girthPins.Count] - c);
        if (nrm.sqrMagnitude < 1e-4f)
        {
            if (hintText != null)
                hintText.text = "핀이 일직선에 가깝습니다 — 다른 위치에 핀을 추가하세요";
            UpdateDrawnPathLine();
            hasPendingGirth = false;
            return;
        }

        int segCount = girthLoopClosed ? girthPins.Count : girthPins.Count - 1;
        for (int s = 0; s < segCount; s++)
        {
            Vector3 a = girthPins[s];
            Vector3 b = girthPins[(s + 1) % girthPins.Count];
            List<Vector3> seg;
            if (planeCutter.TryCutArc(a, b, nrm, girthLoopBuf))
                seg = new List<Vector3>(girthLoopBuf);
            else
                seg = ComputeGeodesicSegment(a, b); // 폴백
            for (int i = (s == 0 ? 0 : 1); i < seg.Count; i++)
                drawnPoints.Add(seg[i]);
        }

        UpdateDrawnPathLine();
        ApplyTapeStyle();
        hasPendingGirth = drawnPoints.Count >= 3;

        sw.Stop();
        // 폴백 시 내부 PIN_PROC 행이 중첩 기록될 수 있음 (분석 시 참고)
        ExperimentLogger.Log("GIRTH_PROC", currentDrawPathIndex,
            currentDrawPathIndex >= 0 ? Path[currentDrawPathIndex].Name : "",
            (float)sw.Elapsed.TotalMilliseconds, drawnPoints.Count, girthPins.Count);
    }

    private void RecomputeGirth(Vector3 planePoint, Vector3 planeNormal, Vector3 seed)
    {
        if (planeCutter == null) return;
        if (!planeCutter.TryCut(planePoint, planeNormal, seed, girthLoopBuf, out lastGirthClosed))
            return;
        drawnPoints.Clear();
        drawnPoints.AddRange(girthLoopBuf);
        UpdateDrawnPathLine();
        ApplyTapeStyle();
        if (hintText != null && isCurrentlyDragging)
            hintText.text = "'" + Path[currentDrawPathIndex].Name + "' [Girth Tape]\n둘레: " +
                CalculateDrawnPathLength().ToString("F1") + "mm (드래그로 높이 조절)";
    }

    // ----- Undo / 상태 정리 -----

    // 씬 버튼 연결용: Draw Path 패널의 Undo 버튼
    public void UndoMeasureInput()
    {
        if (!isDrawPathMode || currentDrawPathIndex < 0) return;

        if (measureMode == MeasureMode.Pin)
        {
            if (pinLoopClosed)
            {
                pinSegments.RemoveAt(pinSegments.Count - 1);
                pinLoopClosed = false;
            }
            else if (pinPoints.Count > 0)
            {
                pinPoints.RemoveAt(pinPoints.Count - 1);
                if (pinMarkers.Count > 0)
                {
                    Destroy(pinMarkers[pinMarkers.Count - 1]);
                    pinMarkers.RemoveAt(pinMarkers.Count - 1);
                }
                if (pinSegments.Count > 0)
                    pinSegments.RemoveAt(pinSegments.Count - 1);
            }
            RebuildPinPolyline();
            ExperimentLogger.Log("MODE_UNDO", pinPoints.Count, Path[currentDrawPathIndex].Name, 1f);
            if (hintText != null)
                hintText.text = "'" + Path[currentDrawPathIndex].Name + "' [Pin & Wrap]\n핀 " +
                    pinPoints.Count + "개" + (pinPoints.Count == 0 ? " — 탭으로 배치" : "");
        }
        else if (measureMode == MeasureMode.Girth)
        {
            if (girthLoopClosed)
            {
                girthLoopClosed = false; // 폐곡선 열기
                RebuildGirthWrap();
            }
            else if (girthPins.Count > 0)
            {
                girthPins.RemoveAt(girthPins.Count - 1);
                if (girthPinMarkers.Count > 0)
                {
                    Destroy(girthPinMarkers[girthPinMarkers.Count - 1]);
                    girthPinMarkers.RemoveAt(girthPinMarkers.Count - 1);
                }
                RebuildGirthWrap();
            }
            else
            {
                // 핀이 없으면 수평 드래그 잠정 윤곽 제거
                drawnPoints.Clear();
                UpdateDrawnPathLine();
                hasPendingGirth = false;
                lastGirthPlaneY = float.NaN;
            }
            ExperimentLogger.Log("MODE_UNDO", girthPins.Count, Path[currentDrawPathIndex].Name, 2f);
            if (hintText != null)
                hintText.text = GetModeHint(currentDrawPathIndex);
        }
        else
        {
            if (hintText != null)
                hintText.text = "Freehand는 Undo 미지원 — Delete로 초기화하세요";
        }
    }

    private void ClearPinState()
    {
        pinPoints.Clear();
        pinSegments.Clear();
        pinLoopClosed = false;
        foreach (var m in pinMarkers)
            if (m != null) Destroy(m);
        pinMarkers.Clear();
    }

    private void ClearGirthState()
    {
        girthPins.Clear();
        foreach (var m in girthPinMarkers)
            if (m != null) Destroy(m);
        girthPinMarkers.Clear();
        hasPendingGirth = false;
        girthLoopClosed = false;
        lastGirthClosed = false;
        lastGirthPlaneY = float.NaN;
    }

    private GameObject CreateModeMarker(Vector3 localPos, Color color, string markerName)
    {
        GameObject m;
        if (landmarkMarker != null)
        {
            m = Instantiate(landmarkMarker, objectToToggle.transform);
        }
        else
        {
            m = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            m.transform.SetParent(objectToToggle.transform, false);
            Collider c = m.GetComponent<Collider>();
            if (c != null) Destroy(c);
        }
        m.transform.localPosition = localPos;
        m.transform.localScale = Vector3.one * 8f;
        m.name = markerName;
        m.SetActive(true);
        Renderer r = m.GetComponent<Renderer>();
        if (r != null) r.material.color = color;
        return m;
    }

    // 그리기용 LR에 눈금 텍스처 적용 (확정 시 녹색 변경은 기존 로직 그대로)
    private void ApplyTapeStyle()
    {
        if (drawnPathLR == null) return;
        drawnPathLR.textureMode = LineTextureMode.Tile;
        drawnPathLR.material.mainTexture = TapeMeasureToolkit.GetTickTexture();
        drawnPathLR.material.mainTextureScale = new Vector2(tapeTicksPerMeter, 1f);
    }

    // ========== Fiducial 테스트 점 (논문 4.2) ==========

    // 씬 PressableButton OnClicked에 연결
    public void ToggleFiducials()
    {
        fiducialsVisible = !fiducialsVisible;
        if (fiducialsVisible && fiducialMarkers.Count == 0)
            CreateFiducialMarkers();
        foreach (var m in fiducialMarkers)
            if (m != null) m.SetActive(fiducialsVisible);
        // MRC 영상 구간 동기화용 타임스탬프
        ExperimentLogger.Log("FIDUCIAL", fiducialsVisible ? 1 : 0, "toggle",
            fiducialPoints != null ? fiducialPoints.Length : 0);
    }

    private void CreateFiducialMarkers()
    {
        if (fiducialPoints == null || fiducialPoints.Length == 0 || objectToToggle == null) return;
        Texture2D crossTex = BuildCrossTexture();
        for (int i = 0; i < fiducialPoints.Length; i++)
        {
            GameObject q = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Collider col = q.GetComponent<Collider>();
            if (col != null) Destroy(col); // 측정 인터랙션 간섭 금지
            q.name = "Fiducial_" + i;
            q.transform.SetParent(objectToToggle.transform, false);
            q.transform.localPosition = fiducialPoints[i];
            q.transform.localScale = Vector3.one * fiducialCrossSizeMm;

            Renderer r = q.GetComponent<Renderer>();
            r.material = new Material(Shader.Find("Sprites/Default")); // Cull Off — 뒷면도 렌더
            r.material.mainTexture = crossTex;

            FiducialMarker fm = q.AddComponent<FiducialMarker>();
            fm.baseLocalPos = fiducialPoints[i];
            fm.towardCameraMm = fiducialTowardCameraMm;

            q.SetActive(false);
            fiducialMarkers.Add(q);
        }
    }

    // 65x65(홀수 — 중심 픽셀이 정확히 존재) 마젠타 십자, 배경 투명, 팔 두께 5px
    private static Texture2D fiducialCrossTex;
    private static Texture2D BuildCrossTexture()
    {
        if (fiducialCrossTex != null) return fiducialCrossTex;
        const int N = 65;
        const int half = N / 2;
        const int arm = 2;
        var tex = new Texture2D(N, N, TextureFormat.RGBA32, false);
        var px = new Color32[N * N];
        var clear = new Color32(0, 0, 0, 0);
        var magenta = new Color32(255, 0, 255, 255);
        for (int i = 0; i < px.Length; i++) px[i] = clear;
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
                if (Mathf.Abs(x - half) <= arm || Mathf.Abs(y - half) <= arm)
                    px[y * N + x] = magenta;
        tex.SetPixels32(px);
        tex.Apply(false, true);
        tex.wrapMode = TextureWrapMode.Clamp;
        fiducialCrossTex = tex;
        return tex;
    }

    // ========== Helper Methods ==========

    private void ClearAll()
    {
        if (isLandmarkTutorialMode) EndLandmarkTutorial();
        if (isPathTutorialMode) EndPathTutorial();
        if (isPickLandmarkMode) EndPickLandmark();
        if (isDrawPathMode) EndDrawPath();
        ClearEducationAnswer();

        if (hintText != null) hintText.gameObject.SetActive(false);
        if (resultText != null) resultText.gameObject.SetActive(false);
    }

    private void AddXRClickEvent(GameObject obj, int index, bool isLandmark)
    {
        Collider col = obj.GetComponent<Collider>();
        if (col == null)
        {
            SphereCollider sphereCol = obj.AddComponent<SphereCollider>();
            sphereCol.radius = 0.5f;
        }

        XRSimpleInteractable interactable = obj.GetComponent<XRSimpleInteractable>();
        if (interactable == null)
            interactable = obj.AddComponent<XRSimpleInteractable>();

        int capturedIndex = index;
        bool capturedIsLandmark = isLandmark;

        interactable.selectEntered.AddListener((args) =>
        {
            if (capturedIsLandmark)
                OnLandmarkClicked(capturedIndex);
            else
                OnPathClicked(capturedIndex);
        });
    }

    private GameObject CreateLabel(string header, string mainText, Transform parent, Vector3 offset, int landmarkIndex = -1, int pathIndex = -1)
    {
        if (landmarkLabelPrefab == null)
            return CreateLabelFallback(header + "\n" + mainText, parent, offset);

        GameObject labelObj = Instantiate(landmarkLabelPrefab, parent);
        labelObj.name = "Label_" + header;
        labelObj.transform.localPosition = offset;
        labelObj.transform.localScale = Vector3.one * 100f;

        Canvas canvas = labelObj.GetComponentInChildren<Canvas>();
        if (canvas != null)
        {
            Transform canvasTransform = canvas.transform;
            TextMeshProUGUI headerTMP = canvasTransform.Find("Header")?.GetComponent<TextMeshProUGUI>();
            if (headerTMP != null) headerTMP.text = header;
            TextMeshProUGUI mainTMP = canvasTransform.Find("Main Text")?.GetComponent<TextMeshProUGUI>();
            if (mainTMP != null) mainTMP.text = mainText;
        }

        if (landmarkIndex >= 0)
        {
            LandmarkLabelController controller = labelObj.AddComponent<LandmarkLabelController>();
            controller.Initialize(this, landmarkIndex);
        }
        else if (pathIndex >= 0)
        {
            PathLabelController controller = labelObj.AddComponent<PathLabelController>();
            controller.Initialize(this, pathIndex);
        }

        return labelObj;
    }

    private GameObject CreateLabelFallback(string text, Transform parent, Vector3 offset)
    {
        GameObject labelObj = new GameObject("Label_Fallback");
        labelObj.transform.SetParent(parent);
        labelObj.transform.localPosition = offset;

        TextMeshPro tmp = labelObj.AddComponent<TextMeshPro>();
        tmp.text = text;
        tmp.fontSize = 36;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.color = Color.white;

        RectTransform rect = labelObj.GetComponent<RectTransform>();
        rect.sizeDelta = new Vector2(200, 100);
        tmp.enableWordWrapping = true;

        return labelObj;
    }

    private Vector3 GetLabelOffset(Vector3 markerLocalPos)
    {
        Vector3 dir = markerLocalPos.normalized;
        return dir * 11f + new Vector3(0, 9f, 0);
    }

    public string[] GetLandmarkNames()
    {
        if (Landmark == null) return new string[0];
        string[] names = new string[Landmark.Length];
        for (int i = 0; i < Landmark.Length; i++)
            names[i] = Landmark[i].Name;
        return names;
    }

    public string[] GetPathNames()
    {
        if (Path == null) return new string[0];
        string[] names = new string[Path.Length];
        for (int i = 0; i < Path.Length; i++)
            names[i] = Path[i].Name;
        return names;
    }

    public int GetLandmarkCount() => Landmark != null ? Landmark.Length : 0;
    public int GetPathCount() => Path != null ? Path.Length : 0;
}