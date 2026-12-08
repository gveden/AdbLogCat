using System.Globalization;
using System.Text;

// 假的 adb：模拟两台在线设备、各自的进程表与持续输出的 logcat，用于无设备环境下的端到端自测。
// 用法：把 AdbLogCat 设置里的「adb 路径」指向本程序即可。

Console.OutputEncoding = Encoding.UTF8;

var arguments = Environment.GetCommandLineArgs().Skip(1).ToArray();
if (arguments.Length == 0)
{
    Console.Error.WriteLine("fake-adb: version | devices -l | -s <serial> shell ps ... | -s <serial> exec-out logcat ...");
    return 1;
}

switch (arguments[0])
{
    case "version":
        Console.WriteLine("Android Debug Bridge version 1.0.41");
        Console.WriteLine("Version 35.0.2-android-tools");
        return 0;

    case "devices":
        Console.WriteLine("List of devices attached");
        Console.WriteLine("FAKE0001               device product:panther model:Pixel_7 device:panther transport_id:1");
        Console.WriteLine("FAKE0002               device product:husky model:Pixel_8_Pro device:husky transport_id:2");
        Console.WriteLine();
        return 0;

    case "-s" when arguments.Length >= 3:
        return arguments[2] switch
        {
            "shell" => PrintShell(arguments[1]),
            "exec-out" => StreamLogcat(arguments[1]),
            "tcpip" => Tcpip(arguments[1]),
            "get-state" => 0,
            _ => 1,
        };

    case "pair":
        // adb pair <host:port> <code>
        Console.WriteLine($"Successfully paired to {arguments[1]} [guid=fake-guid]");
        return 0;

    case "connect":
        Console.WriteLine($"connected to {arguments[1]}");
        return 0;

    case "disconnect":
        Console.WriteLine($"disconnected {arguments[1]}");
        return 0;

    default:
        Console.Error.WriteLine($"fake-adb: 不支持的命令 {string.Join(' ', arguments)}");
        return 1;
}

static int Tcpip(string serial)
{
    Console.WriteLine($"restarting in TCP mode port: 5555 on {serial}");
    return 0;
}

static int PrintShell(string serial)
{
    // ps -A -o PID,NAME / ps -A / ps 都返回同一张表
    Console.WriteLine("  PID NAME");
    Console.WriteLine("    1 init");
    Console.WriteLine("  892 zygote64");
    Console.WriteLine(" 2103 com.android.systemui");

    if (serial == "FAKE0002")
    {
        Console.WriteLine("22341 com.example.pay");
        Console.WriteLine("22402 com.example.pay:wallet");
        Console.WriteLine("23117 com.android.vending");
    }
    else
    {
        Console.WriteLine("12841 com.example.shop");
        Console.WriteLine("12902 com.example.shop:push");
        Console.WriteLine("13011 com.example.shop:remote");
        Console.WriteLine("3379 com.android.settings");
        Console.WriteLine("15220 com.tencent.mm");
    }

    return 0;
}

