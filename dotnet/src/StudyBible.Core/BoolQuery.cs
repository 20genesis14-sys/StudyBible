using System;
using System.Collections.Generic;
using System.Text;

namespace StudyBible.Core;

/// <summary>
/// Boolean query syntax (OQ 112, owner decision 22 Dec): space-separated words are ANDed,
/// <c>AND</c>/<c>OR</c>/<c>NOT</c> are operators, a leading <c>-</c> negates a term or group,
/// parentheses group, and "quoted text" is an exact phrase whose content is never parsed
/// for operators (<c>\"</c> embeds a quote) — the JW Library behavior. Syntax errors never
/// throw: the parse result carries a human-readable error and the search answers empty.
/// </summary>
public static partial class SearchQuery
{
    public enum BoolNodeKind
    {
        Term,
        And,
        Or,
        Not,
    }

    /// <summary>One node of a parsed boolean query tree.</summary>
    public sealed class BoolNode
    {
        public BoolNodeKind Kind { get; private init; }
        public SearchTerm Term { get; private init; }
        public List<BoolNode> Children { get; } = new();
        public BoolNode? Child { get; private init; }

        public static BoolNode Leaf(SearchTerm term) => new() { Kind = BoolNodeKind.Term, Term = term };

        public static BoolNode AndOf(IEnumerable<BoolNode> children)
        {
            var node = new BoolNode { Kind = BoolNodeKind.And };
            node.Children.AddRange(children);
            return node;
        }

        public static BoolNode OrOf(IEnumerable<BoolNode> children)
        {
            var node = new BoolNode { Kind = BoolNodeKind.Or };
            node.Children.AddRange(children);
            return node;
        }

        public static BoolNode Negate(BoolNode child) => new() { Kind = BoolNodeKind.Not, Child = child };
    }

    /// <summary>Result of parsing a boolean query: either the root node or a human-readable error.</summary>
    public readonly record struct BoolQuery(BoolNode? Root, string? Error)
    {
        public bool Ok => Root != null && Error == null;
    }

    private enum BoolTokKind
    {
        Word,
        Phrase,
        And,
        Or,
        Not,
        Minus,
        LParen,
        RParen,
    }

    private readonly struct BoolTok
    {
        public BoolTokKind Kind { get; init; }
        public string Text { get; init; }
    }

    private static List<BoolTok>? BoolTokenize(string query, out string? error)
    {
        var tokens = new List<BoolTok>();
        error = null;
        var i = 0;
        while (i < query.Length)
        {
            var c = query[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }
            if (c == '(')
            {
                tokens.Add(new BoolTok { Kind = BoolTokKind.LParen });
                i++;
                continue;
            }
            if (c == ')')
            {
                tokens.Add(new BoolTok { Kind = BoolTokKind.RParen });
                i++;
                continue;
            }
            if (c == '-')
            {
                tokens.Add(new BoolTok { Kind = BoolTokKind.Minus });
                i++;
                continue;
            }
            if (c == '"')
            {
                i++;
                var buf = new StringBuilder();
                var closed = false;
                while (i < query.Length)
                {
                    if (query[i] == '\\' && i + 1 < query.Length && query[i + 1] == '"')
                    {
                        buf.Append('"');
                        i += 2;
                        continue;
                    }
                    if (query[i] == '"')
                    {
                        closed = true;
                        i++;
                        break;
                    }
                    buf.Append(query[i]);
                    i++;
                }
                if (!closed)
                {
                    error = "search: unterminated quote";
                    return null;
                }
                tokens.Add(new BoolTok { Kind = BoolTokKind.Phrase, Text = buf.ToString() });
                continue;
            }
            var tok = new StringBuilder();
            while (i < query.Length && !char.IsWhiteSpace(query[i]) && query[i] != '(' && query[i] != ')' && query[i] != '"')
            {
                tok.Append(query[i]);
                i++;
            }
            var word = tok.ToString();
            var kind = word switch
            {
                "AND" => BoolTokKind.And,
                "OR" => BoolTokKind.Or,
                "NOT" => BoolTokKind.Not,
                _ => BoolTokKind.Word,
            };
            tokens.Add(new BoolTok { Kind = kind, Text = kind == BoolTokKind.Word ? word : string.Empty });
        }
        return tokens;
    }

