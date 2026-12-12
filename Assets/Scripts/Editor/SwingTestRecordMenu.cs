using UnityEditor;
using UnityEngine;

/// <summary>機構（揺動・ピストンクランク・並行リンク・スライダークランク・レバー・ゼネバ）と動作（内部・動作表）の試験の数字を書き出す所を決める（空にすると書き出さない）</summary>
public static class SwingTestRecordMenu
{
    [MenuItem("Kyotoss/機構の試験の数字を書き出す…")]
    static void Choose()
    {
        var now = EditorPrefs.GetString(SwingTestRecord.PrefDir, "");
        var dir = EditorUtility.OpenFolderPanel("機構の試験の数字を書き出すフォルダ（次の再生から。swing_*.json・piston_*.json・parallel_*.json・slider_*.json・lever_*.json・geneva_*.json・motion_internal_*.json・motion_table_*.json）", now, "");
        if (string.IsNullOrEmpty(dir))
        {
            return;
        }
        EditorPrefs.SetString(SwingTestRecord.PrefDir, dir);
        Debug.Log($"[機構] 次の再生から、機構（揺動・ピストンクランク・並行リンク・スライダークランク・レバー・ゼネバ）と動作（内部・動作表）の試験の数字を書き出します：{dir}");
    }

    [MenuItem("Kyotoss/機構の試験の数字を書き出すのをやめる")]
    static void Stop()
    {
        EditorPrefs.DeleteKey(SwingTestRecord.PrefDir);
        Debug.Log("[機構] 試験の数字は書き出しません");
    }

    [MenuItem("Kyotoss/機構の試験の数字を書き出すのをやめる", true)]
    static bool StopValid() => !string.IsNullOrEmpty(EditorPrefs.GetString(SwingTestRecord.PrefDir, ""));
}