static int StreamLogcat(string serial)
{
    var rate = int.TryParse(Environment.GetEnvironmentVariable("FAKE_ADB_RATE"), out var r) && r > 0 ? r : 12;
    var interval = Math.Max(1, 1000 / rate);
    var second = serial == "FAKE0002";

    var samples = second
        ? new (char Level, string Tag, int Pid, int Tid, string Message)[]
        {
            ('I', "PayApplication", 22341, 22341, "支付应用启动，deviceId=FAKE0002，版本 3.8.1"),
            ('D', "PaySdk", 22341, 22402, "--> POST https://api.example-pay.com/v3/order/create (body=1.2KB)"),
            ('D', "PaySdk", 22341, 22402, "<-- 200 OK https://api.example-pay.com/v3/order/create (188ms)"),
            ('I', "WalletService", 22402, 22402, "钱包余额刷新：available=128.50 CNY，frozen=0.00"),
            ('W', "PaySdk", 22341, 22402, "网络抖动：重试支付请求 retry=1/3，lastRtt=820ms"),
            ('E', "PaySdk", 22341, 22402, "签名校验失败：sign=null，orderId=202612080001"),
            ('V', "PayPerf", 22341, 22341, "onRender: 16ms, frames=3, jank=0"),
            ('I', "WalletService", 22402, 22402, "收到透传消息 msgId=w-77a，type=PAY_RESULT"),
            ('D', "PaySdk", 22341, 22402, "--> GET https://api.example-pay.com/v3/wallet/balance (timeout=8s)"),
            ('W', "ActivityManager", 22341, 22341, "Slow operation: 305ms in com.example.pay/.ui.PayActivity#onResume"),
            ('D', "PayTrace", 22341, 22402, "resp {\"code\":0,\"orderId\":\"202612080001\",\"amount\":128.50,\"currency\":\"CNY\",\"channel\":\"alipay\",\"sign\":\"MEUCIQDx9f2a7c1e4b8d3\",\"notify\":{\"url\":\"https://api.example-pay.com/v3/notify\",\"retry\":3},\"traceId\":\"f0e1d2c3b4a59687\"}"),
            ('F', "CrashHandler", 22341, 22341, "致命错误：支付页面崩溃，已写 /data/data/com.example.pay/files/crash.log"),
            ('I', "NotificationService", 2103, 2244, "通知渠道更新 channel=pay_result，importance=HIGH"),
        }
        : new (char Level, string Tag, int Pid, int Tid, string Message)[]
        {
            ('I', "ActivityManager", 12841, 12841, "Start proc 12841:com.example.shop/u0a312 for activity"),
            ('D', "OkHttp", 12841, 12872, "--> GET https://api.example-shop.com/v2/home/feed?page=1 (timeout=10s, retry=0)"),
            ('D', "OkHttp", 12841, 12872, "<-- 200 OK https://api.example-shop.com/v2/home/feed (312ms, 18.4KB)"),
            ('V', "NetworkMonitor", 12841, 12872, "network changed: WIFI -> WIFI, validated=true, bandwidth=72.4 Mbps"),
            ('W', "ActivityManager", 12841, 12841, "Slow operation: 218ms in com.example.shop/.ui.HomeActivity#onStart, skipped 3 frames"),
            ('I', "PushService", 12902, 12902, "收到透传消息 msgId=8f3a，priority=high，正在唤醒主进程"),
            ('D', "PushService", 12902, 13011, "推送通道重连中 (retry 2/5)，上次心跳 32s 前，next retry in 4s"),
            ('W', "OkHttp", 12841, 12872, "响应超时 8s，切换到备用域名 api2.example-shop.com，当前重试 1/2"),
            ('I', "ShopApplication", 12841, 12841, "应用启动完成，冷启动耗时 842ms，当前进程优先级 foreground"),
            ('E', "RemoteService", 13011, 13011, "绑定远程服务失败：SecurityException: Not allowed to bind to service Intent"),
            ('D', "StrictMode", 12841, 12872, "主线程磁盘写入 42ms: SharedPreferencesImpl.edit，建议迁移到 IO 线程"),
            ('D', "ApiTrace", 12841, 12872, "resp {\"code\":0,\"msg\":\"ok\",\"data\":{\"feed\":[{\"id\":1001,\"title\":\"限时秒杀 · 全场五折\",\"price\":\"￥199.00\",\"stock\":32},{\"id\":1002,\"title\":\"新品首发 · 智能手表\",\"price\":\"￥1299.00\",\"stock\":8}],\"cursor\":\"eyJvZmZzZXQiOjIwLCJsaW1pdCI6MjAsInRzIjoxNzY1MjE4MDAwfQ==\",\"hasMore\":true},\"traceId\":\"a1b2c3d4e5f60718\"}"),
            ('F', "CrashHandler", 12841, 12841, "应用无法继续运行，已写入崩溃日志 /data/data/com.example.shop/files/crash.log"),
            ('I', "NotificationService", 2103, 2244, "更新通知渠道 channel=shop_promotion，importance=HIGH，sound=default"),
            ('V', "ViewRootImpl", 12841, 12841, "performTraversals: 16ms, frames=4, jank=0, surface=Surface(name=ShopWindow)"),
        };

    var crash = second
        ? new[]
        {
            "java.lang.IllegalStateException: Payment session expired at com.example.pay.sdk.Session.validate(Session.kt:41)",
            "    at com.example.pay.ui.PayActivity.onPay(PayActivity.kt:132)",
            "    at android.app.Activity.performCreate(Activity.java:8051)",
        }
        : new[]
        {
            "java.lang.NullPointerException: Attempt to invoke virtual method 'int com.example.shop.model.Cart.size()' on a null object reference",
            "    at com.example.shop.ui.CartActivity.onCreate(CartActivity.kt:88)",
            "    at android.app.Activity.performCreate(Activity.java:8051)",
            "Caused by: java.lang.IllegalStateException: cart not initialized",
        };

    var buffer = new StringBuilder(256);
    var index = 0;
    var stopwatch = System.Diagnostics.Stopwatch.StartNew();

    while (true)
    {
        var sample = samples[index % samples.Length];
        var stamp = DateTime.Now.ToString("MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);

        buffer.Clear();
        buffer.Append(stamp).Append(' ')
            .Append(sample.Pid.ToString(CultureInfo.InvariantCulture).PadLeft(5)).Append(' ')
            .Append(sample.Tid.ToString(CultureInfo.InvariantCulture).PadLeft(5)).Append(' ')
            .Append(sample.Level).Append(' ')
            .Append(sample.Tag).Append(": ")
            .Append(sample.Message);
        Console.Out.Write(buffer.ToString());
        Console.Out.Write('\n');

        if (index % samples.Length == samples.Length - 1)
        {
            var pid = second ? "22341" : "12841";
            Console.Out.Write($"{stamp} {pid} {pid} E AndroidRuntime: FATAL EXCEPTION: main\n");
            foreach (var line in crash)
            {
                Console.Out.Write(line);
                Console.Out.Write('\n');
            }
        }

        Console.Out.Flush();
        index++;

        if (interval >= 20) Thread.Sleep(interval);
        else if (index % 64 == 0) Thread.Sleep(1);

        if (stopwatch.Elapsed.TotalMinutes > 30) return 0;
    }
}
