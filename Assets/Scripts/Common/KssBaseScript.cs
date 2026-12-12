using Parameters;
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Unity.VisualScripting;
using UnityEngine;

public class KssBaseScript : BaseBehaviour
{
    [Serializable]
    public class DataExchange
    {
        public string InputTag;
        public string OutputTag;
        public int InitValue;
        public TagInfo Input;
        public TagInfo Output;
        /// <summary>
        /// タグを引く機番（1 つの接続先を何個かの機番で使う時。null なら通信の機番）
        /// </summary>
        public string MechId;
        /// <summary>
        /// エミュレータどうしの配線（パラレル I/O）の写しか（0＝違う、1＝MICKS の Y → PLC、2＝PLC → MICKS の X）。
        /// PLC エミュレータが版 3 で配線を受け持っている間は使わない
        /// </summary>
        public int PioKind;
        /// <summary>PioKind=2 の時の MICKS の X の番号</summary>
        public int PioBit;
        /// <summary>PioKind≠0 の時の、その配線の MICKS エミュレータのインスタンス番号（MICKS ごとの印で決めるため）</summary>
        public int PioInst;
    }

    public class CanvasValue
    {
        public object value;
        public string unit = "";
        public string format = "";

        public string disp
        {
            get
            {
                var data = "";
                if (value.GetType() == typeof(string))
                {
                    data = ((string)value).ToString();
                }
                else if (value.GetType() == typeof(int))
                {
                    data = ((int)value).ToString(format);
                }
                else if (value.GetType() == typeof(long))
                {
                    data = ((long)value).ToString(format);
                }
                else if (value.GetType() == typeof(float))
                {
                    data = ((float)value).ToString(format);
                }
                else if (value.GetType() == typeof(double))
                {
                    data = ((double)value).ToString(format);
                }
                return data + unit;
            }
        }
    }

    /// <summary>
    /// マニュアル設定
    /// </summary>
    [SerializeField]
    protected bool isManual;

    /// <summary>
    /// マニュアルで動かせる軸（画面のマニュアル操作用。Inspector で manual にして値を変えるのと同じ）
    /// </summary>
    public class ManualAxis
    {
        /// <summary>表示名（X / J1 / 値 など）</summary>
        public string name;
        /// <summary>単位（mm / ° / ms。無ければ空）</summary>
        public string unit = "";
        /// <summary>今の値</summary>
        public Func<float> get;
        /// <summary>値を入れる（マニュアルの時に画面から呼ぶ）</summary>
        public Action<float> set;
        /// <summary>ラベルをドラッグした時の、1ピクセルあたりの変化量</summary>
        public float dragStep = 1f;
        /// <summary>範囲（無ければ無制限）</summary>
        public float min = float.NegativeInfinity;
        public float max = float.PositiveInfinity;
        /// <summary>整数の値か</summary>
        public bool integer;
        /// <summary>行の下に出す説明（可動範囲・動作設定の位置など。無ければ null）</summary>
        public string note;
        /// <summary>原点位置の値（モデルの姿勢のまま＝動かす量 0 になる値。分からない軸は null）。マニュアル操作の「原点位置」で入れる</summary>
        public float? origin;
    }

    /// <summary>
    /// マニュアルで入れた値を、すぐ姿勢に当てる（Stop 中は FixedUpdate が回らないので、マニュアル操作の画面から呼ぶ）。
    /// 対応していないユニットは何もしない（次の FixedUpdate で当たる）
    /// </summary>
    public virtual void ApplyManualNow()
    {
    }

    /// <summary>マニュアル操作の画面の上に出す、ユニットの種類の説明（ロボットの種別など。無ければ null）</summary>
    public virtual string ManualInfo => null;

    /// <summary>
    /// マニュアルの ON/OFF（Inspector の isManual と同じ）
    /// </summary>
    public bool ManualMode
    {
        get { return isManual; }
        set
        {
            var start = value && !isManual;
            isManual = value;
            if (start)
            {
                OnManualStart();
            }
        }
    }

    /// <summary>
    /// マニュアルを入れた時に呼ぶ。マニュアルの値をその時の位置にして、そこで止める
    /// （値を入れるまでタイムチャート・タグのとおりに動き続けないように）。対応するユニットで上書きする
    /// </summary>
    protected virtual void OnManualStart()
    {
    }

    /// <summary>
    /// マニュアルで動かせる軸の一覧。マニュアルに対応していないユニットは null
    /// </summary>
    public virtual List<ManualAxis> GetManualAxes()
    {
        return null;
    }

    /// <summary>
    /// キャンバス表示
    /// </summary>
    protected virtual bool isCanvas { get { return false; } }

