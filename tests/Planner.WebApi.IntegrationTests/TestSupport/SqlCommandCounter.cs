using System.Data.Common;
using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Planner.Infrastructure.Persistence;

namespace Planner.WebApi.IntegrationTests.TestSupport;

/// <summary>
/// Counts the commands the database receives during one HTTP request. A middleware (see <see cref="SqlCountingExtensions"/>) opens a counter
/// for every request and reports it in the response header <see cref="HeaderName"/>; this interceptor adds to the counter of the request it runs in
/// (the counter travels with the request in an <see cref="AsyncLocal{T}"/>, so requests that overlap do not mix). Transactions are not
/// commands; reads, writes and scalar queries are.
/// </summary>
public sealed class SqlCommandCounter : DbCommandInterceptor
{
    public const string HeaderName = "X-Test-Sql-Count";

    internal static readonly AsyncLocal<int[]?> Current = new();

    private static readonly string? TraceFile = Environment.GetEnvironmentVariable("PLANNER_TEST_SQL_TRACE");

    /// <summary>Set <c>PLANNER_TEST_SQL_TRACE</c> to a file name to have the start of every counted command appended to it: how one finds out what an over-budget request sends.</summary>
    private static void Count(DbCommand command)
    {
        var box = Current.Value;
        if (box is not null)
        {
            Interlocked.Increment(ref box[0]);
            if (TraceFile is not null)
            {
                var text = command.CommandText.ReplaceLineEndings(" ");
                File.AppendAllText(TraceFile, "SQL> " + text[..Math.Min(text.Length, 400)] + Environment.NewLine);
            }
        }
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Count(command);
        return base.ReaderExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Count(command);
        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Count(command);
        return base.NonQueryExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Count(command);
        return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        Count(command);
        return base.ScalarExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Count(command);
        return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
    }
}

public static class SqlCountingExtensions
{
    /// <summary>Puts the interceptor into the application's DbContext and the counting middleware in front of the pipeline.</summary>
    public static void CountSqlCommands(this IWebHostBuilder builder)
        => builder.ConfigureTestServices(services =>
        {
            var counter = new SqlCommandCounter();

            // The registration of the application is replaced by one that differs only by the interceptor.
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.RemoveAll<DbContextOptions>();
            services.AddDbContext<AppDbContext>((provider, options) =>
            {
                var connectionString = provider.GetRequiredService<IConfiguration>().GetConnectionString("Postgres")!;
                options.ConfigureCore(connectionString);
                options.AddInterceptors(counter);
            });

            services.AddTransient<IStartupFilter, CountingStartupFilter>();
        });

    private sealed class CountingStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                var box = new int[1];
                SqlCommandCounter.Current.Value = box;
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers[SqlCommandCounter.HeaderName] = Volatile.Read(ref box[0]).ToString(CultureInfo.InvariantCulture);
                    return Task.CompletedTask;
                });
                await nextMiddleware(context);
            });
            next(app);
        };
    }

    /// <summary>The number of commands the request that produced the response sent to the database.</summary>
    public static int SqlCommands(this HttpResponseMessage response)
        => int.Parse(response.Headers.GetValues(SqlCommandCounter.HeaderName).Single(), CultureInfo.InvariantCulture);
}
