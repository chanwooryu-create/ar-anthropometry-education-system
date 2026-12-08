using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Filtering;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using MixedReality.Toolkit.Input;

public class PointerClickHandler : MonoBehaviour, IXRSelectFilter
{
    [Header("Reference")]
    public BodyAnalyzerHoloLens bodyAnalyzer;

    [Header("Ray Interactors (Far Ray)")]
    public MRTKRayInteractor rightRayInteractor;
    public MRTKRayInteractor leftRayInteractor;

    [Header("Settings")]
    public float pinchStartThreshold = 0.4f;
    public float pinchEndThreshold = 0.1f;
    public float dragEndGracePeriod = 0.5f;
    [Tooltip("점 추가 최소 시간 간격 (초)")]
    public float dragTimeInterval = 0.05f;
    [Tooltip("점 추가 최소 이동 거리 (m) — 제자리 지터로 인한 점 누적 방지")]
    public float dragMinDistance = 0.005f;
    [Tooltip("poke 시작 밴드 (m) — 이 안으로 들어와야 스트로크 시작 (접근 궤적 오염 방지). 전 모드 공통")]
    public float pokeStartBand = 0.025f;
    [Tooltip("poke 유지 밴드 (m) — 시작 후 이 밖으로 나가면 종료 (곡면 추적은 관대하게)")]
    public float pokeContinueBand = 0.05f;
    [Tooltip("한 프레임에 이 거리 이상 튀는 점은 오인식으로 간주하고 버림 (m)")]
    public float maxJumpDistance = 0.15f;
    [Tooltip("poke 드로잉 종료 유예 (초) — 핀치용 grace보다 짧게")]
    public float pokeEndGracePeriod = 0.2f;
    [Tooltip("poke 진단 로그 (0.5초 주기, CSV POKE_DBG) — 원인 확인 후 끌 것")]
    public bool enablePokeDebugLog = true;
    private float pokeDbgTimer;

    // 드로잉 세션 입력 잠금: 시작한 입력 방식/손만 인정
    private enum DragSource { None, Poke, Pinch }
    private DragSource activeSource = DragSource.None;
    private IXRInteractor sessionPokeInteractor;

    [Header("Smoothing (One-Euro Filter)")]
    public float filterMinCutoff = 1.5f;
    public float filterBeta = 0.03f;
    private readonly OneEuroFilterV3 pointFilter = new OneEuroFilterV3();

    private XRSimpleInteractable interactable;
    private Collider mannequinCollider;

    // 드래그 상태
    private bool isDragSessionActive = false;
    private Vector3 lastDragPoint;
    private float lastDragTime = 0f;
    private int dragPointCount = 0;

    // Grace period
    private float noInputTimer = 0f;

    // Poke 상태
    private bool isPokeHovering = false;
    private IXRInteractor currentPokeInteractor = null;



    // ========== IXRSelectFilter ==========

    public bool canProcess => isActiveAndEnabled;

    public bool Process(IXRSelectInteractor interactor, IXRSelectInteractable interactable)
    {
        if (bodyAnalyzer != null && bodyAnalyzer.IsDrawPathMode())
            return false;
        return true;
    }

    // ========== Lifecycle ==========

    void Start()
    {
        interactable = GetComponent<XRSimpleInteractable>();
        mannequinCollider = GetComponent<Collider>();

        if (interactable != null)
        {
            interactable.selectFilters.Add(this);
            interactable.selectEntered.AddListener(OnSelectEntered);
            interactable.hoverEntered.AddListener(OnHoverEntered);
            interactable.hoverExited.AddListener(OnHoverExited);
        }

        if (bodyAnalyzer == null)
            bodyAnalyzer = FindObjectOfType<BodyAnalyzerHoloLens>();

        AutoFindRayInteractors();
    }

    private void AutoFindRayInteractors()
    {
        if (rightRayInteractor == null || leftRayInteractor == null)
        {
            var rays = FindObjectsOfType<MRTKRayInteractor>();
            foreach (var ray in rays)
            {
                string path = GetHierarchyPath(ray.transform);
                if (path.Contains("Right")) rightRayInteractor = ray;
                else if (path.Contains("Left")) leftRayInteractor = ray;
            }
        }
    }

    private string GetHierarchyPath(Transform t)
    {
        string path = t.name;
        while (t.parent != null) { t = t.parent; path = t.name + "/" + path; }
        return path;
    }

    void OnDestroy()
    {
        if (interactable != null)
        {
            interactable.selectFilters.Remove(this);
            interactable.selectEntered.RemoveListener(OnSelectEntered);
            interactable.hoverEntered.RemoveListener(OnHoverEntered);
            interactable.hoverExited.RemoveListener(OnHoverExited);
        }
    }

    // ========== Update ==========

