/*
 * LandmarkLabelController.cs
 * ==========================
 * Landmark 라벨에 부착되어 인덱스를 저장하고 Close 버튼 클릭을 WebSocket으로 동기화
 */

using MixedReality.Toolkit.UX;
using UnityEngine;
using UnityEngine.Events;

public class LandmarkLabelController : MonoBehaviour
{
    private BodyAnalyzerHoloLens bodyAnalyzer;
    private int landmarkIndex = -1;

    public void Initialize(BodyAnalyzerHoloLens analyzer, int index)
    {
        bodyAnalyzer = analyzer;
        landmarkIndex = index;

        // Close 버튼 찾기
        PressableButton closeBtn = null;
        
        // 1. 직접 경로로 찾기 (실제 프리팹 계층: CanvasDialog/Canvas/Horizontal/Btn_Close)
        Transform btnTransform = transform.Find("CanvasDialog/Canvas/Horizontal/Btn_Close");
        if (btnTransform != null)
            closeBtn = btnTransform.GetComponent<PressableButton>();
        
        // 2. 이름으로 찾기
        if (closeBtn == null)
        {
            PressableButton[] buttons = GetComponentsInChildren<PressableButton>(true);
            foreach (var btn in buttons)
            {
                if (btn.name.Contains("Close") || btn.name.Contains("close"))
                {
                    closeBtn = btn;
                    break;
                }
            }
        }

        if (closeBtn != null)
        {
            // Inspector에서 설정된 Persistent Listener 비활성화
            int listenerCount = closeBtn.OnClicked.GetPersistentEventCount();
            for (int i = 0; i < listenerCount; i++)
            {
                closeBtn.OnClicked.SetPersistentListenerState(i, UnityEventCallState.Off);
            }
            
            // Runtime Listener도 제거하고 새로 연결
            closeBtn.OnClicked.RemoveAllListeners();
            closeBtn.OnClicked.AddListener(OnCloseClicked);
            Debug.Log($"[LandmarkLabelController] Close button connected for landmark {index}, disabled {listenerCount} persistent listeners");
        }
        else
        {
            Debug.LogWarning($"[LandmarkLabelController] Close button not found for landmark {index}");
        }
    }

    public void OnCloseClicked()
    {
        if (bodyAnalyzer != null && landmarkIndex >= 0)
        {
            // Close 전용 메시지 전송 (토글이 아닌 명시적 닫기)
            bodyAnalyzer.CloseLandmarkLabel(landmarkIndex);
        }
    }
}
