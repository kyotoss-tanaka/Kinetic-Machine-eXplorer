using Godot;

namespace Kmx.Eval
{
    /// <summary>
    /// 触って確かめる形（--explore）の、手でカメラを動かす操作。KMX のコードを写した物（近い物で代えない）：
    ///   refine-URP Assets/Scripts/Camera/CameraController.cs（MouseMoveEvent・MouseWheelEvent・MousePanEvent・Pan・CameraRotate・
    ///   SetInitPosition・InitCameraPosition・FocusTo）と Assets/Scripts/Common/InputManager.cs（MouseUpdate・IsTouchpadScroll）。
    /// 値は Assets/Scenes/Simuration.unity の Main Camera の物（スクリプトの既定値ではなく、シーンで上書きした値）：
    ///   wheelSpeed 0.5・moveSpeed 0.3・rotateSpeed 0.1、位置 (-3.18, 4.55, -5.27)・回転 (0.26158464, 0.14786173, -0.04058945, 0.95292336)、
    ///   縦の画角 26.991467°・近い面 0.1・遠い面 1000。
    /// 計算は Unity の座標（左手系）の数のまま行い、Godot のカメラに置く時だけ Z を反転する（GLB は Unity の場面を Z で反転した物なので、
    /// カメラも同じに反転すれば、映る絵は KMX と同じになる）。
    /// KMX の入力は Unity の画面の座標（Y が上）なので、Godot のマウスの動き（Y が下）は Y の符号を変えて渡す。
    /// </summary>
    public sealed class KmxCamera
    {
        public const float WheelSpeed = 0.5f, MoveSpeed = 0.3f, RotateSpeed = 0.1f;
        public const float Fov = 26.991467f, Near = 0.1f, Far = 1000f;
        static readonly Vector3 InitPosition = new(-3.18f, 4.55f, -5.27f);
        static readonly Quaternion InitRotation = new(0.26158464f, 0.14786173f, -0.04058945f, 0.95292336f);

        // InputManager：タッチパッドの 2 本指のスクロール 1.0 を何ピクセルのドラッグとみなすか・続けてタッチパッドとみなす時間
        const float TouchpadPanPixels = 100f;
        const float TouchpadHoldTime = 0.3f;

        readonly Camera3D _cam;
        Vector3 _pos;          // Unity の座標
        Quaternion _rot;       // Unity の座標
        Vector3 _target;       // 回転中心（Unity の座標）
        float _focusDistance = 0.5f;
        bool _right, _middle;
        double _lastTouchpadScrollTime = -10;

        public KmxCamera(Camera3D cam)
        {
            _cam = cam;
            _cam.Fov = Fov;
            _cam.Near = Near;
            _cam.Far = Far;
            SetInitPosition();
        }

        Vector3 Forward => _rot * new Vector3(0, 0, 1);
        Vector3 Right => _rot * new Vector3(1, 0, 0);
        Vector3 Up => _rot * new Vector3(0, 1, 0);

        // 座標の変換は Kmx.Bridge（1 か所）を通す
        static Vector3 ToGodot(Vector3 unity) => Kmx.Bridge.GodotCoords.UnityToGodot(unity);
        static Vector3 ToUnity(Vector3 godot) => Kmx.Bridge.GodotCoords.GodotToUnity(godot);

        void Apply()
        {
            _cam.GlobalTransform = new Transform3D(Basis.LookingAt(ToGodot(Forward), ToGodot(Up)), ToGodot(_pos));
        }

        // ── CameraController の写し ──

        /// <summary>R：初期位置（位置・向きを最初に戻し、回転中心を原点に）</summary>
        public void SetInitPosition()
        {
            _pos = InitPosition;
            _rot = InitRotation;
            _target = Vector3.Zero;
            Apply();
        }

        /// <summary>O：視点の初期化（回転中心を、カメラの最初の位置にする。KMX のまま）</summary>
        public void InitCameraPosition() => _target = InitPosition;

        /// <summary>選んだ部品の位置（Godot の世界の座標）。選んでいなければ null。KMX の GlobalScript.selectedObject.transform.position</summary>
        public System.Func<Vector3?> SelectedPosition;

        /// <summary>回転中心を置く（Godot の世界の座標で渡す）。KMX の SetTargetPosition</summary>
        public void SetTargetPosition(Vector3 godotWorld) => _target = ToUnity(godotWorld);

        /// <summary>F：フォーカス。選んだ部品があればそこへ、無ければ今の回転中心へ（距離は 3 と 1 を交互に）</summary>
        public void FocusTo()
        {
            var position = _target;
            if (SelectedPosition?.Invoke() is Vector3 sel) position = ToUnity(sel);
            _focusDistance = _focusDistance <= 1f ? 3f : 1f;
            _pos = position - Forward * _focusDistance;
            _target = position;
            Apply();
        }

        public void CameraRotate(Vector2 angle)
        {
            RotateAround(_target, Right, angle.X);
            RotateAround(_target, Vector3.Up, angle.Y);
            Apply();
        }

