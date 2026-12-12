using System.Text;
using Kmx.Shared;
using Xunit;

namespace Kmx.CoreTests.App
{
    /// <summary>
    /// ExMechInfo.json・ActionInfo.json を Core の設定の型（Kmx.Core.Settings）で読めるかを、手で作った形で確かめる（客先の名前・数字は使わない）
    /// </summary>
    public class SettingsFilesTests
    {
        static byte[] J(string s) => Encoding.UTF8.GetBytes(s);

        [Fact]
        public void 拡張機構の設定を読む()
        {
            var list = SettingsFiles.ParseExMech(J(@"[
              { ""mechId"": ""M1"", ""name"": ""U1"", ""type"": 3, ""isVertical"": false, ""swingAxis"": 0,
                ""datas"": [
                  { ""model"": ""a"", ""group"": ""g"", ""path"": ""P/g/a"", ""type"": 0,
                    ""children"": [ { ""model"": ""c"", ""group"": ""g"", ""path"": ""P/g/a/c"", ""type"": 1 } ] },
                  { ""model"": """", ""group"": """", ""path"": """", ""type"": 0, ""children"": [] }
                ],
                ""main"": { ""model"": """", ""group"": """", ""path"": """", ""type"": 0,
                            ""children"": [ { ""model"": ""p"", ""group"": ""g"", ""path"": ""P/g/p"", ""type"": 2 } ] } },
              { ""mechId"": ""M1"", ""name"": ""U2"", ""type"": 5, ""datas"": [] }
            ]"));
            Assert.Equal(2, list.Count);
            var u1 = list[0];
            Assert.Equal(("M1", "U1", 3), (u1.mechId, u1.name, u1.type));
            Assert.Equal(2, u1.datas.Count);
            Assert.Equal("P/g/a", u1.datas[0].path);
            Assert.Equal(("P/g/a/c", 1), (u1.datas[0].children[0].path, u1.datas[0].children[0].type));
            Assert.Equal("", u1.datas[1].path);
            Assert.Equal(("P/g/p", 2), (u1.main.children[0].path, u1.main.children[0].type));
            // main の無い古いデータは null（KMX の exMechSetting.main != null の見分け）
            Assert.Null(list[1].main);
            Assert.Same(list[1], SettingsFiles.FindExMech(list, "M1", "U2"));
            Assert.Null(SettingsFiles.FindExMech(list, "M2", "U2"));
        }

        [Fact]
        public void 動作設定を読む()
        {
            var list = SettingsFiles.ParseActions(J(@"[
              { ""mechId"": ""M1"", ""name"": ""U1"", ""mode"": 1, ""axis"": 2, ""dir"": -1, ""offset"": 0,
                ""exModeChange"": true, ""useStroke"": true, ""strokeMin"": -10.5, ""strokeMax"": 90, ""file"": false,
                ""actions"": [ { ""trg"": 0, ""target"": 45, ""offset"": 5, ""dir"": 1, ""stroke"": 45, ""time"": 0.5 } ] },
              { ""mechId"": ""M1"", ""name"": ""U2"" }
            ]"));
            var a = list[0];
            Assert.Equal((1, 2, -1), (a.mode, a.axis, a.dir));
            Assert.True(a.exModeChange);
            Assert.True(a.useStroke);
            Assert.Equal((-10.5f, 90f), (a.strokeMin, a.strokeMax));
            Assert.Single(a.actions);
            Assert.Equal((45f, 5f, 1, 45f, 0.5f), (a.actions[0].target, a.actions[0].offset, a.actions[0].dir, a.actions[0].stroke, a.actions[0].time));
            // 無い欄は既定の値
            var b = list[1];
            Assert.Equal((0, 0, 0, false), (b.mode, b.axis, b.dir, b.useStroke));
            Assert.Empty(b.actions);
            Assert.Same(b, SettingsFiles.FindAction(list, "M1", "U2"));
        }
    }
}
