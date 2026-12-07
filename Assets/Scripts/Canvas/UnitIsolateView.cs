using System.Collections.Generic;
using System.Linq;
using Parameters;
using UnityEngine;

/// <summary>
/// 選んだユニットだけを表示する（ほかの機械の部品を見えなくする）。部品の付き方や動きを、ほかのユニットに隠されずに確かめるため。
/// 見えなくするのは Renderer.forceRenderingOff だけ（enabled は変えないので、干渉チェックなどの計算には影響しない）。
/// 表示するのは、ユニットの動く部分・ユニットの入れ物・ユニットの CAD の組立（土台・継手なども含む）。ワーク（段ボールなど）はそのまま
/// </summary>
public static class UnitIsolateView
{
    private static readonly List<Renderer> hidden = new();

    /// <summary>今だけ表示しているユニット（していなければ null）</summary>
    public static UnitSetting Current { get; private set; }

    /// <summary>このユニットだけ表示する（前に隠した物は戻してから）</summary>
    public static void Show(UnitSetting us)
    {
        Clear();
        if ((us == null) || (us.unitObject == null))
        {
            return;
        }
        var keep = Roots(us);
        // ユニットの動く部分（MovableObject）は読み込み時に PrefabObjects の外へ移されるので、場面全体のメッシュを見る
        // （床・UI・線（軸の表示など）は隠さない）
        var all = Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.None)
            .Where(r => (r is MeshRenderer) || (r is SkinnedMeshRenderer));
        foreach (var r in all)
        {
            if ((r == null) || r.forceRenderingOff || (r.gameObject.name == "Floor") || (r.gameObject.layer == LayerMask.NameToLayer("UI")))
            {
                continue;
            }
            var t = r.transform;
            if (keep.Exists(k => t.IsChildOf(k)))
            {
                continue;
            }
            r.forceRenderingOff = true;
            hidden.Add(r);
        }
        Current = us;
    }

    /// <summary>全部表示に戻す</summary>
    public static void Clear()
    {
        foreach (var r in hidden)
        {
            if (r != null)
            {
                r.forceRenderingOff = false;
            }
        }
        hidden.Clear();
        Current = null;
    }

    /// <summary>表示する物の一番上（ユニットの入れ物・動く部分・CAD の組立）</summary>
    private static List<Transform> Roots(UnitSetting us)
    {
        var list = new List<Transform>();
        if (us.unitObject != null)
        {
            list.Add(us.unitObject.transform);
        }
        if (us.moveObject != null)
        {
            list.Add(us.moveObject.transform);
        }
        // 子のユニット（拡張機構の動作端・親の動く部分に載っている物）
        foreach (var c in GlobalScript.unitSettings ?? new List<UnitSetting>())
        {
            if ((c == null) || (c == us) || (c.moveObject == null))
            {
                continue;
            }
            var t = c.moveObject.transform;
            if (((us.moveObject != null) && t.IsChildOf(us.moveObject.transform)) || ((us.unitObject != null) && t.IsChildOf(us.unitObject.transform)))
            {
                list.Add(t);
            }
        }
        // ユニットの CAD の組立（動く部分の 1 つ上。土台・継手・配管など、ユニットの入れ物の外に残っている部品も見せる）
        var path = us.path?.Replace('\\', '/');
        if (!string.IsNullOrEmpty(path))
        {
            var cut = path.LastIndexOf('/');
            var group = (cut > 0) ? path.Substring(0, cut) : null;
            if (group != null)
            {
                foreach (var kv in GlobalScript.designPaths)
                {
                    if ((kv.Key != null) && (kv.Value != null) && (kv.Value.Replace('\\', '/') == group))
                    {
                        list.Add(kv.Key.transform);
                        break;
                    }
                }
            }
        }
        return list.Where(t => t != null).Distinct().ToList();
    }
}
