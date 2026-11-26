using Planner.Domain.Common;

namespace Planner.Domain.UnitTests.Common;

public class EntityTests
{
    private sealed class Sample : Entity
    {
        public Sample(Guid id)
            : base(id)
        {
        }
    }

    private sealed class OtherSample : Entity
    {
        public OtherSample(Guid id)
            : base(id)
        {
        }
    }

    private sealed class Transient : Entity;

    [Fact]
    public void Equals_SameIdAndType_IsTrue()
    {
        var id = Ids.New();

        new Sample(id).ShouldBe(new Sample(id));
        (new Sample(id) == new Sample(id)).ShouldBeTrue();
    }

    [Fact]
    public void Equals_DifferentId_IsFalse()
        => (new Sample(Ids.New()) != new Sample(Ids.New())).ShouldBeTrue();

    [Fact]
    public void Equals_SameIdDifferentType_IsFalse()
    {
        var id = Ids.New();

        new Sample(id).Equals(new OtherSample(id)).ShouldBeFalse();
    }

    [Fact]
    public void Equals_TransientEntities_AreEqualOnlyByReference()
    {
        var first = new Transient();

        first.Equals(new Transient()).ShouldBeFalse();
        first.Equals(first).ShouldBeTrue();
    }

    [Fact]
    public void Constructor_EmptyId_Throws()
        => Should.Throw<DomainException>(() => new Sample(Guid.Empty));

    [Fact]
    public void GetHashCode_SameId_IsEqual()
    {
        var id = Ids.New();

        new Sample(id).GetHashCode().ShouldBe(new Sample(id).GetHashCode());
    }
}
