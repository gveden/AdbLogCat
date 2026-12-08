using AdbLogCat.Core.Model;

namespace AdbLogCat.Core.Filtering;

/// <summary>
/// 过滤表达式解析器。语法见 docs/开发方案.md 附录 B：
/// <code>
/// pkg:com.example.shop &amp;&amp; level>=W &amp;&amp; !tag:Noise &amp;&amp; (msg~"timeout" || tag:Net)
/// </code>
/// </summary>
public sealed class FilterParser
{
    private static readonly (string Name, FilterField Field)[] FieldNames =
    {
        ("message", FilterField.Message), ("process", FilterField.Process), ("package", FilterField.Package),
        ("level", FilterField.Level), ("lvl", FilterField.Level), ("msg", FilterField.Message),
        ("tag", FilterField.Tag), ("proc", FilterField.Process), ("pkg", FilterField.Package),
        ("pid", FilterField.Pid), ("tid", FilterField.Tid),
        ("消息", FilterField.Message), ("标签", FilterField.Tag), ("进程", FilterField.Process),
        ("包名", FilterField.Package), ("包", FilterField.Package), ("等级", FilterField.Level),
    };

    private readonly string _text;
    private readonly bool _useRegex;
    private readonly bool _caseSensitive;
    private readonly List<Token> _tokens;
    private int _index;

    private FilterParser(string text, bool useRegex, bool caseSensitive)
    {
        _text = text;
        _useRegex = useRegex;
        _caseSensitive = caseSensitive;
        _tokens = Tokenize();
    }

    /// <summary>解析表达式；空文本返回恒真表达式。</summary>
    public static FilterExpression Parse(string? text, bool useRegex = false, bool caseSensitive = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return FilterExpression.MatchAll;
        return new FilterParser(text, useRegex, caseSensitive).ParseExpression();
    }

    private FilterExpression ParseExpression()
    {
        var expression = ParseOr();
        var token = Peek();
        if (token.Kind != TokenKind.End)
        {
            throw new FilterParseException($"多余的内容 '{token.Text}'", token.Position);
        }

        return expression;
    }

    private FilterExpression ParseOr()
    {
        var left = ParseAnd();
        while (Match(TokenKind.Or))
        {
            left = new OrExpression(left, ParseAnd());
        }

        return left;
    }

    private FilterExpression ParseAnd()
    {
        var left = ParseUnary();
        while (Match(TokenKind.And))
        {
            left = new AndExpression(left, ParseUnary());
        }

        return left;
    }

    private FilterExpression ParseUnary()
    {
        if (Match(TokenKind.Not)) return new NotExpression(ParseUnary());

        if (Match(TokenKind.LParen))
        {
            var inner = ParseOr();
            if (!Match(TokenKind.RParen))
            {
                var token = Peek();
                throw new FilterParseException("缺少右括号 ')'", token.Position);
            }

            return inner;
        }

        return ParseClause();
    }

    private FilterExpression ParseClause()
    {
        var token = Peek();
        if (token.Kind == TokenKind.Field)
        {
            Next();
            var field = ParseField(token);

            if (Match(TokenKind.Colon))
            {
                var value = ExpectValue(token);
                var op = field == FilterField.Level ? FilterOp.GreaterOrEqual : DefaultOp(field);
                return Build(field, op, value, token.Position);
            }

            if (Peek().Kind == TokenKind.Op)
            {
                var opText = Next().Text;
                var value = ExpectValue(token);
                return Build(field, MapOp(opText, token), value, token.Position);
            }

            throw new FilterParseException(
                $"字段 '{token.Text}' 后需要 ':' 或比较符（= ~ !~ >= <=）",
                token.Position + token.Text.Length);
        }

        if (token.Kind == TokenKind.Value)
        {
            Next();
            return Build(FilterField.Message, FilterOp.Contains, token.Text, token.Position);
        }

        throw new FilterParseException(
            token.Kind == TokenKind.End ? "表达式不完整" : $"无法解析 '{token.Text}'",
            token.Position);
    }

