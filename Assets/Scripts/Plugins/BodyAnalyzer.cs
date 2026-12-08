using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Text;
using UnityEngine;
using UnityEngine.UI;
using WebSocketSharp;

 
public class BodyAnalyzer: MonoBehaviour
{

    private WebSocket ws;//소켓 선언


    public GameObject objectToToggle,pointPrefab;

    int     L_BeginTutorial,L_TutorialStart,P_BeginTutorial,P_TutorialStart;
    int     CurrTutorial;

    int     AddLandmarkAction;
    int     PickLandmark,LandmarkNum,PickPath,PathNum;
    int     Count;
    Vector3 AddLandmarkPos;

    LineRenderer LR;
    
    BodyLandmark[] Landmark;
    BodyPath[] Path;

    GameObject LABEL,CUBE,HINT,RESULT;

    public void Start()
    {
        // Read Resource File ::

        TextAsset textAsset = Resources.Load<TextAsset>("Mannequin_Surface");

        if (textAsset != null)
        {
            string[] lines = textAsset.text.Split('\n');
            int i,j;
            int l=0;
            l++;    // [Number of Landmarks]
            int l_num = int.Parse(lines[l++]);

            Landmark = new BodyLandmark[l_num];

            for (i = 0; i < l_num; i++)
            {
                l++;    // [Landmark #]
                string name, desc, pos;
                name = lines[l++];
                desc = lines[l++];
                pos = lines[l++];
                Landmark[i] = new BodyLandmark(name,desc,pos);
             }

            l++;    // [Number of Paths]
            int p_num = int.Parse(lines[l++]);

            Path = new BodyPath[p_num];
            for (i = 0; i < p_num; i++)
            {
                l++;    // [Path #]
                string name, desc, len;
                name = lines[l++];
                desc = lines[l++];
                len = lines[l++];
                Path[i] = new BodyPath(name, desc, float.Parse(len));
                l++;    // [Number of landmarks #]
                l_num = int.Parse(lines[l++]);
                Path[i].AllocLandmark(l_num);
                for (j = 0; j < l_num; j++)
                {
                    // Trim 필수: BodyLandmark.Name이 Trim되므로 CRLF 파일에서 이름 매칭(LandmarkPoint) 깨짐 방지
                    Path[i].Landmark[j] = lines[l++].Trim();
                }

                l++;    // [Number of points #]
                int pt_num= int.Parse(lines[l++]);
                Path[i].AllocPoint(pt_num);
                for (j = 0; j < pt_num; j++)
                {
                    Path[i].SetPoint(j, lines[l++]);
                }
            }

        }
        else
        {
            Debug.LogError("Landmark/Path definition file missing");
        }

        LABEL = GameObject.Find("Label");
        LABEL.SetActive(false);
        CUBE = GameObject.Find("Cube");
        CUBE.SetActive(false);
        HINT= GameObject.Find("Hint");
        HINT.SetActive(false);
        RESULT= GameObject.Find("Result");

        L_BeginTutorial=L_TutorialStart = P_BeginTutorial= P_TutorialStart=0;
        CurrTutorial = 0;

        AddLandmarkAction = 0;
        PickLandmark =  LandmarkNum = 0;
        PickPath = PathNum = 0;

        LR = GameObject.Find("GameObject").GetComponent<LineRenderer>();
        LR.startWidth = 5f;
        LR.endWidth = 5f;

        // Connect server ::

        ws = new WebSocket("ws://SERVER_ADDRESS:PORT");// 127.0.0.1은 본인의 아이피 주소이다. 3333포트로 연결한다는 의미이다.
        ws.OnMessage += ws_OnMessage; //서버에서 유니티 쪽으로 메세지가 올 경우 실행할 함수를 등록한다.
        ws.OnOpen += ws_OnOpen;//서버가 연결된 경우 실행할 함수를 등록한다
        ws.OnClose += ws_OnClose;//서버가 닫힌 경우 실행할 함수를 등록한다.
        ws.Connect();//서버에 연결한다.
    }

