using System;
using Godot;
using Kmx.CoreTests.Frames;

namespace Kmx.Bridge
{
    /// <summary>
    /// NodeFrame（Node3D の IFrame）に、CoreTests の FrameSpec（Unity の Transform の決まり）を掛ける。CoreTests の TestFrame と同じ試験。
    /// 起動：Godot --headless --path Godot res://Bridge/FrameSpecRun.tscn
    /// 結果は標準出力に 1 試験 1 行。終わりのコードは合わなかった数（0 なら全部合う）
    /// </summary>
    public partial class FrameSpecRun : Node3D
    {
        public override void _Ready()
        {
            var world = new Node3D { Name = "World" };
            AddChild(world);
            NodeFrame.World = world;
            int bad = 0;
            foreach (var (name, spec) in FrameSpec.All)
            {
                // 試験ごとに場面を空にする
                foreach (var c in world.GetChildren()) { world.RemoveChild(c); c.QueueFree(); }
                try
                {
                    spec((n, parent) =>
                    {
                        var node = new Node3D { Name = n };
                        ((parent as NodeFrame)?.Node ?? world).AddChild(node);
                        return NodeFrame.Of(node);
                    });
                    GD.Print($"[FrameSpec] OK {name}");
                }
                catch (Exception ex)
                {
                    bad++;
                    GD.Print($"[FrameSpec] NG {name}：{ex.Message}");
                }
            }
            GD.Print($"[FrameSpec] {FrameSpec.All.Count} のうち合わない {bad}");
            GetTree().Quit(bad);
        }
    }
}
