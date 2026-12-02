using System.Globalization;
using System.Text;

namespace CarpaNet.Spaces.Http;

// A token bare item (RFC 8941 §3.3.4)
internal sealed class SfToken : IEquatable<SfToken>
{
    public SfToken(string value) => Value = value;

    public string Value { get; }

    public bool Equals(SfToken? other) => other != null && other.Value == Value;

    public override bool Equals(object? obj) => obj is SfToken other && Equals(other);

    public override int GetHashCode() => Value.GetHashCode();

    public override string ToString() => Value;
}

// Ordered map with overwrite-in-place, as RFC 8941 specifies for duplicate keys
internal class SfOrderedMap<T>
{
    private readonly List<KeyValuePair<string, T>> _entries = new();

    public int Count => _entries.Count;

    public IReadOnlyList<KeyValuePair<string, T>> Entries => _entries;

    public void Set(string key, T value)
    {
        for (var i = 0; i < _entries.Count; i++)
        {
            if (_entries[i].Key == key)
            {
                _entries[i] = new KeyValuePair<string, T>(key, value);
                return;
            }
        }

        _entries.Add(new KeyValuePair<string, T>(key, value));
    }

    public bool TryGet(string key, out T value)
    {
        foreach (var entry in _entries)
        {
            if (entry.Key == key)
            {
                value = entry.Value;
                return true;
            }
        }

        value = default!;
        return false;
    }

    public bool Has(string key) => TryGet(key, out _);
}

// Bare values are long, decimal, string, SfToken, byte[] or bool
internal sealed class SfParameters : SfOrderedMap<object>
{
    public static SfParameters Of(params (string Key, object Value)[] entries)
    {
        var p = new SfParameters();
        foreach (var (key, value) in entries)
        {
            p.Set(key, value);
        }

        return p;
    }

    public string? GetString(string key) => TryGet(key, out var value) ? value as string : null;
}

internal abstract class SfMember
{
    protected SfMember(SfParameters parameters) => Parameters = parameters;

    public SfParameters Parameters { get; }
}

internal sealed class SfItem : SfMember
{
    public SfItem(object value, SfParameters? parameters = null)
        : base(parameters ?? new SfParameters())
    {
        Value = value;
    }

    public object Value { get; }
}

internal sealed class SfInnerList : SfMember
{
    public SfInnerList(IReadOnlyList<SfItem> items, SfParameters? parameters = null)
        : base(parameters ?? new SfParameters())
    {
        Items = items;
    }

    public IReadOnlyList<SfItem> Items { get; }
}

internal sealed class SfDictionary : SfOrderedMap<SfMember>
{
}

internal sealed class StructuredFieldException : FormatException
{
    public StructuredFieldException(string message)
        : base(message)
    {
    }
}

// RFC 8941 structured field values: the parts the space protocol uses
internal static class StructuredFields
{
    public static SfDictionary ParseDictionary(string input)
    {
        var p = new Parser(input);
        p.SkipSp();
        var dict = new SfDictionary();
        while (!p.End)
        {
            var key = p.ParseKey();
            SfMember member;
            if (p.Peek == '=')
            {
                p.Pos++;
                member = p.ParseItemOrInnerList();
            }
            else
            {
                member = new SfItem(true, p.ParseParameters());
            }

            dict.Set(key, member);
            p.SkipOws();
            if (p.End)
            {
                break;
            }

            if (p.Peek != ',')
            {
                throw new StructuredFieldException("Expected ',' in dictionary.");
            }

            p.Pos++;
            p.SkipOws();
            if (p.End)
            {
                throw new StructuredFieldException("Trailing ',' in dictionary.");
            }
        }

        return dict;
    }

    public static SfItem ParseItem(string input)
    {
        var p = new Parser(input);
        p.SkipSp();
        var item = p.ParseItem();
        p.SkipSp();
        if (!p.End)
        {
            throw new StructuredFieldException("Unexpected characters after item.");
        }

        return item;
    }

    public static string SerializeDictionary(SfDictionary dict)
    {
        var sb = new StringBuilder();
        foreach (var entry in dict.Entries)
        {
            if (sb.Length > 0)
            {
                sb.Append(", ");
            }

            sb.Append(SerializeKey(entry.Key));
            if (entry.Value is SfItem item && item.Value is true)
            {
                AppendParameters(sb, item.Parameters);
            }
            else
            {
                sb.Append('=');
                AppendMember(sb, entry.Value);
            }
        }

        return sb.ToString();
    }

    public static string SerializeInnerList(SfInnerList list)
    {
        var sb = new StringBuilder();
        AppendInnerList(sb, list);
        return sb.ToString();
    }

