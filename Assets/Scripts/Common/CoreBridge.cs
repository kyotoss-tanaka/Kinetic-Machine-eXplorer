using Kmx.Core.Logging;
using Kmx.Core.Math3D;
using UnityEngine;

/// <summary>
/// Core（エンジンに依らない計算）と Unity のつなぎ：型の変換と、ログの出し先
/// </summary>
public static class CoreBridge
{
    public static Vec3 ToCore(this Vector3 v) => new Vec3(v.x, v.y, v.z);
    public static Vector3 ToUnity(this Vec3 v) => new Vector3(v.x, v.y, v.z);
    public static Quat ToCore(this Quaternion q) => new Quat(q.x, q.y, q.z, q.w);
    public static Quaternion ToUnity(this Quat q) => new Quaternion(q.x, q.y, q.z, q.w);

    sealed class UnityLog : IKmxLog
    {
        public void Info(string message) => Debug.Log(message);
        public void Warn(string message) => Debug.LogWarning(message);
    }

    /// <summary>再生の始め（ビルドも）にログの出し先をつなぐ</summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Connect()
    {
        KmxLog.Sink = new UnityLog();
    }

#if UNITY_EDITOR
    /// <summary>Editor で読み込んだ時（再生していない時の道具からも Console に出す）</summary>
    [UnityEditor.InitializeOnLoadMethod]
    static void ConnectEditor()
    {
        KmxLog.Sink = new UnityLog();
    }
#endif
}
