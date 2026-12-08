using System.Reflection;
using Xunit;

// 进程内测试运行器：在不允许启动 vstest testhost 的环境（受限沙箱）里执行 xunit 测试。
// 常规开发机仍可直接 dotnet test。

var assembly = typeof(AdbLogCat.Core.Tests.ParserTests).Assembly;
var passed = 0;
var failed = 0;
var failures = new List<string>();

foreach (var type in assembly.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false }).OrderBy(t => t.Name))
{
    var methods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
        .Where(m => m.GetCustomAttributes<FactAttribute>(inherit: true).Any())
        .OrderBy(m => m.Name);

    foreach (var method in methods)
    {
        var rows = method.GetCustomAttributes<InlineDataAttribute>(inherit: true).ToArray();
        if (rows.Length == 0)
        {
            await RunAsync(type, method, null);
            continue;
        }

        foreach (var row in rows)
        {
            var data = row.GetData(method).FirstOrDefault();
            await RunAsync(type, method, data);
        }
    }
}

Console.WriteLine();
Console.WriteLine($"通过 {passed}，失败 {failed}");
if (failed > 0)
{
    Console.WriteLine();
    foreach (var failure in failures) Console.WriteLine(failure);
    return 1;
}

return 0;

async Task RunAsync(Type type, MethodInfo method, object?[]? arguments)
{
    var name = $"{type.Name}.{method.Name}"
               + (arguments is null ? string.Empty : "(" + string.Join(", ", arguments.Select(a => a ?? "null")) + ")");

    object? instance = null;
    try
    {
        instance = Activator.CreateInstance(type);
        var result = method.Invoke(instance, arguments);
        switch (result)
        {
            case Task task:
                await task;
                break;
            case ValueTask valueTask:
                await valueTask;
                break;
        }

        passed++;
        Console.WriteLine($"  PASS  {name}");
    }
    catch (Exception ex)
    {
        failed++;
        var error = ex is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : ex;
        failures.Add($"  FAIL  {name}\n        {error.GetType().Name}: {error.Message}");
        Console.WriteLine($"  FAIL  {name}");
    }
    finally
    {
        switch (instance)
        {
            case IAsyncDisposable asyncDisposable:
                await asyncDisposable.DisposeAsync();
                break;
            case IDisposable disposable:
                disposable.Dispose();
                break;
        }
    }
}
