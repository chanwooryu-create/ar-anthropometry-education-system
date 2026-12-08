/*
 * ExperimentLogger.cs
 * ===================
 * 실험 데이터 CSV 로거 (사용자 연구용)
 * 저장 위치: Application.persistentDataPath/exp_yyyyMMdd_HHmmss.csv
 *   - HoloLens 2: 기기 포털(Device Portal) > LocalAppData > 앱 > LocalState에서 다운로드
 * 포맷: time,participant,event,index,name,v0,v1,...
 */

using System;
using System.Text;
using UnityEngine;

public static class ExperimentLogger
{
    // 실험 시작 전 참가자 ID 설정 (예: Inspector 노출용 컴포넌트나 UI에서)
    public static string ParticipantId = "P00";

    private static string filePath;

    private static string GetFilePath()
    {
        if (filePath == null)
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            filePath = System.IO.Path.Combine(Application.persistentDataPath, "exp_" + stamp + ".csv");
            System.IO.File.AppendAllText(filePath, "time,participant,event,index,name,values\n");
            Debug.Log("[ExperimentLogger] " + filePath);
        }
        return filePath;
    }

    public static void Log(string evt, int index, string name, params float[] values)
    {
        try
        {
            var sb = new StringBuilder();
            sb.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(',')
              .Append(ParticipantId).Append(',')
              .Append(evt).Append(',')
              .Append(index).Append(',')
              .Append(name);
            for (int i = 0; i < values.Length; i++)
                sb.Append(',').Append(values[i].ToString("F2"));
            sb.Append('\n');
            System.IO.File.AppendAllText(GetFilePath(), sb.ToString());
        }
        catch (Exception e)
        {
            Debug.LogWarning("[ExperimentLogger] write failed: " + e.Message);
        }
    }
}
