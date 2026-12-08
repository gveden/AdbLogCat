using AdbLogCat.Core.Filtering;
using AdbLogCat.Core.Model;

namespace AdbLogCat.Core.Tests;

public class FilterTests
{
    private static LogEntry Entry(
        string message = "hello",
        string tag = "Tag",
        LogLevel level = LogLevel.Info,
        string? process = "com.example.shop",
        int pid = 100)
        => new()
        {
            Seq = 1,
            Timestamp = DateTime.Now,
            Level = level,
            Pid = pid,
            Tid = pid + 1,
            Tag = tag,
            Message = message,
            Process = process,
        };

    [Fact]
    public void Empty_expression_matches_everything()
    {
        var expression = FilterParser.Parse("");
        Assert.Same(FilterExpression.MatchAll, expression);
        Assert.True(expression.Matches(Entry()));
    }

    [Fact]
    public void Package_filter_matches_sub_process()
    {
        var expression = FilterParser.Parse("pkg:com.example.shop");

        Assert.True(expression.Matches(Entry(process: "com.example.shop")));
        Assert.True(expression.Matches(Entry(process: "com.example.shop:push")));
        Assert.False(expression.Matches(Entry(process: "com.example.shop2")));
        Assert.False(expression.Matches(Entry(process: "com.other")));
    }

    [Fact]
    public void Level_threshold_filters_lower_levels()
    {
        var expression = FilterParser.Parse("level>=W");

        Assert.False(expression.Matches(Entry(level: LogLevel.Info)));
        Assert.True(expression.Matches(Entry(level: LogLevel.Warn)));
        Assert.True(expression.Matches(Entry(level: LogLevel.Fatal)));
    }

    [Fact]
    public void Not_operator_and_exclusion()
    {
        var expression = FilterParser.Parse("!tag:Noise");

        Assert.False(expression.Matches(Entry(tag: "Noise")));
        Assert.True(expression.Matches(Entry(tag: "Other")));
    }

    [Fact]
    public void And_binds_tighter_than_or()
    {
        // a || b && c  ==  a || (b && c)
        var expression = FilterParser.Parse("tag:A || tag:B && level>=E");

        Assert.True(expression.Matches(Entry(tag: "A", level: LogLevel.Debug)));
        Assert.False(expression.Matches(Entry(tag: "B", level: LogLevel.Debug)));
        Assert.True(expression.Matches(Entry(tag: "B", level: LogLevel.Error)));
    }

    [Fact]
    public void Parentheses_override_precedence()
    {
        var expression = FilterParser.Parse("(tag:A || tag:B) && level>=E");

        Assert.False(expression.Matches(Entry(tag: "A", level: LogLevel.Info)));
        Assert.True(expression.Matches(Entry(tag: "A", level: LogLevel.Error)));
    }

    [Fact]
    public void Quoted_values_keep_spaces()
    {
        var expression = FilterParser.Parse("msg:\"connection timed out\"");

        Assert.True(expression.Matches(Entry(message: "socket: connection timed out after 8s")));
        Assert.False(expression.Matches(Entry(message: "connection refused")));
    }

    [Fact]
    public void Bare_text_searches_message()
    {
        var expression = FilterParser.Parse("timeout");

        Assert.True(expression.Matches(Entry(message: "read timeout")));
        Assert.False(expression.Matches(Entry(message: "ok")));
    }

    [Fact]
    public void Regex_mode_compiles_pattern()
    {
        var expression = FilterParser.Parse(@"msg~""(timeout|refused)""", useRegex: true);

        Assert.True(expression.Matches(Entry(message: "read timeout")));
        Assert.True(expression.Matches(Entry(message: "connection refused")));
        Assert.False(expression.Matches(Entry(message: "ok")));
    }

    [Fact]
    public void Invalid_regex_reports_position()
    {
        var ex = Assert.Throws<FilterParseException>(() => FilterParser.Parse("msg~\"[unclosed\"", useRegex: true));
        Assert.True(ex.Position >= 0);
    }

    [Theory]
    [InlineData("pkg:")]
    [InlineData("level>=")]
    [InlineData("(pkg:a")]
    [InlineData("pkg:a &&")]
    [InlineData("pkg a")]
    public void Invalid_expressions_throw(string text)
    {
        Assert.Throws<FilterParseException>(() => FilterParser.Parse(text));
    }

    [Fact]
    public void Engine_applies_level_mask()
    {
        var engine = new FilterEngine(FilterExpression.MatchAll, LevelFilter.Debug | LevelFilter.Error);

        Assert.False(engine.Accept(Entry(level: LogLevel.Info)));
        Assert.True(engine.Accept(Entry(level: LogLevel.Debug)));
        Assert.True(engine.Accept(Entry(level: LogLevel.Error)));
        Assert.True(engine.IsActive);
    }

    [Fact]
    public void Engine_describe_is_human_readable()
    {
        var engine = new FilterEngine(FilterParser.Parse("tag:Net"), LevelFilter.All);
        Assert.Contains("tag", engine.Describe());
    }
}
