using UnityEngine;

/// <summary>
/// エミュレータの時間合わせの注意を画面の上に出す（EmuTimeLink.ClockNotice。今は「動いている時計のほうが新しくて入れない」）。
/// 自分で作る（シーン編集不要）。× で閉じると同じ注意は出し直さない（記録には EmuTimeLink が 1 回出している）
/// </summary>
public class EmuClockNotice : MonoBehaviour
{
    /// <summary>× で閉じた注意（同じ文なら出さない）</summary>
    private string dismissed;

    private GUIStyle textStyle;

    private const float Width = 640f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        var go = new GameObject("EmuClockNotice");
        DontDestroyOnLoad(go);
        go.AddComponent<EmuClockNotice>();
    }

    private void OnGUI()
    {
        var message = EmuTimeLink.ClockNotice;
        if (string.IsNullOrEmpty(message) || (message == dismissed))
        {
            return;
        }
        if (textStyle == null)
        {
            textStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 14,
                fontStyle = FontStyle.Bold,
                wordWrap = true,
                normal = { textColor = Color.white },
            };
        }
        var text = Lang.T(message);
        var width = Mathf.Min(Width, Screen.width - 20f);
        var height = textStyle.CalcHeight(new GUIContent(text), width - 50f) + 16f;
        var rect = new Rect((Screen.width - width) / 2f, 10f, width, height);

        // 目立つ色の帯（GUI.Box の背景を色で塗る）
        var prevBg = GUI.backgroundColor;
        GUI.backgroundColor = new Color(0.85f, 0.25f, 0.1f, 1f);
        GUI.Box(rect, GUIContent.none);
        GUI.Box(rect, GUIContent.none);   // 2 回重ねて濃くする（既定の箱は半透明）
        GUI.backgroundColor = prevBg;

        GUI.Label(new Rect(rect.x + 10f, rect.y + 8f, width - 50f, height - 16f), text, textStyle);
        if (GUI.Button(new Rect(rect.xMax - 32f, rect.y + 6f, 24f, 22f), "×"))
        {
            dismissed = message;
        }
    }
}
