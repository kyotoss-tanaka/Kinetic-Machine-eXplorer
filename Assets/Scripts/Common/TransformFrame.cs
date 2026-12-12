using System.Collections.Generic;
using Kmx.Core.Math3D;
using Kmx.Core.Mechanisms;
using UnityEngine;

/// <summary>
/// Unity の Transform を Core の IFrame にする（2026-12-12。スライダークランク・レバー・ゼネバの計算を Core に移した時に作った）。
/// 読み書きは Transform にそのまま任せる（ローカルのオイラー角の表し方も Unity が覚えている物のまま）
/// </summary>
public sealed class TransformFrame : IFrame
{
    public readonly Transform transform;

    public TransformFrame(Transform t)
    {
        transform = t;
    }

    /// <summary>t が null なら null</summary>
    public static TransformFrame Of(Transform t) => t != null ? new TransformFrame(t) : null;

    /// <summary>新しい GameObject を作り、その Transform を返す（機構の点・計算の空間）</summary>
    public static IFrame Create(string name) => new TransformFrame(new GameObject(name).transform);

    /// <summary>IFrame の GameObject（Unity で作った物でなければ null）</summary>
    public static GameObject GameObjectOf(IFrame f) => (f as TransformFrame)?.transform.gameObject;

    public string name => transform.name;

    public Vec3 position { get => transform.position.ToCore(); set => transform.position = value.ToUnity(); }
    public Quat rotation { get => transform.rotation.ToCore(); set => transform.rotation = value.ToUnity(); }
    public Vec3 localPosition { get => transform.localPosition.ToCore(); set => transform.localPosition = value.ToUnity(); }
    public Quat localRotation { get => transform.localRotation.ToCore(); set => transform.localRotation = value.ToUnity(); }
    public Vec3 localEulerAngles { get => transform.localEulerAngles.ToCore(); set => transform.localEulerAngles = value.ToUnity(); }
    public Vec3 eulerAngles { get => transform.eulerAngles.ToCore(); set => transform.eulerAngles = value.ToUnity(); }
    public Vec3 localScale { get => transform.localScale.ToCore(); set => transform.localScale = value.ToUnity(); }

    public IFrame parent
    {
        get => Of(transform.parent);
        set => transform.parent = (value as TransformFrame)?.transform;
    }

    public IEnumerable<IFrame> children
    {
        get
        {
            foreach (Transform c in transform)
            {
                yield return new TransformFrame(c);
            }
        }
    }

    public Vec3 TransformPoint(Vec3 p) => transform.TransformPoint(p.ToUnity()).ToCore();
    public Vec3 InverseTransformPoint(Vec3 p) => transform.InverseTransformPoint(p.ToUnity()).ToCore();
    public Vec3 TransformDirection(Vec3 d) => transform.TransformDirection(d.ToUnity()).ToCore();
    public Vec3 InverseTransformDirection(Vec3 d) => transform.InverseTransformDirection(d.ToUnity()).ToCore();
    public Vec3 TransformVector(Vec3 v) => transform.TransformVector(v.ToUnity()).ToCore();
    public Vec3 InverseTransformVector(Vec3 v) => transform.InverseTransformVector(v.ToUnity()).ToCore();
}
