/*
 * LandmarkButtonIndex.cs
 * =======================
 * UI 버튼에 부착하여 랜드마크 인덱스를 전달하는 헬퍼 스크립트
 * 
 * [사용법]
 * - 각 Landmark 버튼에 이 스크립트를 부착
 * - Inspector에서 landmarkIndex (0~18)와 bodyAnalyzer 참조 설정
 * - 버튼 클릭 시 BodyAnalyzerHoloLens.OnPickLandmarkSelected(index) 호출
 */

using UnityEngine;
using UnityEngine.UI;

public class LandmarkButtonIndex : MonoBehaviour
{
    [Header("Settings")]
    public int landmarkIndex;  // Inspector에서 0~18 설정
    public BodyAnalyzerHoloLens bodyAnalyzer;  // ModelTarget의 BodyAnalyzerHoloLens

    void Start()
    {
        // UI Button인 경우
        Button uiButton = GetComponent<Button>();
        if (uiButton != null)
        {
            uiButton.onClick.AddListener(OnButtonClicked);
        }
    }

    public void OnButtonClicked()
    {
        if (bodyAnalyzer != null)
        {
            bodyAnalyzer.OnPickLandmarkSelected(landmarkIndex);
        }
        else
        {
            Debug.LogError("BodyAnalyzer not assigned!");
        }
    }
}
