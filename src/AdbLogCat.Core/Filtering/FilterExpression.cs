using System.Text.RegularExpressions;
using AdbLogCat.Core.Model;

namespace AdbLogCat.Core.Filtering;

public enum FilterField
{
    Message,
    Tag,
    Process,
    Package,
    Pid,
    Tid,
    Level,
}

public enum FilterOp
{
    Equals,
    NotEquals,
    Contains,
    NotContains,
    StartsWith,
    GreaterOrEqual,
    LessOrEqual,
}

/// <summary>过滤表达式树节点。</summary>
public abstract class FilterExpression
{
    public abstract bool Matches(LogEntry entry);

    public abstract override string ToString();

    /// <summary>恒真表达式（空过滤）。</summary>
    public static FilterExpression MatchAll { get; } = new MatchAllExpression();

    public sealed class MatchAllExpression : FilterExpression
    {
        public override bool Matches(LogEntry entry) => true;
        public override string ToString() => "*";
    }
}

public sealed class AndExpression(FilterExpression left, FilterExpression right) : FilterExpression
{
    public FilterExpression Left { get; } = left;
    public FilterExpression Right { get; } = right;

    public override bool Matches(LogEntry entry) => Left.Matches(entry) && Right.Matches(entry);

    public override string ToString() => $"({Left} && {Right})";
}

public sealed class OrExpression(FilterExpression left, FilterExpression right) : FilterExpression
{
    public FilterExpression Left { get; } = left;
    public FilterExpression Right { get; } = right;

    public override bool Matches(LogEntry entry) => Left.Matches(entry) || Right.Matches(entry);

    public override string ToString() => $"({Left} || {Right})";
}

public sealed class NotExpression(FilterExpression inner) : FilterExpression
{
    public FilterExpression Inner { get; } = inner;

    public override bool Matches(LogEntry entry) => !Inner.Matches(entry);

    public override string ToString() => $"!{Inner}";
}

/// <summary>叶子节点：一个字段比较。</summary>
public sealed class FieldExpression : FilterExpression
{
    private readonly Regex? _regex;
    private readonly StringComparison _comparison;
    private readonly int _number;

    public FieldExpression(
        FilterField field,
        FilterOp op,
        string value,
        bool caseSensitive = false,
        bool useRegex = false)
    {
        Field = field;
        Op = op;
        Value = value;
        CaseSensitive = caseSensitive;
        _comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        if (useRegex && op is FilterOp.Contains or FilterOp.NotContains or FilterOp.Equals or FilterOp.NotEquals)
        {
            var options = RegexOptions.Compiled | RegexOptions.CultureInvariant;
            if (!caseSensitive) options |= RegexOptions.IgnoreCase;
            _regex = new Regex(value, options, TimeSpan.FromMilliseconds(200));
        }

        if (op is FilterOp.GreaterOrEqual or FilterOp.LessOrEqual)
        {
            _number = int.TryParse(value, out var n) ? n : int.MinValue;
        }
    }

    public FilterField Field { get; }

    public FilterOp Op { get; }

    public string Value { get; }

    public bool CaseSensitive { get; }

    public override bool Matches(LogEntry entry) => Field switch
    {
        FilterField.Message => MatchText(entry.Message),
        FilterField.Tag => MatchText(entry.Tag),
        FilterField.Process => MatchText(entry.Process ?? string.Empty),
        FilterField.Package => MatchPackage(entry.Process),
        FilterField.Pid => MatchNumber(entry.Pid),
        FilterField.Tid => MatchNumber(entry.Tid),
        FilterField.Level => MatchLevel(entry.Level),
        _ => false,
    };

    private bool MatchText(string text)
    {
        switch (Op)
        {
            case FilterOp.Equals:
                return _regex?.IsMatch(text) ?? string.Equals(text, Value, _comparison);
            case FilterOp.NotEquals:
                return !(_regex?.IsMatch(text) ?? string.Equals(text, Value, _comparison));
            case FilterOp.Contains:
                return _regex?.IsMatch(text) ?? text.Contains(Value, _comparison);
            case FilterOp.NotContains:
                return !(_regex?.IsMatch(text) ?? text.Contains(Value, _comparison));
            case FilterOp.StartsWith:
                return text.StartsWith(Value, _comparison);
            default:
                return false;
        }
    }

