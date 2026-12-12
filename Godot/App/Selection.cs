using System.Collections.Generic;
using System.Linq;
using Godot;
using Kmx.Eval;
using Kmx.Shared;

namespace Kmx.App
{
    /// <summary>
    /// 部品を選ぶ。KMX の写し（refine-URP）：
    /// - MainProcess.MouseDownEvent：Ctrl＋左クリックで選ぶ（Ctrl なしは選ばない）。当たった物を近い順に並べ、
    ///   今選んでいる物が中にあれば、その次の物（同じ所を続けて押すと奥の物へ）。選んでいる物をもう一度選ぶと解除。
    ///   Ctrl＋左クリックでは回転中心も、押した部品の位置（当たらなければ原点）にする
    ///   床（Floor）も当たる。床を押した時は、回転中心を床の上（y = 0）の押した所にし、Ctrl なら選択を解除する
    /// - MouseUpEvent：Ctrl＋右クリック（押して離すまで 5px 以内）で解除
    /// - CanvasMenuAssemblyScript.SetAssembly → SelectObject：色を替えるのは、押した部品を含む一番深い動作ユニット（無ければ押した部品）の下の、
    ///   描く物すべて。色は (1, 1/3, 0)・不透明
    /// 動作ユニットは、UnitInfo.json の path で引いた動作モデル（UnitModels。KMX の transform.Find(path) の写し）。
    /// </summary>
    public sealed class Selection
    {
        const float RightClickSlop = 5f;

        readonly Camera3D _camera;
        readonly KmxCamera _kmxCam;
        readonly PartPicker _picker;
        readonly PartShader _shader;
        readonly Dictionary<MeshInstance3D, int> _partIndex;
        readonly HashSet<Node3D> _units;
        readonly Node _root;

        // 部品のまま描く物の、選んだ色の材質（元の材質ごとに 1 つ）
        readonly Dictionary<Material, Material> _selectMats = new();
        readonly List<MeshInstance3D> _colored = new();
        Vector2? _rightDown;

        /// <summary>選んだ部品（KMX の GlobalScript.selectedObject）</summary>
        public MeshInstance3D Selected { get; private set; }
        /// <summary>色を替えた物（動作ユニットか、選んだ部品）</summary>
        public Node3D Colored { get; private set; }
        public int LastHits { get; private set; }
        /// <summary>最後の左クリックで押した物が床だった</summary>
        public bool LastClickedFloor { get; private set; }

        readonly Floor _floor;

        public Selection(Node root, Camera3D camera, KmxCamera kmxCam, PartPicker picker, PartShader shader,
                         Dictionary<MeshInstance3D, int> partIndex, IEnumerable<Node3D> units, Floor floor = null)
        {
            _floor = floor;
            _root = root;
            _camera = camera;
            _kmxCam = kmxCam;
            _picker = picker;
            _shader = shader;
            _partIndex = partIndex;
            _units = new HashSet<Node3D>(units);
            _kmxCam.SelectedPosition = () => Selected != null && GodotObject.IsInstanceValid(Selected) ? Selected.GlobalPosition : null;
        }

