/*
 * BodyPath.cs
 * ============
 * 인체 측정 경로(Path) 데이터 클래스
 * 
 * [속성]
 * - Name: 경로 이름 (예: "Head Circumference")
 * - Desc: 경로 설명
 * - Length: 실제 측정 길이 (mm)
 * - Point[]: 경로를 구성하는 점들의 좌표
 * - Landmark[]: 경로에 포함된 랜드마크 이름들
 * 
 * [메서드]
 * - MidPoint(): 경로의 중간점 반환 (라벨 표시용)
 * - GetDifference(): 사용자가 그린 경로와 정답 길이의 오차 계산
 */

using UnityEngine;
using System.Collections.Generic;

public class BodyPath
{
    public string Name, Desc;
    public float Length;
    public string[] Landmark;
    public Vector3[] Point;

    // [E] 태그 경로: 교육 전용(겨드랑둘레·겨드랑두께) — 표시·측정은 가능, 본실험 채점 비대상 (2026-07-17)
    public bool IsEducationOnly;

    public List<Vector3> Picked;

    public BodyPath(string name, string desc, float len)
    {
        Name = name.Trim();
        Desc = desc == null ? "" : desc.Trim();

        // desc 접두 태그 파싱 후 표시 문자열에서 제거 — 태그 없으면(구 포맷) 검증으로 간주
        if (Desc.StartsWith("[E]"))
        {
            IsEducationOnly = true;
            Desc = Desc.Substring(3).Trim();
        }
        else if (Desc.StartsWith("[V]"))
        {
            IsEducationOnly = false;
            Desc = Desc.Substring(3).Trim();
        }

        Length = len;
        Picked = new List<Vector3>();
    }

    public void AllocLandmark(int n)
    {
        Landmark = new string[n];
    }

    public void AllocPoint(int n)
    {
        Point = new Vector3[n];
    }

    public void SetPoint(int n, string pos)
    {
        float r = 1.00f;
        string[] p = pos.Split(',');
        Point[n].x = float.Parse(p[0]) * r;
        Point[n].y = float.Parse(p[1]) * r;
        Point[n].z = float.Parse(p[2]) * r; 
    }

    public Vector3 MidPoint()
    {
        return Point[Point.GetLength(0) / 2];
    }

    public void BeginPick()
    {
        Picked.Clear();
    }

    public void AddPick(Vector3 p)
    {
        Picked.Add(p);
    }

    public int PickNum()
    {
        return Picked.Count;
    }

    public float GetDifference()
    {
        float len = 0;
        int i;
        for (i = 0; i < Picked.Count - 1; i++)
        {
            len += Vector3.Distance(Picked[i], Picked[i + 1]);
        }
        return Mathf.Abs(Length - len);
    }
}