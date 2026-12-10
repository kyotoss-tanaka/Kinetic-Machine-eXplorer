using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 段ボールのフラップを折るユニットの部品の形を作っている間、画面の下に進み具合を出す。
/// 形を作るのを毎フレーム進めるのもここ（FlapPushers.Tick）。
/// 形ができるまで段ボールは生成しないので、出ないと固まって見えるため
/// </summary>
public class FlapShapeProgress : MonoBehaviour
{
    private static FlapShapeProgress instance;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        if (instance != null)
        {
            return;
        }
        var go = new GameObject(nameof(FlapShapeProgress));
        DontDestroyOnLoad(go);
        instance = go.AddComponent<FlapShapeProgress>();
    }

    /// <summary>この時間より早く終わる時は出さない（ちらつかないように。秒）</summary>
    private const float ShowDelay = 0.3f;

    private GameObject panel;
    private TextMeshProUGUI label;
    private RectTransform fill;
    private float buildingSince = -1f;

    private void Update()
    {
        FlapPushers.Tick();
        if (!FlapPushers.IsBuilding)
        {
            buildingSince = -1f;
            if (panel != null)
            {
                panel.SetActive(false);
            }
            return;
        }
        if (buildingSince < 0f)
        {
            buildingSince = Time.unscaledTime;
        }
        if (Time.unscaledTime - buildingSince < ShowDelay)
        {
            return;
        }
        if (panel == null)
        {
            Build();
        }
        panel.SetActive(true);
        var p = Mathf.Clamp01(FlapPushers.BuildProgress(out var done, out var total));
        fill.anchorMax = new Vector2(p, 1f);
        label.text = $"フラップを押す部品の形を作っています　{p * 100f:0}%（{done}/{total}）　終わるまで段ボールは生成しません";
    }

    /// <summary>画面の下の中央に、文字とバーの窓を作る</summary>
    private void Build()
    {
        var cgo = new GameObject("FlapShapeProgressCanvas", typeof(Canvas), typeof(CanvasScaler));
        cgo.transform.SetParent(transform, false);
        var canvas = cgo.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 900;
        var scaler = cgo.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        panel = new GameObject("Panel", typeof(RectTransform), typeof(Image));
        var prt = (RectTransform)panel.transform;
        prt.SetParent(cgo.transform, false);
        prt.anchorMin = prt.anchorMax = new Vector2(0.5f, 0f);
        prt.pivot = new Vector2(0.5f, 0f);
        prt.anchoredPosition = new Vector2(0f, 60f);
        prt.sizeDelta = new Vector2(760f, 64f);
        var bg = panel.GetComponent<Image>();
        bg.color = KmxUiStyle.PanelBackground;
        bg.raycastTarget = false;

        label = KmxUiStyle.AddText(prt, "Label", Vector2.zero, Vector2.zero, "", TextAlignmentOptions.Center);
        var lrt = label.rectTransform;
        lrt.anchorMin = new Vector2(0f, 0.4f);
        lrt.anchorMax = new Vector2(1f, 1f);
        lrt.offsetMin = new Vector2(12f, 0f);
        lrt.offsetMax = new Vector2(-12f, -4f);
        label.fontSize = 18f;
        label.color = KmxUiStyle.Text;
        label.raycastTarget = false;
        if (KmxUiStyle.BodyFont != null)
        {
            label.font = KmxUiStyle.BodyFont;
        }

        var track = new GameObject("Track", typeof(RectTransform), typeof(Image));
        var trt = (RectTransform)track.transform;
        trt.SetParent(prt, false);
        trt.anchorMin = new Vector2(0f, 0f);
        trt.anchorMax = new Vector2(1f, 0f);
        trt.pivot = new Vector2(0.5f, 0f);
        trt.offsetMin = new Vector2(16f, 12f);
        trt.offsetMax = new Vector2(-16f, 20f);
        var timg = track.GetComponent<Image>();
        timg.color = KmxUiStyle.SliderTrack;
        timg.raycastTarget = false;

        var fgo = new GameObject("Fill", typeof(RectTransform), typeof(Image));
        fill = (RectTransform)fgo.transform;
        fill.SetParent(trt, false);
        fill.anchorMin = Vector2.zero;
        fill.anchorMax = new Vector2(0f, 1f);
        fill.offsetMin = Vector2.zero;
        fill.offsetMax = Vector2.zero;
        var fimg = fgo.GetComponent<Image>();
        fimg.color = KmxUiStyle.SliderFill;
        fimg.raycastTarget = false;
    }
}