    /// <summary>Parse a boolean query; errors are reported, never thrown.</summary>
    public static BoolQuery ParseBoolean(string query)
    {
        var tokens = BoolTokenize(query, out var error);
        if (error != null)
        {
            return new BoolQuery(null, error);
        }
        if (tokens == null || tokens.Count == 0)
        {
            return new BoolQuery(null, null);
        }
        var pos = 0;
        var node = ParseOr(tokens, ref pos, 0, out error);
        if (error != null)
        {
            return new BoolQuery(null, error);
        }
        if (pos < tokens.Count)
        {
            return new BoolQuery(null, tokens[pos].Kind switch
            {
                BoolTokKind.RParen => "search: unexpected closing parenthesis",
                BoolTokKind.And => "search: unexpected AND",
                BoolTokKind.Or => "search: unexpected OR",
                _ => "search: unexpected operator",
            });
        }
        if (node == null)
        {
            return new BoolQuery(null, null);
        }
        return new BoolQuery(node, null);
    }

    /// <summary>Depth cap of the boolean parser: nesting past it is a syntax error, never
    /// a stack overflow — every parenthesis or NOT/`-` step consumes one level, so the tree
    /// stays shallow enough for the recursive compile/eval walks.</summary>
    private const int MaxBoolDepth = 128;

    private static BoolNode? ParseOr(List<BoolTok> tokens, ref int pos, int depth, out string? error)
    {
        var left = ParseAnd(tokens, ref pos, depth, out error);
        if (error != null || left == null)
        {
            return null;
        }
        var parts = new List<BoolNode> { left };
        while (pos < tokens.Count && tokens[pos].Kind == BoolTokKind.Or)
        {
            pos++;
            var right = ParseAnd(tokens, ref pos, depth, out error);
            if (error != null)
            {
                return null;
            }
            if (right == null)
            {
                error = "search: missing term after OR";
                return null;
            }
            parts.Add(right);
        }
        return parts.Count == 1 ? left : BoolNode.OrOf(parts);
    }

    private static bool StartsUnary(BoolTokKind kind) =>
        kind is BoolTokKind.Word or BoolTokKind.Phrase or BoolTokKind.Minus or BoolTokKind.Not or BoolTokKind.LParen;

    private static BoolNode? ParseAnd(List<BoolTok> tokens, ref int pos, int depth, out string? error)
    {
        error = null;
        var parts = new List<BoolNode>();
        while (pos < tokens.Count)
        {
            if (!StartsUnary(tokens[pos].Kind))
            {
                break;
            }
            var node = ParseUnary(tokens, ref pos, depth, out error);
            if (error != null)
            {
                return null;
            }
            if (node == null)
            {
                break;
            }
            parts.Add(node);
            if (pos < tokens.Count && tokens[pos].Kind == BoolTokKind.And)
            {
                pos++;
                if (pos >= tokens.Count || !StartsUnary(tokens[pos].Kind))
                {
                    error = "search: missing term after AND";
                    return null;
                }
            }
        }
        if (parts.Count == 0)
        {
            return null;
        }
        return parts.Count == 1 ? parts[0] : BoolNode.AndOf(parts);
    }

    private static BoolNode? ParseUnary(List<BoolTok> tokens, ref int pos, int depth, out string? error)
    {
        error = null;
        if (pos < tokens.Count && tokens[pos].Kind is BoolTokKind.Not or BoolTokKind.Minus)
        {
            if (depth >= MaxBoolDepth)
            {
                error = "search: query nested too deeply";
                return null;
            }
            pos++;
            var inner = ParseUnary(tokens, ref pos, depth + 1, out error);
            if (error != null)
            {
                return null;
            }
            if (inner == null)
            {
                error = "search: missing term after NOT";
                return null;
            }
            return BoolNode.Negate(inner);
        }
        return ParsePrimary(tokens, ref pos, depth, out error);
    }

