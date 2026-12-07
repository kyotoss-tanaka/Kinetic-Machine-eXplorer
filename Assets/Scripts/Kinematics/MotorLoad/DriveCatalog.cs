using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

/// <summary>
/// CAD の購入品（品名・型式）から、モータの回転数と負荷の計算に要る値を読む。
/// - サーボモータ：定格トルク・最大トルク・ロータの慣性・定格回転数（型式ごとの表。Datas/MotorSpecs.json で足す・直す）
/// - 減速機：減速比（型式の頭の数字。シンポ VRXF/VRGF・ハーモニック HPG）
/// - プーリ：1 回転の送り＝歯数×ピッチ（ユニッタ P30-T10・P40-8YU、ミスミ GPM44GT5）
/// - ねじ：リード（THK SKR/KR・ボールねじ・ミスミの台形ねじ）
/// </summary>
public static class DriveCatalog
{
    /// <summary>部品の種類</summary>
    public enum Kind
    {
        None,
        Servo,
        Reducer,
        Pulley,
        Screw,
        /// <summary>エアシリンダ・エアチャック・ロータリアクチュエータ（モータ負荷では見ない）</summary>
        Cylinder,
    }

    /// <summary>
    /// SMC・CKD などのエア機器（シリンダ・チャック・ロータリアクチュエータ）の型式の頭。
    /// 品名にシリンダと書いていない物もあるので、型式でも見る
    /// </summary>
    private static readonly Regex CylinderCode = new(
        @"^(CD?Q2|CD?J2|CD?G1|CD?M2|CD?U[JK]?\d|CD?85|CD?96|CP96|CD?A2|CD?S1|CD?RB|CY[13]|MY1|MGP|MGJ|MGQ|MGG|MGC|MXS|MXQ|MXH|MXU|MXJ|MXP|MXW|MXY|MXZ|MSQ|MRQ|CRA1|CRQ2|MHZ|MHF|MHK|MHL|MHS|MHY|MHC|MHT|MHW|MHQ|SSD2?-|SCA2|STG-|LCR-|RRC-)",
        RegexOptions.Compiled);

    /// <summary>
    /// モータの値（単位は SI。カタログの「×10⁻⁴ kg·m²」は掛けてから入れる）
    /// </summary>
    [Serializable]
    public class MotorSpec
    {
        public string model;
        /// <summary>定格トルク [N·m]</summary>
        public float ratedTorque;
        /// <summary>最大トルク [N·m]</summary>
        public float maxTorque;
        /// <summary>ロータの慣性モーメント [kg·m²]</summary>
        public float rotorInertia;
        /// <summary>定格回転数 [r/min]</summary>
        public float ratedSpeed;
        /// <summary>最高回転数 [r/min]</summary>
        public float maxSpeed;
    }

    [Serializable]
    private class MotorSpecFile
    {
        public List<MotorSpec> motors = new();
    }

    /// <summary>
    /// 減速機の値（入力軸＝モータ軸に換算した慣性モーメント [kg·m²]。カタログの「×10⁻⁴ kg·m²」は掛けてから入れる）。
    /// 型式で始まる一番長い物を使う（例：「VRXF-35C」と入れれば VRXF-35C-S-200(HG-KR23) に当たる）。
    /// 型式の「□」は 1〜3 文字の何か（ニッセイの軸の形など）。motor があればそのモータの物を先に使う（HPG は同じ型式でもモータで慣性が違う）。
    /// 0 の値は「分からない」
    /// </summary>
    [Serializable]
    public class ReducerSpec
    {
        public string model;
        /// <summary>組み合わせるモータの型式（空ならどのモータでも）</summary>
        public string motor;
        /// <summary>減速比（0 なら型式から読む）</summary>
        public float ratio;
        public float inertia;
        /// <summary>効率（0 なら 0.9 とみなす）</summary>
        public float efficiency;
        /// <summary>最大入力回転数 [r/min]</summary>
        public float maxInputSpeed;
        /// <summary>定格出力トルク [N·m]</summary>
        public float ratedOutputTorque;
        /// <summary>瞬間最大トルク（出力軸）[N·m]</summary>
        public float maxOutputTorque;
    }