    void ws_OnMessage(object sender, MessageEventArgs e)
    {
        Debug.Log(e.Data);//받은 메세지를 디버그 콘솔에 출력한다.

        string msg = e.Data.ToString();
        string[] words = msg.Split(',');

        if (words[0] == "CMD")
        {
            if (words[1] == "STARTLT")
            {
                if (L_BeginTutorial == 0) StartLandmarkTutorial();
            }
            if (words[1] == "STARTPT")
            {
                if (P_BeginTutorial == 0) StartPathTutorial();
            }
            if (words[1] == "LANDMARK")
            {
                AddLandmark(float.Parse(words[2]), float.Parse(words[3]), float.Parse(words[4]));
            }
        }
            

    }

    void ws_OnOpen(object sender, System.EventArgs e)
    {
        Debug.Log("open"); //디버그 콘솔에 "open"이라고 찍는다.
    }

    void ws_OnClose(object sender, CloseEventArgs e)
    {
        Debug.Log("close"); //디버그 콘솔에 "close"이라고 찍는다.
    }


    public void Update()
    {
        if (L_BeginTutorial == 1)
        {
            HINT.SetActive(false);
            ClearPickedLandmark();
            L_TutorialStart = 1;
            L_BeginTutorial = 0;

        }


        if (L_TutorialStart == 1)   // Landmark tutorial mode
        {
            Count--;
            if (Count == 0)
            {
                if (CurrTutorial == Landmark.GetLength(0))
                {
                    LABEL.SetActive(false);
                    CUBE.SetActive(false);
                    L_TutorialStart = 0;
                }
                else
                {
                    Vector3 a = Landmark[CurrTutorial].Pos;
                    CUBE.transform.position = a;
                    
                    TextMesh t = LABEL.GetComponent<TextMesh>();
                    t.text = Landmark[CurrTutorial].Name + "-" + Landmark[CurrTutorial].Desc;
                    
                    a.y += 20;
                    LABEL.transform.position = a;
                    LABEL.SetActive(true);
                    CUBE.SetActive(true);
                    CurrTutorial++;
                }
                Count = 100;
            }
        }

        if (PickLandmark == 1)  // Pick landmark mode
        {
            if (Input.GetMouseButtonDown(0))
            {
                Ray ray = Camera.main.ScreenPointToRay(Input.mousePosition);
                RaycastHit hit;
                if (Physics.Raycast(ray, out hit))
                {
                    ws.Send("CMD,LANDMARK,"+hit.point.x.ToString("0.00")+"," + hit.point.y.ToString("0.00") + "," + hit.point.z.ToString("0.00"));


                }
            }
        }

        if (AddLandmarkAction == 1)
        {
            AddLandmarkAction = 0;
            GameObject newObject = Instantiate(pointPrefab, AddLandmarkPos, Quaternion.identity);
            newObject.name = "Landmark" + LandmarkNum.ToString();
            Landmark[LandmarkNum++].Picked = AddLandmarkPos;
            if (LandmarkNum == Landmark.GetLength(0))   // 결과표시
            {
                HINT.SetActive(false);
                PickLandmark = 0;

                // 결과 평가 :

                List<float> d = new List<float>();
                int i;
                for (i = 0; i < Landmark.GetLength(0); i++)
                {
                    d.Add(Vector3.Distance(Landmark[i].Pos, Landmark[i].Picked));
                }
                SetResult(d);
            }
            else
            {
                SetLandmarkHint();
            }

        }

        if (P_BeginTutorial == 1)
        {

            HINT.SetActive(false);
            ClearPickedLandmark();
            P_TutorialStart = 1;
            P_BeginTutorial = 0;
        }


        if (P_TutorialStart == 1)   // Path tutorial mode
        {
            Count--;
            if (Count == 0)
            {
                if (CurrTutorial == Path.GetLength(0))
                {
                    LABEL.SetActive(false);
                    P_TutorialStart = 0;
                    HidePath(CurrTutorial-1);
                }
                else
                {
                    Vector3 a = Path[CurrTutorial].MidPoint();
                    CUBE.transform.position = a;
                    TextMesh t = LABEL.GetComponent<TextMesh>();
                    t.text = Path[CurrTutorial].Name + "-" + Path[CurrTutorial].Desc;
                    
                    a.y += 20;  // 약간 위에 표시
                    LABEL.transform.position = a;
                    LABEL.SetActive(true);
                    if (CurrTutorial>0) HidePath(CurrTutorial - 1);
                    DrawPath(CurrTutorial);

                    CurrTutorial++;
                }
                Count = 200;
            }
        }

        if (PickPath == 1)  // Pick path mode
        {
            if (Input.GetMouseButtonDown(0))    // 왼쪽 버튼
            {
                Ray ray = Camera.main.ScreenPointToRay(Input.mousePosition);
                RaycastHit hit;

                if (Physics.Raycast(ray, out hit))
                {
                    GameObject newObject = Instantiate(pointPrefab, hit.point, Quaternion.identity);
                    newObject.name = "PickPoint" + Path[PathNum].PickNum().ToString();
                    Path[PathNum].AddPick(hit.point);
                }
            }

            if (Input.GetMouseButtonDown(1))    // 오른쪽 버튼 - 홀로렌즈에서는 어떻게 ?
            {
                ClearPickPoint(Path[PathNum].PickNum());
                PathNum++;
                if (PathNum == Path.GetLength(0))   // 전부 찍은 경우
                {
                    HINT.SetActive(false);
                    PickPath = 0;

                    // 결과 평가 :

                    List<float> d = new List<float>();
                    int i;
                    for (i = 0; i < Path.GetLength(0); i++)
                    {
                        d.Add(Path[i].GetDifference());
                    }
                    SetResult(d);

                }
                else
                {
                    SetPathHint();
                }
            }
        }
    }