    private bool MatchPackage(string? process)
    {
        var name = process ?? string.Empty;
        switch (Op)
        {
            case FilterOp.Equals:
                return IsSamePackage(name, Value);
            case FilterOp.NotEquals:
                return !IsSamePackage(name, Value);
            case FilterOp.Contains:
                return name.Contains(Value, _comparison);
            case FilterOp.NotContains:
                return !name.Contains(Value, _comparison);
            case FilterOp.StartsWith:
                return name.StartsWith(Value, _comparison);
            default:
                return false;
        }
    }

    /// <summary>包名相等：完全一致，或该包的子进程（<c>pkg:remote</c>）。</summary>
    private bool IsSamePackage(string processName, string package)
    {
        if (string.Equals(processName, package, StringComparison.OrdinalIgnoreCase)) return true;
        return processName.Length > package.Length
               && processName.StartsWith(package, StringComparison.OrdinalIgnoreCase)
               && processName[package.Length] == ':';
    }

    private bool MatchNumber(int number) => Op switch
    {
        FilterOp.Equals => number == _number,
        FilterOp.NotEquals => number != _number,
        FilterOp.GreaterOrEqual => number >= _number,
        FilterOp.LessOrEqual => number <= _number,
        _ => false,
    };

    private bool MatchLevel(LogLevel level)
    {
        if (!LogLevelExtensions.TryParse(Value, out var target)) return false;
        return Op switch
        {
            FilterOp.Equals => level == target,
            FilterOp.NotEquals => level != target,
            FilterOp.GreaterOrEqual => level >= target,
            FilterOp.LessOrEqual => level <= target,
            _ => level >= target,
        };
    }

    public override string ToString() => Op switch
    {
        FilterOp.Equals => $"{Field.ToFieldName()}={Quote(Value)}",
        FilterOp.NotEquals => $"{Field.ToFieldName()}!={Quote(Value)}",
        FilterOp.Contains => $"{Field.ToFieldName()}~{Quote(Value)}",
        FilterOp.NotContains => $"{Field.ToFieldName()}!~{Quote(Value)}",
        FilterOp.StartsWith => $"{Field.ToFieldName()}^={Quote(Value)}",
        FilterOp.GreaterOrEqual => $"{Field.ToFieldName()}>={Value}",
        _ => $"{Field.ToFieldName()}<={Value}",
    };

    private string Quote(string value) => value.Contains(' ') ? $"\"{value}\"" : value;
}

public static class FilterFieldExtensions
{
    public static string ToFieldName(this FilterField field) => field switch
    {
        FilterField.Message => "msg",
        FilterField.Tag => "tag",
        FilterField.Process => "proc",
        FilterField.Package => "pkg",
        FilterField.Pid => "pid",
        FilterField.Tid => "tid",
        _ => "level",
    };

    /// <summary>解析字段名；支持中英文别名。</summary>
    public static bool TryParseField(string text, out FilterField field)
    {
        switch (text.ToLowerInvariant())
        {
            case "msg":
            case "message":
            case "消息":
                field = FilterField.Message; return true;
            case "tag":
            case "标签":
                field = FilterField.Tag; return true;
            case "proc":
            case "process":
            case "进程":
                field = FilterField.Process; return true;
            case "pkg":
            case "package":
            case "包":
            case "包名":
                field = FilterField.Package; return true;
            case "pid":
                field = FilterField.Pid; return true;
            case "tid":
                field = FilterField.Tid; return true;
            case "level":
            case "lvl":
            case "等级":
                field = FilterField.Level; return true;
            default:
                field = FilterField.Message; return false;
        }
    }
}

public sealed class FilterParseException(string message, int position) : Exception(message)
{
    public int Position { get; } = position;
}
