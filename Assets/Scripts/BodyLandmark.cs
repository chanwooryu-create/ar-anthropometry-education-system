using UnityEngine;

public class BodyLandmark
{
    public  string  Name, Desc;
    public Vector3 Pos,Picked;

    // [구성] 태그 랜드마크: path 생성용 좌표 — 버튼·튜토리얼·라벨에서 숨김 (2026-07-17 표준 18항목 세트)
    public bool IsConstruction;

    public BodyLandmark(string name,string desc,string pos)
    {
        Name = name.Trim();
        Desc = desc == null ? "" : desc.Trim();

        // desc 접두 태그 파싱 후 표시 문자열에서 제거 — 태그 없으면(구 포맷) 전부 표시로 간주
        if (Desc.StartsWith("[구성]"))
        {
            IsConstruction = true;
            Desc = Desc.Substring(4).Trim();
        }
        else if (Desc.StartsWith("[표시]"))
        {
            IsConstruction = false;
            Desc = Desc.Substring(4).Trim();
        }

        string[] p = pos.Split(',');
        Pos.x = float.Parse(p[0]);
        Pos.y = float.Parse(p[1]);
        Pos.z = float.Parse(p[2]);
    }

}
