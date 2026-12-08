using UnityEngine;

public class Billboard : MonoBehaviour
{
    private Transform camT; // Camera.main은 태그 검색이라 매 프레임 호출 금지

    void Update()
    {
        if (camT == null)
        {
            Camera cam = Camera.main;
            if (cam == null) return;
            camT = cam.transform;
        }
        transform.LookAt(camT);
        transform.Rotate(0, 180, 0);
    }
}