    void Update()
    {
        if (bodyAnalyzer == null || !bodyAnalyzer.IsDrawPathMode())
        {
            if (isDragSessionActive) ForceEndDrag();
            return;
        }

        // 입력 감지
        Vector3? hitPoint = null;
        DragSource source = DragSource.None;

        // 1. Poke 우선 — 손끝이 표면 밴드 안이면 poke 의도가 명백하므로 pinch 세션도 선점 가능.
        //    (poke 자세에서 SelectProgress가 0.4를 넘어 pinch가 세션을 먼저 잡으면
        //     poke가 영구 차단되는 문제 방지. hover는 인터랙터 획득용으로만 사용)
        if (currentPokeInteractor != null &&
            (activeSource == DragSource.None ||
             activeSource == DragSource.Pinch ||
             ReferenceEquals(currentPokeInteractor, sessionPokeInteractor)))
        {
            // 히스테리시스: 시작은 좁게(접근 꼬리 방지), poke 세션 중에는 넓게(곡면 추적 유지)
            bool pokeSessionActive = isDragSessionActive && activeSource == DragSource.Poke;
            float band = pokeSessionActive ? pokeContinueBand : pokeStartBand;
            Vector3? pokeHit = GetPokeHitFromInteractor(currentPokeInteractor, band);
            if (pokeHit.HasValue)
            {
                if (activeSource == DragSource.Pinch)
                    ForceEndDrag(); // 핀치 세션 종료 → 이 프레임에 poke로 새 세션 시작 (다중획이라 점은 누적)
                hitPoint = pokeHit;
                source = DragSource.Poke;
            }
        }

        // 2. Pinch — poke로 시작한 세션에는 개입 금지 (손 뗄 때 핀치 오인식 방지)
        if (!hitPoint.HasValue && activeSource != DragSource.Poke)
        {
            MRTKRayInteractor activeRay = GetActiveRayInteractor();
            if (activeRay != null)
            {
                float threshold = isDragSessionActive ? pinchEndThreshold : pinchStartThreshold;
                if (activeRay.SelectProgress > threshold)
                {
                    hitPoint = RaycastMannequinAll(activeRay);
                    if (hitPoint.HasValue) source = DragSource.Pinch;
                }
            }
        }

        // 3. 상태 처리
        if (hitPoint.HasValue)
        {
            noInputTimer = 0f;

            if (!isDragSessionActive)
            {
                isDragSessionActive = true;
                activeSource = source;
                sessionPokeInteractor = (source == DragSource.Poke) ? currentPokeInteractor : null;
                pointFilter.Reset();
                Vector3 p0 = pointFilter.Filter(hitPoint.Value, Time.time, filterMinCutoff, filterBeta);
                lastDragPoint = p0;
                lastDragTime = Time.time;
                dragPointCount = 1;
                bodyAnalyzer.OnPointerDragStart(p0);
            }
            else
            {
                // 지터 제거 후, 시간 + 최소거리 조건을 모두 만족할 때만 점 추가
                Vector3 p = pointFilter.Filter(hitPoint.Value, Time.time, filterMinCutoff, filterBeta);
                float move = Vector3.Distance(p, lastDragPoint);
                if (move > maxJumpDistance)
                {
                    // 순간이동 수준의 점프는 오인식으로 간주하고 버림
                }
                else if (Time.time - lastDragTime >= dragTimeInterval && move >= dragMinDistance)
                {
                    bodyAnalyzer.OnPointerDrag(p);
                    lastDragPoint = p;
                    lastDragTime = Time.time;
                    dragPointCount++;
                }
            }
        }
        else if (isDragSessionActive)
        {
            noInputTimer += Time.deltaTime;
            // poke는 접촉이 끊기면 빨리 종료, 핀치는 flicker 대비 길게 유지
            float grace = (activeSource == DragSource.Poke) ? pokeEndGracePeriod : dragEndGracePeriod;
            if (noInputTimer >= grace)
            {
                ForceEndDrag();
            }
        }

        // poke 파이프라인 진단 (0.5초 주기)
        // values = activeSource(0/1/2), hover, 인터랙터확보, 투영성공, 손끝-표면거리(mm, 실패시 -1), SelectProgress
        if (enablePokeDebugLog)
        {
            pokeDbgTimer += Time.deltaTime;
            if (pokeDbgTimer >= 0.5f)
            {
                pokeDbgTimer = 0f;
                float distMm = -1f;
                int projOk = 0;
                if (currentPokeInteractor != null && bodyAnalyzer != null)
                {
                    Transform tt = currentPokeInteractor.transform;
                    if (currentPokeInteractor is XRBaseInteractor bi && bi.attachTransform != null)
                        tt = bi.attachTransform;
                    if (bodyAnalyzer.TryGetSurfacePoint(tt.position, out Vector3 sp, pokeContinueBand))
                    {
                        projOk = 1;
                        distMm = Vector3.Distance(tt.position, sp) * 1000f;
                    }
                }
                MRTKRayInteractor dbgRay = GetActiveRayInteractor();
                ExperimentLogger.Log("POKE_DBG", (int)activeSource, "poke_diag",
                    isPokeHovering ? 1f : 0f,
                    currentPokeInteractor != null ? 1f : 0f,
                    projOk, distMm,
                    dbgRay != null ? dbgRay.SelectProgress : -1f);
            }
        }
    }

