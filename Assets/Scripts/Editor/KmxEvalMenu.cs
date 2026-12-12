using System;
using UnityEditor;
using UnityEngine;

/// <summary>
/// 描画の重さを測る仕組み（KmxEval）の Editor のメニュー。設定は EditorPrefs に持つ（プロジェクトのファイルは変えない）
/// </summary>
public static class KmxEvalMenu
{
    const string Root = "Kyotoss/測定/";
    const string MenuAll = Root + "測定する（全部のプレハブ）";
    const string MenuOnlyC0 = Root + "測定する（C0 だけ）";
    const string MenuOff = Root + "測定しない";
    const string MenuQuit = Root + "終わったら再生を止める";
    const string MenuOut = Root + "出力先を選ぶ…";
    const string MenuBuild = Root + "測定用にビルド（Frame Timing Stats を入れて Build and Run from KMXTool Config）";

    const string PrefOn = "KMX_Eval_On";
    const string PrefOnly = "KMX_Eval_Only";
    const string PrefOut = "KMX_Eval_Out";
    const string PrefQuit = "KMX_Eval_Quit";

    [MenuItem(MenuAll, false, 200)]
    static void SetAll() { EditorPrefs.SetBool(PrefOn, true); EditorPrefs.SetString(PrefOnly, ""); Log(); }

    [MenuItem(MenuAll, true)]
    static bool SetAllCheck() { Menu.SetChecked(MenuAll, EditorPrefs.GetBool(PrefOn, false) && EditorPrefs.GetString(PrefOnly, "") == ""); return !EditorApplication.isPlaying; }

    [MenuItem(MenuOnlyC0, false, 201)]
    static void SetC0() { EditorPrefs.SetBool(PrefOn, true); EditorPrefs.SetString(PrefOnly, "C0"); Log(); }

    [MenuItem(MenuOnlyC0, true)]
    static bool SetC0Check() { Menu.SetChecked(MenuOnlyC0, EditorPrefs.GetBool(PrefOn, false) && EditorPrefs.GetString(PrefOnly, "") == "C0"); return !EditorApplication.isPlaying; }

    [MenuItem(MenuOff, false, 202)]
    static void SetOff() { EditorPrefs.SetBool(PrefOn, false); Log(); }

    [MenuItem(MenuOff, true)]
    static bool SetOffCheck() { Menu.SetChecked(MenuOff, !EditorPrefs.GetBool(PrefOn, false)); return !EditorApplication.isPlaying; }

    [MenuItem(MenuQuit, false, 220)]
    static void ToggleQuit() { EditorPrefs.SetBool(PrefQuit, !EditorPrefs.GetBool(PrefQuit, false)); }

    [MenuItem(MenuQuit, true)]
    static bool ToggleQuitCheck() { Menu.SetChecked(MenuQuit, EditorPrefs.GetBool(PrefQuit, false)); return true; }

    [MenuItem(MenuOut, false, 221)]
    static void ChooseOut()
    {
        var cur = EditorPrefs.GetString(PrefOut, "");
        var dir = EditorUtility.OpenFolderPanel("測定の出力先", cur, "");
        if (!string.IsNullOrEmpty(dir))
        {
            EditorPrefs.SetString(PrefOut, dir);
            Log();
        }
    }

    /// <summary>
    /// リリースのビルドで GPU の時間を取るには Player Settings の Frame Timing Stats が要る。
    /// ビルドの間だけ入れて、終わったら元に戻す（ProjectSettings を変えたままにしない）
    /// </summary>
    [MenuItem(MenuBuild, false, 240)]
    static void BuildForEval()
    {
        bool prev = PlayerSettings.enableFrameTimingStats;
        try
        {
            PlayerSettings.enableFrameTimingStats = true;
            BuildAndRun.ReleaseBuildAndRunFromConfig();
        }
        finally
        {
            PlayerSettings.enableFrameTimingStats = prev;
            AssetDatabase.SaveAssets();
            Debug.Log($"[KmxEval] Frame Timing Stats を元に戻しました（{prev}）");
        }
    }

    static void Log()
    {
        bool on = EditorPrefs.GetBool(PrefOn, false);
        var only = EditorPrefs.GetString(PrefOnly, "");
        var outDir = EditorPrefs.GetString(PrefOut, "");
        Debug.Log(on
            ? $"[KmxEval] 次の再生で 1 回だけ測ります（その再生が始まると「測定しない」に戻ります）：{(only == "" ? "全部のプレハブ" : only + " だけ")}　出力先={(outDir == "" ? "（未設定：persistentDataPath/eval_unity）" : outDir)}"
            : "[KmxEval] 測定しません（ふだんどおり）");
    }
}