    /// <summary>
    /// 減速機の組み込みの表（直動ユニット原動計算シート Ver.1.04 の「原動パラメータ」の写し。シンポ・ハーモニック・ニッセイ × HG-KR）。
    /// 慣性はカタログの ×10⁻⁴ kg·m² のまま書き、Red で掛ける
    /// </summary>
    private static readonly List<ReducerSpec> builtInReducers = new()
    {
        // シンポ HG-KR053
        Red("VRXF-3B-K-50", "HG-KR053", 3.0f, 0.0888f, 0.75f, 5000.0f, 4.46f, 12.0f),
        Red("VRXF-5B-K-50", "HG-KR053", 5.0f, 0.0604f, 0.82f, 5000.0f, 3.69f, 9.94f),
        Red("VRXF-9B-K-50", "HG-KR053", 9.0f, 0.0497f, 0.82f, 5000.0f, 3.06f, 8.23f),
        Red("VRXF-15B-K-50", "HG-KR053", 15.0f, 0.0526f, 0.77f, 5000.0f, 5.23f, 14.1f),
        Red("VRXF-20B-K-50", "HG-KR053", 20.0f, 0.0517f, 0.77f, 5000.0f, 6.5f, 17.5f),
        Red("VRXF-25B-K-50", "HG-KR053", 25.0f, 0.0517f, 0.77f, 5000.0f, 8.15f, 21.9f),
        Red("VRXF-35B-K-50", "HG-KR053", 35.0f, 0.0512f, 0.77f, 5000.0f, 4.99f, 13.4f),
        Red("VRXF-45C-K-50", "HG-KR053", 45.0f, 0.0635f, 0.76f, 5000.0f, 12.4f, 33.3f),
        Red("VRXF-81C-K-50", "HG-KR053", 81.0f, 0.0626f, 0.76f, 5000.0f, 12.6f, 34.0f),
        // シンポ HG-KR13
        Red("VRXF-3B-K-100", "HG-KR13", 3.0f, 0.0888f, 0.86f, 5000.0f, 4.46f, 12.0f),
        Red("VRXF-5B-K-100", "HG-KR13", 5.0f, 0.0604f, 0.9f, 5000.0f, 3.69f, 9.94f),
        Red("VRXF-9B-K-100", "HG-KR13", 9.0f, 0.0497f, 0.9f, 5000.0f, 3.06f, 8.23f),
        Red("VRXF-15B-K-100", "HG-KR13", 15.0f, 0.0526f, 0.86f, 5000.0f, 5.23f, 14.1f),
        Red("VRXF-20B-K-100", "HG-KR13", 20.0f, 0.0517f, 0.86f, 5000.0f, 6.5f, 17.5f),
        Red("VRXF-25B-K-100", "HG-KR13", 25.0f, 0.0517f, 0.86f, 5000.0f, 8.15f, 21.9f),
        Red("VRXF-35C-K-100", "HG-KR13", 35.0f, 0.0853f, 0.81f, 5000.0f, 20.2f, 54.3f),
        Red("VRXF-45C-K-100", "HG-KR13", 45.0f, 0.0635f, 0.82f, 5000.0f, 12.4f, 33.3f),
        Red("VRXF-81D-K-100", "HG-KR13", 81.0f, 0.0682f, 0.77f, 5000.0f, 23.1f, 62.3f),
        // シンポ HG-KR23
        Red("VRXF-3B-K-200", "HG-KR23", 3.0f, 0.175f, 0.91f, 5000.0f, 4.46f, 12.0f),
        Red("VRXF-5B-K-200", "HG-KR23", 5.0f, 0.147f, 0.92f, 5000.0f, 3.69f, 9.94f),
        Red("VRXF-9C-K-200", "HG-KR23", 9.0f, 0.273f, 0.83f, 5000.0f, 12.6f, 34.0f),
        Red("VRXF-15C-K-200", "HG-KR23", 15.0f, 0.302f, 0.86f, 5000.0f, 21.1f, 56.7f),
        Red("VRXF-20C-K-200", "HG-KR23", 20.0f, 0.296f, 0.86f, 5000.0f, 27.4f, 73.9f),
        Red("VRXF-25C-K-200", "HG-KR23", 25.0f, 0.293f, 0.86f, 5000.0f, 34.3f, 92.4f),
        Red("VRXF-35C-K-200", "HG-KR23", 35.0f, 0.291f, 0.86f, 5000.0f, 20.2f, 54.3f),
        Red("VRXF-45D-K-200", "HG-KR23", 45.0f, 0.275f, 0.84f, 5000.0f, 36.8f, 99.1f),
        Red("VRXF-81E-K-14BM14", "HG-KR23", 81.0f, 0.35f, 0.78f, 5000.0f, 56.3f, 130.0f),
        // シンポ HG-KR43
        Red("VRXF-3B-K-400", "HG-KR43", 3.0f, 0.175f, 0.94f, 5000.0f, 4.46f, 12.0f),
        Red("VRXF-5C-K-400", "HG-KR43", 5.0f, 0.37f, 0.88f, 5000.0f, 15.0f, 40.3f),
        Red("VRXF-9C-K-400", "HG-KR43", 9.0f, 0.273f, 0.88f, 5000.0f, 12.6f, 34.0f),
        Red("VRXF-15C-K-400", "HG-KR43", 15.0f, 0.302f, 0.89f, 5000.0f, 21.1f, 56.7f),
        Red("VRXF-20C-K-400", "HG-KR43", 20.0f, 0.296f, 0.89f, 5000.0f, 27.4f, 73.9f),
        Red("VRXF-25C-K-400", "HG-KR43", 25.0f, 0.293f, 0.89f, 5000.0f, 34.3f, 92.4f),
        Red("VRXF-35D-K-400", "HG-KR43", 35.0f, 0.328f, 0.87f, 5000.0f, 48.1f, 130.0f),
        Red("VRXF-45E-K-14BM14", "HG-KR43", 45.0f, 0.36f, 0.84f, 5000.0f, 119.0f, 274.0f),
        // シンポ HG-KR73
        Red("VRXF-3C-K-750", "HG-KR73", 3.0f, 1.02f, 0.91f, 5000.0f, 8.92f, 24.0f),
        Red("VRXF-5C-K-750", "HG-KR73", 5.0f, 0.817f, 0.92f, 5000.0f, 15.0f, 40.3f),
        Red("VRXF-9D-K-750", "HG-KR73", 9.0f, 0.755f, 0.91f, 5000.0f, 23.7f, 63.7f),
        Red("VRXF-15D-K-750", "HG-KR73", 15.0f, 0.685f, 0.89f, 5000.0f, 39.5f, 106.0f),
        Red("VRXF-20D-K-750", "HG-KR73", 20.0f, 0.664f, 0.89f, 5000.0f, 52.8f, 142.0f),
        Red("VRXF-25D-K-750", "HG-KR73", 25.0f, 0.658f, 0.89f, 5000.0f, 65.9f, 177.0f),
        Red("VRXF-35E-K-19DC19", "HG-KR73", 35.0f, 0.99f, 0.85f, 5000.0f, 92.3f, 213.0f),
        Red("VRXF-45E-K-19DC19", "HG-KR73", 45.0f, 0.81f, 0.87f, 5000.0f, 119.0f, 274.0f),
        // ハーモニック HG-KR053
        Red("HPG-11B-05", "HG-KR053", 5.0f, 0.005f, 0.653f, 6000.0f, 2.5f, 7.8f),
        Red("HPG-11B-09", "HG-KR053", 9.0f, 0.003f, 0.796f, 6000.0f, 2.5f, 3.9f),
        Red("HPG-14A-11", "HG-KR053", 11.0f, 0.06f, 0.653f, 6000.0f, 7.8f, 56.0f),
        Red("HPG-14A-15", "HG-KR053", 15.0f, 0.058f, 0.778f, 6000.0f, 9.0f, 56.0f),
        Red("HPG-14A-21", "HG-KR053", 21.0f, 0.05f, 0.772f, 6000.0f, 8.8f, 56.0f),
        Red("HPG-14A-33", "HG-KR053", 33.0f, 0.044f, 0.831f, 6000.0f, 10.0f, 56.0f),
        Red("HPG-14A-45", "HG-KR053", 45.0f, 0.044f, 0.831f, 6000.0f, 10.0f, 56.0f),
        // ハーモニック HG-KR13
        Red("HPG-11B-05", "HG-KR13", 5.0f, 0.005f, 0.802f, 6000.0f, 2.5f, 7.8f),
        Red("HPG-14A-11", "HG-KR13", 11.0f, 0.06f, 0.802f, 6000.0f, 7.8f, 56.0f),
        Red("HPG-14A-15", "HG-KR13", 15.0f, 0.058f, 0.864f, 6000.0f, 9.0f, 56.0f),
        Red("HPG-14A-21", "HG-KR13", 21.0f, 0.05f, 0.864f, 6000.0f, 8.8f, 56.0f),
        Red("HPG-20A-33", "HG-KR13", 33.0f, 0.065f, 0.772f, 6000.0f, 29.0f, 217.0f),
        Red("HPG-20A-45", "HG-KR13", 45.0f, 0.063f, 0.805f, 6000.0f, 29.0f, 217.0f),
        // ハーモニック HG-KR23
        Red("HPG-14A-03", "HG-KR23", 3.0f, 0.26f, 0.638f, 6000.0f, 2.9f, 37.0f),
        Red("HPG-14A-05", "HG-KR23", 5.0f, 0.207f, 0.805f, 6000.0f, 5.9f, 56.0f),
        Red("HPG-14A-11", "HG-KR23", 11.0f, 0.193f, 0.877f, 6000.0f, 7.8f, 56.0f),
        Red("HPG-20A-15", "HG-KR23", 15.0f, 0.56f, 0.787f, 6000.0f, 24.0f, 217.0f),
        Red("HPG-20A-21", "HG-KR23", 21.0f, 0.49f, 0.819f, 6000.0f, 25.0f, 217.0f),
        Red("HPG-20A-33", "HG-KR23", 33.0f, 0.45f, 0.862f, 6000.0f, 29.0f, 217.0f),
        Red("HPG-20A-45", "HG-KR23", 45.0f, 0.45f, 0.877f, 6000.0f, 29.0f, 217.0f),
        // ハーモニック HG-KR43
        Red("HPG-14A-03", "HG-KR43", 3.0f, 0.26f, 0.797f, 6000.0f, 2.9f, 37.0f),
        Red("HPG-14A-05", "HG-KR43", 5.0f, 0.207f, 0.878f, 6000.0f, 5.9f, 56.0f),
        Red("HPG-20A-11", "HG-KR43", 11.0f, 0.57f, 0.84f, 6000.0f, 7.8f, 217.0f),
        Red("HPG-20A-15", "HG-KR43", 15.0f, 0.56f, 0.87f, 6000.0f, 24.0f, 217.0f),
        Red("HPG-20A-21", "HG-KR43", 21.0f, 0.49f, 0.886f, 6000.0f, 25.0f, 217.0f),
        Red("HPG-32A-33", "HG-KR43", 33.0f, 0.62f, 0.848f, 6000.0f, 108.0f, 650.0f),
        Red("HPG-32A-45", "HG-KR43", 45.0f, 0.61f, 0.855f, 6000.0f, 108.0f, 650.0f),
        // ハーモニック HG-KR73
        Red("HPG-20A-03", "HG-KR73", 3.0f, 1.0f, 0.752f, 6000.0f, 8.8f, 124.0f),
        Red("HPG-20A-05", "HG-KR73", 5.0f, 0.68f, 0.839f, 6000.0f, 16.0f, 217.0f),
        Red("HPG-20A-11", "HG-KR73", 11.0f, 0.6f, 0.891f, 6000.0f, 7.8f, 217.0f),
        Red("HPG-32A-15", "HG-KR73", 15.0f, 3.2f, 0.835f, 6000.0f, 92.0f, 650.0f),
        Red("HPG-32A-21", "HG-KR73", 21.0f, 3.0f, 0.855f, 6000.0f, 98.0f, 650.0f),
        Red("HPG-32A-33", "HG-KR73", 33.0f, 2.7f, 0.895f, 6000.0f, 108.0f, 650.0f),
        Red("HPG-32A-45", "HG-KR73", 45.0f, 2.7f, 0.899f, 6000.0f, 108.0f, 650.0f),
        // ニッセイ HG-KR13
        Red("AFCZ12S-7.5□100S1", "HG-KR13", 7.5f, 1.5f, 0.708333f, 5000.0f, 1.7f, 6.3f),
        Red("AFCZ12S-10□100S1", "HG-KR13", 10.0f, 1.47727f, 0.6875f, 5000.0f, 2.2f, 6.7f),
        Red("AFCZ15S-10□100S1", "HG-KR13", 10.0f, 1.54545f, 0.6875f, 5000.0f, 2.2f, 10.0f),
        Red("AFCZ15S-12□100S1", "HG-KR13", 12.5f, 1.51136f, 0.677083f, 5000.0f, 2.6f, 11.6f),
        Red("AFCZ15S-15□100S1", "HG-KR13", 15.0f, 1.5f, 0.645833f, 5000.0f, 3.1f, 14.0f),
        Red("AFCZ15S-20□100S1", "HG-KR13", 20.0f, 1.47727f, 0.640625f, 5000.0f, 4.1f, 18.6f),
        Red("AFCZ15S-25□100S1", "HG-KR13", 25.0f, 1.46591f, 0.65f, 5000.0f, 5.2f, 23.3f),
        Red("AFCZ15S-30□100S1", "HG-KR13", 30.0f, 1.45455f, 0.645833f, 5000.0f, 6.2f, 23.3f),
        Red("AFCZ18S-40□100S1", "HG-KR13", 40.0f, 1.45455f, 0.695312f, 5000.0f, 8.9f, 26.7f),
        Red("AFCZ18S-50□100S1", "HG-KR13", 50.0f, 1.45455f, 0.69375f, 5000.0f, 11.1f, 33.4f),
        Red("AFCZ18S-60□100S1", "HG-KR13", 60.0f, 1.44318f, 0.697917f, 5000.0f, 13.4f, 40.1f),
        // ニッセイ HG-KR23
        Red("AFCZ12S-3□200S2", "HG-KR23", 3.0f, 0.288f, 0.729167f, 5000.0f, 1.4f, 6.4f),
        Red("AFCZ12S-5□200S2", "HG-KR23", 5.0f, 0.263f, 0.75f, 5000.0f, 2.4f, 10.7f),
        Red("AFCZ15S-7.5□200S2", "HG-KR23", 7.5f, 0.29f, 0.75f, 5000.0f, 3.6f, 13.4f),
        Red("AFCZ15S-10□200S2", "HG-KR23", 10.0f, 0.281f, 0.75f, 5000.0f, 4.8f, 14.3f),
        Red("AFCZ18S-10□200S2", "HG-KR23", 10.0f, 0.274f, 0.75f, 5000.0f, 4.8f, 21.5f),
        Red("AFCZ18S-12□200S2", "HG-KR23", 12.5f, 0.269f, 0.729167f, 5000.0f, 5.6f, 25.1f),
        Red("AFCZ18S-15□200S2", "HG-KR23", 15.0f, 0.266f, 0.697917f, 5000.0f, 6.7f, 30.1f),
        Red("AFCZ18S-20□200S2", "HG-KR23", 20.0f, 0.263f, 0.695312f, 5000.0f, 8.9f, 40.1f),
        Red("AFCZ18S-25□200S2", "HG-KR23", 25.0f, 0.26f, 0.69375f, 5000.0f, 11.1f, 50.1f),
        Red("AFCZ18S-30□200S2", "HG-KR23", 30.0f, 0.259f, 0.697917f, 5000.0f, 13.4f, 50.1f),
        Red("AFCZ22S-40□200S2", "HG-KR23", 40.0f, 0.277f, 0.746094f, 5000.0f, 19.1f, 57.3f),
        Red("AFCZ22S-50□200S2", "HG-KR23", 50.0f, 0.275f, 0.746875f, 5000.0f, 23.9f, 71.6f),
        Red("AFCZ22S-60□200S2", "HG-KR23", 60.0f, 0.274f, 0.747396f, 5000.0f, 28.7f, 86.0f),
        // ニッセイ HG-KR43
        Red("AFCZ15S-3□400S1", "HG-KR43", 3.0f, 0.9f, 0.794872f, 5000.0f, 3.1f, 13.7f),
        Red("AFCZ15S-5□400S1", "HG-KR43", 5.0f, 0.792857f, 0.784615f, 5000.0f, 5.1f, 22.9f),
        Red("AFCZ18S-7.5□400S1", "HG-KR43", 7.5f, 0.930952f, 0.779487f, 5000.0f, 7.6f, 28.7f),
        Red("AFCZ18S-10□400S1", "HG-KR43", 10.0f, 0.902381f, 0.784615f, 5000.0f, 10.2f, 30.6f),
        Red("AFCZ22S-10□400S1", "HG-KR43", 10.0f, 0.854762f, 0.784615f, 5000.0f, 10.2f, 45.8f),
        Red("AFCZ22S-12□400S1", "HG-KR43", 12.3684f, 0.82619f, 0.762821f, 5000.0f, 11.9f, 53.7f),
        Red("AFCZ22S-15□400S1", "HG-KR43", 15.0f, 0.807143f, 0.733333f, 5000.0f, 14.3f, 64.5f),
        Red("AFCZ22S-20□400S1", "HG-KR43", 20.0f, 0.785714f, 0.734615f, 5000.0f, 19.1f, 86.0f),
        Red("AFCZ22S-25□400S1", "HG-KR43", 25.0f, 0.769048f, 0.735385f, 5000.0f, 23.9f, 107.4f),
        Red("AFCZ22S-30□400S1", "HG-KR43", 30.0f, 0.759524f, 0.733333f, 5000.0f, 28.6f, 107.4f),
        Red("AFCZ28S-40□400S1", "HG-KR43", 40.0f, 0.878571f, 0.784615f, 5000.0f, 40.8f, 122.3f),
        Red("AFCZ28S-50□400S1", "HG-KR43", 50.0f, 0.871429f, 0.783077f, 5000.0f, 50.9f, 152.8f),
        Red("AFCZ28S-60□400S1", "HG-KR43", 60.0f, 0.866667f, 0.783333f, 5000.0f, 61.1f, 183.4f),
        // ニッセイ HG-KR73
        Red("AFCZ18S-3□750S2", "HG-KR73", 3.0f, 1.236f, 0.819444f, 5000.0f, 5.9f, 26.7f),
        Red("AFCZ18S-5□750S2", "HG-KR73", 5.0f, 1.101f, 0.825f, 5000.0f, 9.9f, 37.1f),
        Red("AFCZ22S-7.5□750S2", "HG-KR73", 7.5f, 1.311f, 0.827778f, 5000.0f, 14.9f, 55.7f),
        Red("AFCZ22S-10□750S2", "HG-KR73", 10.0f, 1.229f, 0.825f, 5000.0f, 19.8f, 59.5f),
        Red("AFCZ28S-10□750S2", "HG-KR73", 10.0f, 1.091f, 0.825f, 5000.0f, 19.8f, 74.3f),
        Red("AFCZ28S-12□750S2", "HG-KR73", 12.3684f, 1.062f, 0.829861f, 5000.0f, 23.9f, 89.5f),
        Red("AFCZ28S-15□750S2", "HG-KR73", 15.0f, 1.042f, 0.797222f, 5000.0f, 28.7f, 107.4f),
        Red("AFCZ28S-20□750S2", "HG-KR73", 20.0f, 1.021f, 0.795833f, 5000.0f, 38.2f, 143.3f),
        Red("AFCZ28S-25□750S2", "HG-KR73", 25.0f, 1.008f, 0.796667f, 5000.0f, 47.8f, 179.1f),
        Red("AFCZ28S-30□750S2", "HG-KR73", 30.0f, 0.999f, 0.795833f, 5000.0f, 57.3f, 214.9f),
        Red("AFCZ32S-40□750S2", "HG-KR73", 40.0f, 1.22f, 0.826042f, 5000.0f, 79.3f, 237.8f),
        Red("AFCZ32S-50□750S2", "HG-KR73", 50.0f, 1.209f, 0.825833f, 5000.0f, 99.1f, 297.3f),
        Red("AFCZ32S-60□750S2", "HG-KR73", 60.0f, 1.204f, 0.825694f, 5000.0f, 118.9f, 356.7f),
    };