    /// <summary>
    /// 情報キャンパススクリプト
    /// </summary>
    protected InfoCanvasScript canvasScript;

    /// <summary>
    /// ユニット設定
    /// </summary>
    [SerializeField]
    public UnitSetting unitSetting;

    /// <summary>
    /// 表示データ
    /// </summary>
    protected Dictionary<string, CanvasValue> dctDispValue = new Dictionary<string, CanvasValue>();

    /// <summary>
    /// ルートからの名前
    /// </summary>
    public string pathString
    {
        get
        {
            return GlobalScript.GetPathString(this.transform);
        }
    }

    /// <summary>
    /// 開始処理
    /// </summary>
    protected override void Start()
    {
        base.Start();

        if (unitSetting != null)
        {
            var script = GetComponent<KssBaseScript>();
            if ((script != null) && script.isCanvas)
            {
                /*
                // キャンバス表示 
                var c = (GameObject)Resources.Load("Canvas/InfoCanvas");
                var canvas = Instantiate(c);
                canvas.transform.parent = transform;
                canvas.transform.localPosition = new Vector3 { x = 0, y = 0.1f, z = 0 };
                canvas.transform.localEulerAngles = new Vector3();
                canvasScript = canvas.transform.GetComponentInChildren<InfoCanvasScript>();
                canvasScript.SetUnitSetting(unitSetting);
                */
            }
        }
    }

    protected override void Update()
    {
        base.Update();

        // チャートスクリプト
        if (canvasScript != null)
        {
            RenewCanvasValues();
            canvasScript.SetValues(dctDispValue);
        }
    }

    public virtual void RenewCanvasValues()
    {
    }

    /// <summary>
    /// パラメータをセットする
    /// </summary>
    /// <param name="components"></param>
    /// <param name="scriptables"></param>
    /// <param name="kssInstanceIds"></param>
    /// <param name="root"></param>
    public virtual void SetParameter(List<Component> components, List<KssPartsBase> scriptables, List<KssInstanceIds> kssInstanceIds, JsonElement root)
    {
    }

    /// <summary>
    /// パラメータをセットする
    /// </summary>
    /// <param name="unitSetting"></param>
    /// <param name="robo"></param>
    public virtual void SetParameter(UnitSetting unitSetting, object obj)
    {
        this.unitSetting = unitSetting;
    }

    protected bool GetBooleanFromPrm(JsonElement root, string name)
    {
        try
        {
            return root.GetProperty(name).GetBoolean();

        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
        }
        return false;
    }

    protected string GetStringFromPrm(JsonElement root, string name)
    {
        try
        {
            return root.GetProperty(name).GetString();

        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
        }
        return "";
    }

    protected int GetInt32FromPrm(JsonElement root, string name)
    {
        try
        {
            return root.GetProperty(name).GetInt32();

        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
        }
        return 0;
    }

    protected float GetFloatFromPrm(JsonElement root, string name)
    {
        try
        {
            return (float)root.GetProperty(name).GetDouble();

        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
        }
        return 0;
    }

    protected Vector3 GetVector3FromPrm(JsonElement root, string name)
    {
        try
        {
            var vec = root.GetProperty(name);
            return new Vector3
            {
                x = (float)vec.GetProperty("x").GetDouble(),
                y = (float)vec.GetProperty("y").GetDouble(),
                z = (float)vec.GetProperty("z").GetDouble()
            };
        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
        }
        return new Vector3();
    }

    protected GameObject GetGameObjectFromPrm(List<Component> components, List<KssInstanceIds> kssInstanceIds, JsonElement root, string name)
    {
        var id = GetInstanceID(root, name);
        if (id != 0)
        {
            var objname = kssInstanceIds.Find(d => d.id == id);
            if (objname != null)
            {
                var cmps = components.FindAll(d => d.name == objname.name);
                var component = cmps.Find(d => GlobalScript.GetPathString(d.gameObject.transform) == objname.path);
                return component == null ? null : component.gameObject;
            }
        }
        return null;
    }

    protected GameObject[] GetGameObjectsFromPrm(List<Component> components, List<KssInstanceIds> kssInstanceIds, JsonElement root, string name)
    {
        var ret = new List<GameObject>();
        var ids = GetInstanceIDs(root, name);
        foreach (var id in ids)
        {
            if (id != 0)
            {
                var objname = kssInstanceIds.Find(d => d.id == id);
                if (objname != null)
                {
                    var cmps = components.FindAll(d => d.name == objname.name);
                    var component = cmps.Find(d => GlobalScript.GetPathString(d.gameObject.transform) == objname.path);
                    ret.Add(component == null ? null : component.gameObject);
                }
            }
        }
        return ret.ToArray();
    }