        // Unity の Transform.RotateAround と同じ
        void RotateAround(Vector3 point, Vector3 axis, float angleDeg)
        {
            var q = new Quaternion(axis.Normalized(), Mathf.DegToRad(angleDeg));
            _pos = point + q * (_pos - point);
            _rot = (q * _rot).Normalized();
        }

        // Unity の Transform.Translate（自分の向きで）と同じ
        void Translate(Vector3 v) => _pos += _rot * v;

        void MouseWheel(float delta)
        {
            float dist = _pos.DistanceTo(_target);
            float speedFactor = Mathf.Clamp(dist / 10f, 0f, 1f);   // 距離 10 以上なら最大速、近いときは遅く
            float moveSpeed = WheelSpeed * speedFactor;
            _pos += Forward * delta * moveSpeed;
            Apply();
        }

        void MouseMove(Vector2 moveDelta)
        {
            if (moveDelta.Length() < 1e-5f) return;
            if (_middle) Pan(moveDelta);
            else if (_right) CameraRotate(new Vector2(-moveDelta.Y, moveDelta.X) * RotateSpeed);
        }

        void Pan(Vector2 moveDelta)
        {
            if (moveDelta.Length() < 1e-5f) return;
            float depth = (_target - _pos).Dot(Forward);   // WorldToScreenPoint(targetPosition).z
            Translate(new Vector3(-moveDelta.X, -moveDelta.Y, 0) * 0.01f * MoveSpeed * depth / 5f);
            Apply();
        }

        // ── InputManager の写し（Godot の入力から） ──

        /// <summary>入力を受けたら true</summary>
        public bool HandleInput(InputEvent e)
        {
            switch (e)
            {
                case InputEventMouseButton mb when mb.ButtonIndex is MouseButton.Right:
                    _right = mb.Pressed; return true;
                case InputEventMouseButton mb when mb.ButtonIndex is MouseButton.Middle:
                    _middle = mb.Pressed; return true;
                case InputEventMouseButton mb when mb.Pressed && mb.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown or MouseButton.WheelLeft or MouseButton.WheelRight:
                    {
                        // Unity の Input System は 1 目盛りを 1.0 で返す。Godot の factor も 1 目盛りが 1（タッチパッドは端数）
                        float f = mb.Factor > 0 ? mb.Factor : 1f;
                        var scroll = mb.ButtonIndex switch
                        {
                            MouseButton.WheelUp => new Vector2(0, f),
                            MouseButton.WheelDown => new Vector2(0, -f),
                            MouseButton.WheelRight => new Vector2(f, 0),
                            _ => new Vector2(-f, 0),
                        };
                        Scroll(scroll, mb.CtrlPressed);
                        return true;
                    }
                case InputEventPanGesture pg:
                    // タッチパッドの 2 本指（Godot が手振りとして送ってくる時）。Unity の scroll と同じ向きに直して、パンとして渡す
                    _lastTouchpadScrollTime = Time.GetTicksMsec() / 1000.0;
                    Pan(-new Vector2(pg.Delta.X, -pg.Delta.Y) * TouchpadPanPixels);
                    return true;
                case InputEventMouseMotion mm:
                    MouseMove(new Vector2(mm.Relative.X, -mm.Relative.Y));   // Unity の画面は Y が上
                    return true;
                case InputEventKey { Pressed: true, Echo: false } k:
                    switch (k.Keycode)
                    {
                        case Key.R: SetInitPosition(); return true;
                        case Key.O: InitCameraPosition(); return true;
                        case Key.F when !k.ShiftPressed: FocusTo(); return true;
                        case Key.F:
                            // Shift+F：選んだ部品を回転中心にする（カメラは動かさない）
                            if (SelectedPosition?.Invoke() is Vector3 sel) SetTargetPosition(sel);
                            return true;
                    }
                    break;
            }
            return false;
        }

        void Scroll(Vector2 scrollDelta, bool ctrl)
        {
            if (IsTouchpadScroll(scrollDelta) && !ctrl)
                Pan(-scrollDelta * TouchpadPanPixels);   // タッチパッドの 2 本指＝中ボタンのドラッグと同じ移動
            else
                MouseWheel(scrollDelta.Y);                // ホイール、またはピンチ（Ctrl＋ホイール）＝ズーム
        }

        bool IsTouchpadScroll(Vector2 scroll)
        {
            double now = Time.GetTicksMsec() / 1000.0;
            bool fractional = Mathf.Abs(scroll.Y - Mathf.Round(scroll.Y)) > 0.001f;
            if (scroll.X != 0 || fractional)
            {
                _lastTouchpadScrollTime = now;
                return true;
            }
            return now - _lastTouchpadScrollTime < TouchpadHoldTime;
        }

        /// <summary>Space の自動で回す（評価用。回転中心の周りに水平に回す）</summary>
        public void AutoRotate(float degrees) => CameraRotate(new Vector2(0, degrees));
    }
}
