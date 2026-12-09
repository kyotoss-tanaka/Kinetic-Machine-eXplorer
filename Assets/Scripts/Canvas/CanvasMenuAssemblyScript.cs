using Parameters;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using Unity.VisualScripting;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

public class CanvasMenuAssemblyScript : CanvasMenuBaseScript
{
    private RectTransform sv;
    private RectTransform content;
    private TextMeshProUGUI baseText;

    private List<TextMeshProUGUI> viewTexts = new();
    /// <summary>行ごとのオブジェクト（行を作った時の階層。ダブルクリックでコピーするパスを、この行のオブジェクトから取る）</summary>
    private readonly Dictionary<TextMeshProUGUI, GameObject> textTargets = new();

    private GameObject selectedObject;
    private TextMeshProUGUI selectedText;

    private GameObject selectedVisible;
    private List<GameObject> invisibleObjects = new();

    private CanvasMenuActUnitScript actScript;

    private CanvasMenuInfoScript menuInfoScript = null;

    private Dictionary<GameObject, Renderer> selectedRenderer = new();

    private readonly int ColorId = Shader.PropertyToID("_Color");
    private readonly int AlphaId = Shader.PropertyToID("_Alpha");

    /// <summary>
    /// メインプロセス
    /// </summary>
    private MainProcess mainProcess;

    private bool isMoving = false;
    private bool isWork = false;

    /// <summary>
    /// 動作ユニット
    /// </summary>
    private List<string> motionUnits = new();

    /// <summary>
    /// 開始処理
    /// </summary>
    protected override void Awake()
    {
        base.Awake();

        // オブジェクト取得
        mainProcess = GameObject.FindObjectsByType<MainProcess>(FindObjectsSortMode.None)[0];
        sv = GetComponentsInChildren<RectTransform>().ToList().Find(d => d.name == "Scroll View");
        content = GetComponentsInChildren<RectTransform>().ToList().Find(d => d.name == "Content");
        baseText = GetComponentsInChildren<TextMeshProUGUI>(true).ToList().Find(d => d.name == "AssemblyText");
        baseText.gameObject.SetActive(false);
        menuInfoScript = FindObjectsByType<CanvasMenuInfoScript>(FindObjectsSortMode.None).ToList()[0];

        SetAssembly(null);
    }

    /// <summary>
    /// 有効時
    /// </summary>
    protected override void OnEnable()
    {
        base.OnEnable();
        InputManager.Instance.RegisterKey(Key.V, HandleKey);
        InputManager.Instance.RegisterKey(Key.X, HandleKey);
        InputManager.Instance.RegisterKey(Key.Y, HandleKey);
        InputManager.Instance.RegisterKey(Key.Z, HandleKey);
        InputManager.Instance.RegisterKey(Key.Delete, HandleKey);
    }

    /// <summary>
    /// 無効時
    /// </summary>
    protected override void OnDisable()
    {
        base.OnDisable();
        InputManager.Instance.UnregisterKey(Key.V, HandleKey);
        InputManager.Instance.UnregisterKey(Key.X, HandleKey);
        InputManager.Instance.UnregisterKey(Key.Y, HandleKey);
        InputManager.Instance.UnregisterKey(Key.Z, HandleKey);
        InputManager.Instance.UnregisterKey(Key.Delete, HandleKey);
    }

    /// <summary>
    /// 開始処理
    /// </summary>
    protected override void Start()
    {
        base.Start();
    }

    protected override void Update()
    {
        base.Update();
    }