    public static string SerializeItem(SfItem item)
    {
        var sb = new StringBuilder();
        AppendItem(sb, item);
        return sb.ToString();
    }

    private static void AppendMember(StringBuilder sb, SfMember member)
    {
        if (member is SfInnerList list)
        {
            AppendInnerList(sb, list);
        }
        else
        {
            AppendItem(sb, (SfItem)member);
        }
    }

    private static void AppendInnerList(StringBuilder sb, SfInnerList list)
    {
        sb.Append('(');
        for (var i = 0; i < list.Items.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(' ');
            }

            AppendItem(sb, list.Items[i]);
        }

        sb.Append(')');
        AppendParameters(sb, list.Parameters);
    }

    private static void AppendItem(StringBuilder sb, SfItem item)
    {
        AppendBareItem(sb, item.Value);
        AppendParameters(sb, item.Parameters);
    }

    private static void AppendParameters(StringBuilder sb, SfParameters parameters)
    {
        foreach (var entry in parameters.Entries)
        {
            sb.Append(';').Append(SerializeKey(entry.Key));
            if (entry.Value is not true)
            {
                sb.Append('=');
                AppendBareItem(sb, entry.Value);
            }
        }
    }

    private static string SerializeKey(string key)
    {
        if (key.Length == 0 || !(IsLcAlpha(key[0]) || key[0] == '*'))
        {
            throw new StructuredFieldException($"Invalid key: {key}");
        }

        foreach (var c in key)
        {
            if (!IsKeyChar(c))
            {
                throw new StructuredFieldException($"Invalid key: {key}");
            }
        }

        return key;
    }

    private static void AppendBareItem(StringBuilder sb, object value)
    {
        switch (value)
        {
            case long l:
                if (l > 999_999_999_999_999 || l < -999_999_999_999_999)
                {
                    throw new StructuredFieldException("Integer out of range.");
                }

                sb.Append(l.ToString(CultureInfo.InvariantCulture));
                break;
            case int i:
                AppendBareItem(sb, (long)i);
                break;
            case decimal d:
                var rounded = Math.Round(d, 3, MidpointRounding.ToEven);
                var text = rounded.ToString("0.0##", CultureInfo.InvariantCulture);
                if (text.IndexOf('.') > 13 + (rounded < 0 ? 1 : 0))
                {
                    throw new StructuredFieldException("Decimal out of range.");
                }

                sb.Append(text);
                break;
            case string s:
                sb.Append('"');
                foreach (var c in s)
                {
                    if (c < 0x20 || c > 0x7e)
                    {
                        throw new StructuredFieldException("Invalid character in string.");
                    }

                    if (c == '"' || c == '\\')
                    {
                        sb.Append('\\');
                    }

                    sb.Append(c);
                }

                sb.Append('"');
                break;
            case SfToken token:
                sb.Append(token.Value);
                break;
            case byte[] bytes:
                sb.Append(':').Append(Convert.ToBase64String(bytes)).Append(':');
                break;
            case bool b:
                sb.Append(b ? "?1" : "?0");
                break;
            default:
                throw new StructuredFieldException($"Unsupported bare item: {value?.GetType().Name}");
        }
    }

    private static bool IsLcAlpha(char c) => c >= 'a' && c <= 'z';

    private static bool IsAlpha(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

    private static bool IsDigit(char c) => c >= '0' && c <= '9';

    private static bool IsKeyChar(char c) => IsLcAlpha(c) || IsDigit(c) || c == '_' || c == '-' || c == '.' || c == '*';

    private static bool IsTChar(char c) =>
        IsAlpha(c) || IsDigit(c) || "!#$%&'*+-.^_`|~".IndexOf(c) >= 0;

    private sealed class Parser
    {
        private readonly string _input;

        public Parser(string input)
        {
            _input = input;
        }

        public int Pos { get; set; }

        public bool End => Pos >= _input.Length;

        public char Peek => End ? '\0' : _input[Pos];

        public void SkipSp()
        {
            while (!End && _input[Pos] == ' ')
            {
                Pos++;
            }
        }

        public void SkipOws()
        {
            while (!End && (_input[Pos] == ' ' || _input[Pos] == '\t'))
            {
                Pos++;
            }
        }

        public string ParseKey()
        {
            if (End || !(IsLcAlpha(Peek) || Peek == '*'))
            {
                throw new StructuredFieldException("Invalid key.");
            }

            var start = Pos;
            while (!End && IsKeyChar(Peek))
            {
                Pos++;
            }

            return _input.Substring(start, Pos - start);
        }

        public SfMember ParseItemOrInnerList() => Peek == '(' ? ParseInnerList() : ParseItem();

        public SfInnerList ParseInnerList()
        {
            Pos++;
            var items = new List<SfItem>();
            while (!End)
            {
                SkipSp();
                if (Peek == ')')
                {
                    Pos++;
                    return new SfInnerList(items, ParseParameters());
                }

                items.Add(ParseItem());
                if (Peek != ' ' && Peek != ')')
                {
                    throw new StructuredFieldException("Invalid inner list.");
                }
            }

            throw new StructuredFieldException("Unterminated inner list.");
        }

        public SfItem ParseItem()
        {
            var value = ParseBareItem();
            return new SfItem(value, ParseParameters());
        }

        public SfParameters ParseParameters()
        {
            var parameters = new SfParameters();
            while (Peek == ';')
            {
                Pos++;
                SkipSp();
                var key = ParseKey();
                object value = true;
                if (Peek == '=')
                {
                    Pos++;
                    value = ParseBareItem();
                }

                parameters.Set(key, value);
            }

            return parameters;
        }

        private object ParseBareItem()
        {
            var c = Peek;
            if (c == '-' || IsDigit(c))
            {
                return ParseNumber();
            }

            if (c == '"')
            {
                return ParseString();
            }

            if (c == '*' || IsAlpha(c))
            {
                return ParseToken();
            }

            if (c == ':')
            {
                return ParseByteSequence();
            }

            if (c == '?')
            {
                return ParseBoolean();
            }

            throw new StructuredFieldException("Invalid bare item.");
        }

        private object ParseNumber()
        {
            var start = Pos;
            if (Peek == '-')
            {
                Pos++;
            }

            if (End || !IsDigit(Peek))
            {
                throw new StructuredFieldException("Invalid number.");
            }

            var isDecimal = false;
            var digitsStart = Pos;
            while (!End)
            {
                var c = Peek;
                if (IsDigit(c))
                {
                    Pos++;
                }
                else if (!isDecimal && c == '.')
                {
                    if (Pos - digitsStart > 12)
                    {
                        throw new StructuredFieldException("Invalid decimal.");
                    }

                    isDecimal = true;
                    Pos++;
                }
                else
                {
                    break;
                }

                if (!isDecimal && Pos - digitsStart > 15)
                {
                    throw new StructuredFieldException("Integer too long.");
                }

                if (isDecimal && Pos - digitsStart > 16)
                {
                    throw new StructuredFieldException("Decimal too long.");
                }
            }

            var text = _input.Substring(start, Pos - start);
            if (!isDecimal)
            {
                return long.Parse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            }

            var fraction = text.Length - text.IndexOf('.') - 1;
            if (fraction < 1 || fraction > 3)
            {
                throw new StructuredFieldException("Invalid decimal fraction.");
            }

            return decimal.Parse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        }

        private string ParseString()
        {
            Pos++;
            var sb = new StringBuilder();
            while (!End)
            {
                var c = _input[Pos++];
                if (c == '\\')
                {
                    if (End)
                    {
                        throw new StructuredFieldException("Invalid escape.");
                    }

                    var next = _input[Pos++];
                    if (next != '"' && next != '\\')
                    {
                        throw new StructuredFieldException("Invalid escape.");
                    }

                    sb.Append(next);
                }
                else if (c == '"')
                {
                    return sb.ToString();
                }
                else if (c < 0x20 || c > 0x7e)
                {
                    throw new StructuredFieldException("Invalid character in string.");
                }
                else
                {
                    sb.Append(c);
                }
            }

            throw new StructuredFieldException("Unterminated string.");
        }

        private SfToken ParseToken()
        {
            var start = Pos;
            Pos++;
            while (!End && (IsTChar(Peek) || Peek == ':' || Peek == '/'))
            {
                Pos++;
            }

            return new SfToken(_input.Substring(start, Pos - start));
        }

        private byte[] ParseByteSequence()
        {
            Pos++;
            var end = _input.IndexOf(':', Pos);
            if (end < 0)
            {
                throw new StructuredFieldException("Unterminated byte sequence.");
            }

            var text = _input.Substring(Pos, end - Pos);
            Pos = end + 1;
            foreach (var c in text)
            {
                if (!(IsAlpha(c) || IsDigit(c) || c == '+' || c == '/' || c == '='))
                {
                    throw new StructuredFieldException("Invalid byte sequence.");
                }
            }

            try
            {
                return Internal.Bytes.FromBase64Lenient(text);
            }
            catch (FormatException)
            {
                throw new StructuredFieldException("Invalid byte sequence.");
            }
        }

        private bool ParseBoolean()
        {
            Pos++;
            var c = Peek;
            Pos++;
            return c switch
            {
                '1' => true,
                '0' => false,
                _ => throw new StructuredFieldException("Invalid boolean."),
            };
        }
    }
}
