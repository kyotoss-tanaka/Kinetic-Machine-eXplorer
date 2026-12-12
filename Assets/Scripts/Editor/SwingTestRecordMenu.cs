using UnityEditor;
using UnityEngine;

/// <summary>揺動機構の試験の数字を書き出す所を決める（空にすると書き出さない）</summary>
public static class SwingTestRecordMenu
{
    [MenuItem("Kyotoss/揺動機構の試験の数字を書き出す…")]
    static void Choose()
    {
        var now = EditorPrefs.GetString(SwingTestRecord.PrefDir, "");
        var dir = EditorUtility.OpenFolderPanel("揺動機構の試験の数字を書き出すフォルダ（次の再生から）", now, "");
        if (string.IsNullOrEmpty(dir))
        {
            return;
        }
        EditorPrefs.SetString(SwingTestRecord.PrefDir, dir);
        Debug.Log($"[揺動機構] 次の再生から、試験の数字を書き出します：{dir}");
    }

    [MenuItem("Kyotoss/揺動機構の試験の数字を書き出すのをやめる")]
    static void Stop()
    {
        EditorPrefs.DeleteKey(SwingTestRecord.PrefDir);
        Debug.Log("[揺動機構] 試験の数字は書き出しません");
    }

    [MenuItem("Kyotoss/揺動機構の試験の数字を書き出すのをやめる", true)]
    static bool StopValid() => !string.IsNullOrEmpty(EditorPrefs.GetString(SwingTestRecord.PrefDir, ""));
}
