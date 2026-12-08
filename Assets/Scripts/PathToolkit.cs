/*
 * PathToolkit.cs
 * ==============
 * Draw Path 후처리 유틸리티 + 메쉬 표면 최근접점 그리드
 * 좌표계: objectToToggle 로컬 (단위 mm) — drawnPoints / Path[i].Point와 동일
 */

using System.Collections.Generic;
using UnityEngine;

public static class PathToolkit
{
    // Laplacian 스무딩 (양 끝점 고정) — 핸드트래킹 지터 제거
    public static List<Vector3> Smooth(List<Vector3> pts, int iterations = 3, float lambda = 0.5f)
    {
        if (pts == null) return new List<Vector3>();
        if (pts.Count < 3) return new List<Vector3>(pts);

        List<Vector3> a = new List<Vector3>(pts);
        List<Vector3> b = new List<Vector3>(pts);
        for (int it = 0; it < iterations; it++)
        {
            for (int i = 1; i < a.Count - 1; i++)
                b[i] = a[i] + lambda * (0.5f * (a[i - 1] + a[i + 1]) - a[i]);
            var tmp = a; a = b; b = tmp;
        }
        return a;
    }

    // 균일 간격 리샘플 — 지터로 인한 길이 과대측정 방지
    public static List<Vector3> Resample(List<Vector3> pts, float spacing)
    {
        List<Vector3> outPts = new List<Vector3>();
        if (pts == null || pts.Count == 0) return outPts;

        outPts.Add(pts[0]);
        if (pts.Count == 1 || spacing <= 0f) return outPts;

        float remain = spacing;
        for (int i = 0; i < pts.Count - 1; i++)
        {
            Vector3 p0 = pts[i], p1 = pts[i + 1];
            float seg = Vector3.Distance(p0, p1);
            if (seg < 1e-6f) continue;
            float t = 0f;
            while (seg - t >= remain)
            {
                t += remain;
                outPts.Add(Vector3.Lerp(p0, p1, t / seg));
                remain = spacing;
            }
            remain -= (seg - t);
        }
        if (Vector3.Distance(outPts[outPts.Count - 1], pts[pts.Count - 1]) > spacing * 0.25f)
            outPts.Add(pts[pts.Count - 1]);
        return outPts;
    }

    public static float PolylineLength(IList<Vector3> pts)
    {
        if (pts == null || pts.Count < 2) return 0f;
        float len = 0f;
        for (int i = 0; i < pts.Count - 1; i++)
            len += Vector3.Distance(pts[i], pts[i + 1]);
        return len;
    }

    // 형태 오차: drawn 각 점에서 truth 폴리라인까지 최단거리의 평균/최대 (mm)
    public static void Deviation(IList<Vector3> drawn, Vector3[] truth, out float mean, out float max)
    {
        mean = 0f; max = 0f;
        if (drawn == null || drawn.Count == 0 || truth == null || truth.Length < 2) return;

        float sum = 0f;
        for (int i = 0; i < drawn.Count; i++)
        {
            float d = DistToPolyline(drawn[i], truth);
            sum += d;
            if (d > max) max = d;
        }
        mean = sum / drawn.Count;
    }

    private static float DistToPolyline(Vector3 p, Vector3[] poly)
    {
        float best = float.MaxValue;
        for (int i = 0; i < poly.Length - 1; i++)
        {
            float d = DistToSegment(p, poly[i], poly[i + 1]);
            if (d < best) best = d;
        }
        return best;
    }

    private static float DistToSegment(Vector3 p, Vector3 a, Vector3 b)
    {
        Vector3 ab = b - a;
        float len2 = ab.sqrMagnitude;
        if (len2 < 1e-12f) return Vector3.Distance(p, a);
        float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / len2);
        return Vector3.Distance(p, a + t * ab);
    }
}

// 메쉬 표면 최근접점 질의용 uniform grid.
// non-convex MeshCollider에서 Collider.ClosestPoint가 동작하지 않아 자체 구현
public class SurfaceGrid
{
    private readonly float cell;
    private readonly Dictionary<Vector3Int, List<int>> buckets = new Dictionary<Vector3Int, List<int>>();
    private readonly Vector3[] v0, v1, v2;

