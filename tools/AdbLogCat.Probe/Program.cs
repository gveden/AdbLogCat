using AdbLogCat.Core.Adb;

// 手动探针：用指定 adb（或 FakeAdb）验证「设备枚举 → 进程表刷新」链路。
var adbPath = args.Length > 0 ? args[0] : AdbLocator.Locate() ?? "adb";

Console.WriteLine($"adb: {adbPath}");
var client = new AdbClient(adbPath);

var devices = await client.GetDevicesAsync();
Console.WriteLine($"devices: {devices.Count}");
foreach (var device in devices)
{
    Console.WriteLine($"  {device.Serial} | {device.State} | {device.Model} | online={device.IsOnline}");
}

if (devices.Count == 0) return 2;

var serial = devices.FirstOrDefault(d => d.IsOnline)?.Serial ?? devices[0].Serial;
var resolver = new ProcessResolver(client);

var started = DateTime.UtcNow;
var ok = await resolver.RefreshAsync(serial);
Console.WriteLine($"refresh: {ok} in {(DateTime.UtcNow - started).TotalMilliseconds:0} ms");
Console.WriteLine($"processes: {resolver.Snapshot.Count}");
foreach (var process in resolver.Snapshot.Take(10))
{
    Console.WriteLine($"  {process.Pid,7} {process.Name}");
}

return ok ? 0 : 1;