    private static FilterField ParseField(Token token)
    {
        if (FilterFieldExtensions.TryParseField(token.Text, out var field)) return field;
        throw new FilterParseException($"未知字段 '{token.Text}'", token.Position);
    }

    private string ExpectValue(Token fieldToken)
    {
        var token = Peek();
        if (token.Kind != TokenKind.Value)
        {
            throw new FilterParseException(
                $"字段 '{fieldToken.Text}' 缺少值",
                token.Position);
        }

        Next();
        return token.Text;
    }

    private FilterExpression Build(FilterField field, FilterOp op, string value, int position)
    {
        if (op is FilterOp.GreaterOrEqual or FilterOp.LessOrEqual
            && field is not (FilterField.Level or FilterField.Pid or FilterField.Tid))
        {
            throw new FilterParseException($"字段 '{field.ToFieldName()}' 不支持大小比较", position);
        }

        try
        {
            return new FieldExpression(field, op, value, _caseSensitive, _useRegex);
        }
        catch (ArgumentException ex)
        {
            throw new FilterParseException($"正则无效：{ex.Message}", position);
        }
    }

    private static FilterOp DefaultOp(FilterField field) => field switch
    {
        FilterField.Message => FilterOp.Contains,
        FilterField.Level => FilterOp.GreaterOrEqual,
        FilterField.Pid or FilterField.Tid => FilterOp.Equals,
        _ => FilterOp.Equals,
    };

    private static FilterOp MapOp(string text, Token token) => text switch
    {
        "=" => FilterOp.Equals,
        "!=" => FilterOp.NotEquals,
        "~" => FilterOp.Contains,
        "!~" => FilterOp.NotContains,
        ">=" => FilterOp.GreaterOrEqual,
        "<=" => FilterOp.LessOrEqual,
        _ => throw new FilterParseException($"未知比较符 '{text}'", token.Position),
    };

    private Token Peek() => _tokens[_index];

    private Token Next() => _tokens[_index++];

    private bool Match(TokenKind kind)
    {
        if (_tokens[_index].Kind != kind) return false;
        _index++;
        return true;
    }

    // ───────────────────────── 词法 ─────────────────────────

    private List<Token> Tokenize()
    {
        var tokens = new List<Token>();
        var i = 0;

        while (i < _text.Length)
        {
            var c = _text[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }

            switch (c)
            {
                case '(':
                    tokens.Add(new Token(TokenKind.LParen, "(", i));
                    i++;
                    continue;
                case ')':
                    tokens.Add(new Token(TokenKind.RParen, ")", i));
                    i++;
                    continue;
                case '&':
                    if (i + 1 < _text.Length && _text[i + 1] == '&')
                    {
                        tokens.Add(new Token(TokenKind.And, "&&", i));
                        i += 2;
                        continue;
                    }

                    throw new FilterParseException("未知符号 '&'，是否想写 '&&'？", i);
                case '|':
                    if (i + 1 < _text.Length && _text[i + 1] == '|')
                    {
                        tokens.Add(new Token(TokenKind.Or, "||", i));
                        i += 2;
                        continue;
                    }

                    throw new FilterParseException("未知符号 '|'，是否想写 '||'？", i);
                case '!':
                    if (i + 1 < _text.Length && _text[i + 1] == '~')
                    {
                        tokens.Add(new Token(TokenKind.Op, "!~", i));
                        i += 2;
                        continue;
                    }

                    if (i + 1 < _text.Length && _text[i + 1] == '=')
                    {
                        tokens.Add(new Token(TokenKind.Op, "!=", i));
                        i += 2;
                        continue;
                    }

                    tokens.Add(new Token(TokenKind.Not, "!", i));
                    i++;
                    continue;
                case '~':
                    tokens.Add(new Token(TokenKind.Op, "~", i));
                    i++;
                    continue;
                case '=':
                    tokens.Add(new Token(TokenKind.Op, "=", i));
                    i++;
                    continue;
                case '>':
                    if (i + 1 < _text.Length && _text[i + 1] == '=')
                    {
                        tokens.Add(new Token(TokenKind.Op, ">=", i));
                        i += 2;
                        continue;
                    }

                    throw new FilterParseException("不支持单独的 '>'，请写 '>='", i);
                case '<':
                    if (i + 1 < _text.Length && _text[i + 1] == '=')
                    {
                        tokens.Add(new Token(TokenKind.Op, "<=", i));
                        i += 2;
                        continue;
                    }

                    throw new FilterParseException("不支持单独的 '<'，请写 '<='", i);
            }

            var start = i;
            var chunk = ReadChunk(ref i);
            if (chunk.Length == 0) continue;
            EmitChunk(tokens, chunk, start);
        }

        tokens.Add(new Token(TokenKind.End, string.Empty, _text.Length));
        return tokens;
    }