    // meshTransform: 메쉬가 붙은 트랜스폼 / localSpace: drawnPoints 기준(objectToToggle)
    public SurfaceGrid(Mesh mesh, Transform meshTransform, Transform localSpace, float cellSize = 25f)
    {
        cell = cellSize;
        Vector3[] verts = mesh.vertices;
        int[] tris = mesh.triangles;

        // 메쉬 로컬 → 월드 → objectToToggle 로컬(mm)로 1회 변환
        Vector3[] lv = new Vector3[verts.Length];
        for (int i = 0; i < verts.Length; i++)
            lv[i] = localSpace.InverseTransformPoint(meshTransform.TransformPoint(verts[i]));

        int triCount = tris.Length / 3;
        v0 = new Vector3[triCount]; v1 = new Vector3[triCount]; v2 = new Vector3[triCount];
        for (int t = 0; t < triCount; t++)
        {
            v0[t] = lv[tris[t * 3]];
            v1[t] = lv[tris[t * 3 + 1]];
            v2[t] = lv[tris[t * 3 + 2]];

            Vector3 mn = Vector3.Min(v0[t], Vector3.Min(v1[t], v2[t]));
            Vector3 mx = Vector3.Max(v0[t], Vector3.Max(v1[t], v2[t]));
            Vector3Int c0 = Cell(mn), c1 = Cell(mx);
            for (int x = c0.x; x <= c1.x; x++)
                for (int y = c0.y; y <= c1.y; y++)
                    for (int z = c0.z; z <= c1.z; z++)
                    {
                        var key = new Vector3Int(x, y, z);
                        if (!buckets.TryGetValue(key, out var list))
                        {
                            list = new List<int>();
                            buckets[key] = list;
                        }
                        list.Add(t);
                    }
        }
    }

    private Vector3Int Cell(Vector3 p)
    {
        return new Vector3Int(
            Mathf.FloorToInt(p.x / cell),
            Mathf.FloorToInt(p.y / cell),
            Mathf.FloorToInt(p.z / cell));
    }

    // p(로컬 mm)의 최근접 표면점. maxRadius 내에 없으면 p 그대로 반환
    public Vector3 ClosestPoint(Vector3 p, float maxRadius = 100f)
    {
        TryClosestPoint(p, maxRadius, out Vector3 result);
        return result;
    }

    // 못 찾으면 false (ClosestPoint는 이때 입력점을 그대로 반환하므로 거리로 구분 불가 → poke 투영은 이걸 사용)
    public bool TryClosestPoint(Vector3 p, float maxRadius, out Vector3 result)
    {
        int maxRing = Mathf.CeilToInt(maxRadius / cell);
        Vector3Int c = Cell(p);
        float bestD2 = float.MaxValue;
        Vector3 best = p;
        bool found = false;

        for (int ring = 0; ring <= maxRing; ring++)
        {
            for (int x = -ring; x <= ring; x++)
                for (int y = -ring; y <= ring; y++)
                    for (int z = -ring; z <= ring; z++)
                    {
                        // ring 셸 표면 셀만 순회 (내부는 이전 ring에서 처리됨)
                        if (Mathf.Max(Mathf.Abs(x), Mathf.Max(Mathf.Abs(y), Mathf.Abs(z))) != ring)
                            continue;

                        var key = new Vector3Int(c.x + x, c.y + y, c.z + z);
                        if (!buckets.TryGetValue(key, out var list)) continue;

                        for (int i = 0; i < list.Count; i++)
                        {
                            int t = list[i];
                            Vector3 q = ClosestPointOnTriangle(p, v0[t], v1[t], v2[t]);
                            float d2 = (q - p).sqrMagnitude;
                            if (d2 < bestD2) { bestD2 = d2; best = q; found = true; }
                        }
                    }

            // 다음 ring의 최소 가능 거리보다 이미 가까우면 종료
            if (found && bestD2 <= (ring * cell) * (ring * cell)) break;
        }
        result = best;
        return found && bestD2 <= maxRadius * maxRadius;
    }

    // Ericson, Real-Time Collision Detection 5.1.5
    private static Vector3 ClosestPointOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a;
        float d1 = Vector3.Dot(ab, ap);
        float d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0f && d2 <= 0f) return a;

        Vector3 bp = p - b;
        float d3 = Vector3.Dot(ab, bp);
        float d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0f && d4 <= d3) return b;

        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0f && d1 >= 0f && d3 <= 0f)
            return a + (d1 / (d1 - d3)) * ab;

        Vector3 cp = p - c;
        float d5 = Vector3.Dot(ab, cp);
        float d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0f && d5 <= d6) return c;

        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0f && d2 >= 0f && d6 <= 0f)
            return a + (d2 / (d2 - d6)) * ac;

        float va = d3 * d6 - d5 * d4;
        if (va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f)
            return b + ((d4 - d3) / ((d4 - d3) + (d5 - d6))) * (c - b);

        float denom = 1f / (va + vb + vc);
        return a + ab * (vb * denom) + ac * (vc * denom);
    }
}
