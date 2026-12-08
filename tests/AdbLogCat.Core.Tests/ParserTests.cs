using AdbLogCat.Core.Model;
using AdbLogCat.Core.Parsing;

namespace AdbLogCat.Core.Tests;

public class ParserTests
{
    private static LogcatLineParser NewParser(int? year = 2026) => new(year);

    [Fact]
    public void Parses_threadtime_line()
    {
        var parser = NewParser();
        var entry = parser.Parse("12-08 11:54:04.123  12841 12902 I ActivityManager: Start proc 12841:com.example.shop/u0a312");

        Assert.NotNull(entry);
        Assert.Equal(LogLevel.Info, entry!.Level);
        Assert.Equal(12841, entry.Pid);
        Assert.Equal(12902, entry.Tid);
        Assert.Equal("ActivityManager", entry.Tag);
        Assert.Equal("Start proc 12841:com.example.shop/u0a312", entry.Message);
        Assert.Equal(new DateTime(2026, 12, 8, 11, 54, 4, 123), entry.Timestamp);
        Assert.Equal("12-08 11:54:04.123", entry.TimeText);
        Assert.False(entry.IsContinuation);
    }

    [Fact]
    public void Parses_empty_message_and_long_tag()
    {
        var parser = NewParser();
        var entry = parser.Parse("12-08 11:54:04.123 1 2 D SomeVeryLongTagNameHere: ");

        Assert.NotNull(entry);
        Assert.Equal("SomeVeryLongTagNameHere", entry!.Tag);
        Assert.Equal(string.Empty, entry.Message);
        Assert.Equal(1, entry.Pid);
    }

    [Fact]
    public void Message_may_contain_colons()
    {
        var parser = NewParser();
        var entry = parser.Parse("12-08 11:54:04.123 1 2 E Net: failed: 10.0.0.1:8080 -> timeout");

        Assert.Equal("failed: 10.0.0.1:8080 -> timeout", entry!.Message);
    }

    [Fact]
    public void Buffer_separator_is_ignored_and_breaks_continuation()
    {
        var parser = NewParser();
        Assert.Null(parser.Parse("--------- beginning of main"));
        Assert.Null(parser.Parse("--------- switch to crash"));

        var error = parser.Parse("12-08 11:54:04.123 1 2 E AndroidRuntime: boom");
        Assert.NotNull(error);
        Assert.Null(parser.Parse("--------- switch to system"));
        var next = parser.Parse("    at com.example.Foo.bar(Foo.kt:12)");

        Assert.NotNull(next);
        Assert.False(next!.IsContinuation);
    }

    [Fact]
    public void Stack_trace_lines_become_continuations()
    {
        var parser = NewParser();
        var head = parser.Parse("12-08 11:54:04.123 1 2 E AndroidRuntime: FATAL EXCEPTION: main");
        var line1 = parser.Parse("java.lang.NullPointerException: boom");
        var line2 = parser.Parse("    at com.example.Foo.bar(Foo.kt:12)");
        var line3 = parser.Parse("\tat android.app.Activity.performCreate(Activity.java:8051)");
        var line4 = parser.Parse("Caused by: java.io.IOException: eof");

        Assert.NotNull(head);
        foreach (var line in new[] { line1, line2, line3, line4 })
        {
            Assert.NotNull(line);
            Assert.True(line!.IsContinuation);
            Assert.Equal(LogLevel.Error, line.Level);
            Assert.Equal(1, line.Pid);
            Assert.False(string.IsNullOrEmpty(line.Message));
        }

        Assert.Equal(string.Empty, line2!.TimeText);
    }

    [Fact]
    public void Year_is_taken_from_line_when_present()
    {
        var parser = new LogcatLineParser();
        var entry = parser.Parse("2024-03-01 08:00:00.500 10 11 I Tag: hello");

        Assert.NotNull(entry);
        Assert.Equal(2024, entry!.Timestamp.Year);
        Assert.Equal(new DateTime(2024, 3, 1, 8, 0, 0, 500), entry.Timestamp);
    }

    [Fact]
    public void Sequence_increases_monotonically()
    {
        var parser = NewParser();
        var a = parser.Parse("12-08 11:54:04.123 1 2 I Tag: a");
        var b = parser.Parse("12-08 11:54:04.124 1 2 I Tag: b");

        Assert.True(b!.Seq > a!.Seq);
    }

    [Fact]
    public void Unknown_line_falls_back_to_raw_entry()
    {
        var parser = NewParser();
        var entry = parser.Parse("this is not a logcat line");

        Assert.NotNull(entry);
        Assert.Equal("this is not a logcat line", entry!.Message);
        Assert.Equal(LogLevel.Info, entry.Level);
    }

    [Fact]
    public void Oversized_message_is_truncated()
    {
        var parser = NewParser();
        var huge = new string('x', LogcatLineParser.MaxMessageLength + 500);
        var entry = parser.Parse($"12-08 11:54:04.123 1 2 I Tag: {huge}");

        Assert.NotNull(entry);
        Assert.True(entry!.Message.Length < huge.Length);
        Assert.Contains("[已截断]", entry.Message);
    }

    [Fact]
    public void Invalid_date_does_not_throw()
    {
        var parser = NewParser();
        var entry = parser.Parse("02-30 11:54:04.123 1 2 I Tag: impossible");

        Assert.NotNull(entry);
    }
}