    void    SetLandmarkHint()
    {
        Text t = HINT.GetComponent<Text>();
        t.text = "Pick '" + Landmark[LandmarkNum].Name + "' (" + (LandmarkNum + 1).ToString() + "/" + Landmark.GetLength(0).ToString() + ")";
    }

    void    SetPathHint()
    {
        Text t = HINT.GetComponent<Text>();
        t.text = "Pick '" + Path[PathNum].Name + "' (" + (PathNum + 1).ToString() + "/" + Path.GetLength(0).ToString() + ")";
    }

    void    SetResult(List<float> d)
    {
        float s1, s2, ave, cv;
        int i, total;
        total = d.Count;
        s1 = s2 = 0;
        for (i = 0; i < total; i++)
        {
            s1 += d[i];
            s2 += d[i] * d[i];
        }
        ave = s1 / (float)total;
        cv = Mathf.Sqrt(s2 / (float)total - ave * ave);
        Text t = RESULT.GetComponent<Text>();
        t.text = "Ave=" + ave.ToString("F2") + ", CV=" + cv.ToString("F2");
    }


    void DrawPath(int p)
    {
        int i;
        Vector3 lp=new Vector3();
        for (i = 0; i < Path[p].Landmark.GetLength(0); i++)
        {
            lp = LandmarkPoint(Path[p].Landmark[i]);
            GameObject newObject = Instantiate(pointPrefab, lp, Quaternion.identity);
            newObject.name = "PathLandmark" + i.ToString();
        }

        if (LR != null)
        {
            LR.positionCount = Path[p].Point.GetLength(0);
            for (i = 0; i < Path[p].Point.GetLength(0); i++)
            {
                LR.SetPosition(i, Path[p].Point[i]);
            }
        }
    }

    void    HidePath(int p)
    {
        int i;
        for (i = 0; i < Path[p].Landmark.GetLength(0); i++)
        {
            GameObject lm = GameObject.Find("PathLandmark" + i.ToString());
            if (lm != null) Destroy(lm);
        }
        LR.positionCount = 0;
    }

