using System.Reflection;
using System.Text.Json;
using Xunit;
using Xunit.Sdk;
using MongoDB.Driver;
using MongoDB.Bson;

if (args.FirstOrDefault() == "--mongo-check")
{
    try
    {
        var settings = MongoClientSettings.FromConnectionString(
            Environment.GetEnvironmentVariable("STOCKMIND_TEST_MONGO") ?? "mongodb://127.0.0.1:27017/");
        settings.ServerSelectionTimeout = TimeSpan.FromSeconds(3);
        settings.ConnectTimeout = TimeSpan.FromSeconds(2);
        var client = new MongoClient(settings);
        await client.GetDatabase("admin").RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1));
        Console.WriteLine("MongoDB ping: OK");
        return 0;
    }
    catch (Exception ex)
    {
        Console.WriteLine($"MongoDB ping: blocked or unavailable ({ex.GetType().Name})");
        return 1;
    }
}

// Explicit in-process modes preserve the distinction from VSTest. Integration
// invokes the existing TestServer/MongoDB fixtures against their isolated DBs.
var integration = args.FirstOrDefault() == "--integration";
var outputPath = integration ? args.ElementAtOrDefault(1) : args.FirstOrDefault();
var assembly = integration ? typeof(StockMind.IntegrationTests.SalesAndInventoryTests).Assembly
    : typeof(StockMind.UnitTests.OperationalPlanningTests).Assembly;
var testNamespace = integration ? "StockMind.IntegrationTests" : "StockMind.UnitTests";
var results = new List<object>();
var failed = 0;
foreach (var type in assembly.GetTypes().Where(t => t.IsPublic && t.Namespace == testNamespace).OrderBy(t => t.Name))
foreach (var method in type.GetMethods().Where(m => m.GetCustomAttribute<FactAttribute>() is not null).OrderBy(m => m.Name))
{
    var fact = method.GetCustomAttribute<FactAttribute>()!;
    var data = method.GetCustomAttributes<DataAttribute>().SelectMany(attribute => attribute.GetData(method)).ToArray();
    if (data.Length == 0) data = [Array.Empty<object>()];
    for (var index = 0; index < data.Length; index++)
    {
        var name = $"{type.Name}.{method.Name}[{index}]";
        if (fact.Skip is not null) { results.Add(new { name, outcome = "Skipped", reason = fact.Skip }); continue; }
        object? instance = null;
        var fixtures = new List<object>();
        try
        {
            var constructor = type.GetConstructors().Single();
            foreach (var parameter in constructor.GetParameters())
                fixtures.Add(Activator.CreateInstance(parameter.ParameterType)!);
            instance = constructor.Invoke(fixtures.ToArray());
            if (instance is IAsyncLifetime lifecycle) await lifecycle.InitializeAsync();
            // xUnit treats [InlineData(null)] as a single null argument, not a zero-argument row.
            var arguments = data[index] ?? (method.GetParameters().Length == 1 ? [null!] : Array.Empty<object>());
            var result = method.Invoke(instance, arguments);
            if (result is Task task) await task;
            else if (result is ValueTask valueTask) await valueTask;
            results.Add(new { name, outcome = "Passed" });
        }
        catch (Exception ex)
        {
            failed++; var error = ex is TargetInvocationException invocation ? invocation.InnerException ?? ex : ex;
            results.Add(new { name, outcome = "Failed", error = error.ToString() });
        }
        finally
        {
            if (instance is IAsyncLifetime lifecycle) await lifecycle.DisposeAsync();
            else if (instance is IDisposable disposable) disposable.Dispose();
            foreach (var fixture in fixtures)
                if (fixture is IAsyncDisposable asyncFixture) await asyncFixture.DisposeAsync();
                else if (fixture is IDisposable disposableFixture) disposableFixture.Dispose();
        }
    }
}
var output = JsonSerializer.Serialize(new { runner = integration
    ? "Local in-process xUnit integration assertions using TestServer and MongoDB; not VSTest"
    : "Local in-process xUnit assertions; not VSTest", total = results.Count, failed, results }, new JsonSerializerOptions { WriteIndented = true });
Console.WriteLine(output);
if (outputPath is not null) await File.WriteAllTextAsync(outputPath, output);
return failed == 0 ? 0 : 1;
