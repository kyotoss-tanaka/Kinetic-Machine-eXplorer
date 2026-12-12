// メニュー Kyotoss ▸ SolidWorks から変換（Pixyz なし）…
//   組立ファイル（.sldasm）を選んで、Pixyz の prefab と同じ形のプレハブを作る。
//   部品・下の組立を探す所（ルートフォルダ）は、組立ファイルのフォルダの一つ上（例：…/CAD/A/x.sldasm なら …/CAD）
//   作った物は Assets/_SwImportTest/ に置く（客先のデータなので .gitignore で外してある）。
//   読むのは別のスレッド（大きな組立は、初めて 2〜3 分・2 回目から数十秒）。プレハブを組むのは Unity の手番で行う
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Kmx.SwImport
{
    public class SwImportWindow : EditorWindow
    {
        const string OutDir = "Assets/_SwImportTest";
        const string PrefAsm = "KMX_SwImport_Asm";
        const string PrefTol = "KMX_SwImport_Tol";
        const string PrefRef = "KMX_SwImport_RefPrefab";
        const string PrefRefNode = "KMX_SwImport_RefNode";
        const string PrefJson = "KMX_SwImport_Json";
        const string PrefReport = "KMX_SwImport_ReportDir";

        string asmPath, tol, refNode, jsonPath, reportDir;
        GameObject refPrefab;
        GameObject made;
        SwBuildStats lastStats;
        Task<(SwModel, Dictionary<SwNode, List<(SwBody body, SwMesh mesh)>>)> task;
        DateTime taskStart;
        string status = "";

        [MenuItem("Kyotoss/SolidWorks から変換（Pixyz なし）…", false, 300)]
        static void Open() => GetWindow<SwImportWindow>("SolidWorks から変換");

        void OnEnable()
        {
            asmPath = EditorPrefs.GetString(PrefAsm, "");
            tol = EditorPrefs.GetString(PrefTol, SwModel.DEFAULT_TOL);
            refNode = EditorPrefs.GetString(PrefRefNode, "");
            jsonPath = EditorPrefs.GetString(PrefJson, "");
            reportDir = EditorPrefs.GetString(PrefReport, "");
            var rp = EditorPrefs.GetString(PrefRef, "");
            if (rp != "") refPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(rp);
            if (asmPath != "") made = AssetDatabase.LoadAssetAtPath<GameObject>($"{OutDir}/{Path.GetFileNameWithoutExtension(asmPath)}.prefab");
        }

        void Save()
        {
            EditorPrefs.SetString(PrefAsm, asmPath ?? "");
            EditorPrefs.SetString(PrefTol, tol ?? "");
            EditorPrefs.SetString(PrefRefNode, refNode ?? "");
            EditorPrefs.SetString(PrefJson, jsonPath ?? "");
            EditorPrefs.SetString(PrefReport, reportDir ?? "");
            EditorPrefs.SetString(PrefRef, refPrefab != null ? AssetDatabase.GetAssetPath(refPrefab) : "");
        }

        void OnGUI()
        {
            using (new EditorGUI.DisabledScope(task != null))
            {
                EditorGUILayout.LabelField("変換", EditorStyles.boldLabel);
                PathRow("組立ファイル（.sldasm）", ref asmPath, () => EditorUtility.OpenFilePanel("組立ファイル", Dir(asmPath), "sldasm"));
                var root = RootOf(asmPath);
                EditorGUILayout.LabelField("部品を探す所", string.IsNullOrEmpty(root) ? "（組立ファイルを選ぶと決まります）" : root);
                tol = EditorGUILayout.TextField(new GUIContent("細かさ", "abs:0.1＝0.1 mm（Pixyz 相当）。rel:K＝体の箱の対角×K"), tol);
                EditorGUILayout.HelpBox($"作った物は {OutDir}/ に置きます（今のプレハブとシーンは変えません）。大きな組立は、初めて読む時に 2〜3 分、2 回目からは数十秒かかります。", MessageType.None);
                if (GUILayout.Button("変換する", GUILayout.Height(28))) StartConvert();

                EditorGUILayout.Space();
                EditorGUILayout.LabelField("比べる", EditorStyles.boldLabel);
                made = (GameObject)EditorGUILayout.ObjectField("作ったプレハブ", made, typeof(GameObject), false);
                refPrefab = (GameObject)EditorGUILayout.ObjectField("今のプレハブ（答え）", refPrefab, typeof(GameObject), false);
                refNode = EditorGUILayout.TextField(new GUIContent("答えの節の名前", "今のプレハブの中で、組立を置いている節（例：組立の名前-1）"), refNode);
                if (GUILayout.Button($"答えを探す（{RefSearchDir} の中から、答えの節の名前がある物）")) FindRef();
                bool refIsMade = RefIsMade();
                if (refIsMade)
                {
                    EditorGUILayout.HelpBox($"今のプレハブ（答え）に、作った方（{OutDir} の物）が入っています。{RefSearchDir} などの今のプレハブを選んでください。", MessageType.Warning);
                }
                PathRow("KMXTool のプロジェクト（JSON・無くてよい）", ref jsonPath, () => EditorUtility.OpenFilePanel("KMXTool のプロジェクト", Dir(jsonPath), "json"));
                PathRow("結果を書くフォルダ", ref reportDir, () => EditorUtility.OpenFolderPanel("比べた結果を書くフォルダ", reportDir, ""));
                using (new EditorGUI.DisabledScope(made == null || refPrefab == null || refIsMade))
                {
                    if (GUILayout.Button("比べる", GUILayout.Height(24))) Compare();
                    if (GUILayout.Button("並べて見るシーンを作る（今のシーンを閉じます）", GUILayout.Height(24))) SideBySide();
                }
            }
            if (status != "") EditorGUILayout.HelpBox(status, MessageType.Info);
            if (GUI.changed) Save();
        }

        /// 答えを探す所（今のプレハブの置き場）
        const string RefSearchDir = "Assets/3DModels";

        /// 答えの欄に、作った方（OutDir の物）が入っているか
        bool RefIsMade()
        {
            if (refPrefab == null) return false;
            if (refPrefab == made) return true;
            return AssetDatabase.GetAssetPath(refPrefab).StartsWith(OutDir + "/", StringComparison.Ordinal);
        }

        /// 答えの節の名前（空なら 作ったプレハブの名前-1）を持つプレハブを RefSearchDir から探す。
        /// プレハブは読み込まず、.prefab の文字（m_Name の行）を見る
        void FindRef()
        {
            string node = !string.IsNullOrWhiteSpace(refNode) ? refNode.Trim() : (made != null ? made.name + "-1" : "");
            if (node == "") { status = "答えの節の名前か、作ったプレハブを先に入れてください"; return; }
            string want = "m_Name: " + node;
            var paths = AssetDatabase.FindAssets("t:Prefab", new[] { RefSearchDir }).Select(AssetDatabase.GUIDToAssetPath).OrderBy(p => p, StringComparer.Ordinal).ToList();
            var hits = new List<string>();
            try
            {
                for (int i = 0; i < paths.Count; i++)
                {
                    if (EditorUtility.DisplayCancelableProgressBar("答えを探す", paths[i], (float)i / Math.Max(1, paths.Count))) break;
                    foreach (var line in File.ReadLines(paths[i]))
                    {
                        if (line.Trim() == want) { hits.Add(paths[i]); break; }
                    }
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            if (hits.Count == 0) { status = $"{RefSearchDir} の中に、節「{node}」があるプレハブは見つかりません"; return; }
            refPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(hits[0]);
            if (string.IsNullOrWhiteSpace(refNode)) refNode = node;
            status = $"答え：{hits[0]}（節「{node}」）" + (hits.Count > 1 ? $"\nほかにも {hits.Count - 1} 個あります：" + string.Join("、", hits.Skip(1)) : "");
            Save();
        }

        /// 部品・下の組立を探す所＝組立ファイルのフォルダの一つ上
        static string RootOf(string asm)
        {
            if (string.IsNullOrEmpty(asm)) return "";
            var d = Path.GetDirectoryName(asm);
            var up = string.IsNullOrEmpty(d) ? null : Path.GetDirectoryName(d);
            return string.IsNullOrEmpty(up) ? (d ?? "") : up;
        }

        static string Dir(string p) => string.IsNullOrEmpty(p) ? "" : Path.GetDirectoryName(p);

        static void PathRow(string label, ref string value, Func<string> pick)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                value = EditorGUILayout.TextField(label, value);
                if (GUILayout.Button("選ぶ", GUILayout.Width(48)))
                {
                    var p = pick();
                    if (!string.IsNullOrEmpty(p)) { value = p; GUI.changed = true; }
                }
            }
        }

        void StartConvert()
        {
            if (!File.Exists(asmPath)) { status = "組立ファイルがありません"; return; }
            string cadRoot = RootOf(asmPath);
            if (!Directory.Exists(cadRoot)) { status = "部品を探す所（組立ファイルのフォルダの一つ上）がありません"; return; }
            Save();
            string a = asmPath, cr = cadRoot, tl = string.IsNullOrWhiteSpace(tol) ? SwModel.DEFAULT_TOL : tol.Trim();
            var warns = new List<string>();
            SwLog.Sink = s => { lock (warns) warns.Add(s); };
            taskStart = DateTime.Now;
            task = Task.Run(() =>
            {
                var M = SwModel.Load(a, cr);
                M.TolSpec = tl;
                var meshes = M.BuildMeshes();
                return (M, meshes);
            });
            EditorApplication.update += Poll;
        }

        void Poll()
        {
            if (task == null) { EditorApplication.update -= Poll; return; }
            double sec = (DateTime.Now - taskStart).TotalSeconds;
            if (!task.IsCompleted)
            {
                if (EditorUtility.DisplayCancelableProgressBar("SolidWorks から変換", $"組立・部品のファイルを読んでいます（{sec:0} 秒）", (float)Math.Min(0.9, sec / 120.0)))
                {
                    status = "止めました（読み終わるまで裏で動きますが、結果は使いません）";
                    EditorUtility.ClearProgressBar();
                    EditorApplication.update -= Poll;
                    task = null;
                }
                return;
            }
            EditorApplication.update -= Poll;
            var t = task; task = null;
            try
            {
                if (t.IsFaulted) throw t.Exception.GetBaseException();
                var (M, meshes) = t.Result;
                EditorUtility.DisplayProgressBar("SolidWorks から変換", "プレハブを組んでいます", 0.95f);
                Material lineTemplate = null;
                if (refPrefab != null)
                {
                    lineTemplate = refPrefab.GetComponentsInChildren<MeshRenderer>(true).SelectMany(r => r.sharedMaterials)
                        .FirstOrDefault(m => m != null && m.name.Contains("Default Line Material"));
                }
                if (!AssetDatabase.IsValidFolder(OutDir)) AssetDatabase.CreateFolder("Assets", "_SwImportTest");
                var st = SwPrefabBuilder.Build(M, meshes, OutDir, lineTemplate);
                lastStats = st;
                made = AssetDatabase.LoadAssetAtPath<GameObject>(st.PrefabPath);
                if (string.IsNullOrEmpty(refNode)) refNode = M.Asm.Root.Name + "-1";
                Save();
                status = $"できました：{st.PrefabPath}（{sec:0} 秒）\n節 {st.Nodes:N0}・体 {st.Bodies:N0}・固有のメッシュ {st.UniqueMeshes:N0}・材質 {st.Materials:N0}・三角形 {st.Triangles:N0}・稜線 {st.Lines:N0}"
                    + (M.Warnings.Count > 0 ? $"\n知らせ {M.Warnings.Count} 件（Console）" : "");
                foreach (var w in M.Warnings) Debug.LogWarning("[SwImport] " + w);
                Debug.Log("[SwImport] " + status.Replace("\n", "　"));
            }
            catch (Exception ex)
            {
                status = "変換できませんでした：" + ex.Message;
                Debug.LogException(ex);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                Repaint();
            }
        }

        void Compare()
        {
            Save();
            try
            {
                EditorUtility.DisplayProgressBar("比べる", "比べています", 0.5f);
                string dir = string.IsNullOrEmpty(reportDir) ? OutDir : reportDir;
                string outPath = Path.Combine(dir, $"compare_{made.name}.txt");
                SwPrefabCompare.Run(made, refPrefab, refNode, jsonPath, outPath, lastStats);
                status = "比べた結果：" + outPath;
                Debug.Log("[SwImport] " + status);
                EditorUtility.RevealInFinder(outPath);
            }
            catch (Exception ex)
            {
                status = "比べられませんでした：" + ex.Message;
                Debug.LogException(ex);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        /// 新しいシーンに、今のプレハブ（答えの節だけを残す）と作ったプレハブを横に並べる。シーンは Assets/_SwImportTest/SwCompare.unity に保存
        void SideBySide()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            // 今の方：プレハブを置き、答えの節を世界の位置のまま外に出して、残りは消す
            var refInst = (GameObject)PrefabUtility.InstantiatePrefab(refPrefab, scene);
            PrefabUtility.UnpackPrefabInstance(refInst, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            Transform FindName(Transform t, string n) { if (t.name == n) return t; foreach (Transform k in t) { var r = FindName(k, n); if (r != null) return r; } return null; }
            var anchor = FindName(refInst.transform, refNode);
            GameObject left = refInst;
            if (anchor != null)
            {
                anchor.SetParent(null, true);
                DestroyImmediate(refInst);
                left = anchor.gameObject;
                left.name = "今の方（Pixyz）_" + refNode;
            }
            // 作った方：答えの節と同じ所に置いてから、横へずらす
            var right = (GameObject)PrefabUtility.InstantiatePrefab(made, scene);
            right.name = "作った方（Pixyz なし）_" + made.name;
            var ga = SwPrefabCompare.GeneratedAnchor(right);
            if (ga != null && anchor != null)
            {
                // ga（構成の節）が left と同じ位置・向きになるように right を動かす
                var rel = Quaternion.Inverse(ga.rotation) * right.transform.rotation;
                right.transform.rotation = left.transform.rotation * rel;
                right.transform.position += left.transform.position - ga.position;
            }
            var b = Bounds(left);
            right.transform.position += Vector3.right * (b.size.x + 0.5f);
            EditorSceneManager.SaveScene(scene, $"{OutDir}/SwCompare.unity");
            Selection.objects = new UnityEngine.Object[] { left, right };
            SceneView.lastActiveSceneView?.FrameSelected();
            status = "並べました：左が今の方（Pixyz）、右が作った方（Pixyz なし）。シーンは " + OutDir + "/SwCompare.unity";
        }

        static Bounds Bounds(GameObject go)
        {
            var rs = go.GetComponentsInChildren<Renderer>();
            if (rs.Length == 0) return new Bounds(go.transform.position, Vector3.one);
            var b = rs[0].bounds;
            foreach (var r in rs) b.Encapsulate(r.bounds);
            return b;
        }
    }
}