        /// <summary>受けたら true（カメラにも渡してよい物は false）</summary>
        public bool HandleInput(InputEvent e)
        {
            if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } l)
            {
                LeftDown(l.Position, l.CtrlPressed);
                return l.CtrlPressed;
            }
            if (e is InputEventMouseButton { ButtonIndex: MouseButton.Right } r)
            {
                if (r.Pressed) _rightDown = r.CtrlPressed ? r.Position : null;
                else
                {
                    var down = _rightDown;
                    _rightDown = null;
                    if (down != null && r.CtrlPressed && (r.Position - down.Value).Length() <= RightClickSlop) Select(null);
                }
            }
            return false;
        }

        /// <summary>確かめ用：その画面の位置を Ctrl＋左クリックしたのと同じ</summary>
        public void CtrlClick(Vector2 mouse) => LeftDown(mouse, true);

        /// <summary>その画面の位置で一番手前の部品</summary>
        public MeshInstance3D PickAt(Vector2 mouse)
        {
            var hits = _picker.RaycastAll(_camera.ProjectRayOrigin(mouse), _camera.ProjectRayNormal(mouse));
            return hits.Count > 0 ? hits[0].part : null;
        }

        void LeftDown(Vector2 mouse, bool ctrl)
        {
            var origin = _camera.ProjectRayOrigin(mouse);
            var dir = _camera.ProjectRayNormal(mouse).Normalized();
            var hits = _picker.RaycastAll(origin, dir);
            // 床の当たりも同じ並びに入れる（KMX は床も Physics.RaycastAll に当たる）
            if (_floor != null && _floor.Raycast(origin, dir, out float floorT))
            {
                hits.Add((_floor.Node, floorT));
                hits.Sort((a, b) => a.distance.CompareTo(b.distance));
            }
            LastHits = hits.Count;
            LastClickedFloor = false;
            var rotateCenter = Vector3.Zero;
            if (hits.Count > 0)
            {
                int cur = Selected == null ? -1 : hits.FindIndex(h => h.part == Selected);
                var clicked = cur < 0 ? hits[0].part : hits[(cur + 1) % hits.Count].part;
                if (_floor != null && clicked == _floor.Node)
                {
                    // 床なら、床の上（y = 0 の面）で押した所を回転中心に（Plane(Vector3.up, Vector3.zero).Raycast）
                    LastClickedFloor = true;
                    if (dir.Y != 0)
                    {
                        float enter = -origin.Y / dir.Y;
                        if (enter > 0) rotateCenter = origin + dir * enter;
                    }
                    // 床は KssBaseScript（ObjectDeleteScript）を持つ。OnMouseDown は何もせず、Ctrl の時は選択を解除する
                    if (ctrl) Select(null);
                }
                else
                {
                    rotateCenter = clicked.GlobalPosition;
                    if (ctrl) Select(Selected == clicked ? null : clicked);
                }
            }
            if (ctrl) _kmxCam.SetTargetPosition(rotateCenter);
        }

        public void Select(MeshInstance3D part)
        {
            ClearColor();
            Selected = part;
            if (part == null) return;
            // 押した部品を含む一番深い動作ユニット。無ければ押した部品
            Node3D target = part;
            for (Node n = part; n != null && n != _root; n = n.GetParent())
                if (n is Node3D n3 && _units.Contains(n3)) { target = n3; break; }
            Colored = target;
            foreach (var mi in CadScene.Walk(target).OfType<MeshInstance3D>()) Color(mi, true);
            _shader.Flush();
        }

        void ClearColor()
        {
            foreach (var mi in _colored)
                if (GodotObject.IsInstanceValid(mi)) Color(mi, false);
            _colored.Clear();
            Colored = null;
            _shader.Flush();
        }

        void Color(MeshInstance3D mi, bool on)
        {
            if (mi.Mesh == null) return;
            if (on) _colored.Add(mi);
            if (_partIndex.TryGetValue(mi, out int id))
            {
                // くっつけた部品：シェーダーで
                _shader.SetSelected(id, on);
                return;
            }
            // 部品のまま描く物：面ごとに選んだ色の材質に替える
            for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
                mi.SetSurfaceOverrideMaterial(s, on ? SelectMaterial(mi.Mesh.SurfaceGetMaterial(s)) : null);
        }

        Material SelectMaterial(Material source)
        {
            if (source is not BaseMaterial3D bm) return null;
            if (_selectMats.TryGetValue(source, out var m)) return m;
            var dup = (BaseMaterial3D)bm.Duplicate();
            dup.AlbedoColor = PartShader.SelectColor;
            dup.AlbedoTexture = null;
            _selectMats[source] = dup;
            return dup;
        }

        /// <summary>確かめ用：くっつけた部品を隠す・出す（シェーダーで）。部品のまま描く物はノードを隠す</summary>
        public void SetHidden(MeshInstance3D mi, bool hidden)
        {
            if (_partIndex.TryGetValue(mi, out int id)) _shader.SetHidden(id, hidden);
            else mi.Visible = !hidden;
            _shader.Flush();
        }
    }
}
