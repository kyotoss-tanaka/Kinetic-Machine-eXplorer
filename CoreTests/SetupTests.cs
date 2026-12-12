using Xunit;

namespace Kmx.CoreTests
{
    /// <summary>試験の仕組みそのものが動くかだけを見る（Core の試験は Core ができてから足す）</summary>
    public class SetupTests
    {
        [Fact]
        public void TestRunnerWorks() => Assert.True(true);
    }
}
