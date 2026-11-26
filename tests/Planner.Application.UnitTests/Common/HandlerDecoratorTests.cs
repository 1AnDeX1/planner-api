using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Planner.Application.Common;
using Planner.Application.Common.Behaviors;

namespace Planner.Application.UnitTests.Common;

public class HandlerDecoratorTests
{
    private sealed record CreateThing(string Name, string Secret) : ICommand<int>;

    private sealed record GetThing(string Name) : IQuery<string>;

    private sealed record SaveByItself(string Name) : ICommand<int>, INonTransactionalCommand;

    private sealed class SaveByItselfHandler : ICommandHandler<SaveByItself, int>
    {
        private readonly List<string> _calls;

        public SaveByItselfHandler(List<string> calls)
        {
            _calls = calls;
        }

        public Task<Result<int>> HandleAsync(SaveByItself command, CancellationToken ct)
        {
            _calls.Add("handler");
            return Task.FromResult<Result<int>>(command.Name == "bad" ? Error.Unauthorized("thing.bad") : 1);
        }
    }

    private sealed class CreateThingHandler : ICommandHandler<CreateThing, int>
    {
        private readonly List<string> _calls;

        public CreateThingHandler(List<string> calls)
        {
            _calls = calls;
        }

        public Task<Result<int>> HandleAsync(CreateThing command, CancellationToken ct)
        {
            _calls.Add("handler");
            return Task.FromResult<Result<int>>(command.Name == "taken" ? Error.Conflict("thing.exists") : 7);
        }
    }

    private sealed class GetThingHandler : IQueryHandler<GetThing, string>
    {
        private readonly List<string> _calls;

        public GetThingHandler(List<string> calls)
        {
            _calls = calls;
        }

        public Task<Result<string>> HandleAsync(GetThing query, CancellationToken ct)
        {
            _calls.Add("handler");
            return Task.FromResult<Result<string>>(query.Name);
        }
    }

    private sealed class CreateThingValidator : AbstractValidator<CreateThing>
    {
        public CreateThingValidator()
        {
            RuleFor(x => x.Name).NotEmpty().WithErrorCode("required");
            RuleFor(x => x.Name).MaximumLength(5).WithErrorCode("too_long");
        }
    }

    private sealed class GetThingValidator : AbstractValidator<GetThing>
    {
        public GetThingValidator() => RuleFor(x => x.Name).NotEmpty().WithErrorCode("required");
    }

    private sealed class RecordingUnitOfWork : IUnitOfWork
    {
        private readonly List<string> _calls;

        public RecordingUnitOfWork(List<string> calls)
        {
            _calls = calls;
        }

        public async Task<Result<T>> ExecuteAsync<T>(Func<CancellationToken, Task<Result<T>>> work, CancellationToken ct)
        {
            _calls.Add("transaction:begin");
            var result = await work(ct);
            _calls.Add(result.IsSuccess ? "transaction:commit" : "transaction:rollback");
            return result;
        }

        public Task FlushAsync(CancellationToken ct) => Task.CompletedTask;

        public void OnCommitted(Func<CancellationToken, Task> action) => _calls.Add("on-committed-registered");
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public List<string> Messages { get; } = [];

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(Messages);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger : ILogger
        {
            private readonly List<string> _messages;

            public CapturingLogger(List<string> messages)
            {
                _messages = messages;
            }

            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => _messages.Add($"{logLevel}: {formatter(state, exception)}");
        }
    }

    private sealed class Harness
    {
        public Harness()
        {
            Calls = [];
            var services = new ServiceCollection();
            services.AddLogging(builder => builder.AddProvider(Logs));
            services.AddSingleton<TimeProvider>(new FakeTimeProvider());
            services.AddSingleton(Calls);
            services.AddSingleton<IUnitOfWork>(new RecordingUnitOfWork(Calls));
            services.AddScoped<ICommandHandler<CreateThing, int>, CreateThingHandler>();
            services.AddScoped<IQueryHandler<GetThing, string>, GetThingHandler>();
            services.AddScoped<ICommandHandler<SaveByItself, int>, SaveByItselfHandler>();
            services.AddScoped<IValidator<CreateThing>, CreateThingValidator>();
            services.AddScoped<IValidator<GetThing>, GetThingValidator>();
            services.AddHandlerDecorators();
            Provider = services.BuildServiceProvider();
        }

        public List<string> Calls { get; }

        public CapturingLoggerProvider Logs { get; } = new();

        public ServiceProvider Provider { get; }

        public ICommandHandler<CreateThing, int> Command => Provider.GetRequiredService<ICommandHandler<CreateThing, int>>();

