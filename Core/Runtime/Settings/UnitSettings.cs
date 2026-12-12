using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using Kmx.Core.Math3D;

namespace Kmx.Core.Settings
{
    // 2026-12-13 Unity の AppParameter（Parameters）から、機構と主軸の動かし方の設定の型を移した（Unity と Godot で同じ型を使うため）。
    // JSON の名前と中身（Datas の ActionInfo.json・ExMechInfo.json）は変えない。読むのは System.Text.Json の既定（プロパティの名前どおり）。
    // 読み込みの後に作る値（[JsonIgnore]）は、エンジンに依らない型（Vec3）か、エンジンのノードの型（TNode。Unity は GameObject）にする。
    // 2026-12-13 同期ユニット（チャック）の設定（ChuckUnitInfo.json）も移した。結ぶユニットの設定は TUnit（Unity は Parameters.UnitSetting）。

    /// <summary>主軸の動かし方の設定（ActionInfo.json の 1 ユニット）</summary>
    [Serializable]
    public class UnitActionSetting
    {
        /// <summary>
        /// 機番
        /// </summary>
        public string mechId { get; set; }
        /// <summary>
        /// ユニット名
        /// </summary>
        public string name { get; set; }
        /// <summary>
        /// 動作モード 0:直線 1:回転 2:外部(直線) 3:外部(回転)
        /// </summary>
        public int mode { get; set; }
        /// <summary>
        /// 動作軸 0:X 1:Y 2:Z
        /// </summary>
        public int axis { get; set; }
        /// <summary>
        /// 回転方向
        /// </summary>
        public int dir { get; set; }
        /// <summary>
        /// オフセット
        /// </summary>
        public int offset { get; set; }
        /// <summary>
        /// 加速度設定 0:加速度(G) 1:時間 2:角加速度(deg/s²。直動は mm/s²)
        /// </summary>
        public int acl { get; set; }
        /// <summary>
        /// 動作タグ
        /// </summary>
        public string tag { get; set; }
        /// <summary>
        /// 動作タグ倍率
        /// </summary>
        public int rate { get; set; }
        /// <summary>
        /// 通信遅れ時間
        /// </summary>
        public int delay { get; set; }
        /// <summary>
        /// サイクル時間
        /// </summary>
        public int cycle { get; set; }
        /// <summary>
        /// 拡張機構モード変更
        /// </summary>
        public bool exModeChange { get; set; }
        /// <summary>
        /// 可動範囲（機械として動ける範囲）を使うか・下限・上限（KMXTool のタイムチャートの位置と同じ単位・同じ基準。直動 mm・回転 °）
        /// </summary>
        public bool useStroke { get; set; }
        public float strokeMin { get; set; }
        public float strokeMax { get; set; }
        /// <summary>
        /// 同じ向きに回り続ける動作の周回の長さ（mm。例：フィーダーの 110+L）。0 = 回り続けない。
        /// 回り続ける時は、動作ごとにその動作の開始位置（目標 − ストローク）から動く（前の動作の終わりとは周回の長さだけ違う同じ所）
        /// </summary>
        public float loopLength { get; set; }
        /// <summary>
        /// 動作ファイル
        /// </summary>
        public bool file { get; set; }
        /// <summary>
        /// 動作設定
        /// </summary>
        public List<UnitAction> actions { get; set; } = new List<UnitAction>();

        public bool isInternal
        {
            get
            {
                return (mode == 0 || mode == 1) && !file;
            }
        }
        public bool isExternal
        {
            get
            {
                return (mode == 2 || mode == 3) && !file;
            }
        }
        public bool isActionTable
        {
            get
            {
                return file;
            }
        }
        public bool isRobo
        {
            get
            {
                return mode == 4;
            }
        }
        public bool isLinear
        {
            get
            {
                return mode == 5;
            }
        }
        public bool isPlanarMotor
        {
            get
            {
                return mode == 6;
            }
        }
        public bool isConveyer
        {
            get
            {
                return mode == 7;
            }
        }
        public bool isChangeOver
        {
            get
            {
                return mode == 8;
            }
        }
    }

