using System.Text;
using Planner.JiraSeed;

Console.OutputEncoding = Encoding.UTF8;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

try
{
    return await new SeedApp(Environment.GetEnvironmentVariable, Console.Out).RunAsync(args, cancellation.Token);
}
catch (OperationCanceledException)
{
    Console.WriteLine("Перервано.");
    return 1;
}