    /// <summary>读取一个词；双引号内的内容（含空格）整体保留，<c>\"</c> 表示引号本身。</summary>
    private string ReadChunk(ref int i)
    {
        var builder = new System.Text.StringBuilder();

        while (i < _text.Length)
        {
            var c = _text[i];
            if (c == '"')
            {
                i++;
                while (i < _text.Length)
                {
                    if (_text[i] == '\\' && i + 1 < _text.Length)
                    {
                        builder.Append(_text[i + 1]);
                        i += 2;
                        continue;
                    }

                    if (_text[i] == '"')
                    {
                        i++;
                        break;
                    }

                    builder.Append(_text[i]);
                    i++;
                }

                continue;
            }

            if (char.IsWhiteSpace(c) || c is '(' or ')' or '&' or '|') break;

            builder.Append(c);
            i++;
        }

        return builder.ToString();
    }

    /// <summary>把一个词拆成 字段 + 比较符/冒号 + 值。</summary>
    private void EmitChunk(List<Token> tokens, string chunk, int position)
    {
        foreach (var (name, field) in FieldNames)
        {
            if (!chunk.StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;

            var rest = chunk[name.Length..];
            if (rest.Length == 0) break;

            if (rest[0] == ':')
            {
                var value = rest[1..];
                if (value.Length == 0)
                {
                    throw new FilterParseException($"字段 '{name}' 后面缺少值", position + name.Length);
                }

                tokens.Add(new Token(TokenKind.Field, name, position));
                tokens.Add(new Token(TokenKind.Colon, ":", position + name.Length));
                tokens.Add(new Token(TokenKind.Value, value, position + name.Length + 1));
                return;
            }

            var op = MatchOperatorPrefix(rest);
            if (op is not null)
            {
                var value = rest[op.Length..];
                if (value.Length == 0)
                {
                    throw new FilterParseException($"比较符 '{op}' 后面缺少值", position + name.Length);
                }

                tokens.Add(new Token(TokenKind.Field, name, position));
                tokens.Add(new Token(TokenKind.Op, op, position + name.Length));
                tokens.Add(new Token(TokenKind.Value, value, position + name.Length + op.Length));
                return;
            }

            break;
        }

        tokens.Add(new Token(TokenKind.Value, chunk, position));
    }

    private static string? MatchOperatorPrefix(string text)
    {
        foreach (var op in new[] { "!~", "!=", ">=", "<=", "~", "=" })
        {
            if (text.StartsWith(op, StringComparison.Ordinal)) return op;
        }

        return null;
    }

    private enum TokenKind
    {
        End,
        LParen,
        RParen,
        And,
        Or,
        Not,
        Field,
        Colon,
        Op,
        Value,
    }

    private readonly record struct Token(TokenKind Kind, string Text, int Position);
}
