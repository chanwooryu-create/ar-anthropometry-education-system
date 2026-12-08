/*
 * TapeMeasureToolkit.cs
 * =====================
 * 줄자 은유 측정 인터랙션의 기하 코어 (논문 4.1 기법 비교용)
 *  - MeshGeodesic : 메쉬 정점 그래프 Dijkstra 측지선 (Pin & Wrap 모드)
 *  - PlaneCutter  : 삼각형-평면 교차 → 윤곽 체인 → 둘레 (Girth Tape 모드)
 *  - RelaxOnSurface / GetTickTexture 유틸
 * 좌표계: objectToToggle 로컬(mm) — PathToolkit / SurfaceGrid와 동일
 * 의존성: UnityEngine만 (MRTK 무관). 무거운 연산은 핀 배치/드래그 시점에만 수행.
 */

using System.Collections.Generic;
using UnityEngine;

public static class TapeMeasureToolkit
{
    // Dijkstra 정점 경로(모서리 지그재그)를 리샘플 + 스무딩 + 표면 재투영 반복으로
    // 측지선에 근사시킴. 양 끝점(핀)은 고정. 길이가 수렴하면(0.1%) 조기 종료.
    public static List<Vector3> RelaxOnSurface(List<Vector3> path, SurfaceGrid grid, float spacing, int maxRounds = 10)
    {
        if (path == null || path.Count < 2)
            return path != null ? new List<Vector3>(path) : new List<Vector3>();

        List<Vector3> p = PathToolkit.Resample(path, spacing);
        float prevLen = PathToolkit.PolylineLength(p);
        for (int r = 0; r < maxRounds; r++)
        {
            p = PathToolkit.Smooth(p, 2, 0.5f);
            if (grid != null)
                for (int i = 1; i < p.Count - 1; i++)
                    p[i] = grid.ClosestPoint(p[i]);

            float len = PathToolkit.PolylineLength(p);
            if (Mathf.Abs(prevLen - len) < prevLen * 0.001f) break;
            prevLen = len;
        }
        return p;
    }

    // 줄자 눈금 텍스처 (LineRenderer Tile 모드용, 가로 1타일 = 눈금 1칸)
    private static Texture2D tickTex;
    public static Texture2D GetTickTexture()
    {
        if (tickTex != null) return tickTex;

        const int W = 32, H = 4;
        tickTex = new Texture2D(W, H, TextureFormat.RGBA32, false);
        Color32[] px = new Color32[W * H];
        Color32 bg = new Color32(255, 255, 255, 255);
        Color32 tick = new Color32(35, 35, 35, 255);
        for (int i = 0; i < px.Length; i++) px[i] = bg;
        for (int y = 0; y < H; y++) { px[y * W] = tick; px[y * W + 1] = tick; } // 주눈금 (2px)
        for (int y = H / 2; y < H; y++) px[y * W + W / 2] = tick;               // 중간 보조눈금
        tickTex.SetPixels32(px);
        tickTex.wrapMode = TextureWrapMode.Repeat;
        tickTex.filterMode = FilterMode.Point;
        tickTex.Apply(false, true);
        return tickTex;
    }
}

// 메쉬 정점 그래프 최단경로 (Dijkstra). 생성 시 1회 그래프 구축, 질의는 핀 배치 시점.
// tri=5600 규모에서 질의당 수 ms 이하 — HoloLens 2에서 프레임 예산 문제 없음.
public class MeshGeodesic
{
    private readonly Vector3[] pos;   // 웰딩된 정점 위치 (로컬 mm)
    private readonly int[][] nbr;     // 인접 리스트

    // Dijkstra 스크래치 (매 질의 재사용 — GC 없음)
    private readonly float[] dist;
    private readonly int[] prev;
    private readonly bool[] done;
    private int[] heapV;
    private float[] heapD;
    private int heapN;

    public int VertexCount { get { return pos != null ? pos.Length : 0; } }