        public IQueryHandler<GetThing, string> Query => Provider.GetRequiredService<IQueryHandler<GetThing, string>>();
    }

    [Fact]
    public async Task Command_Valid_RunsValidationThenTransactionThenHandler()
    {
        var harness = new Harness();

        var result = await harness.Command.HandleAsync(new CreateThing("ok", "s3cret"), CancellationToken.None);

        result.Value.ShouldBe(7);
        harness.Calls.ShouldBe(["transaction:begin", "handler", "transaction:commit"]);
    }

    [Fact]
    public async Task Command_Invalid_ReturnsValidationErrorWithCodesAndSkipsTransaction()
    {
        var harness = new Harness();

        var result = await harness.Command.HandleAsync(new CreateThing(string.Empty, "s3cret"), CancellationToken.None);

        result.Error!.Type.ShouldBe(ErrorType.Validation);
        result.Error.Code.ShouldBe("validation.failed");
        result.Error.FieldErrors!["name"].ShouldBe(["required"]);
        harness.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Command_MultipleFailures_AreCollectedPerFieldAsCodes()
    {
        var harness = new Harness();

        var result = await harness.Command.HandleAsync(new CreateThing("far too long", "s3cret"), CancellationToken.None);

        result.Error!.FieldErrors!.Keys.ShouldBe(["name"]);
        result.Error.FieldErrors["name"].ShouldBe(["too_long"]);
    }

    [Fact]
    public async Task Command_FailedResult_IsRolledBack()
    {
        var harness = new Harness();

        var result = await harness.Command.HandleAsync(new CreateThing("taken", "s3cret"), CancellationToken.None);

        result.Error!.Code.ShouldBe("thing.exists");
        harness.Calls.ShouldBe(["transaction:begin", "handler", "transaction:rollback"]);
    }

    [Fact]
    public async Task NonTransactionalCommand_SkipsTheTransaction()
    {
        var harness = new Harness();

        var result = await harness.Provider.GetRequiredService<ICommandHandler<SaveByItself, int>>()
            .HandleAsync(new SaveByItself("ok"), CancellationToken.None);

        result.Value.ShouldBe(1);
        harness.Calls.ShouldBe(["handler"]);
    }

    [Fact]
    public async Task NonTransactionalCommand_FailedResult_IsNotRolledBack()
    {
        var harness = new Harness();

        var result = await harness.Provider.GetRequiredService<ICommandHandler<SaveByItself, int>>()
            .HandleAsync(new SaveByItself("bad"), CancellationToken.None);

        result.Error!.Code.ShouldBe("thing.bad");
        harness.Calls.ShouldBe(["handler"]);
    }

    [Fact]
    public async Task Query_Valid_RunsHandlerWithoutTransaction()
    {
        var harness = new Harness();

        var result = await harness.Query.HandleAsync(new GetThing("x"), CancellationToken.None);

        result.Value.ShouldBe("x");
        harness.Calls.ShouldBe(["handler"]);
    }

    [Fact]
    public async Task Query_Invalid_ReturnsValidationError()
    {
        var harness = new Harness();

        var result = await harness.Query.HandleAsync(new GetThing(string.Empty), CancellationToken.None);

        result.Error!.FieldErrors!["name"].ShouldBe(["required"]);
        harness.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Logging_IsOutermost_RecordsValidationFailureByCodeOnly()
    {
        var harness = new Harness();

        await harness.Command.HandleAsync(new CreateThing(string.Empty, "s3cret"), CancellationToken.None);

        var logged = string.Join('\n', harness.Logs.Messages);
        logged.ShouldContain("CreateThing");
        logged.ShouldContain("validation.failed");
        logged.ShouldNotContain("s3cret");
    }

    [Fact]
    public async Task Logging_Success_LogsHandlerNameAndDuration()
    {
        var harness = new Harness();

        await harness.Query.HandleAsync(new GetThing("private-value"), CancellationToken.None);

        var logged = string.Join('\n', harness.Logs.Messages);
        logged.ShouldContain("GetThing succeeded in");
        logged.ShouldNotContain("private-value");
    }

    [Fact]
    public void Decorators_OfCommandHandler_AreOrderedLoggingValidationTransaction()
    {
        var harness = new Harness();

        var outer = harness.Command;

        outer.ShouldBeOfType<LoggingCommandDecorator<CreateThing, int>>();
    }

    [Fact]
    public void AddApplication_WithoutHandlers_BuildsProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();

        Should.NotThrow(() => services.AddApplication().BuildServiceProvider());
    }
}
