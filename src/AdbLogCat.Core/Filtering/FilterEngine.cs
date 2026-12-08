using AdbLogCat.Core.Model;

namespace AdbLogCat.Core.Filtering;

/// <summary>等级开关：与表达式是 AND 关系。</summary>
[Flags]
public enum LevelFilter
{
    None = 0,
    Verbose = 1 << 0,
    Debug = 1 << 1,
    Info = 1 << 2,
    Warn = 1 << 3,
    Error = 1 << 4,
    Fatal = 1 << 5,
    All = Verbose | Debug | Info | Warn | Error | Fatal,
}

/// <summary>可执行的过滤：等级掩码 + 表达式树。</summary>
public sealed class FilterEngine
{
    public static FilterEngine Empty { get; } = new(FilterExpression.MatchAll, LevelFilter.All);

    public FilterEngine(FilterExpression expression, LevelFilter levels)
    {
        Expression = expression;
        Levels = levels;
    }

    public FilterExpression Expression { get; }

    public LevelFilter Levels { get; }

    public bool IsActive => !ReferenceEquals(Expression, FilterExpression.MatchAll) || Levels != LevelFilter.All;

    public bool Accept(LogEntry entry) =>
        (Levels & ToFlag(entry.Level)) != 0 && Expression.Matches(entry);

    public FilterEngine WithLevels(LevelFilter levels) => new(Expression, levels);

    public FilterEngine WithExpression(FilterExpression expression) => new(expression, Levels);

    public static LevelFilter ToFlag(LogLevel level) => (LevelFilter)(1 << (int)level);

    public string Describe()
    {
        var text = Expression is FilterExpression.MatchAllExpression ? string.Empty : Expression.ToString();
        if (Levels != LevelFilter.All)
        {
            var letters = new string(new[] { 'V', 'D', 'I', 'W', 'E', 'F' }
                .Where((_, i) => (Levels & (LevelFilter)(1 << i)) != 0)
                .ToArray());
            text = string.IsNullOrEmpty(text) ? $"level in [{letters}]" : $"{text} && level in [{letters}]";
        }

        return string.IsNullOrEmpty(text) ? "全部" : text;
    }
}