    private static ReducerSpec Red(string model, string motor, float ratio, float inertiaE4, float efficiency, float maxInputSpeed, float ratedOut, float maxOut)
    {
        return new ReducerSpec
        {
            model = model,
            motor = motor,
            ratio = ratio,
            inertia = inertiaE4 * 1e-4f,
            efficiency = efficiency,
            maxInputSpeed = maxInputSpeed,
            ratedOutputTorque = ratedOut,
            maxOutputTorque = maxOut,
        };
    }

    [Serializable]
    private class ReducerSpecFile
    {
        public List<ReducerSpec> reducers = new();
    }

    private static List<ReducerSpec> reducerSpecs = new();

    /// <summary>
    /// 減速機の値を探す（Datas/ReducerSpecs.json を先に、次に組み込みの表。同じならモータの合う物、型式の長い物）。無ければ null
    /// </summary>
    public static ReducerSpec FindReducer(string code, string motorCode)
    {
        if (motors == null)
        {
            Reload();
        }
        var c = Normalize(code);
        var m = Normalize(motorCode);
        ReducerSpec Pick(List<ReducerSpec> list) => list
            .Where(d => !string.IsNullOrEmpty(d?.model) && ModelMatches(c, d.model))
            .Where(d => string.IsNullOrEmpty(d.motor) || string.IsNullOrEmpty(m) || m.StartsWith(Normalize(d.motor)))
            .OrderByDescending(d => !string.IsNullOrEmpty(d.motor) && !string.IsNullOrEmpty(m))
            .ThenByDescending(d => d.model.Length)
            .FirstOrDefault();
        return Pick(reducerSpecs) ?? Pick(builtInReducers);
    }