    /// <summary>
    /// キーイベント
    /// </summary>
    /// <param name="key"></param>
    private void HandleKey(Key key, bool value, bool isCtrl, bool isShift)
    {
        if (value)
        {
            if (key == Key.V)
            {
                // V 表示/非表示切り替え
                if (isCtrl)
                {
                    foreach (var obj in invisibleObjects)
                    {
                        obj.SetActive(true);
                    }
                    invisibleObjects.Clear();
                }
                else
                {
                    if (selectedVisible != null)
                    {
                        if (invisibleObjects.Contains(selectedVisible))
                        {
                            invisibleObjects.Remove(selectedVisible);
                        }
                        selectedVisible.SetActive(!selectedVisible.gameObject.activeSelf);
                        if (!selectedVisible.gameObject.activeSelf)
                        {
                            invisibleObjects.Add(selectedVisible);
                        }
                    }
                }
                SetTextColor();
            }
            else if (key == Key.X)
            {
                if (selectedVisible != null)
                {
                    StartCoroutine(MoveAxis(selectedVisible, new Vector3(1, 0, 0), isShift));
                }
            }
            else if (key == Key.Y)
            {
                if (selectedVisible != null)
                {
                    StartCoroutine(MoveAxis(selectedVisible, new Vector3(0, 1, 0), isShift));
                }
            }
            else if (key == Key.Z)
            {
                if (selectedVisible != null)
                {
                    StartCoroutine(MoveAxis(selectedVisible, new Vector3(0, 0, 1), isShift));
                }
            }
            else if (isWork && (key == Key.Delete))
            {
                // 二重削除防止（返却済みワークを再度削除するとプール在庫を破壊するため、即座に選択状態を解除する）
                isWork = false;
                StartCoroutine(DeleteWork(selectedVisible));
            }
        }
    }

    /// <summary>
    /// イベントセット
    /// </summary>
    /// <param name="uiActUnitInfo"></param>
    public void SetEvents(GameObject uiActUnitInfo)
    {
        actScript = uiActUnitInfo.GetComponent<CanvasMenuActUnitScript>();
        SetAssembly(null);
        base.SetEvents();
    }

    /// <summary>
    /// イベントリセット
    /// </summary>
    public override void ResetEvents()
    {
        base.ResetEvents();
        /*
        viewCollision.onValueChanged.RemoveAllListeners();

        */
    }

    /// <summary>
    // オブジェクトクリック
    /// </summary>
    /// <param name="clickedObject"></param>
    protected override void ClickObject(GameObject clickedObject, bool isRight, bool isDoubleClick)
    {
        var text = clickedObject.GetComponent<TextMeshProUGUI>();
        if ((text != null) && (clickedObject.transform.parent.gameObject == content.gameObject))
        {
            if (!isRight)
            {
                if (selectedText != text)
                {
                    selectedText = text;
                    for (var obj = selectedObject; obj.transform.parent != null; obj = obj.transform.parent.gameObject)
                    {
                        var names = CommonFunction.GetScenePath(obj);
                        if (names.Count > 0)
                        {
                            names.Reverse();
                            names.RemoveAt(0);
                            var name = string.Join('\\', names);
                            if (text.name == name)
                            {
                                StartCoroutine(SelectObject(obj));
                                selectedVisible = obj;
                                // 段ボールは動作機構ではないため AxisMotionBase を持たず、
                                // 従来は部品選択に流れてドロップダウンがクリアされていた。
                                // 製函状態を見られるようユニット選択として扱う
                                var cardboard = obj == null ? null : obj.GetComponentInParent<CardboardScript>();
                                if ((cardboard != null) && (actScript != null))
                                {
                                    // 段ボール選択（クリックした個体の時間を表示する）
                                    // 通常ユニットと同じく ActUnitInfo を自動で開く
                                    menuInfoScript.btnMotion_Visible(true);
                                    var cbUnit = cardboard.GetUnitSetting();
                                    actScript.SelectUnit(cbUnit == null ? obj.name : cbUnit.name);
                                    // ※SelectUnit がドロップダウンを変えて行を作り直すので、個体指定は後に行う
                                    actScript.SelectCardboard(cardboard);
                                    menuInfoScript.SetAssemblyObject(obj, true);
                                }
                                else if ((motionUnits.Count > 0) && (actScript != null))
                                {
                                    // ユニット選択
                                    menuInfoScript.btnMotion_Visible(true);
                                    actScript.SelectUnit(obj.name);
                                    menuInfoScript.SetAssemblyObject(obj, true);
                                }
                                else
                                {
                                    // 部品選択
                                    actScript.SelectParts(obj);
                                    menuInfoScript.SetAssemblyObject(obj, true);
                                }
                                break;
                            }
                        }
                    }
                }
                SetTextColor();
            }
            if (isDoubleClick)
            {
                if (!isRight)
                {
                    // 一瞬テキスト色を変える
                    StartCoroutine(TextEffect(text));
                    // クリップボードにコピー：prefab内の設計パスを優先する
                    // （再構成後のシーンパスはKMXToolのprefabツリーと一致しないため、
                    //   KMXToolの*パス貼り付けで解決できる設計パスを記録から引く）。
                    // オブジェクトはダブルクリックした行のもの（以前は前に選んだオブジェクト selectedVisible のままのことがあり、
                    // 違うモデルや KMXTool で探せないパスがコピーされて貼り付かなかった）
                    var target = textTargets.TryGetValue(text, out var tt) ? tt : selectedVisible;
                    var path = DesignPathOf(target) ?? text.name;
                    GUIUtility.systemCopyBuffer = "*" + path;
                    Debug.Log($"[Assembly] コピー：*{path}");
                }
            }
        }
    }