    public MeshGeodesic(Mesh mesh, Transform meshTransform, Transform localSpace)
    {
        Vector3[] verts = mesh.vertices;
        int[] tris = mesh.triangles;

        // 1) 메쉬 로컬 → objectToToggle 로컬(mm) 변환 + 0.1mm 격자 웰딩
        //    (UV 심에서 분리된 중복 정점을 병합 — 안 하면 그래프가 심에서 단절됨)
        Dictionary<Vector3Int, int> map = new Dictionary<Vector3Int, int>(verts.Length);
        int[] remap = new int[verts.Length];
        List<Vector3> posList = new List<Vector3>(verts.Length);
        for (int i = 0; i < verts.Length; i++)
        {
            Vector3 p = localSpace.InverseTransformPoint(meshTransform.TransformPoint(verts[i]));
            Vector3Int key = new Vector3Int(
                Mathf.RoundToInt(p.x * 10f),
                Mathf.RoundToInt(p.y * 10f),
                Mathf.RoundToInt(p.z * 10f));
            int idx;
            if (!map.TryGetValue(key, out idx))
            {
                idx = posList.Count;
                posList.Add(p);
                map.Add(key, idx);
            }
            remap[i] = idx;
        }

        // 2) 인접 리스트 + 엣지 중점 Steiner 노드 (빌드 1회이므로 HashSet 허용)
        //    정점만 쓰면 경로가 메쉬 결(엣지 방향)에 갇혀 우회·방향 왜곡 발생
        //    → 각 엣지 중점을 노드로 추가하고 삼각형 내 6노드를 완전연결해 방향 자유도 확대
        List<HashSet<int>> nbrSets = new List<HashSet<int>>(posList.Count * 4);
        for (int i = 0; i < posList.Count; i++) nbrSets.Add(new HashSet<int>());

        Dictionary<long, int> midMap = new Dictionary<long, int>();
        int MidNode(int a, int b)
        {
            long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
            int idx;
            if (!midMap.TryGetValue(key, out idx))
            {
                idx = posList.Count;
                posList.Add((posList[a] + posList[b]) * 0.5f);
                nbrSets.Add(new HashSet<int>());
                midMap.Add(key, idx);
            }
            return idx;
        }
        void Link(int x, int y)
        {
            if (x < 0 || y < 0 || x == y) return;
            nbrSets[x].Add(y);
            nbrSets[y].Add(x);
        }

        int[] triNodes = new int[6];
        for (int t = 0; t + 2 < tris.Length; t += 3)
        {
            int a = remap[tris[t]], b = remap[tris[t + 1]], c = remap[tris[t + 2]];
            triNodes[0] = a;
            triNodes[1] = b;
            triNodes[2] = c;
            triNodes[3] = a != b ? MidNode(a, b) : -1;
            triNodes[4] = b != c ? MidNode(b, c) : -1;
            triNodes[5] = c != a ? MidNode(c, a) : -1;
            for (int x = 0; x < 6; x++)
                for (int y = x + 1; y < 6; y++)
                    Link(triNodes[x], triNodes[y]);
        }

        nbr = new int[posList.Count][];
        for (int i = 0; i < posList.Count; i++)
        {
            nbr[i] = new int[nbrSets[i].Count];
            nbrSets[i].CopyTo(nbr[i]);
        }
        pos = posList.ToArray(); // Steiner 노드까지 포함해 확정

        dist = new float[pos.Length];
        prev = new int[pos.Length];
        done = new bool[pos.Length];
        heapV = new int[Mathf.Max(64, pos.Length)];
        heapD = new float[heapV.Length];
    }

    public int NearestVertex(Vector3 p)
    {
        int best = -1;
        float bestD2 = float.MaxValue;
        for (int i = 0; i < pos.Length; i++)
        {
            float d2 = (pos[i] - p).sqrMagnitude;
            if (d2 < bestD2) { bestD2 = d2; best = i; }
        }
        return best;
    }

    // from→to 최단 정점 경로. 결과: [from, 정점들..., to] (로컬 mm)
    // 경로를 못 찾으면 false (결과에는 [from, to]만 남음 — 호출측 폴백용)
    public bool TryFindPath(Vector3 from, Vector3 to, List<Vector3> result)
    {
        result.Clear();
        result.Add(from);
        if (pos.Length == 0) { result.Add(to); return false; }

        int s = NearestVertex(from);
        int t = NearestVertex(to);
        if (s != t)
        {
            if (!Dijkstra(s, t)) { result.Add(to); return false; }
            List<int> stack = new List<int>(64);
            for (int v = t; v != -1; v = prev[v]) stack.Add(v);
            for (int i = stack.Count - 1; i >= 0; i--) result.Add(pos[stack[i]]);
        }
        result.Add(to);

        // 연속 중복점 제거 (핀이 정점과 겹치는 경우 등)
        for (int i = result.Count - 1; i > 0; i--)
            if ((result[i] - result[i - 1]).sqrMagnitude < 0.01f)
                result.RemoveAt(i);
        return result.Count >= 2;
    }