    private void ForceEndDrag()
    {
        if (isDragSessionActive)
        {
            bodyAnalyzer.OnPointerDragEnd();
            isDragSessionActive = false;
            noInputTimer = 0f;
            activeSource = DragSource.None;
            sessionPokeInteractor = null;
        }
    }

    // ========== Raycast (RaycastNonAlloc으로 공간 메시 관통) ==========

    private MRTKRayInteractor GetActiveRayInteractor()
    {
        float right = rightRayInteractor != null ? rightRayInteractor.SelectProgress : 0f;
        float left = leftRayInteractor != null ? leftRayInteractor.SelectProgress : 0f;
        if (right >= left && rightRayInteractor != null) return rightRayInteractor;
        return leftRayInteractor;
    }

    private readonly RaycastHit[] _rayBuf = new RaycastHit[16];

    private Vector3? RaycastMannequinAll(MRTKRayInteractor ray)
    {
        if (ray == null || mannequinCollider == null) return null;

        Ray physicsRay = new Ray(ray.transform.position, ray.transform.forward);

        // NonAlloc: 매 프레임 배열 할당 제거 (GC 스파이크 방지)
        int n = Physics.RaycastNonAlloc(physicsRay, _rayBuf, 10f);
        float closestDist = float.MaxValue;
        Vector3? closestPoint = null;

        for (int i = 0; i < n; i++)
        {
            if (_rayBuf[i].collider == mannequinCollider && _rayBuf[i].distance < closestDist)
            {
                closestDist = _rayBuf[i].distance;
                closestPoint = _rayBuf[i].point;
            }
        }

        return closestPoint;
    }

    // ========== Poke (Hover 이벤트 기반) ==========

    private void OnHoverEntered(HoverEnterEventArgs args)
    {
        if (!IsPokeInteractor(args.interactorObject)) return;

        isPokeHovering = true;
        currentPokeInteractor = args.interactorObject;

        if (bodyAnalyzer != null && !bodyAnalyzer.IsDrawPathMode())
        {
            Vector3? hit = GetPokeHitFromInteractor(args.interactorObject, pokeStartBand);
            if (hit.HasValue) bodyAnalyzer.OnPointerClick(hit.Value);
        }
    }

    private void OnHoverExited(HoverExitEventArgs args)
    {
        if (!IsPokeInteractor(args.interactorObject)) return;
        isPokeHovering = false;
        // currentPokeInteractor는 유지 — hover는 획득용이고, 그리기 여부는 표면 밴드가 판정.
        // (MRTK3 poke hover는 거의 접촉 시에만 발화해 곡면에서 계속 끊기므로 게이트로 쓰지 않음)
    }

    private bool IsPokeInteractor(IXRInteractor interactor)
    {
        if (interactor == null) return false;
        string name = interactor.transform.gameObject.name.ToLower();
        return name.Contains("poke") || name.Contains("indextip");
    }

    private Vector3? GetPokeHitFromInteractor(IXRInteractor interactor, float band)
    {
        if (interactor == null || bodyAnalyzer == null) return null;
        Transform t = interactor.transform;
        if (interactor is XRBaseInteractor baseInt && baseInt.attachTransform != null)
            t = baseInt.attachTransform;

        // 접촉 판정 대신 표면 투영: 손끝이 밴드 안이면 최근접 표면점을 그림
        // (촉각 없는 홀로그램에서 접촉 들락날락으로 경로 끊기는 문제 해결)
        if (bodyAnalyzer.TryGetSurfacePoint(t.position, out Vector3 sp, band))
            return sp;
        return null;
    }

    // ========== Select 이벤트 (Pick Landmark 등) ==========

    private void OnSelectEntered(SelectEnterEventArgs args)
    {
        if (args.interactorObject is XRRayInteractor rayInteractor)
        {
            if (rayInteractor.TryGetCurrent3DRaycastHit(out RaycastHit hit))
                bodyAnalyzer?.OnPointerClick(hit.point);
        }
    }

    // ========== One-Euro Filter (Casiez et al., CHI 2012) ==========

    private class OneEuroFilterV3
    {
        private bool initialized;
        private Vector3 xPrev, dxPrev;
        private float tPrev;

        public void Reset() { initialized = false; }

        public Vector3 Filter(Vector3 x, float t, float minCutoff, float beta)
        {
            if (!initialized)
            {
                initialized = true;
                xPrev = x; dxPrev = Vector3.zero; tPrev = t;
                return x;
            }

            float dt = Mathf.Max(t - tPrev, 1e-4f);
            tPrev = t;

            Vector3 dx = (x - xPrev) / dt;
            dxPrev = Vector3.Lerp(dxPrev, dx, Alpha(1f, dt));

            // 속도가 빠르면 cutoff를 올려 lag 최소화, 느리면 지터 강하게 억제
            float cutoff = minCutoff + beta * dxPrev.magnitude;
            xPrev = Vector3.Lerp(xPrev, x, Alpha(cutoff, dt));
            return xPrev;
        }

        private static float Alpha(float cutoff, float dt)
        {
            float tau = 1f / (2f * Mathf.PI * cutoff);
            return 1f / (1f + tau / dt);
        }
    }
}