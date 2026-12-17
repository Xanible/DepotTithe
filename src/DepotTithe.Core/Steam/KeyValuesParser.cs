using System.Text;

namespace DepotTithe.Core.Steam;

public sealed record KeyValuesDiagnostic(string Message, int Line, int Column);

public sealed class KeyValuesNode
{
    private readonly List<KeyValuesNode> _children;

    public KeyValuesNode(string key, string value, int line, int column)
    {
        Key = key;
        Value = value;
        IsObject = false;
        Line = line;
        Column = column;
        _children = [];
    }

    public KeyValuesNode(string key, IEnumerable<KeyValuesNode> children, int line, int column)
    {
        Key = key;
        Value = null;
        IsObject = true;
        Line = line;
        Column = column;
        _children = children.ToList();
    }

    public string Key { get; }
    public string? Value { get; }
    public bool IsObject { get; }
    public int Line { get; }
    public int Column { get; }
    public IReadOnlyList<KeyValuesNode> Children => _children;

    public bool TryGetValue(string key, out string? value)
    {
        foreach (KeyValuesNode child in _children)
        {
            if (!child.IsObject && string.Equals(child.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                value = child.Value;
                return true;
            }
        }

        value = null;
        return false;
    }

    public bool TryGetChild(string key, out KeyValuesNode? childNode)
    {
        foreach (KeyValuesNode child in _children)
        {
            if (string.Equals(child.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                childNode = child;
                return true;
            }
        }

        childNode = null;
        return false;
    }

    public IEnumerable<KeyValuesNode> GetChildren(string key) =>
        _children.Where(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase));
}

public sealed record KeyValuesParseResult(
    KeyValuesNode? Root,
    IReadOnlyList<KeyValuesDiagnostic> Diagnostics)
{
    public bool Succeeded => Root is not null && Diagnostics.Count == 0;
}

public static class KeyValuesParser
{
    public const int MaxInputChars = 16 * 1024 * 1024;
    public const int MaxNestingDepth = 64;

    public static KeyValuesParseResult Parse(string input)
    {
        if (input is null)
        {
            return new KeyValuesParseResult(null, [new KeyValuesDiagnostic("Input is null.", 1, 1)]);
        }

        if (input.Length > MaxInputChars)
        {
            return new KeyValuesParseResult(
                null,
                [new KeyValuesDiagnostic($"Input exceeds maximum supported length of {MaxInputChars} characters.", 1, 1)]);
        }

        List<KeyValuesDiagnostic> diagnostics = [];
        List<Token> tokens = Tokenize(input, diagnostics);

        if (diagnostics.Count > 0)
        {
            return new KeyValuesParseResult(null, diagnostics);
        }

        int index = 0;
        List<KeyValuesNode> topLevelNodes = [];

        while (index < tokens.Count)
        {
            if (tokens[index].Kind == TokenKind.CloseBrace)
            {
                diagnostics.Add(new KeyValuesDiagnostic("Unexpected closing brace '}' at top level.", tokens[index].Line, tokens[index].Column));
                return new KeyValuesParseResult(null, diagnostics);
            }

            KeyValuesNode? node = ParsePair(tokens, ref index, depth: 0, diagnostics);
            if (node is null)
            {
                return new KeyValuesParseResult(null, diagnostics);
            }

            topLevelNodes.Add(node);
        }

        if (topLevelNodes.Count == 0)
        {
            diagnostics.Add(new KeyValuesDiagnostic("Document contains no KeyValues entries.", 1, 1));
            return new KeyValuesParseResult(null, diagnostics);
        }

        KeyValuesNode root = topLevelNodes.Count == 1
            ? topLevelNodes[0]
            : new KeyValuesNode("$root", topLevelNodes, 1, 1);

        return new KeyValuesParseResult(root, diagnostics);
    }

    private static KeyValuesNode? ParsePair(
        List<Token> tokens,
        ref int index,
        int depth,
        List<KeyValuesDiagnostic> diagnostics)
    {
        if (depth > MaxNestingDepth)
        {
            Token tok = tokens[Math.Min(index, tokens.Count - 1)];
            diagnostics.Add(new KeyValuesDiagnostic($"KeyValues nesting exceeds maximum depth ({MaxNestingDepth}).", tok.Line, tok.Column));
            return null;
        }

        Token keyToken = tokens[index];
        if (keyToken.Kind != TokenKind.String)
        {
            diagnostics.Add(new KeyValuesDiagnostic($"Expected key token, found '{keyToken.Text}'.", keyToken.Line, keyToken.Column));
            return null;
        }

        index++;
        if (index >= tokens.Count)
        {
            diagnostics.Add(new KeyValuesDiagnostic($"Unexpected end of input after key '{keyToken.Text}'.", keyToken.Line, keyToken.Column));
            return null;
        }

        Token valueToken = tokens[index];
        if (valueToken.Kind == TokenKind.String)
        {
            index++;
            // Optional platform conditional token like [$WIN32] or [!$OSX] after value
            if (index < tokens.Count && tokens[index].Kind == TokenKind.Conditional)
            {
                index++;
            }

            return new KeyValuesNode(keyToken.Text, valueToken.Text, keyToken.Line, keyToken.Column);
        }

        // Optional conditional token before opening brace
        if (valueToken.Kind == TokenKind.Conditional)
        {
            index++;
            if (index >= tokens.Count)
            {
                diagnostics.Add(new KeyValuesDiagnostic($"Unexpected end of input after conditional for key '{keyToken.Text}'.", valueToken.Line, valueToken.Column));
                return null;
            }

            valueToken = tokens[index];
        }

        if (valueToken.Kind != TokenKind.OpenBrace)
        {
            diagnostics.Add(new KeyValuesDiagnostic($"Expected string value or '{{' after key '{keyToken.Text}', found '{valueToken.Text}'.", valueToken.Line, valueToken.Column));
            return null;
        }

        index++; // consume '{'
        List<KeyValuesNode> children = [];

        while (index < tokens.Count)
        {
            if (tokens[index].Kind == TokenKind.CloseBrace)
            {
                index++; // consume '}'
                return new KeyValuesNode(keyToken.Text, children, keyToken.Line, keyToken.Column);
            }

            KeyValuesNode? child = ParsePair(tokens, ref index, depth + 1, diagnostics);
            if (child is null)
            {
                return null;
            }

            children.Add(child);
        }

        diagnostics.Add(new KeyValuesDiagnostic($"Unterminated object block for key '{keyToken.Text}'; missing '}}'.", keyToken.Line, keyToken.Column));
        return null;
    }