    private bool Dijkstra(int s, int t)
    {
        for (int i = 0; i < dist.Length; i++)
        {
            dist[i] = float.MaxValue;
            done[i] = false;
            prev[i] = -1;
        }
        heapN = 0;
        dist[s] = 0f;
        Push(s, 0f);

        while (heapN > 0)
        {
            int u; float du;
            Pop(out u, out du);
            if (done[u]) continue;
            done[u] = true;
            if (u == t) return true;

            int[] adj = nbr[u];
            for (int k = 0; k < adj.Length; k++)
            {
                int v = adj[k];
                if (done[v]) continue;
                float nd = du + Vector3.Distance(pos[u], pos[v]);
                if (nd < dist[v])
                {
                    dist[v] = nd;
                    prev[v] = u;
                    Push(v, nd);
                }
            }
        }
        return false;
    }

    // ----- 최소 힙 (lazy deletion) -----
    private void Push(int v, float d)
    {
        if (heapN == heapV.Length)
        {
            System.Array.Resize(ref heapV, heapN * 2);
            System.Array.Resize(ref heapD, heapN * 2);
        }
        int i = heapN++;
        heapV[i] = v; heapD[i] = d;
        while (i > 0)
        {
            int p = (i - 1) >> 1;
            if (heapD[p] <= heapD[i]) break;
            SwapHeap(i, p);
            i = p;
        }
    }

    private void Pop(out int v, out float d)
    {
        v = heapV[0]; d = heapD[0];
        heapN--;
        heapV[0] = heapV[heapN]; heapD[0] = heapD[heapN];
        int i = 0;
        while (true)
        {
            int l = 2 * i + 1, r = l + 1, m = i;
            if (l < heapN && heapD[l] < heapD[m]) m = l;
            if (r < heapN && heapD[r] < heapD[m]) m = r;
            if (m == i) break;
            SwapHeap(i, m);
            i = m;
        }
    }

    private void SwapHeap(int a, int b)
    {
        int tv = heapV[a]; heapV[a] = heapV[b]; heapV[b] = tv;
        float td = heapD[a]; heapD[a] = heapD[b]; heapD[b] = td;
    }
}

// 평면-메쉬 절단: 교차 선분 수집 → 끝점 해시 체인 → seed에 가장 가까운 (닫힌) 윤곽 반환.
// 버퍼 재사용으로 실시간(드래그 중 ≤20Hz) 호출 대응. tri=5600에서 호출당 1ms 미만 수준.
public class PlaneCutter
{
    private readonly Vector3[] v0, v1, v2;   // 삼각형 정점 (로컬 mm)

    // 재사용 버퍼
    private readonly List<Vector3> segA = new List<Vector3>();
    private readonly List<Vector3> segB = new List<Vector3>();
    private readonly Dictionary<long, int> endFirst = new Dictionary<long, int>();
    private readonly Dictionary<long, int> endSecond = new Dictionary<long, int>();
    private bool[] used = new bool[256];
    private readonly List<Vector3> chainBuf = new List<Vector3>();
    private readonly List<Vector3> bestBuf = new List<Vector3>();

    public PlaneCutter(Mesh mesh, Transform meshTransform, Transform localSpace)
    {
        Vector3[] verts = mesh.vertices;
        int[] tris = mesh.triangles;

        Vector3[] lv = new Vector3[verts.Length];
        for (int i = 0; i < verts.Length; i++)
            lv[i] = localSpace.InverseTransformPoint(meshTransform.TransformPoint(verts[i]));

        int triCount = tris.Length / 3;
        v0 = new Vector3[triCount];
        v1 = new Vector3[triCount];
        v2 = new Vector3[triCount];
        for (int t = 0; t < triCount; t++)
        {
            v0[t] = lv[tris[t * 3]];
            v1[t] = lv[tris[t * 3 + 1]];
            v2[t] = lv[tris[t * 3 + 2]];
        }
    }

