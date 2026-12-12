using System;

namespace Kmx.Core.Logging
{
    /// <summary>
    /// ログの出し先（エンジン側がつなぐ：Unity は Debug.Log／LogWarning、Godot は GD.Print／GD.PushWarning）
    /// </summary>
    public interface IKmxLog
    {
        void Info(string message);
        void Warn(string message);
    }

    /// <summary>
    /// Core のログの入口。Sink が無い時（試験など）は標準出力に出す
    /// </summary>
    public static class KmxLog
    {
        /// <summary>出し先。エンジン側が起動の時に入れる</summary>
        public static IKmxLog Sink { get; set; }

        public static void Info(string message)
        {
            if (Sink != null)
            {
                Sink.Info(message);
            }
            else
            {
                Console.WriteLine(message);
            }
        }

        public static void Warn(string message)
        {
            if (Sink != null)
            {
                Sink.Warn(message);
            }
            else
            {
                Console.WriteLine("[警告] " + message);
            }
        }
    }
}