    /// <summary>
    /// 型式 code が表の型式 model で始まるか（model の「□」は 1〜3 文字の何か）。
    /// シンポの VR 系は 3 つ目の文字（軸の形 K・S など。慣性・効率は変わらない）を問わない（VRXF-15D-K-750 は VRXF-15D-S-750 にも当たる）
    /// </summary>
    private static bool ModelMatches(string code, string model)
    {
        var n = Normalize(model);
        var vr = Regex.Match(n, @"^(VR[A-Z]+-\d+[A-Z]*-)[A-Z]+(-.+)$");
        if (vr.Success)
        {
            n = vr.Groups[1].Value + "□" + vr.Groups[2].Value;
        }
        if (!n.Contains('□'))
        {
            return code.StartsWith(n);
        }
        var pattern = "^" + string.Join(".{1,3}", n.Split('□').Select(Regex.Escape));
        return Regex.IsMatch(code, pattern);
    }

    /// <summary>
    /// 三菱電機 HG-KR（低慣性・小容量）と HG-SR（中慣性・中容量）。末尾 B はブレーキ付き（慣性が少し大きい）。
    /// 値はカタログからの写しなので、使う前にカタログで確かめる（違えば Datas/MotorSpecs.json で直す）。
    /// HG-KR は原動計算シートと同じ値（定格トルク＝容量÷定格の角速度、最大＝その 3.5 倍）
    /// </summary>
    private static readonly List<MotorSpec> builtIn = new()
    {
        Spec("HG-KR053", 0.159155f, 0.557042f, 0.0450e-4f, 3000, 6000),
        Spec("HG-KR053B", 0.159155f, 0.557042f, 0.0472e-4f, 3000, 6000),
        Spec("HG-KR13", 0.31831f, 1.11408f, 0.0777e-4f, 3000, 6000),
        Spec("HG-KR13B", 0.31831f, 1.11408f, 0.0837e-4f, 3000, 6000),
        Spec("HG-KR23", 0.63662f, 2.22817f, 0.221e-4f, 3000, 6000),
        Spec("HG-KR23B", 0.63662f, 2.22817f, 0.243e-4f, 3000, 6000),
        Spec("HG-KR43", 1.27324f, 4.45634f, 0.371e-4f, 3000, 6000),
        Spec("HG-KR43B", 1.27324f, 4.45634f, 0.393e-4f, 3000, 6000),
        Spec("HG-KR73", 2.38732f, 8.35563f, 1.26e-4f, 3000, 6000),
        Spec("HG-KR73B", 2.38732f, 8.35563f, 1.37e-4f, 3000, 6000),
        Spec("HG-SR152", 7.16f, 21.5f, 20.0e-4f, 2000, 3000),
        Spec("HG-SR152B", 7.16f, 21.5f, 22.0e-4f, 2000, 3000),
    };

