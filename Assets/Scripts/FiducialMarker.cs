using UnityEngine;

/*
 * Fiducial 십자 billboard (논문 4.2 — 순수 시스템 공간 오차 측정)
 * - 항상 카메라 정면 (기존 Billboard.cs 규약: LookAt + 180°)
 * - towardCameraMm: 기준점에서 카메라 쪽 시선 방향으로 오프셋.
 *   같은 시선(ray) 위이므로 화면 투영 중심은 불변 — 마네킹 메시에
 *   십자 중심이 가려지거나 z-fighting 하는 것만 방지한다.
 */
public class FiducialMarker : MonoBehaviour
{
    public Vector3 baseLocalPos;       // 부모(objectToToggle) 로컬 mm
    public float towardCameraMm = 10f; // 0이면 오프셋 없음

    private Transform camT; // Camera.main은 태그 검색이라 캐싱 (Billboard.cs와 동일)

    void LateUpdate()
    {
        if (camT == null)
        {
            Camera cam = Camera.main;
            if (cam == null) return;
            camT = cam.transform;
        }

        Transform parent = transform.parent;
        Vector3 baseWorld = parent != null ? parent.TransformPoint(baseLocalPos) : baseLocalPos;
        if (towardCameraMm > 0f)
        {
            Vector3 toCam = camT.position - baseWorld;
            float d = toCam.magnitude;
            if (d > 1e-4f)
                baseWorld += toCam * (towardCameraMm * 0.001f / d);
        }
        transform.position = baseWorld;
        transform.LookAt(camT);
        transform.Rotate(0f, 180f, 0f);
    }
}