    /// <summary>主軸の動作 1 つ（ActionInfo.json の actions の 1 つ）</summary>
    [Serializable]
    public class UnitAction
    {
        /// <summary>
        /// トリガタイミング
        /// </summary>
        public int trg { get; set; }
        /// <summary>
        /// 目標位置
        /// </summary>
        public float target { get; set; }
        /// <summary>
        /// オフセット
        /// </summary>
        public float offset { get; set; }
        /// <summary>
        /// 方向
        /// </summary>
        public int dir { get; set; }
        /// <summary>
        /// ストローク
        /// </summary>
        public float stroke { get; set; }
        /// <summary>
        /// 動作時間
        /// </summary>
        public float time { get; set; }
        /// <summary>
        /// 加速設定
        /// </summary>
        public float acl { get; set; }
        /// <summary>
        /// 減速設定
        /// </summary>
        public float dcl { get; set; }
        /// <summary>
        /// 開始トリガI/O
        /// </summary>
        public string start { get; set; }
        /// <summary>
        /// 完了I/O
        /// </summary>
        public string end { get; set; }
        /// <summary>
        /// 開始名
        /// </summary>
        public string startName { get; set; }
        /// <summary>
        /// 完了名
        /// </summary>
        public string endName { get; set; }
        /// <summary>
        /// 継続フラグ
        /// </summary>
        public bool isContinue { get; set; }
        /// <summary>
        /// 継続動作時の停止時間
        /// </summary>
        public float stop { get; set; }
        /// <summary>
        /// 加速曲線（0：台形＝加速度・加速時間で決める、1：MS＝変形正弦。MS は動作時間だけで決まる）
        /// </summary>
        public int curve { get; set; }
        /// <summary>
        /// 目標座標
        /// </summary>
        [JsonIgnore]
        public Vec3 targetPos { get; set; }
        /// <summary>
        /// 開始座標（目標 − ストローク）。同じ向きに回り続ける軸は、ここから動く
        /// </summary>
        [JsonIgnore]
        public Vec3 startPos { get; set; }
        /// <summary>
        /// 速度
        /// </summary>
        [JsonIgnore]
        public float velocity { get; set; }
        /// <summary>
        /// 加速時間
        /// </summary>
        [JsonIgnore]
        public float aclTime { get; set; }
        /// <summary>
        /// 減速時間
        /// </summary>
        [JsonIgnore]
        public float dclTime { get; set; }
        /// <summary>
        /// 加速度
        /// </summary>
        [JsonIgnore]
        public float aclVal { get; set; }
        /// <summary>
        /// 減速度
        /// </summary>
        [JsonIgnore]
        public float dclVal { get; set; }
        /// <summary>
        /// データ変更フラグ
        /// </summary>
        [JsonIgnore]
        public bool isChanged { get; set; }
    }

    /// <summary>
    /// 拡張機構の設定（ExMechInfo.json の 1 ユニット）。TNode＝読み込みの後に結ぶエンジンのノード（Unity は GameObject）
    /// </summary>
    [Serializable]
    public class ExMechSetting<TNode> where TNode : class
    {
        public string mechId { get; set; }
        public string name { get; set; }
        public int type { get; set; }
        public List<ExMechModel<TNode>> datas { get; set; }
        /// <summary>主軸（動作部モデル）の子モデル（回転中心指定用。旧データはnull）</summary>
        public ExMechModel<TNode> main { get; set; }
        /// <summary>
        /// 使わない（旧データ互換）。もとは揺動機構（type 4）・ピストンクランク機構（type 5）の回る軸（0＝自動、1＝X、2＝Y、3＝Z）。
        /// 2026-12-12 から回る軸は自動だけで決め、この値は読まない（読み込みで壊れないよう欄だけ残す）
        /// </summary>
        public int swingAxis { get; set; }
    }

    /// <summary>拡張機構の欄 1 つ（モデルと、その子）</summary>
    [Serializable]
    public class ExMechModel<TNode> : ExMechChildren<TNode> where TNode : class
    {
        public List<ExMechChildren<TNode>> children { get; set; } = new List<ExMechChildren<TNode>>();
    }

    /// <summary>拡張機構のモデル・子 1 つ</summary>
    [Serializable]
    public class ExMechChildren<TNode> where TNode : class
    {
        public string model { get; set; } = "";
        public string group { get; set; } = "";
        public string path { get; set; } = "";
        /// <summary>0=通常、1=回転中心（この子の原点（transform.position）が親モデルの回転中心。モデルは親に追従）、2=回転中心(位置のみ)（回る中心の位置だけ使い、親子は変えない。止まっている部品にも、ほかの欄のモデルの中の部品（その欄と一緒に動く）にも使える）</summary>
        public int type { get; set; }
        /// <summary>読み込みの後に結ぶエンジンのノード（Unity は GameObject。path で引いた物）</summary>
        [JsonIgnore]
        public TNode gameObject { get; set; }
        [JsonIgnore]
        public bool isChild { get; set; }
    }

    /// <summary>
    /// 同期ユニット（チャック）の設定（ChuckUnitInfo.json の 1 ユニット）。この軸に合わせて children のユニットが動く。
    /// TUnit＝読み込みの後に結ぶユニットの設定（Unity は Parameters.UnitSetting）
    /// </summary>
    [Serializable]
    public class ChuckUnitSetting<TUnit> where TUnit : class
    {
        /// <summary>
        /// 機番
        /// </summary>
        public string mechId { get; set; }
        /// <summary>
        /// ユニット名
        /// </summary>
        public string name { get; set; }
        /// <summary>
        /// チャックユニット名
        /// </summary>
        public List<ChuckUnit<TUnit>> children { get; set; }
    }

    /// <summary>同期ユニット（チャック）の子 1 つ。子の位置＝親の位置 × dir × rate ＋ offset</summary>
    [Serializable]
    public class ChuckUnit<TUnit> where TUnit : class
    {
        public string name { get; set; }
        public int offset { get; set; }
        public float rate { get; set; }
        public int dir { get; set; }
        /// <summary>読み込みの後に結ぶ、name のユニットの設定</summary>
        [JsonIgnore]
        public TUnit setting { get; set; }
        /// <summary>使っていない（もとの型にあった欄。読み書きしない）</summary>
        [JsonIgnore]
        public Vec3 startPos { get; set; }
    }
}