    // planePoint/planeNormal로 정의된 평면으로 절단, seed에 가장 가까운 윤곽을 outContour에 반환.
    // closed=true면 폐곡선 (outContour 마지막 점 == 첫 점으로 닫혀 있음)
    public bool TryCut(Vector3 planePoint, Vector3 planeNormal, Vector3 seed,
                       List<Vector3> outContour, out bool closed)
    {
        closed = false;
        outContour.Clear();
        Vector3 n = planeNormal.normalized;
        if (n.sqrMagnitude < 1e-8f || v0.Length == 0) return false;

        // 1) 삼각형-평면 교차 선분 수집
        segA.Clear();
        segB.Clear();
        for (int t = 0; t < v0.Length; t++)
        {
            float d0 = Vector3.Dot(n, v0[t] - planePoint);
            float d1 = Vector3.Dot(n, v1[t] - planePoint);
            float d2 = Vector3.Dot(n, v2[t] - planePoint);
            // 꼭짓점이 평면 위에 놓이는 퇴화 회피 (같은 정점은 인접 삼각형에서도 같은 값 → 일관됨)
            if (Mathf.Abs(d0) < 1e-4f) d0 = 1e-4f;
            if (Mathf.Abs(d1) < 1e-4f) d1 = 1e-4f;
            if (Mathf.Abs(d2) < 1e-4f) d2 = 1e-4f;

            bool s0 = d0 > 0f, s1 = d1 > 0f, s2 = d2 > 0f;
            if (s0 == s1 && s1 == s2) continue;

            Vector3 pA = Vector3.zero, pB = Vector3.zero;
            int m = 0;
            CrossEdge(v0[t], v1[t], d0, d1, ref pA, ref pB, ref m);
            CrossEdge(v1[t], v2[t], d1, d2, ref pA, ref pB, ref m);
            CrossEdge(v2[t], v0[t], d2, d0, ref pA, ref pB, ref m);
            if (m == 2 && (pA - pB).sqrMagnitude > 1e-6f)
            {
                segA.Add(pA);
                segB.Add(pB);
            }
        }
        if (segA.Count == 0) return false;

        // 2) 끝점 해시 (0.05mm 격자) — 각 키에 최대 2개 (매니폴드 내부 간선)
        endFirst.Clear();
        endSecond.Clear();
        if (used.Length < segA.Count)
            used = new bool[Mathf.NextPowerOfTwo(segA.Count)];
        else
            System.Array.Clear(used, 0, used.Length);
        for (int i = 0; i < segA.Count; i++)
        {
            AddEnd(Key(segA[i]), i << 1);
            AddEnd(Key(segB[i]), (i << 1) | 1);
        }

        // 3) 체인 구성 → 닫힌 루프 우선 + seed 최근접 선택
        float bestD2 = float.MaxValue;
        bool bestClosed = false;
        bestBuf.Clear();
        for (int i = 0; i < segA.Count; i++)
        {
            if (used[i]) continue;
            bool loopClosed = BuildChain(i);
            if (chainBuf.Count < 2) continue;
            float d2 = MinSqrDist(chainBuf, seed);
            bool better = (loopClosed && !bestClosed) ||
                          (loopClosed == bestClosed && d2 < bestD2);
            if (better)
            {
                bestD2 = d2;
                bestClosed = loopClosed;
                bestBuf.Clear();
                bestBuf.AddRange(chainBuf);
            }
        }
        if (bestBuf.Count < 2) return false;

        outContour.AddRange(bestBuf);
        if (bestClosed) outContour.Add(bestBuf[0]); // 닫힘 명시 (둘레 길이에 포함)
        closed = bestClosed;
        return true;
    }

    // a→b를 잇는 '평면호(planar arc)': 두 핀을 포함하면서 refNormal에 최대한 평행한 평면으로
    // 표면을 절단하고, 윤곽 위에서 a→b의 짧은 쪽 호를 반환. 핀을 정확히 통과함.
    // (N핀 girth 랩용 — 핀들이 한 평면 위면 단일 평면 절단과 동일해지는 일반화)
    private readonly List<Vector3> arcContour = new List<Vector3>();