    protected TagInfo GetTagInfoFromPrm(List<KssPartsBase> scriptables, List<KssInstanceIds> kssInstanceIds, JsonElement root, string name)
    {
        var id = GetInstanceID(root, name);
        if (id != 0)
        {
            var objname = kssInstanceIds.Find(d => d.id == id);
            if (objname != null)
            {
                return (TagInfo)scriptables.Find(d => d.pathString == objname.path);
            }
        }
        return null;
    }

    protected List<TagInfo> GetTagInfosFromPrm(List<Component> components, List<KssPartsBase> scriptables, List<KssInstanceIds> kssInstanceIds, JsonElement root, string name)
    {
        var ret = new List<TagInfo>();
        try
        {
            JsonElement obj = root.GetProperty(name);
            foreach (var child in obj.EnumerateArray())
            {
                var id = child.GetProperty("instanceID").GetInt32();
                var objname = kssInstanceIds.Find(d => d.id == id);
                if (objname != null)
                {
                    var tag = (TagInfo)scriptables.Find(d => d.pathString == objname.path);
                    if (tag != null)
                    {
                        ret.Add(tag);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
        }
        return ret;
    }

    protected T GetObjectFromPrm<T>(List<Component> components, List<KssPartsBase> scriptables, List<KssInstanceIds> kssInstanceIds, JsonElement root, string name)
    {
        var id = GetInstanceID(root, name);
        if (id != 0)
        {
            var objname = kssInstanceIds.Find(d => d.id == id);
            if (objname != null)
            {
                var tmp = components.Find(d => d.name == objname.name);
            }
        }
        return default(T);
    }

    protected List<DataExchange> GetDataExchangeFromPrm(List<Component> components, List<KssPartsBase> scriptables, List<KssInstanceIds> kssInstanceIds, JsonElement root, string name)
    {
        var ret = new List<DataExchange>();
        try
        {
            JsonElement obj = root.GetProperty(name);
            foreach (var child in obj.EnumerateArray())
            {
                ret.Add(new DataExchange
                {
                    Input = GetTagInfoFromPrm(scriptables, kssInstanceIds, child, "Input"),
                    Output = GetTagInfoFromPrm(scriptables, kssInstanceIds, child, "Output")
                });
            }
        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
        }
        return ret;
    }

    protected int GetInstanceID(JsonElement root, string name)
    {
        try
        {
            var obj = root.GetProperty(name);
            var instanceID = obj.GetProperty("instanceID");
            return instanceID.GetInt32();
        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
        }
        return 0;
    }
    protected List<int> GetInstanceIDs(JsonElement root, string name)
    {
        var ret = new List<int>();
        try
        {
            JsonElement obj = root.GetProperty(name);
            foreach (var child in obj.EnumerateArray())
            {
                ret.Add(child.GetProperty("instanceID").GetInt32());
            }
        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
        }
        return ret;
    }

    /// <summary>
    /// タグの値取得
    /// </summary>
    /// <param name="tag"></param>
    /// <param name="tagInfo"></param>
    /// <returns></returns>
    protected int GetTagValue(string tag, ref TagInfo tagInfo, int index = -1)
    {
        return GetTagValue(unitSetting.Database, unitSetting.mechId, tag, ref tagInfo, index);
    }
    /// <summary>
    /// "name:bit" 形式のタグを正規表現なしで解析する。bit指定があれば tag を基底名に書き換え true を返す。
    /// （毎フレーム多数呼ばれるため Regex を排除し、通常ケースのアロケーションをゼロにする）
    /// </summary>
    protected static bool TryParseBitTag(ref string tag, out int bitNo)
    {
        if (!ParseBitNo(tag, out bitNo, out int colon))
        {
            return false;
        }
        tag = tag.Substring(0, colon);
        return true;
    }

    /// <summary>
    /// "name:bit" のビット番号だけを読む（文字列を作らない）。colon は ':' の位置
    /// </summary>
    protected static bool ParseBitNo(string tag, out int bitNo, out int colon)
    {
        bitNo = 0;
        colon = (tag == null) ? -1 : tag.LastIndexOf(':');
        if (colon < 0 || colon >= tag.Length - 1)
        {
            return false;
        }
        int n = 0;
        for (int i = colon + 1; i < tag.Length; i++)
        {
            char c = tag[i];
            if (c < '0' || c > '9')
            {
                return false;
            }
            n = n * 10 + (c - '0');
        }
        bitNo = n;
        return true;
    }

    protected int GetTagValue(string dbName, string mechId, string tag, ref TagInfo tagInfo, int index = -1)
    {
        // タグ情報を覚えている時（毎フレームの普通の場合）は、基底名の文字列を作らない
        bool hasBit = ParseBitNo(tag, out int bitNo, out int colon);
        if (tagInfo != null)
        {
            if (tagInfo.IsDestroyed())
            {
                tagInfo = null;
            }
            else
            {
                if (hasBit)
                {
                    return (tagInfo.Value >> bitNo) & 1;
                }
                else
                {
                    return tagInfo.isFloat ? (int)(tagInfo.fValue * 1000000f) : tagInfo.Value;
                }
            }
        }
        if (hasBit)
        {
            tag = tag.Substring(0, colon);
        }
        int value = 0;
        if ((dbName == null) || (tag == ""))
        {
            return 0;
        }
        else if (int.TryParse(tag, out value))
        {
            // 数値
            return value;
        }
        else if (index >= 0)
        {
            tag += $"[{index}]";
        }
        tagInfo = GlobalScript.GetTagInfo(dbName, mechId, tag);
        if (tagInfo == null)
        {
            return 0;
        }
        else
        {
            if (hasBit)
            {
                return (tagInfo.Value >> bitNo) & 1;
            }
            else
            {
                return tagInfo.isFloat ? (int)(tagInfo.fValue * 1000000f) : tagInfo.Value;
            }
        }
    }

    /// <summary>
    /// タグの値取得
    /// </summary>
    /// <param name="tag"></param>
    /// <param name="tagInfo"></param>
    /// <returns></returns>
    protected float GetTagValueF(string tag, ref TagInfo tagInfo, int index = -1)
    {
        return GetTagValueF(unitSetting.Database, unitSetting.mechId, tag, ref tagInfo, index);
    }
    protected float GetTagValueF(string dbName, string mechId, string tag, ref TagInfo tagInfo, int index = -1)
    {
        if (tagInfo != null)
        {
            if (tagInfo.IsDestroyed())
            {
                tagInfo = null;
            }
            else
            {
                return tagInfo.isFloat ? tagInfo.fValue : tagInfo.Value;
            }
        }
        int value = 0;
        if ((dbName == null) || (tag == ""))
        {
            return 0;
        }
        else if (int.TryParse(tag, out value))
        {
            // 数値
            return value;
        }
        else if (index >= 0)
        {
            tag += $"[{index}]";
        }
        tagInfo = GlobalScript.GetTagInfo(dbName, mechId, tag);
        return tagInfo == null ? 0 : (tagInfo.isFloat ? tagInfo.fValue : tagInfo.Value);
    }

    /// <summary>
    /// タグの値セット
    /// </summary>
    /// <param name="tag"></param>
    /// <param name="tagInfo"></param>
    /// <returns></returns>
    protected void SetTagValue(string tag, ref TagInfo tagInfo, int value, int index = -1)
    {
        SetTagValue(unitSetting.Database, unitSetting.mechId, tag, ref tagInfo, value, index);
    }
    /// <summary>
    /// タグの値の 1 ビットだけ書き換える。
    /// 外部通信のシリンダは通信スレッドからも完了IOを書くため、読んでから書くまでの間に
    /// 別のスレッドが同じ値の別のビットを書くと、その書き換えが消える。CompareExchange で書く
    /// </summary>
    protected static void SetTagBit(TagInfo tagInfo, int bitNo, bool on)
    {
        while (true)
        {
            var old = tagInfo.Value;
            var value = on ? (old | (1 << bitNo)) : (old & ~(1 << bitNo));
            if (System.Threading.Interlocked.CompareExchange(ref tagInfo.Value, value, old) == old)
            {
                return;
            }
        }
    }

    protected void SetTagValue(string dbName, string mechId, string tag, ref TagInfo tagInfo, int value, int index = -1)
    {
        bool hasBit = ParseBitNo(tag, out int bitNo, out int colon);
        if (tagInfo != null)
        {
            if (hasBit)
            {
                SetTagBit(tagInfo, bitNo, value == 1);
            }
            else
            {
                tagInfo.Value = value;
            }
            return;
        }
        if (hasBit)
        {
            tag = tag.Substring(0, colon);
        }
        if (tag == "")
        {
            return;
        }
        else if (index >= 0)
        {
            tag += $"[{index}]";
        }
        tagInfo = GlobalScript.GetTagInfo(dbName, mechId, tag);
        if (tagInfo != null)
        {
            if (hasBit)
            {
                SetTagBit(tagInfo, bitNo, value == 1);
            }
            else
            {
                tagInfo.Value = value;
            }
        }
    }
}