    Vector3 LandmarkPoint(string name)
    {
        int i;
        for (i = 0; i < Landmark.GetLength(0); i++)
        {
            if (Landmark[i].Name == name) return Landmark[i].Pos;
        }
        return new Vector3(0, 0, 0);
    }

    public void Show()
    {
         Renderer objectRenderer = objectToToggle.GetComponentInChildren<Renderer>();
        if (objectRenderer != null)
        {
            Color cr = objectRenderer.material.color;
            cr.a = 1.0F;
            objectRenderer.material.color = cr;
        }
    }

    public void Hide()
    {
         Renderer objectRenderer = objectToToggle.GetComponentInChildren<Renderer>();
        if (objectRenderer != null)
        {
            Color cr = objectRenderer.material.color;
            cr.a = 0.01F;
            objectRenderer.material.color = cr;
        }
    }

    public void LandmdarkTutorial()
    {
        ws.Send("CMD,STARTLT");
 
    }

    public void StartPickLandmark()
    { 
        if (L_TutorialStart == 0)
        {
            ClearPickedLandmark();
            PickLandmark = 1;
            PickPath = 0;
            LandmarkNum = 0;
            HINT.SetActive(true);
            SetLandmarkHint();

            ws.Send("CMD,STARTPL");

        }
    }

    public void PathTutorial()
    {
        ws.Send("CMD,STARTPT");
 
    }

    public void StartPickPath()
    {
        if (P_TutorialStart == 0)
        {
            ClearPickedLandmark();
            ShowLandmark();
            PickLandmark = 0;
            PickPath=1;
            PathNum = 0;
            Path[PathNum].BeginPick();
            HINT.SetActive(true);
            SetPathHint();

            ws.Send("CMD,STARTPP");
        }
    }

    public void SetView(int dir)
    {
        switch (dir)
        {
            case 0:
                Camera.main.transform.position = new Vector3(0, 0, -1800);
                break;
            case 1:
                Camera.main.transform.position = new Vector3(0, 0, 1800);
                break;
            case 2:
                Camera.main.transform.position = new Vector3(-1800, 0, 0);
                break;
            case 3:
                Camera.main.transform.position = new Vector3(1800, 0, 0);
                break;
        }
        Camera.main.transform.LookAt(new Vector3(0, 0, 0));
    }


    void    ShowLandmark()
    {
        int i;
        Vector3 lp = new Vector3();
        for (i = 0; i < Landmark.GetLength(0); i++)
        {
            lp = Landmark[i].Pos;
            GameObject newObject = Instantiate(pointPrefab, lp, Quaternion.identity);
            newObject.name = "Landmark" + i.ToString();
        }
    }

    void     ClearPickedLandmark()
    {
        int i;
        for (i = 0; i < Landmark.GetLength(0); i++)
        {
            GameObject lm = GameObject.Find("Landmark" + i.ToString());
            if (lm != null) Destroy(lm);
        }
    }

    void    ClearPickPoint(int n)
    {
        int i;
        for (i = 0; i < n; i++)
        {
            GameObject lm = GameObject.Find("PickPoint" + i.ToString());
            if (lm != null) Destroy(lm);
        }
    }

    void    StartLandmarkTutorial()
    {
        Debug.Log("Starting Landmark Tutorial");

        CurrTutorial = 0;
        Count = 100;

        L_BeginTutorial = 1;

        L_TutorialStart = 0;
        P_TutorialStart = 0;
     }

    void    StartPathTutorial()
    {
        Debug.Log("Starting Path Tutorial");

        CurrTutorial = 0;
        Count = 200;
        P_BeginTutorial = 1;
        P_TutorialStart = 1;
        L_TutorialStart = 0;
    }

    void    AddLandmark(float x,float y,float z)
    {
        AddLandmarkPos.x = x;
        AddLandmarkPos.y = y;
        AddLandmarkPos.z = z;
        AddLandmarkAction = 1;
       
    }



}