    public bool TryCutArc(Vector3 a, Vector3 b, Vector3 refNormal, List<Vector3> outArc)
    {
        outArc.Clear();
        Vector3 ab = b - a;
        if (ab.sqrMagnitude < 1e-6f) return false;
        Vector3 u = ab.normalized;
        Vector3 n = refNormal - Vector3.Dot(refNormal, u) * u; // a,b를 포함하는 평면의 법선
        if (n.sqrMagnitude < 1e-8f) return false;

        bool closed;
        if (!TryCut(a, n, a, arcContour, out closed)) return false;

        int m = arcContour.Count;
        if (closed) m -= 1; // 닫힘 중복점 제외하고 인덱싱
        if (m < 2) return false;

        int ia = NearestIdx(arcContour, m, a);
        int ib = NearestIdx(arcContour, m, b);
        // b가 이 체인 위에 없으면(팔 등 다른 루프) 실패 → 호출측 폴백
        if ((arcContour[ib] - b).sqrMagnitude > 225f) return false; // 15mm
        if (ia == ib)
        {
            outArc.Add(a);
            outArc.Add(b);
            return true;
        }

        outArc.Add(a);
        if (closed)
        {
            // 두 방향 호 길이 비교 → 짧은 쪽 (핀 간격은 반둘레 미만 전제)
            float fwd = 0f;
            for (int i = ia; i != ib; i = (i + 1) % m)
                fwd += Vector3.Distance(arcContour[i], arcContour[(i + 1) % m]);
            float total = 0f;
            for (int i = 0; i < m; i++)
                total += Vector3.Distance(arcContour[i], arcContour[(i + 1) % m]);
            if (fwd <= total - fwd)
                for (int i = (ia + 1) % m; i != ib; i = (i + 1) % m) outArc.Add(arcContour[i]);
            else
                for (int i = (ia - 1 + m) % m; i != ib; i = (i - 1 + m) % m) outArc.Add(arcContour[i]);
        }
        else
        {
            if (ia < ib) for (int i = ia + 1; i < ib; i++) outArc.Add(arcContour[i]);
            else for (int i = ia - 1; i > ib; i--) outArc.Add(arcContour[i]);
        }
        outArc.Add(b);
        return outArc.Count >= 2;
    }

    private static int NearestIdx(List<Vector3> pts, int count, Vector3 p)
    {
        int best = 0;
        float bestD2 = float.MaxValue;
        for (int i = 0; i < count; i++)
        {
            float d2 = (pts[i] - p).sqrMagnitude;
            if (d2 < bestD2) { bestD2 = d2; best = i; }
        }
        return best;
    }

    private static void CrossEdge(Vector3 a, Vector3 b, float da, float db,
                                  ref Vector3 pA, ref Vector3 pB, ref int m)
    {
        if ((da > 0f) == (db > 0f)) return;
        float t = da / (da - db);
        Vector3 p = a + t * (b - a);
        if (m == 0) pA = p;
        else if (m == 1) pB = p;
        m++;
    }

    // 0.05mm 격자 양자화 → 64bit 키 (좌표 ±26m 범위까지 안전)
    private static long Key(Vector3 p)
    {
        long qx = (long)Mathf.RoundToInt(p.x * 20f) + 1048576;
        long qy = (long)Mathf.RoundToInt(p.y * 20f) + 1048576;
        long qz = (long)Mathf.RoundToInt(p.z * 20f) + 1048576;
        return (qx << 42) | (qy << 21) | qz;
    }

    private void AddEnd(long key, int enc)
    {
        if (!endFirst.ContainsKey(key)) endFirst.Add(key, enc);
        else if (!endSecond.ContainsKey(key)) endSecond.Add(key, enc);
        // 3개 이상(비매니폴드)은 무시 — 체인이 그 지점에서 끊길 뿐 안전
    }

    private int FindOther(long key)
    {
        int e;
        if (endFirst.TryGetValue(key, out e) && !used[e >> 1]) return e;
        if (endSecond.TryGetValue(key, out e) && !used[e >> 1]) return e;
        return -1;
    }

    // start 선분에서 시작해 양방향으로 연장. 반환값: 폐곡선 여부
    private bool BuildChain(int start)
    {
        chainBuf.Clear();
        used[start] = true;
        chainBuf.Add(segA[start]);
        chainBuf.Add(segB[start]);
        bool loop = Extend(true);
        if (!loop) Extend(false);
        return loop;
    }

    private bool Extend(bool fromTail)
    {
        while (true)
        {
            Vector3 tip = fromTail ? chainBuf[chainBuf.Count - 1] : chainBuf[0];
            int enc = FindOther(Key(tip));
            if (enc < 0) return false;

            int seg = enc >> 1;
            used[seg] = true;
            Vector3 far = (enc & 1) == 0 ? segB[seg] : segA[seg];

            Vector3 opposite = fromTail ? chainBuf[0] : chainBuf[chainBuf.Count - 1];
            if ((far - opposite).sqrMagnitude < 0.0025f) // 0.05mm 격자 일치 → 루프 닫힘
                return true;

            if (fromTail) chainBuf.Add(far);
            else chainBuf.Insert(0, far);
        }
    }

    private static float MinSqrDist(List<Vector3> pts, Vector3 seed)
    {
        float best = float.MaxValue;
        for (int i = 0; i < pts.Count; i++)
        {
            float d = (pts[i] - seed).sqrMagnitude;
            if (d < best) best = d;
        }
        return best;
    }
}
