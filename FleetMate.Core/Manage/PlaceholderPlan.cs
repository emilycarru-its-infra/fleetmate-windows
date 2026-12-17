using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FleetMate.Core.Models.Manage;

namespace FleetMate.Core.Manage;

/// <summary>
/// How a saved command takes values. A <c>&lt;PLACEHOLDER&gt;</c> is replaced by
/// its value written as a PowerShell single-quoted literal, so a value is always
/// data: nothing in it can end the string, expand, or start another command.
/// Inside single quotes only a quote character is special, and every one of
/// them (the ASCII apostrophe and the four typographic single quotes that
/// PowerShell also reads as quotes) is doubled.
///
/// A value with a line break, a control character or any other invisible
/// character is refused. So is a template where a placeholder sits somewhere
/// the quoting cannot be reasoned about: inside a quoted string (unless the
/// string is nothing but the placeholder, which stands for the value either
/// way), a here-string, a comment, a script block or glued to other text.
/// Those templates are refused whole rather than guessed at.
/// </summary>
public sealed class PlaceholderPlan
{
    public const int MaxValueLength = 1024;

    private static readonly Regex Token = new(@"<([A-Z][A-Z0-9_]*)>", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly string _text;
    private readonly IReadOnlyList<Slot> _slots;

    private readonly record struct Slot(int Start, int Length, string Token);

    private PlaceholderPlan(string text, IReadOnlyList<Slot> slots)
    {
        _text = text;
        _slots = slots;
        Placeholders = slots.Select(s => s.Token).Distinct().ToList();
    }

    /// <summary>Each distinct placeholder, in the order it first appears.</summary>
    public IReadOnlyList<string> Placeholders { get; }

    public bool HasPlaceholders => _slots.Count > 0;

    /// <summary>
    /// Reads the template. False with a reason when a placeholder sits where it
    /// cannot be filled safely; a template with no placeholders always reads.
    /// </summary>
    public static bool TryParse(string template, out PlaceholderPlan plan, out string? refusal)
    {
        template ??= "";
        plan = new PlaceholderPlan(template, Array.Empty<Slot>());
        refusal = null;
        var tokens = Token.Matches(template).Count;
        if (tokens == 0) return true;

        var scan = new Scan(template);
        scan.Code(stopAt: null, refused: null);
        refusal = scan.Refusal;
        if (refusal == null && scan.Slots.Count != tokens)
            refusal = "This command can't take values: its placeholders could not be matched to the text around them.";
        if (refusal != null) return false;
        plan = new PlaceholderPlan(template, scan.Slots);
        return true;
    }

    /// <summary>A placeholder whose value is secret: entered masked, shown as a mark and kept out of the history.</summary>
    public static bool IsHidden(string placeholder)
    {
        if (PlaceholderTemplate.IsSensitive(placeholder)) return true;
        var words = placeholder.Trim('<', '>').ToUpperInvariant().Split('_', '-');
        return words.Any(w => w is "PASS" or "PASSWD" or "PASSCODE" or "PASSPHRASE" or "PWD" or "PSK" or "OTP" or "PIN" or "KEY" or "CRED" or "CREDENTIAL" or "CREDENTIALS" or "AUTH" or "PRIVATE");
    }

    public bool HasHidden => Placeholders.Any(IsHidden);

    /// <summary>Why <paramref name="value"/> may not be used for any placeholder, or null.</summary>
    public static string? RefuseValue(string placeholder, string? value)
    {
        var name = placeholder;
        if (string.IsNullOrWhiteSpace(value)) return $"A value for {name} is missing.";
        if (value.Length > MaxValueLength) return $"The value for {name} is longer than {MaxValueLength} characters.";
        foreach (var rune in value.EnumerateRunes())
        {
            switch (Rune.GetUnicodeCategory(rune))
            {
                case UnicodeCategory.Control:
                case UnicodeCategory.LineSeparator:
                case UnicodeCategory.ParagraphSeparator:
                case UnicodeCategory.Format:
                case UnicodeCategory.PrivateUse:
                case UnicodeCategory.OtherNotAssigned:
                case UnicodeCategory.Surrogate:
                    return $"The value for {name} has a line break or a control or invisible character, which a command cannot take.";
            }
        }
        return null;
    }

    public bool IsComplete(IReadOnlyDictionary<string, string> values) =>
        Placeholders.All(p => values.TryGetValue(p, out var v) && RefuseValue(p, v) == null);

    /// <summary>A value as one PowerShell single-quoted literal.</summary>
    public static string Quote(string value)
    {
        var sb = new StringBuilder(value.Length + 2).Append('\'');
        foreach (var c in value)
        {
            sb.Append(c);
            if (IsSingleQuote(c)) sb.Append(c);
        }
        return sb.Append('\'').ToString();
    }

    /// <summary>The value a PowerShell single-quoted literal stands for, or null when it is not exactly one literal.</summary>
    internal static string? Unquote(string literal)
    {
        if (literal.Length < 2 || !IsSingleQuote(literal[0]) || !IsSingleQuote(literal[^1])) return null;
        var sb = new StringBuilder();
        for (var i = 1; i < literal.Length - 1; i++)
        {
            var c = literal[i];
            if (IsSingleQuote(c))
            {
                if (i + 1 >= literal.Length - 1 || !IsSingleQuote(literal[i + 1])) return null;
                i++;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>
    /// The command with every value in place, as parts: the text that is sent,
    /// with each hidden value marked, or the reason a value was refused.
    /// </summary>
    public bool TryFill(IReadOnlyDictionary<string, string> values, out IReadOnlyList<ScriptPart> parts, out string? refusal)
    {
        var result = new List<ScriptPart>();
        parts = result;
        refusal = null;
        var at = 0;
        foreach (var slot in _slots)
        {
            values.TryGetValue(slot.Token, out var value);
            if (RefuseValue(slot.Token, value) is { } reason) { refusal = reason; return false; }
            var literal = Quote(value!);
            if (Unquote(literal) != value)
            {
                refusal = $"The value for {slot.Token} did not read back as written, so it was not used.";
                return false;
            }
            if (slot.Start > at) result.Add(new ScriptPart(_text[at..slot.Start]));
            result.Add(new ScriptPart(literal, Hidden: IsHidden(slot.Token)));
            at = slot.Start + slot.Length;
        }
        if (at < _text.Length) result.Add(new ScriptPart(_text[at..]));
        return true;
    }

    /// <summary>
    /// The command for the prompt's preview: filled values quoted, hidden values
    /// as the mark, anything not yet acceptable left as the placeholder.
    /// </summary>
    public string Preview(IReadOnlyDictionary<string, string> values)
    {
        var sb = new StringBuilder();
        var at = 0;
        foreach (var slot in _slots)
        {
            sb.Append(_text, at, slot.Start - at);
            values.TryGetValue(slot.Token, out var value);
            sb.Append(RefuseValue(slot.Token, value) != null ? slot.Token : IsHidden(slot.Token) ? ConfirmedRun.HiddenMark : Quote(value!));
            at = slot.Start + slot.Length;
        }
        sb.Append(_text, at, _text.Length - at);
        return sb.ToString();
    }

    // PowerShell reads all of these as a single quote, and a quote of one kind can close a string opened with another.
    private static bool IsSingleQuote(char c) => c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B';
    private static bool IsDoubleQuote(char c) => c is '"' or '\u201C' or '\u201D' or '\u201E';

    /// <summary>A small PowerShell lexer: just enough to know where a placeholder sits.</summary>
    private sealed class Scan(string s)
    {
        private int _i;
        public List<Slot> Slots { get; } = new();
        public string? Refusal { get; private set; }

        private void Refuse(string where) =>
            Refusal ??= $"This command can't take values: a placeholder is {where}, where it cannot be filled in safely. Put the placeholder on its own as a whole argument.";

        private bool TokenIn(int from, int to) => to > from && Token.Match(s, from, to - from).Success;

        private void Skipped(int from, int to, string where)
        {
            if (TokenIn(from, to)) Refuse(where);
        }

        /// <summary>
        /// Reads code up to the end, or up to the unmatched closing parenthesis
        /// when reading a sub-expression. <paramref name="refused"/> names the
        /// kind of place when everything read is inside one that refuses placeholders.
        /// </summary>
        public void Code(char? stopAt, string? refused)
        {
            var braces = new Stack<bool>();
            var parens = 0;
            while (_i < s.Length && Refusal == null)
            {
                var c = s[_i];
                if (c == '`') { _i += 2; continue; }
                if (stopAt == ')' && c == ')' && parens == 0) return;
                if (c == '(') { parens++; _i++; continue; }
                if (c == ')') { parens--; _i++; continue; }

                if (IsSingleQuote(c)) { Quoted(refused, braces, single: true); continue; }
                if (IsDoubleQuote(c)) { Quoted(refused, braces, single: false); continue; }

                if (c == '@' && _i + 1 < s.Length && (s[_i + 1] == '\'' || s[_i + 1] == '"') && HereString()) continue;

                if (c == '<' && _i + 1 < s.Length && s[_i + 1] == '#')
                {
                    var end = s.IndexOf("#>", _i + 2, StringComparison.Ordinal);
                    if (end < 0) { Refuse("in a comment that is never closed"); return; }
                    Skipped(_i, end + 2, "inside a comment");
                    _i = end + 2;
                    continue;
                }

                if (c == '#' && (_i == 0 || char.IsWhiteSpace(s[_i - 1]) || ";(){}|,=".Contains(s[_i - 1])))
                {
                    var end = s.IndexOf('\n', _i);
                    end = end < 0 ? s.Length : end;
                    Skipped(_i, end, "inside a comment");
                    _i = end;
                    continue;
                }

                if (c == '{')
                {
                    var prev = _i > 0 ? s[_i - 1] : ' ';
                    if (prev == '$')
                    {
                        var end = s.IndexOf('}', _i);
                        if (end < 0) { Refuse("in a braced variable name that is never closed"); return; }
                        Skipped(_i, end, "inside a braced variable name");
                        _i = end + 1;
                        continue;
                    }
                    braces.Push(prev != '@');
                    _i++;
                    continue;
                }
                if (c == '}') { if (braces.Count > 0) braces.Pop(); _i++; continue; }

                if (c == '<')
                {
                    var m = Token.Match(s, _i);
                    if (m.Success && m.Index == _i)
                    {
                        Bare(m, refused, braces.Contains(true));
                        continue;
                    }
                }
                _i++;
            }
        }

        private void Bare(Match m, string? refused, bool inBlock)
        {
            if (refused != null) { Refuse(refused); return; }
            if (inBlock) { Refuse("inside a script block"); return; }
            var before = m.Index == 0 ? ' ' : s[m.Index - 1];
            var afterAt = m.Index + m.Length;
            var after = afterAt >= s.Length ? ' ' : s[afterAt];
            if (!(char.IsWhiteSpace(before) || "(,=;|:".Contains(before)) || !(char.IsWhiteSpace(after) || "),;|".Contains(after)))
            {
                Refuse("joined to other text");
                return;
            }
            Slots.Add(new Slot(m.Index, m.Length, m.Value));
            _i = afterAt;
        }

        private void Quoted(string? refused, Stack<bool> braces, bool single)
        {
            var start = _i++;
            while (true)
            {
                if (_i >= s.Length) { Refuse("in a quoted string that is never closed"); return; }
                var c = s[_i];
                if (!single && c == '`') { _i += 2; continue; }
                if (single ? IsSingleQuote(c) : IsDoubleQuote(c))
                {
                    var doubled = _i + 1 < s.Length && (single ? IsSingleQuote(s[_i + 1]) : IsDoubleQuote(s[_i + 1]));
                    if (doubled) { _i += 2; continue; }
                    break;
                }
                if (!single && c == '$' && _i + 1 < s.Length && s[_i + 1] == '(')
                {
                    _i += 2;
                    Code(')', "inside a quoted string");
                    if (Refusal != null) return;
                    if (_i >= s.Length) { Refuse("in a quoted string that is never closed"); return; }
                    _i++;
                    continue;
                }
                _i++;
            }
            var end = _i + 1;
            var inner = s.Substring(start + 1, _i - start - 1);
            _i = end;
            var whole = Token.Match(inner);
            if (whole.Success && whole.Index == 0 && whole.Length == inner.Length)
            {
                // A string that is only the placeholder stands for the value either way: the quotes are replaced.
                if (refused != null) Refuse(refused);
                else if (braces.Contains(true)) Refuse("inside a script block");
                else Slots.Add(new Slot(start, end - start, whole.Value));
                return;
            }
            Skipped(start, end, single ? "inside a quoted string" : "inside a double-quoted string");
        }

        private bool HereString()
        {
            var quote = s[_i + 1];
            var j = _i + 2;
            while (j < s.Length && (s[j] == ' ' || s[j] == '\t')) j++;
            if (j >= s.Length || (s[j] != '\n' && s[j] != '\r')) return false;
            var close = s.IndexOf("\n" + quote + "@", j, StringComparison.Ordinal);
            if (close < 0) { Refuse("in a here-string that is never closed"); return true; }
            Skipped(_i, close + 3, "inside a here-string");
            _i = close + 3;
            return true;
        }
    }
}