    private static BoolNode? ParsePrimary(List<BoolTok> tokens, ref int pos, int depth, out string? error)
    {
        error = null;
        if (pos >= tokens.Count)
        {
            return null;
        }
        var tok = tokens[pos];
        if (tok.Kind == BoolTokKind.LParen)
        {
            pos++;
            if (pos < tokens.Count && tokens[pos].Kind == BoolTokKind.RParen)
            {
                error = "search: empty parentheses";
                return null;
            }
            if (depth >= MaxBoolDepth)
            {
                error = "search: query nested too deeply";
                return null;
            }
            var inner = ParseOr(tokens, ref pos, depth + 1, out error);
            if (error != null)
            {
                return null;
            }
            if (inner == null)
            {
                error = "search: empty parentheses";
                return null;
            }
            if (pos >= tokens.Count || tokens[pos].Kind != BoolTokKind.RParen)
            {
                error = "search: unbalanced parenthesis";
                return null;
            }
            pos++;
            return inner;
        }
        if (tok.Kind == BoolTokKind.Phrase)
        {
            pos++;
            var norm = string.Join(' ', NormTokens(Normalize.ForSearch(tok.Text)));
            if (norm.Length == 0)
            {
                error = "search: empty phrase";
                return null;
            }
            return BoolNode.Leaf(new SearchTerm(SearchTermKind.Phrase, norm));
        }
        if (tok.Kind == BoolTokKind.Word)
        {
            pos++;
            return BoolNode.Leaf(ClassifyWord(tok.Text, out error));
        }
        error = "search: unexpected operator";
        return null;
    }

    /// <summary>Classify one raw word token exactly like the legacy flat parser:
    /// trailing-star prefix, inner star/question glob, plain word otherwise.</summary>
    private static SearchTerm ClassifyWord(string raw, out string? error)
    {
        error = null;
        var normTok = Normalize.ForSearch(raw).Trim();
        if (normTok.Length == 0)
        {
            error = "search: empty term";
            return new SearchTerm(SearchTermKind.Word, string.Empty);
        }
        var end = normTok.Length;
        while (end > 0 && normTok[end - 1] == '*')
        {
            end--;
        }
        var stem = normTok.Substring(0, end);
        if (end < normTok.Length && stem.Length > 0 && !stem.Contains('*') && !stem.Contains('?'))
        {
            return new SearchTerm(SearchTermKind.Prefix, stem);
        }
        if (normTok.Contains('*') || normTok.Contains('?'))
        {
            return new SearchTerm(SearchTermKind.Glob, normTok);
        }
        return new SearchTerm(SearchTermKind.Word, normTok);
    }

    /// <summary>True when any term of the tree is a glob FTS5 cannot express.</summary>
    public static bool BoolHasGlob(BoolNode node)
    {
        switch (node.Kind)
        {
            case BoolNodeKind.Term:
                return node.Term.Kind == SearchTermKind.Glob;
            case BoolNodeKind.Not:
                return BoolHasGlob(node.Child!);
            default:
                foreach (var child in node.Children)
                {
                    if (BoolHasGlob(child))
                    {
                        return true;
                    }
                }
                return false;
        }
    }

    private static string FtsQuote(string value)
    {
        var b = new StringBuilder(value.Length + 2);
        b.Append('"');
        foreach (var c in value)
        {
            if (c == '"')
            {
                b.Append('"');
            }
            b.Append(c);
        }
        b.Append('"');
        return b.ToString();
    }

    /// <summary>
    /// Compile the tree into an FTS5 MATCH expression, or null when FTS5 cannot express it
    /// (globs, pure-negative conjunctions, negation outside an AND chain) — the scan path
    /// answers those. Negations compile as <c>(positive) NOT (excluded)</c> with every group
    /// parenthesized, so FTS5 operator precedence never reshapes the tree.
    /// </summary>
    public static string? FtsCompile(BoolNode node)
    {
        switch (node.Kind)
        {
            case BoolNodeKind.Term:
                if (node.Term.Kind == SearchTermKind.Glob)
                {
                    return null;
                }
                return node.Term.Kind == SearchTermKind.Prefix ? FtsQuote(node.Term.Value) + "*" : FtsQuote(node.Term.Value);
            case BoolNodeKind.Not:
                return null;
            case BoolNodeKind.And:
            {
                var positive = new List<string>();
                var negative = new List<string>();
                foreach (var child in node.Children)
                {
                    if (child.Kind == BoolNodeKind.Not)
                    {
                        var inner = FtsCompile(child.Child!);
                        if (inner == null)
                        {
                            return null;
                        }
                        negative.Add(inner);
                    }
                    else
                    {
                        var compiled = FtsCompile(child);
                        if (compiled == null)
                        {
                            return null;
                        }
                        positive.Add(compiled);
                    }
                }
                if (positive.Count == 0)
                {
                    return null; // FTS5 has no pure-negative rowset
                }
                var result = "(" + string.Join(" AND ", positive.ConvertAll(p => "(" + p + ")")) + ")";
                foreach (var neg in negative)
                {
                    result += " NOT (" + neg + ")";
                }
                return result;
            }
            case BoolNodeKind.Or:
            {
                var parts = new List<string>();
                foreach (var child in node.Children)
                {
                    var compiled = FtsCompile(child);
                    if (compiled == null)
                    {
                        return null;
                    }
                    parts.Add("(" + compiled + ")");
                }
                return string.Join(" OR ", parts);
            }
            default:
                return null;
        }
    }

