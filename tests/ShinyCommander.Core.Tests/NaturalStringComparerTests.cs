using ShinyCommander.Core.Util;

namespace ShinyCommander.Core.Tests;

public class NaturalStringComparerTests
{
    [Fact]
    public void Numbers_sort_by_value()
        => new[] { "file10.txt", "file2.txt", "file1.txt" }.Order(NaturalStringComparer.Instance).ShouldBe(["file1.txt", "file2.txt", "file10.txt"]);

    [Fact]
    public void Case_is_ignored()
        => new[] { "beta", "Alpha", "alpha2" }.Order(NaturalStringComparer.Instance).ShouldBe(["Alpha", "alpha2", "beta"]);

    [Fact]
    public void Leading_zeros_and_long_runs()
    {
        NaturalStringComparer.Instance.Compare("img007", "img7").ShouldBe(0);
        NaturalStringComparer.Instance.Compare("v99999999999999999999", "v100000000000000000000").ShouldBeLessThan(0);
    }

    [Fact]
    public void Shorter_prefix_first() => NaturalStringComparer.Instance.Compare("photo", "photo1").ShouldBeLessThan(0);
}
