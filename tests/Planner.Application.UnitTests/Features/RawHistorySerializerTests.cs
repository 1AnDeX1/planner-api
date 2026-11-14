using System.Text.Json;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Features.Issues;
using Planner.Domain.Issues;

namespace Planner.Application.UnitTests.Features;

public class RawHistorySerializerTests
{
    private static readonly Guid Author = Guid.Parse("00000000-0000-0000-0000-0000000000a1");

    private static readonly RawChange Transition = new(
        new DateTimeOffset(2026, 3, 2, 10, 0, 0, TimeSpan.Zero),
        "status",
        "status",
        "1",
        "To Do",
        "3",
        "In Progress",
        Author);

    [Fact]
    public void Serialize_Empty_IsAnEmptyArray()
        => RawHistorySerializer.Serialize([]).ShouldBe("[]");

    [Fact]
    public void Serialize_UsesCamelCaseNamesOfThePayloadFormat()
    {
        using var document = JsonDocument.Parse(RawHistorySerializer.Serialize([Transition]));

        var element = document.RootElement[0];
        element.EnumerateObject().Select(p => p.Name).ShouldBe(["at", "fieldId", "field", "fromId", "from", "toId", "to", "authorPersonId"]);
        element.GetProperty("field").GetString().ShouldBe("status");
        element.GetProperty("fromId").GetString().ShouldBe("1");
        element.GetProperty("from").GetString().ShouldBe("To Do");
        element.GetProperty("toId").GetString().ShouldBe("3");
        element.GetProperty("to").GetString().ShouldBe("In Progress");
        element.GetProperty("authorPersonId").GetGuid().ShouldBe(Author);
    }

    [Fact]
    public void Serialize_WritesTheInstantInUtc()
    {
        var local = Transition with { At = Transition.At.ToOffset(TimeSpan.FromHours(2)) };

        using var document = JsonDocument.Parse(RawHistorySerializer.Serialize([local]));

        var at = document.RootElement[0].GetProperty("at").GetDateTimeOffset();
        at.ShouldBe(Transition.At);
        at.Offset.ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public void Serialize_KeepsMissingValuesAsNull()
    {
        var change = new RawChange(Transition.At, null, "summary", null, null, null, "New title", null);

        using var document = JsonDocument.Parse(RawHistorySerializer.Serialize([change]));

        var element = document.RootElement[0];
        element.GetProperty("fieldId").ValueKind.ShouldBe(JsonValueKind.Null);
        element.GetProperty("from").ValueKind.ShouldBe(JsonValueKind.Null);
        element.GetProperty("authorPersonId").ValueKind.ShouldBe(JsonValueKind.Null);
        element.GetProperty("to").GetString().ShouldBe("New title");
    }

    [Fact]
    public void Serialize_KeepsTheOrderOfTheChanges()
    {
        var second = Transition with { At = Transition.At.AddHours(1), To = "Done" };

        using var document = JsonDocument.Parse(RawHistorySerializer.Serialize([Transition, second]));

        document.RootElement.GetArrayLength().ShouldBe(2);
        document.RootElement[1].GetProperty("to").GetString().ShouldBe("Done");
    }

    [Fact]
    public void Serialize_DoesNotEscapeCyrillic()
    {
        var change = Transition with { To = "Виконується" };

        RawHistorySerializer.Serialize([change]).ShouldContain("Виконується");
    }

    [Fact]
    public void RawHistory_CarriesThePayloadSourceAndFetchTime()
    {
        var fetched = new DateTimeOffset(2026, 3, 3, 0, 0, 0, TimeSpan.Zero);

        var history = new RawHistory("[]", "fake-1", fetched);

        history.PayloadJson.ShouldBe("[]");
        history.SourceVersion.ShouldBe("fake-1");
        history.FetchedAt.ShouldBe(fetched);
    }
}
