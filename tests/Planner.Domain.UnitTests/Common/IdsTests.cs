using Planner.Domain.Common;

namespace Planner.Domain.UnitTests.Common;

public class IdsTests
{
    [Fact]
    public void Ids_New_ProducesVersion7AndMonotonicUuids()
    {
        var before = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var ids = Enumerable.Range(0, 2_000).Select(_ => Ids.New()).ToArray();
        var after = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        ids.ShouldAllBe(id => id.Version == 7);
        ids.ShouldAllBe(id => (id.ToByteArray(bigEndian: true)[8] & 0xC0) == 0x80, "RFC 9562 variant bits");
        ids.Distinct().Count().ShouldBe(ids.Length);

        // The leading 48 bits are the unix time in ms: they never decrease and stay within the generation window.
        var timestamps = ids.Select(UnixMilliseconds).ToArray();
        timestamps.ShouldBe(timestamps.Order());
        timestamps.First().ShouldBeGreaterThanOrEqualTo(before);
        timestamps.Last().ShouldBeLessThanOrEqualTo(after);
    }

    private static long UnixMilliseconds(Guid id)
    {
        var bytes = id.ToByteArray(bigEndian: true);
        long value = 0;
        for (var i = 0; i < 6; i++)
        {
            value = (value << 8) | bytes[i];
        }

        return value;
    }
}