    /// <summary>Positive conjuncts every hit must contain, for the scan prefilter:
    /// top-level ANDed terms only — anything under OR/NOT is not required.</summary>
    public static List<SearchTerm> RequiredTerms(BoolNode node)
    {
        var result = new List<SearchTerm>();
        void Walk(BoolNode n)
        {
            if (n.Kind == BoolNodeKind.Term)
            {
                result.Add(n.Term);
            }
            else if (n.Kind == BoolNodeKind.And)
            {
                foreach (var child in n.Children)
                {
                    if (child.Kind != BoolNodeKind.Not)
                    {
                        Walk(child);
                    }
                }
            }
        }
        Walk(node);
        return result;
    }

    /// <summary>Evaluate the boolean tree against normalized verse text; on match —
    /// a snippet with <c>[</c> <c>]</c> around the words of positive terms.</summary>
    public static string? ScanMatch(string norm, BoolNode root)
    {
        Span<int> pairs = stackalloc int[StackTokens * 2];
        var capacity = StackTokens;
        var count = 0;
        var i = 0;
        while (i < norm.Length)
        {
            if (!IsTokenChar(norm[i]))
            {
                i++;
                continue;
            }
            var start = i;
            for (i++; i < norm.Length && IsTokenChar(norm[i]); i++)
            {
            }
            if (count == capacity)
            {
                capacity *= 2;
                var bigger = new int[capacity * 2];
                pairs.CopyTo(bigger);
                pairs = bigger;
            }
            pairs[count * 2] = start;
            pairs[count * 2 + 1] = i - start;
            count++;
        }
        var tokens = pairs;
        if (!EvalNode(root, norm, tokens, count))
        {
            return null;
        }
        var mark = new bool[count];
        MarkPositive(root, false, norm, tokens, count, mark);
        var b = new StringBuilder();
        for (var k = 0; k < count; k++)
        {
            if (b.Length > 0)
            {
                b.Append(' ');
            }
            var start = tokens[k * 2];
            var len = tokens[k * 2 + 1];
            if (mark[k])
            {
                b.Append('[');
            }
            b.Append(norm, start, len);
            if (mark[k])
            {
                b.Append(']');
            }
        }
        return b.ToString();
    }

    private static bool EvalNode(BoolNode node, string norm, ReadOnlySpan<int> tokens, int count)
    {
        switch (node.Kind)
        {
            case BoolNodeKind.Term:
                return TermMatches(node.Term, norm, tokens, count);
            case BoolNodeKind.Not:
                return !EvalNode(node.Child!, norm, tokens, count);
            case BoolNodeKind.And:
                foreach (var child in node.Children)
                {
                    if (!EvalNode(child, norm, tokens, count))
                    {
                        return false;
                    }
                }
                return true;
            default:
                foreach (var child in node.Children)
                {
                    if (EvalNode(child, norm, tokens, count))
                    {
                        return true;
                    }
                }
                return false;
        }
    }

    private static void MarkPositive(BoolNode node, bool negated, string norm, ReadOnlySpan<int> tokens, int count, bool[] mark)
    {
        switch (node.Kind)
        {
            case BoolNodeKind.Term:
                if (!negated)
                {
                    MarkTerm(node.Term, norm, tokens, count, mark);
                }
                break;
            case BoolNodeKind.Not:
                MarkPositive(node.Child!, !negated, norm, tokens, count, mark);
                break;
            default:
                foreach (var child in node.Children)
                {
                    MarkPositive(child, negated, norm, tokens, count, mark);
                }
                break;
        }
    }
}
