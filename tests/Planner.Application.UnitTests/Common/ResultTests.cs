using Planner.Application.Common;

namespace Planner.Application.UnitTests.Common;

public class ResultTests
{
    [Fact]
    public void Success_HasNoError()
    {
        var result = Result.Success();

        result.IsSuccess.ShouldBeTrue();
        result.IsFailure.ShouldBeFalse();
        result.Error.ShouldBeNull();
    }

    [Fact]
    public void Failure_CarriesError()
    {
        var error = Error.NotFound("project.not_found");

        var result = Result.Failure(error);

        result.IsSuccess.ShouldBeFalse();
        result.Error.ShouldBe(error);
    }

    [Fact]
    public void ImplicitConversion_FromValue_IsSuccessWithValue()
    {
        Result<int> result = 42;

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe(42);
    }

    [Fact]
    public void ImplicitConversion_FromError_IsFailure()
    {
        Result<int> result = Error.Conflict("connection.in_use");

        result.IsFailure.ShouldBeTrue();
        result.Error!.Code.ShouldBe("connection.in_use");
        result.Error.Type.ShouldBe(ErrorType.Conflict);
    }

    [Fact]
    public void Value_OnFailure_Throws()
    {
        Result<int> result = Error.Unexpected("unexpected");

        Should.Throw<InvalidOperationException>(() => result.Value);
    }

    [Fact]
    public void GenericFactories_CreateTypedResults()
    {
        Result.Success("x").Value.ShouldBe("x");
        Result.Failure<string>(Error.Forbidden("a.b")).Error!.Type.ShouldBe(ErrorType.Forbidden);
    }

    [Fact]
    public void Error_Factories_SetTypeAndFieldErrors()
    {
        Error.Validation("validation.failed").Type.ShouldBe(ErrorType.Validation);
        Error.NotFound("a.b").Type.ShouldBe(ErrorType.NotFound);
        Error.Forbidden("a.b").Type.ShouldBe(ErrorType.Forbidden);
        Error.Conflict("a.b").Type.ShouldBe(ErrorType.Conflict);
        Error.Unauthorized("a.b").Type.ShouldBe(ErrorType.Unauthorized);
        Error.Unexpected("a.b").Type.ShouldBe(ErrorType.Unexpected);

        var fields = new Dictionary<string, string[]> { ["name"] = ["required"] };
        Error.Validation("validation.failed", fields).FieldErrors.ShouldBe(fields);
    }
}