    /// <summary>
    /// オブジェクトの prefab 内の設計パス。KMX が実行中に作ったオブジェクト（ユニット・回転中心のピボットなど）は設計パスが無いので、
    /// その下で一番近い設計パスのあるオブジェクト（ユニットならそのモデル）のパスにする。無ければ null
    /// </summary>
    private static string DesignPathOf(GameObject obj)
    {
        if (obj == null)
        {
            return null;
        }
        if (GlobalScript.designPaths.TryGetValue(obj, out var path))
        {
            return path;
        }
        var queue = new Queue<Transform>();
        queue.Enqueue(obj.transform);
        while (queue.Count > 0)
        {
            var tr = queue.Dequeue();
            foreach (Transform child in tr)
            {
                if (GlobalScript.designPaths.TryGetValue(child.gameObject, out var p))
                {
                    return p;
                }
                queue.Enqueue(child);
            }
        }
        return null;
    }

    /// <summary>
    /// 一瞬色を変える
    /// </summary>
    /// <returns></returns>
    private IEnumerator TextEffect(TextMeshProUGUI text)
    {
        Color original = text.color;
        text.color = Color.yellow;
        yield return new WaitForSeconds(0.3f);
        text.color = original;
    }

    /// <summary>
    /// 軸動作
    /// </summary>
    /// <param name="gameObject"></param>
    /// <param name="dir"></param>
    private IEnumerator MoveAxis(GameObject gameObject, Vector3 dir, bool isRotate)
    {
        if (!isMoving)
        {
            isMoving = true;
            var startPos = isRotate ? gameObject.transform.localEulerAngles : gameObject.transform.localPosition;
            if (isRotate)
            {
                yield return MoveTo(gameObject, isRotate, startPos + dir * 360f, 2f);
            }
            else
            {
                // 前半：0.5秒で+distance移動
                yield return MoveTo(gameObject, isRotate, startPos + dir * 1f, 1f);
                // 後半：0.5秒で元の位置に戻る
                yield return MoveTo(gameObject, isRotate, startPos, 1f);
            }
            isMoving = false;
        }
    }

    /// <summary>
    /// 動作処理
    /// </summary>
    /// <param name="targetPos"></param>
    /// <param name="time"></param>
    /// <returns></returns>
    private IEnumerator MoveTo(GameObject gameObject, bool isRotate, Vector3 targetPos, float time)
    {
        Vector3 initialPos = isRotate ? gameObject.transform.localEulerAngles : gameObject.transform.localPosition;
        float t = 0f;
        while (t < time)
        {
            t += Time.deltaTime;
            if (isRotate)
            {
                gameObject.transform.localEulerAngles = Vector3.Lerp(initialPos, targetPos, t / time);
            }
            else
            {
                gameObject.transform.localPosition = Vector3.Lerp(initialPos, targetPos, t / time);
            }
            yield return null;
        }
        if (isRotate)
        {
            gameObject.transform.localEulerAngles = targetPos; // 誤差防止
        }
        else
        {
            gameObject.transform.localPosition = targetPos; // 誤差防止
        }
    }

    /// <summary>
    /// ワークを削除する
    /// </summary>
    /// <param name="work"></param>
    /// <returns></returns>
    IEnumerator DeleteWork(GameObject work)
    {
        yield return null;
        // プール経由で返却する（Destroy直接だとプールのactiveObjectsに破棄済み参照が残り、再利用もされない）
        var factories = FindObjectsByType<MultiObjectFactoryScript>(FindObjectsSortMode.None);
        if (factories.Length > 0)
        {
            factories[0].ReleaseWork(work);
        }
        else
        {
            Destroy(work);
        }
        SetAssembly(null);
    }