    private static MotorSpec Spec(string model, float rated, float max, float j, float ratedSpeed, float maxSpeed)
    {
        return new MotorSpec { model = model, ratedTorque = rated, maxTorque = max, rotorInertia = j, ratedSpeed = ratedSpeed, maxSpeed = maxSpeed };
    }

    private static List<MotorSpec> motors;

    /// <summary>
    /// モータの表を読み直す（組み込みの表に Datas/MotorSpecs.json の分を足す。同じ型式はファイルの方を使う）
    /// </summary>
    public static void Reload()
    {
        motors = new List<MotorSpec>(builtIn);
        var path = Path.Combine(Application.streamingAssetsPath, "Datas", "MotorSpecs.json");
        try
        {
            if (File.Exists(path))
            {
                var file = JsonUtility.FromJson<MotorSpecFile>(File.ReadAllText(path));
                foreach (var m in file?.motors ?? new List<MotorSpec>())
                {
                    if (string.IsNullOrEmpty(m?.model))
                    {
                        continue;
                    }
                    motors.RemoveAll(d => Normalize(d.model) == Normalize(m.model));
                    motors.Add(m);
                }
                Debug.Log($"[MotorLoad] モータの表に {path} の {file?.motors?.Count ?? 0} 件を足しました");
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[MotorLoad] {path} を読めませんでした：{ex.Message}");
        }
        reducerSpecs = new List<ReducerSpec>();
        var reducerPath = Path.Combine(Application.streamingAssetsPath, "Datas", "ReducerSpecs.json");
        try
        {
            if (File.Exists(reducerPath))
            {
                var file = JsonUtility.FromJson<ReducerSpecFile>(File.ReadAllText(reducerPath));
                reducerSpecs = file?.reducers ?? new List<ReducerSpec>();
                Debug.Log($"[MotorLoad] 減速機の値を {reducerPath} から {reducerSpecs.Count} 件読みました（組み込みの表より先に使う）");
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[MotorLoad] {reducerPath} を読めませんでした：{ex.Message}");
        }
    }

    /// <summary>
    /// 型式からモータの値を探す（表の型式で始まる一番長いもの。HG-KR13BJ なら HG-KR13B）
    /// </summary>
    public static MotorSpec FindMotor(string code)
    {
        if (motors == null)
        {
            Reload();
        }
        var c = Normalize(code);
        return motors.Where(d => c.StartsWith(Normalize(d.model))).OrderByDescending(d => d.model.Length).FirstOrDefault();
    }

    /// <summary>
    /// 品名と型式から部品の種類を決める（品名は半角カナを全角に直して見る）
    /// </summary>
    public static Kind Classify(string name, string code)
    {
        var n = (name ?? "").Normalize(NormalizationForm.FormKC);
        // 長音の書き方（ー・-）が揃っていないので、長音を抜いた形でも見る（サ-ボモ-タ）
        var flat = Regex.Replace(n, "[ー\\-‐－]", "");
        var c = Normalize(code);
        if (flat.Contains("サボモタ") || c.StartsWith("HG-"))
        {
            return Kind.Servo;
        }
        if (flat.Contains("ゲンソクキ") || n.Contains("減速機"))
        {
            return Kind.Reducer;
        }
        // エア機器（品名か型式で）。継手・センサ・パッドなどの付属品は型式の頭が違うので入らない
        if (flat.Contains("シリンダ") || flat.Contains("エアチャック") || flat.Contains("エアハンド")
            || flat.Contains("ロタリアクチュエタ") || flat.Contains("ロタリテブル") || CylinderCode.IsMatch(c))
        {
            return Kind.Cylinder;
        }
        if (flat.Contains("ナット"))
        {
            return Kind.None;
        }
        // 「カップリング」「スプリング」も長音を抜くと「プリ」を含むので、長音つきで見る
        if (Regex.IsMatch(n, "プ[ー\\-‐－]リ") && !n.Contains("ベルト"))
        {
            return Kind.Pulley;
        }
        // 送りのねじだけ（ボールねじ・台形ねじ・すべりねじ・リードねじ、または型式でリードが読める物）。
        // レベル調整ねじ・止めねじ・ボルトなどは送りではないので入れない
        if ((flat.Contains("ネジ") || n.Contains("ねじ"))
            && (flat.Contains("ボルネジ") || n.Contains("ボールねじ") || flat.Contains("台形") || flat.Contains("スベリネジ") || flat.Contains("リドネジ")
                || flat.Contains("リドスクリュ") || flat.Contains("オクリネジ") || n.Contains("送りねじ") || (ScrewLead(c) > 0)))
        {
            return Kind.Screw;
        }
        // THK LM ガイドアクチュエータ（KR・SKR、TH20 などの TH 系。TH 系はリードを型式から読まないので DriveOverrides.json の leadMm で入れる）
        if (flat.Contains("アクチュエタ") && (c.StartsWith("SKR") || c.StartsWith("KR") || Regex.IsMatch(c, @"^TH\d")))
        {
            return Kind.Screw;
        }
        return Kind.None;
    }

    /// <summary>
    /// 減速機の減速比（読めなければ 0）
    /// </summary>
    public static float ReducerRatio(string code)
    {
        var c = Normalize(code);
        // シンポ VRXF-15C-S-400・VRGF-5D120-… は頭の数字（VRL-070C-10 のように末尾が減速比の型は読まない）
        var m = Regex.Match(c, @"^VR(?:XF|GF|SF|AF)-(\d+)[A-Z]");
        if (m.Success)
        {
            return float.Parse(m.Groups[1].Value);
        }
        // ハーモニック HPG-14A-11
        m = Regex.Match(c, @"^HPG-\d+[A-Z]-(\d+)");
        if (m.Success)
        {
            return float.Parse(m.Groups[1].Value);
        }
        // ニッセイ AFCZ18H-20M200S2・AFCZ15S-12□100S1（ハイフンの後が減速比。12 は 12.5）
        m = Regex.Match(c, @"^AFC[A-Z]*\d+[A-Z]-(\d+(?:\.\d+)?)");
        if (m.Success)
        {
            var r = float.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            return Mathf.Approximately(r, 12f) ? 12.5f : r;
        }
        return 0;
    }

    /// <summary>
    /// プーリ 1 回転の送り [mm]（歯数×ピッチ。読めなければ 0）
    /// </summary>
    public static float PulleyLead(string code, out int teeth)
    {
        teeth = 0;
        var c = Normalize(code);
        // ユニッタ・ニッタ：P30-T10-…（T10＝10mm）、P40-8YU-…（8YU＝8mm）、P30-S5M-…（5mm）
        var m = Regex.Match(c, @"^P(\d+)-(?:T(\d+(?:\.\d+)?)|(\d+(?:\.\d+)?)YU|S(\d+(?:\.\d+)?)M|(\d+(?:\.\d+)?)M)");
        if (m.Success)
        {
            teeth = int.Parse(m.Groups[1].Value);
            var pitch = Enumerable.Range(2, 4).Select(i => m.Groups[i]).First(g => g.Success).Value;
            return teeth * float.Parse(pitch, System.Globalization.CultureInfo.InvariantCulture);
        }
        // ミスミ：GPM44GT5090-…（44 歯・GT5＝5mm）
        m = Regex.Match(c, @"^GP[A-Z]*?(\d+)GT(\d)");
        if (m.Success)
        {
            teeth = int.Parse(m.Groups[1].Value);
            return teeth * float.Parse(m.Groups[2].Value);
        }
        // ユニッタ：P48-5GT-…（48 歯・5GT＝5mm）
        m = Regex.Match(c, @"^P(\d+)-(\d+(?:\.\d+)?)GT");
        if (m.Success)
        {
            teeth = int.Parse(m.Groups[1].Value);
            return teeth * float.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        }
        // アイアンラバー：30-MA8-…（30 歯・MA8＝8mm）
        m = Regex.Match(c, @"^(\d+)-MA(\d+(?:\.\d+)?)-");
        if (m.Success)
        {
            teeth = int.Parse(m.Groups[1].Value);
            return teeth * float.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        }
        return 0;
    }

    /// <summary>
    /// ミスミの 30° 台形ねじ（MTSTR など）の、径ごとのピッチ（1 条ねじ＝リード）[mm]。
    /// JIS（ISO）の並目 Tr10×2〜Tr32×6 に合わせた。カタログで確かめる。表に無い径は分からない
    /// </summary>
    private static readonly Dictionary<int, float> trapezoidPitch = new()
    {
        { 10, 2 },
        { 12, 3 },
        { 14, 3 },
        { 16, 4 },
        { 18, 4 },
        { 20, 4 },
        { 22, 5 },
        { 25, 5 },
        { 28, 5 },
        { 32, 6 },
    };

    /// <summary>
    /// ねじのリード [mm]（読めなければ 0）
    /// </summary>
    public static float ScrewLead(string code)
    {
        var c = Normalize(code);
        // THK LM ガイドアクチュエータ SKR4610B・KR3310（後ろ 2 桁がリード）
        var m = Regex.Match(c, @"^S?KR(\d{2})(\d{2})");
        if (m.Success)
        {
            return float.Parse(m.Groups[2].Value);
        }
        // ボールねじ BNK1510・BLK1510・SBN1605 など（軸径 2〜3 桁＋リード 2 桁）
        // ミスミ BSST1004-459（軸径 10・リード 4）
        m = Regex.Match(c, @"^(?:BNK|BLK|BIF|BNF|BTK|DIK|SBN|SBK|SDA|WGF|MDK|BSS[A-Z]*)(\d{2,3})(\d{2})");
        if (m.Success)
        {
            return float.Parse(m.Groups[2].Value);
        }
        // ミスミ 30° 台形ねじ MTSTR25-624（径 25）
        m = Regex.Match(c, @"^MTS[A-Z]*?(\d+)-");
        if (m.Success && trapezoidPitch.TryGetValue(int.Parse(m.Groups[1].Value), out var p))
        {
            return p;
        }
        return 0;
    }

    /// <summary>
    /// SMC のシリンダ・スライドテーブル（型式の「-」の後がストローク mm）。
    /// CDQ2B12-20DM・CDJ2B16-50・CDG1BN20-75Z・CDUJB20-5D・MGPL12-50Z・MXS8L-50・MXQ12B-30Z・CY3B25-300 など
    /// </summary>
    private static readonly Regex LinearStrokeCode = new(
        @"^(?:CD?Q2|CD?J2|CD?G1|CD?M2|CD?U[JK]?|CD?85|CD?A2|CD?S1|CY[13]|MY1|MGP|MGJ|MGQ|MGG|MGC|MX[SQHUJPWYZ])[A-Z]*\d+[A-Z]*-(\d+(?:\.\d+)?)",
        RegexOptions.Compiled);

    /// <summary>
    /// SMC のロータリアクチュエータ（型式の「-」の後が回転角 °）。CDRBT40-90・CDRB1BW50-180S・CDRQ2BS20-90・CDRA1BS50-90 など
    /// </summary>
    private static readonly Regex RotaryAngleCode = new(
        @"^(?:CD?RB[A-Z0-9]*?|CD?RQ2|CD?RA1)[A-Z]*\d+[A-Z]*-(\d+)",
        RegexOptions.Compiled);

    /// <summary>
    /// エア機器の型式から、動ける長さ（直動のストローク mm）か回転角（°）を読む。読めなければ false
    /// （エアチャックなど、型式に動ける長さの無い物も false）
    /// </summary>
    public static bool CylinderStroke(string code, out float value, out bool rotary)
    {
        value = 0f;
        var c = Normalize(code);
        var m = RotaryAngleCode.Match(c);
        rotary = m.Success;
        if (!m.Success)
        {
            m = LinearStrokeCode.Match(c);
        }
        if (!m.Success)
        {
            return false;
        }
        value = float.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        return value > 0f;
    }

    /// <summary>
    /// 型式を比べやすい形に（全角を半角に・大文字・空白なし）
    /// </summary>
    public static string Normalize(string code)
    {
        return Regex.Replace((code ?? "").Normalize(NormalizationForm.FormKC).ToUpperInvariant(), @"\s+", "");
    }
}
