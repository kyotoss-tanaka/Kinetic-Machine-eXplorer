using System.Collections.Generic;
using Kmx.Core.Math3D;
using Kmx.Core.Motion;
using Xunit;

namespace Kmx.CoreTests.Motion
{
    /// <summary>
    /// 動作表の計算（Core の ActionTable。refine-URP 05f6da5）を、手で作った表で確かめる。
    /// 7603 には動作表のユニットが無いので、合成した入力だけで見る（点の並べ替え・点の間の直線・同じ時刻の点・端の外・
    /// 探す位置を戻す時・倍率・オフセット・向き・サイクル・表示の単位）
    /// </summary>
    public class ActionTableTests
    {
        static TablePoint P(decimal t, decimal v) => new(t, v);

        /// <summary>時刻の順でない・同じ時刻が 2 つある表（100 ms で 500 から 800 へ跳ぶ）</summary>
        static ActionTable Table(int rate = 1000, int offset = 0, int dir = 1, bool rotate = false, int cycle = 0) =>
            new(new[] { P(200, 1000), P(0, 0), P(100, 500), P(100, 800) }, rate, offset, dir, Vec3.up, rotate, cycle);

        [Fact]
        public void 点は時刻の順に並べ同じ時刻は元の順のまま()
        {
            var a = Table();
            Assert.Equal(new[] { P(0, 0), P(100, 500), P(100, 800), P(200, 1000) }, a.points);
            Assert.True(a.HasTable);
        }

        [Fact]
        public void 点の間は直線で同じ時刻は後の点の値()
        {
            var a = Table();
            int i = 0;
            Assert.Equal(250m, a.ValueAt(50, ref i));
            // 同じ時刻の点が並ぶ所：その時刻ちょうどは後の点（before は time ≦ t の最後）
            Assert.Equal(800m, a.ValueAt(100, ref i));
            Assert.Equal(900m, a.ValueAt(150, ref i));
            // 端の外は端の値
            Assert.Equal(1000m, a.ValueAt(250, ref i));
            Assert.Equal(0m, a.ValueAt(-10, ref i));
            // 探す位置（index）が後ろにあっても、戻って同じ値になる
            Assert.Equal(250m, a.ValueAt(50, ref i));
            i = 3;
            Assert.Equal(250m, a.ValueAt(50, ref i));
        }

        [Fact]
        public void 挟む点を探す()
        {
            var a = Table();
            int i = 0;
            ActionTable.FindSpan(a.points, 100, ref i, out var b, out var f);
            Assert.Equal((2, 1), (b, f));   // before＝同じ時刻の最後、after＝同じ時刻の先頭
            ActionTable.FindSpan(a.points, 300, ref i, out b, out f);
            Assert.Equal((3, -1), (b, f));
            ActionTable.FindSpan(a.points, -1, ref i, out b, out f);
            Assert.Equal((-1, 0), (b, f));
            ActionTable.FindSpan(new List<TablePoint>(), 0, ref i, out b, out f);
            Assert.Equal((-1, -1), (b, f));
        }

        [Fact]
        public void 値から位置は倍率とオフセットと向き()
        {
            // 直動：倍率 0 は 1000、オフセットは mm → m、向き −1
            var lin = Table(rate: 0, offset: 5, dir: -1);
            Assert.Equal(-2.005f, lin.PositionOf(2000), 5);
            var l = lin.LocalOf(2000);
            Assert.Equal((0f, -2.005f, 0f), (l.x, (float)System.Math.Round(l.y, 5), l.z));
            int i = 0;
            Assert.Equal(-(0.25f + 0.005f), lin.LocalAt(50, ref i).y, 5);
            // 回転：オフセットは °のまま
            var rot = Table(rate: 10, offset: 5, rotate: true);
            Assert.Equal(95f, rot.PositionOf(900), 4);
        }

        [Fact]
        public void サイクルと点の間隔()
        {
            Assert.Equal(1000, Table(cycle: 0).Cycle);
            var a = Table(cycle: 400);
            Assert.Equal(400, a.Cycle);
            Assert.Equal(100, a.CycleTime(2500));
            // 間隔の中央値（同じ時刻の 0 は除く）：100・100
            Assert.Equal(100, a.StepMs);
            var b = new ActionTable(new[] { P(0, 0), P(10, 1), P(30, 2), P(60, 3) }, 1000, 0, 1, Vec3.right, false, 0);
            Assert.Equal(20, b.StepMs);
            Assert.Equal(1, new ActionTable(new[] { P(5, 0) }, 1000, 0, 1, Vec3.right, false, 0).StepMs);
        }

        [Fact]
        public void 表示の単位と範囲()
        {
            var lin = Table(rate: 1000);
            lin.ShowRange(out var lo, out var hi);
            Assert.Equal((0f, 1000f), (lo, hi));   // 直動は mm（値 ÷ 倍率 × 1000）。オフセット・向きは掛けない
            Assert.Equal(500f, lin.ValueToShow(500));
            Assert.Equal(500m, lin.ShowToValue(500f));
            var rot = Table(rate: 10, rotate: true, offset: 30, dir: -1);
            Assert.Equal(90f, rot.ValueToShow(900));
            Assert.Equal(900m, rot.ShowToValue(90f));
        }

        [Fact]
        public void 表が空()
        {
            var a = new ActionTable(null, 1000, 0, 1, Vec3.right, false, 0);
            Assert.False(a.HasTable);
            int i = 0;
            Assert.Equal(0m, a.ValueAt(10, ref i));
            a.ShowRange(out var lo, out var hi);
            Assert.True(lo > hi);
            Assert.Equal(1, a.StepMs);
        }
    }
}