    /// <summary>
    /// アセンブリセット
    /// </summary>
    public void SetAssembly(GameObject gameObject)
    {
        // 選択解除
        if (gameObject == null)
        {
            ClearSelected();
        }
        selectedObject = gameObject;
        selectedVisible = gameObject;
        selectedText = null;
        isWork = false;
        foreach (var text in viewTexts)
        {
            try
            {
                Destroy(text.gameObject);
            }
            catch (System.Exception e)
            {
                CommonFunction.DebugLog($"viewText破棄エラー: {e.Message}");
            }
        }
        viewTexts.Clear();
        textTargets.Clear();
        // 階層取得
        var texts = selectedObject == null ? new() : CommonFunction.GetScenePath(selectedObject);
        texts.Reverse();
        if (texts.Count > 0)
        {
            texts.RemoveAt(0);
        }
        // 階層のオブジェクト（texts と同じ並び：一番上を除いた、上から選んだオブジェクトまで）
        var chain = new List<GameObject>();
        for (var tr = (selectedObject == null) ? null : selectedObject.transform; tr != null; tr = tr.parent)
        {
            chain.Add(tr.gameObject);
        }
        chain.Reverse();
        if (chain.Count > 0)
        {
            chain.RemoveAt(0);
        }
        // 動作ユニット取得
        var fontSize = baseText.fontSize + 5;
        var width = 0f;
        var index = 0;
        var works = gameObject == null ? new List<ObjectScript>(): gameObject.GetComponentsInParent<ObjectScript>().ToList();
        var names = new List<string>();
        if (works.Count == 1)
        {
            motionUnits = new List<string>();
            var obj = Instantiate(baseText.gameObject);
            var t = obj.gameObject.GetComponentInChildren<TextMeshProUGUI>();
            var rt = obj.GetComponent<RectTransform>();
            var text = works[0].name;
            foreach (var tmp in texts)
            {
                names.Add(tmp);
                if (text == tmp)
                {
                    break;
                }
            }
            t.text = (index == 0 ? "" : "- ") + text + (motionUnits.Count > 0 ? "(Motion)" : "");
            t.transform.SetParent(baseText.transform.parent);
            t.transform.localPosition = new Vector3(5, -5 - (fontSize * index), 0);
            t.gameObject.SetActive(true);
            //            t.fontSharedMaterial.EnableKeyword("GLOW_ON");
            t.name = string.Join('\\', names);
            viewTexts.Add(t);
            if ((names.Count > 0) && (names.Count <= chain.Count))
            {
                textTargets[t] = chain[names.Count - 1];
            }
            LayoutRebuilder.ForceRebuildLayoutImmediate(rt);
            index++;
            isWork = true;
        }
        else
        {
            var motions = gameObject == null ? new List<AxisMotionBase>() : gameObject.GetComponentsInParent<AxisMotionBase>().ToList();
            motionUnits = motions.Select(d => d.name).ToList();
            var lastUnitView = -1;
            // ユニット選択時に追加表示するAssembly行＝選択したアセンブリの親
            // （末端はメッシュ名になりがちなので1段上を出す。親がユニットなら選択アセンブリ自身を出す）
            var selIndex = -1;
            if ((motionUnits.Count > 0) && (texts.Count > 0))
            {
                selIndex = texts.Count - 2;   // 選択アセンブリの親
                if ((selIndex < 0) || motionUnits.Contains(texts[selIndex]))
                {
                    selIndex = texts.Count - 1;   // 親がユニット→選択アセンブリ自身
                }
                if (motionUnits.Contains(texts[selIndex]))
                {
                    selIndex = -1;   // 選択がユニットのモデル自体→追加行なし
                }
            }
            for (var i = 0; i < texts.Count; i++)
            {
                var text = texts[i];
                names.Add(text);
                // ユニット選択時は「動作ユニット行」に加えて「ユニット直下のAssembly行」も表示する
                var isUnitLine = (motionUnits.Count == 0) || motionUnits.Contains(text);
                var isSelectedLine = i == selIndex;
                if (!isUnitLine && !isSelectedLine)
                {
                    continue;
                }
                var obj = Instantiate(baseText.gameObject);
                var t = obj.gameObject.GetComponentInChildren<TextMeshProUGUI>();
                var rt = obj.GetComponent<RectTransform>();
                var left = index * 10;
                t.text = (index == 0 ? "" : "- ") + text + ((isUnitLine && (motionUnits.Count > 0)) ? "(Motion)" : "");
                t.transform.SetParent(baseText.transform.parent);
                t.transform.localPosition = new Vector3(5 + left, -5 - (fontSize * index), 0);
                t.gameObject.SetActive(true);
                //            t.fontSharedMaterial.EnableKeyword("GLOW_ON");
                t.name = string.Join('\\', names);
                viewTexts.Add(t);
                if (i < chain.Count)
                {
                    textTargets[t] = chain[i];
                }
                if (isUnitLine)
                {
                    lastUnitView = viewTexts.Count - 1;
                }
                LayoutRebuilder.ForceRebuildLayoutImmediate(rt);
                if (width < rt.rect.width + left)
                {
                    width = rt.rect.width + left;
                }
                index++;
            }
            lastUnitViewIndex = lastUnitView;
        }
        var height = index * fontSize + 10;
        var size = content.sizeDelta;
        size.x = width - 400 + 20;
        size.y = height;
        content.sizeDelta = size;
        size = sv.sizeDelta;
        size.y = height + (width >= 380 ? 20 : 0);
        sv.sizeDelta = size;
        size.y += 30;
        SetPanelSize(size);   // 最小化中は展開時の大きさとして控えるだけ
        menuInfoScript.btnAsm_Visible(index != 0);
//        this.gameObject.SetActive();
        if (viewTexts.Count > 0)
        {
            // 既定の選択はこれまで通り一番深い動作ユニット行（なければ最後の行）
            var clickIndex = ((motionUnits != null) && (motionUnits.Count > 0) && (lastUnitViewIndex >= 0)) ? lastUnitViewIndex : viewTexts.Count - 1;
            ClickObject(viewTexts[clickIndex].gameObject, false, false);
        }
    }