    private static List<Token> Tokenize(string input, List<KeyValuesDiagnostic> diagnostics)
    {
        List<Token> tokens = [];
        int pos = 0;
        int line = 1;
        int col = 1;

        if (input.Length > 0 && input[0] == '\uFEFF')
        {
            pos = 1;
            col = 2;
        }

        while (pos < input.Length)
        {
            char c = input[pos];

            if (c is ' ' or '\t' or '\r')
            {
                pos++;
                col++;
                continue;
            }

            if (c == '\n')
            {
                pos++;
                line++;
                col = 1;
                continue;
            }

            // Single-line comment // ...
            if (c == '/' && pos + 1 < input.Length && input[pos + 1] == '/')
            {
                pos += 2;
                col += 2;
                while (pos < input.Length && input[pos] != '\n')
                {
                    pos++;
                    col++;
                }

                continue;
            }

            if (c == '{')
            {
                tokens.Add(new Token(TokenKind.OpenBrace, "{", line, col));
                pos++;
                col++;
                continue;
            }

            if (c == '}')
            {
                tokens.Add(new Token(TokenKind.CloseBrace, "}", line, col));
                pos++;
                col++;
                continue;
            }

            if (c == '[')
            {
                int startLine = line;
                int startCol = col;
                int startPos = pos;
                pos++;
                col++;
                while (pos < input.Length && input[pos] != ']' && input[pos] != '\n')
                {
                    pos++;
                    col++;
                }

                if (pos >= input.Length || input[pos] != ']')
                {
                    diagnostics.Add(new KeyValuesDiagnostic("Unterminated conditional bracket '['.", startLine, startCol));
                    return tokens;
                }

                pos++;
                col++;
                tokens.Add(new Token(TokenKind.Conditional, input[startPos..pos], startLine, startCol));
                continue;
            }

            if (c == '"')
            {
                int startLine = line;
                int startCol = col;
                pos++; // skip opening quote
                col++;
                StringBuilder sb = new();
                bool terminated = false;

                while (pos < input.Length)
                {
                    char ch = input[pos];
                    if (ch == '"')
                    {
                        pos++;
                        col++;
                        terminated = true;
                        break;
                    }

                    if (ch == '\\' && pos + 1 < input.Length)
                    {
                        char next = input[pos + 1];
                        switch (next)
                        {
                            case '\\':
                                sb.Append('\\');
                                pos += 2;
                                col += 2;
                                continue;
                            case '"':
                                sb.Append('"');
                                pos += 2;
                                col += 2;
                                continue;
                            case 'n':
                                sb.Append('\n');
                                pos += 2;
                                col += 2;
                                continue;
                            case 'r':
                                sb.Append('\r');
                                pos += 2;
                                col += 2;
                                continue;
                            case 't':
                                sb.Append('\t');
                                pos += 2;
                                col += 2;
                                continue;
                            default:
                                // Preserve literal backslash for unescaped Windows path segments seen in non-standard VDF files.
                                sb.Append('\\');
                                pos++;
                                col++;
                                continue;
                        }
                    }

                    if (ch == '\n')
                    {
                        line++;
                        col = 1;
                    }
                    else
                    {
                        col++;
                    }

                    sb.Append(ch);
                    pos++;
                }

                if (!terminated)
                {
                    diagnostics.Add(new KeyValuesDiagnostic("Unterminated quoted string.", startLine, startCol));
                    return tokens;
                }

                tokens.Add(new Token(TokenKind.String, sb.ToString(), startLine, startCol));
                continue;
            }

            // Unquoted token
            {
                int startLine = line;
                int startCol = col;
                StringBuilder sb = new();
                while (pos < input.Length)
                {
                    char ch = input[pos];
                    if (char.IsWhiteSpace(ch) || ch is '{' or '}' or '"' or '[' or ']')
                    {
                        break;
                    }

                    if (ch == '/' && pos + 1 < input.Length && input[pos + 1] == '/')
                    {
                        break;
                    }

                    sb.Append(ch);
                    pos++;
                    col++;
                }

                tokens.Add(new Token(TokenKind.String, sb.ToString(), startLine, startCol));
            }
        }

        return tokens;
    }

    private enum TokenKind
    {
        String,
        OpenBrace,
        CloseBrace,
        Conditional,
    }

    private readonly record struct Token(TokenKind Kind, string Text, int Line, int Column);
}
