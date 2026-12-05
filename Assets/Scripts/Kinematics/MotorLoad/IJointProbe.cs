using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// モータの負荷の計算（MotorLoadMonitor）のために、ロボットなど関節がいくつもある機構が出す口。
/// 関節の値を仮に変えて部品を動かし、各部品がどれだけ動くか（ヤコビアン）を数値で測るのに使う。
/// 関節の値は減速機の出力側（回転は度・直動は mm）
/// </summary>
public interface IJointProbe
{
    /// <summary>関節の数（組み立てられていない時は 0）</summary>
    int JointCount { get; }

    /// <summary>関節の名前（表に出す）</summary>
    string JointName(int j);

    /// <summary>回転の関節か（false＝直動）</summary>
    bool IsRotary(int j);

    /// <summary>関節の今の値（回転は度・直動は mm）</summary>
    float GetJoint(int j);

    /// <summary>
    /// 関節の値を仮に当てて部品を動かす（今の値を変えない。戻す時は今の値で呼ぶ）
    /// </summary>
    void PoseJoints(float[] q);

    /// <summary>
    /// 関節を回す部品（モータ・減速機を探す手がかり。減速機の回転部そのものならその減速機を当てる。無ければ null）
    /// </summary>
    Transform JointPart(int j);

    /// <summary>
    /// 関節で動く部品（この下の質量は、部品ごとに分けて数える。組立の質量で 1 つにまとめない）
    /// </summary>
    IEnumerable<Transform> MovingParts { get; }
}