    /// <summary>
    /// 表示中の一番深い動作ユニット行のインデックス（既定クリック用）
    /// </summary>
    private int lastUnitViewIndex = -1;

    /// <summary>
    /// テキストの色セット
    /// </summary>
    private void SetTextColor()
    {
        var invisible = false;
        foreach (var text in viewTexts)
        {
            if (text == selectedText)
            {
                text.color = new Color(1f, 1 / 2f, 0);
            }
            else
            {
                text.color = new Color(1f, 1f, 1f);
            }
            var delObj = new List<GameObject>();
            foreach (var obj in invisibleObjects)
            {
                if (invisible)
                {
                    text.color = text.color * 0.7f;
                }
                if (obj != null)
                {
                    var path = CommonFunction.GetScenePath(obj);
                    path.Reverse();
                    path.RemoveAt(0);
                    var name = string.Join('\\', path);
                    if (text.name == name)
                    {
                        text.color = text.color * 0.8f;
                        invisible = true;
                    }
                }
                else
                {
                    delObj.Add(obj);
                }
            }
            invisibleObjects.RemoveAll(d => delObj.Contains(d));
        }
    }

    /// <summary>
    /// 選択解除
    /// </summary>
    private void ClearSelected()
    {
        foreach (var gameObject in selectedRenderer)
        {
            if (!gameObject.Key.IsUnityNull())
            {
                foreach (var renderer in gameObject.Key.GetComponentsInChildren<Renderer>())
                {
                        renderer.SetPropertyBlock(null);
                }
            }
        }
        selectedRenderer.Clear();
    }

    /// <summary>
    /// オブジェクトを選択する
    /// </summary>
    /// <param name="gameObject"></param>
    public IEnumerator SelectObject(GameObject gameObject)
    {
        // 一旦選択解除
        ClearSelected();

        if (gameObject != null)
        {
            // 再選択
            var renderers = gameObject.GetComponentsInChildren<Renderer>().ToList();
            foreach (var renderer in renderers)
            {
                selectedRenderer[gameObject] = renderer;
                MaterialPropertyBlock block = new MaterialPropertyBlock();
                block.SetColor(ColorId, new Color(1f, 1f / 3f, 0f));
                block.SetFloat(AlphaId, 1f);

                renderer.SetPropertyBlock(block);
            }
        }
        yield return null;
    }
}
