using System;
using System.Collections.Generic;
using System.Linq;
using StudyBible.Core;

namespace StudyBible.Data;

/// <summary>Dictionary matches of one normalized query (semantic.rs:376-388).</summary>
public sealed class TopicMatches
{
    /// <summary>A content-bearing anchor exists: exact/stem match not produced by a function word.</summary>
    public bool ContentAnchor { get; set; }

    /// <summary>(term vid, SIF-based weight) in insertion order.</summary>
    public List<(long Vid, float Weight)> Terms { get; } = new();

    /// <summary>vec_tmpl vids of matched question templates.</summary>
    public List<long> Tmpl { get; } = new();
}

/// <summary>One ranked hit before snippets: mirror of the oracle's RankedHit tuple (semantic.rs:1268).</summary>
public readonly record struct TopicRankedHit(float Score, long Vno, long BookId, long Chapter, long Verse);

/// <summary>
/// Exact port of the legacy (dim 256, SIF) topical ranking pipeline of
/// apps/studybible-flutter/rust/src/api/semantic.rs: query normalization, term
/// matching against the dictionary, SIF-weighted query vector, the A/T/X/FTS
/// candidate channels, the fused score and pericope smoothing. Every constant and
/// formula cites the oracle line; all arithmetic is f32 like the Rust original.
/// The harrier branch (dim 640 + ONNX) is out of scope for the live v0.2.0 index
/// and documented in DECISIONS.
/// </summary>
public static class TopicRanker
{
    // semantic.rs:31-32
    public const int MaxTerms = 12;
    public const int MaxCandidates = 800;

    // semantic.rs:396-400 — query stop words, English only.
    private static readonly string[] Stop =
    {
        "a", "an", "and", "any", "as", "at", "be", "but", "by", "for", "from", "her", "his", "in",
        "into", "is", "it", "not", "of", "on", "or", "that", "the", "their", "this", "to", "unto",
        "upon", "who", "whom", "with",
    };

    // semantic.rs:416-682 — extended function words (evidence side only).
    private static readonly string[] FnExtra =
    {
        "he", "we", "you", "my", "me", "was", "are", "have", "do", "no", "so", "if", "all", "shall",
        "i", "they", "she", "your", "yours", "our", "ours", "him", "them", "us", "its", "were", "been",
        "being", "am", "has", "had", "does", "did", "would", "could", "should", "must", "can", "shalt",
        "wilt", "hath", "doth", "dost", "art", "ye", "thee", "thou", "thy", "thine", "mine", "might",
        "happen", "happens", "nor", "yet", "than", "then", "when", "where", "which", "what", "whose",
        "why", "how", "here", "there", "now", "ever", "never", "always", "often", "still", "even",
        "only", "just", "also", "very", "too", "some", "such", "same", "own", "other", "others",
        "another", "each", "either", "neither", "both", "few", "many", "more", "most", "much", "less",
        "least", "every", "everything", "everyone", "something", "someone", "anything", "anyone",
        "nothing", "none", "nobody", "everybody", "somebody", "anybody", "about", "above", "across",
        "after", "again", "against", "along", "among", "around", "before", "behind", "below", "beneath",
        "beside", "besides", "between", "beyond", "down", "during", "off", "out", "over", "through",
        "throughout", "till", "under", "until", "up", "within", "without", "therefore", "thus", "hence",
        "thence", "whence", "wherein", "whereby", "wherefore", "howbeit", "nevertheless", "nonetheless",
        "notwithstanding", "else", "rather", "whether", "while", "whilst", "though", "although",
        "because", "since", "unless", "except", "lest", "yea", "nay", "per", "via", "vs", "etc", "ie",
        "eg", "не", "что", "и", "в", "на", "с", "по", "за", "к", "у", "от", "до", "из", "для", "как",
        "но", "же", "ли", "или", "если", "то", "это", "этот", "эта", "эти", "все", "всё", "мы", "вы",
        "они", "он", "она", "оно", "я", "ты", "его", "её", "их", "мой", "твой", "свой", "кто", "чем",
        "где", "когда", "уже", "ещё", "только", "тоже", "также", "да", "нет", "при", "над", "под",
        "про", "без", "со", "во", "об", "обо", "ото", "бы", "ведь", "вот", "вон", "там", "здесь",
        "тут", "теперь", "всегда", "никогда", "иногда", "очень", "лишь", "хотя", "чтобы", "чтоб",
        "какой", "какая", "какие", "который", "которая", "которые", "которому", "сам", "сама", "сами",
        "много", "мало", "после", "могут", "можно", "нужно",
    };

    // semantic.rs:696-791 — metatextual question boilerplate.
    private static readonly string[] Boilerplate =
    {
        "scripture", "scriptures", "passage", "passages", "verse", "verses", "chapter", "chapters",
        "bible", "biblical", "testament", "text", "texts", "place", "places", "words", "find", "show",
        "tell", "give", "list", "read", "search", "quote", "locate", "say", "says", "said", "advise",
        "advises", "advised", "библия", "библии", "библию", "библией", "библейские", "библейский",
        "библейская", "библейское", "библейских", "места", "место", "мест", "местах", "тексты",
        "текст", "текстов", "текстах", "слова", "слов", "стихи", "стих", "стихов", "стихе", "пассаж",
        "отрывок", "отрывки", "глава", "главы", "писание", "писании", "писания", "найди", "найти",
        "покажи", "показать", "расскажи", "назови", "перечисли", "говорится", "сказано", "написано",
        "описано", "рассказано", "упоминается", "перечислены", "описан", "описывает",
    };

    private static readonly HashSet<string> StopSet = new(Stop);
    private static readonly HashSet<string> FnExtraSet = new(FnExtra);
    private static readonly HashSet<string> BoilerplateSet = new(Boilerplate);

    /// <summary>is_fn — STOP ∪ FN_EXTRA ∪ BOILERPLATE (semantic.rs:793-795).</summary>
    public static bool IsFn(string w) =>
        StopSet.Contains(w) || FnExtraSet.Contains(w) || BoilerplateSet.Contains(w);

    /// <summary>Query norm: for_search, non-alphanumeric runs collapse to one space, trim (semantic.rs:64-78).</summary>
    public static string Norm(string s)
    {
        var norm = Normalize.ForSearch(s);
        var chars = new System.Text.StringBuilder(norm.Length);
        var sp = true;
        foreach (var c in norm)
        {
            if (char.IsLetterOrDigit(c))
            {
                chars.Append(c);
                sp = false;
            }
            else if (!sp)
            {
                chars.Append(' ');
                sp = true;
            }
        }
        return chars.ToString().Trim();
    }

    private static bool IsCyrillic(string tok)
    {
        foreach (var c in tok)
        {
            if (c is >= '\u0430' and <= '\u044F' or 'ё')
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>add_term_f: weight = (sif_w or 200) + 1, scaled by factor, capped at MAX_TERMS vids (semantic.rs:364-374).</summary>
    private static void AddTermF(TopicIndexReader idx, Dictionary<long, float> seen, List<(long Vid, float Weight)> order, long vid, float factor)
    {
        if (seen.ContainsKey(vid) || seen.Count >= MaxTerms)
        {
            return;
        }
        var w = idx.SifWeight(vid) ?? 200;
        var weight = (w + 1.0f) * factor;
        seen[vid] = weight;
        order.Add((vid, weight));
    }

    /// <summary>match_terms: phrase, exact/stem/prefix tokens, question templates (semantic.rs:800-950).</summary>
    public static TopicMatches MatchTerms(TopicIndexReader idx, string nq)
    {
        var seen = new Dictionary<long, float>();
        var order = new List<(long Vid, float Weight)>();
        var result = new TopicMatches();
        var tokens = nq.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var hasContentToken = tokens.Any(t => !IsFn(t));
        bool FrameFallback(string t) => !hasContentToken && BoilerplateSet.Contains(t);
        bool AnchorContent(string t) => !IsFn(t) || FrameFallback(t);
        var phraseAnchorContent = tokens.Any(AnchorContent);
        var contentAnchor = false;
        // whole phrase (semantic.rs:820-828)
        foreach (var v in idx.TermNormVids(nq))
        {
            if (phraseAnchorContent)
            {
                contentAnchor = true;
            }
            AddTermF(idx, seen, order, v, 1.0f);
        }
        // tokens: exact → stem (+top-2 ×0.5) → stem-only ×0.6 → prefix (semantic.rs:847-913)
        var raw = tokens;
        var hasContent = raw.Any(t => !IsFn(t));
        var processed = new HashSet<string>();
        var ci = 0;
        foreach (var tok in raw)
        {
            if (hasContent && IsFn(tok))
            {
                continue;
            }
            var posW = ci == 0 ? 1.0f : 0.75f;
            ci++;
            var nchar = tok.Length;
            if (nchar < 2 || seen.Count >= MaxTerms || !processed.Add(tok))
            {
                continue;
            }
            var hit = false;
            foreach (var v in idx.TermNormVids(tok))
            {
                hit = true;
                if (AnchorContent(tok))
                {
                    contentAnchor = true;
                }
                AddTermF(idx, seen, order, v, posW);
            }
            if (hit)
            {
                // exact hit: live same-root terms still join through the stem, top-2 ×0.5 (semantic.rs:883-890)
                if (nchar >= 3)
                {
                    var stem = IsCyrillic(tok) ? SnowballStemmer.StemRussian(tok) : SnowballStemmer.StemEnglish(tok);
                    foreach (var v in idx.TermStemVids(stem).Take(2))
                    {
                        AddTermF(idx, seen, order, v, 0.5f * posW);
                    }
                }
                continue;
            }
            if (nchar >= 3)
            {
                var stem = IsCyrillic(tok) ? SnowballStemmer.StemRussian(tok) : SnowballStemmer.StemEnglish(tok);
                foreach (var v in idx.TermStemVids(stem))
                {
                    hit = true;
                    if (AnchorContent(tok))
                    {
                        contentAnchor = true;
                    }
                    AddTermF(idx, seen, order, v, 0.6f * posW);
                }
                if (hit)
                {
                    continue;
                }
                foreach (var v in idx.TermPrefixVids(tok + "%"))
                {
                    AddTermF(idx, seen, order, v, posW);
                }
            }
        }
        result.ContentAnchor = contentAnchor;
        // templates: prefix/suffix + slot in the dictionary (semantic.rs:914-944)
        foreach (var (vid, prefix, suffix) in idx.TmplMatchAll())
        {
            if (prefix.Length > 0 && !nq.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }
            if (suffix.Length > 0 && !nq.EndsWith(suffix, StringComparison.Ordinal))
            {
                continue;
            }
            var slot = nq;
            if (prefix.Length > 0 && slot.StartsWith(prefix, StringComparison.Ordinal))
            {
                slot = slot.Substring(prefix.Length);
            }
            if (suffix.Length > 0 && slot.EndsWith(suffix, StringComparison.Ordinal))
            {
                slot = slot.Substring(0, slot.Length - suffix.Length);
            }
            slot = slot.Trim();
            if (slot.Length > 0)
            {
                foreach (var v in idx.TermNormVids(slot))
                {
                    AddTermF(idx, seen, order, v, 1.0f);
                    break; // query_row — first row only (semantic.rs:939)
                }
            }
            result.Tmpl.Add(vid);
        }
        foreach (var t in order)
        {
            result.Terms.Add(t);
        }
        return result;
    }

    /// <summary>query_vector: Σ w·vec_term + Σ 150·vec_tmpl, divided by total weight, L2-normed (semantic.rs:954-1000).</summary>
    public static float[]? QueryVector(TopicIndexReader idx, int dim, TopicMatches matches)
    {
        // The oracle prepares both vec selects upfront with .ok()? — a missing vec_term
        // OR vec_tmpl table drops the whole query vector even when the other table is
        // intact (semantic.rs:958-960, 971-973). Not per-row: the dense channel is all or nothing.
        if (!idx.VecTablesPresent())
        {
            return null;
        }
        var acc = new float[dim];
        var total = 0.0f;
        foreach (var (vid, w) in matches.Terms)
        {
            var blob = idx.VecTermBlob(vid);
            var v = blob == null ? null : TopicBlob.Dequant(blob, dim);
            if (v == null)
            {
                continue;
            }
            for (var i = 0; i < dim; i++)
            {
                acc[i] += w * v[i];
            }
            total += w;
        }
        foreach (var vid in matches.Tmpl)
        {
            var blob = idx.VecTmplBlob(vid);
            var v = blob == null ? null : TopicBlob.Dequant(blob, dim);
            if (v == null)
            {
                continue;
            }
            for (var i = 0; i < dim; i++)
            {
                acc[i] += 150.0f * v[i]; // template weight (semantic.rs:980)
            }
            total += 150.0f;
        }
        if (total <= 0.0f)
        {
            return null;
        }
        for (var i = 0; i < dim; i++)
        {
            acc[i] /= total;
        }
        var n2 = 0.0f;
        foreach (var x in acc)
        {
            n2 += x * x;
        }
        n2 = MathF.Sqrt(n2);
        if (n2 > 0.0f)
        {
            for (var i = 0; i < dim; i++)
            {
                acc[i] /= n2;
            }
        }
        return acc;
    }

    /// <summary>add_postings: accumulate w8·sif/255 per verse (semantic.rs:357-361).</summary>
    private static void AddPostings(Dictionary<long, float> score, byte[] blob, float sif)
    {
        foreach (var (vno, w8) in TopicBlob.DecodePairs(blob))
        {
            score.TryGetValue(vno, out var cur);
            score[vno] = cur + w8 * sif / 255.0f;
        }
    }

    /// <summary>
    /// fused_candidates_full: A (post_sem of terms and all expand_sem neighbors), T (post_topic
    /// of own terms + top-3 neighbors ×0.3), X (post_xref of own terms), FTS (sidecar RRF);
    /// normalized into the pool and sorted by 0.25a+0.25f+0.2t+0.05x, truncated to 800
    /// (semantic.rs:1012-1207).
    /// </summary>
    public static (List<(long Vno, float A, float F, float T, float X)> Cands, bool FtsContentHit) FusedCandidates(
        TopicIndexReader idx,
        ModuleReader? tm,
        string? tmPath,
        TopicMatches matches,
        string nq,
        Dictionary<(long BookId, long Chapter, long Verse), long> vnoOfEng)
    {
        var aScore = new Dictionary<long, float>();
        // neighbors C: expand_sem blobs, weighted by the parent's sif (semantic.rs:1024-1036)
        var neighbors = new List<(long Vid, float W)>();
        var own = new HashSet<long>();
        foreach (var (vid, _) in matches.Terms)
        {
            own.Add(vid);
        }
        foreach (var (vid, sif) in matches.Terms)
        {
            var blob = idx.ExpandSemBlob(vid);
            if (blob == null)
            {
                continue;
            }
            foreach (var (nv, w8) in TopicBlob.DecodePairs(blob))
            {
                if (!own.Contains(nv))
                {
                    neighbors.Add((nv, w8 * sif / 255.0f));
                }
            }
        }
        // A postings of terms and neighbors (semantic.rs:1037-1049)
        foreach (var (vid, sif) in matches.Terms.Concat(neighbors))
        {
            var blob = idx.PostSemBlob(vid);
            if (blob != null)
            {
                AddPostings(aScore, blob, sif);
            }
        }
        var aMax = aScore.Values.Count > 0 ? aScore.Values.Max() : 0.0f;
        // T/X postings of own terms only (semantic.rs:1056-1073)
        var topicScore = new Dictionary<long, float>();
        var xrefScore = new Dictionary<long, float>();
        foreach (var (vid, sif) in matches.Terms)
        {
            var blob = idx.PostTopicBlob(vid);
            if (blob != null)
            {
                AddPostings(topicScore, blob, sif);
            }
            var xb = idx.PostXrefBlob(vid);
            if (xb != null)
            {
                AddPostings(xrefScore, xb, sif);
            }
        }
        // top-3 neighbors pull post_topic weakly ×0.3 (semantic.rs:1074-1082)
        neighbors.Sort((x, y) => y.W.CompareTo(x.W));
        foreach (var (nv, nw) in neighbors.Take(3))
        {
            var blob = idx.PostTopicBlob(nv);
            if (blob != null)
            {
                AddPostings(topicScore, blob, nw * 0.3f);
            }
        }
        var tMax = topicScore.Values.Count > 0 ? topicScore.Values.Max() : 0.0f;
        var xMax = xrefScore.Values.Count > 0 ? xrefScore.Values.Max() : 0.0f;
        // FTS channel (semantic.rs:1085-1181)
        var ftsRr = new Dictionary<long, float>();
        var ftsContentHit = false;
        if (tm != null && tmPath != null)
        {
            using var sidx = TopicFtsIndex.Open(tmPath, tm);
            if (sidx != null
                && Versification.Builtin(tm.Meta.Versification) is { } from
                && Versification.Builtin("eng") is { } eng)
            {
                var cat = BookCatalog.Builtin;
                var nqLoc = Norm(nq);
                var rawWords = nqLoc.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                var hasContentWords = rawWords.Any(w => !IsFn(w));
                var words = rawWords.Where(w => !hasContentWords || !IsFn(w)).Take(6).ToList();
                // content_tok / phrase_content (semantic.rs:1125-1129)
                bool ContentTok(string w) =>
                    (!IsFn(w) || (!hasContentWords && BoilerplateSet.Contains(w))) && w.Length >= 2;
                var phraseContent = words.Any(ContentTok);
                var queries = new List<(string Q, float Wq, bool Content)> { (nq, 1.0f, phraseContent) };
                foreach (var w in words)
                {
                    var cw = ContentTok(w);
                    queries.Add((w, 0.8f, cw));
                    if (w.Length >= 4)
                    {
                        queries.Add((w + "*", 0.5f, cw)); // cheap OOV morphology (semantic.rs:1137-1139)
                    }
                }
                foreach (var (fq, wq, content) in queries)
                {
                    var hits = sidx.Search(fq, 150);
                    if (content && hits.Count > 0)
                    {
                        ftsContentHit = true;
                    }
                    for (var rank = 0; rank < hits.Count; rank++)
                    {
                        var h = hits[rank];
                        if (!BookCode.TryCreate(h.Book.ToUpperInvariant(), out var code))
                        {
                            continue;
                        }
                        if (h.Chapter > ushort.MaxValue || h.Verse > ushort.MaxValue)
                        {
                            continue;
                        }
                        var key = new VerseKey(code, (ushort)h.Chapter, (ushort)h.Verse);
                        // translation → org → eng (semantic.rs:1153-1177)
                        long? vno = null;
                        foreach (var org in from.ToOrg(key))
                        {
                            foreach (var k in eng.FromOrg(org))
                            {
                                if (cat.ByCode(k.Book)?.OrderList is ushort b2
                                    && vnoOfEng.TryGetValue((b2, k.Chapter, k.Verse), out var v))
                                {
                                    vno = v;
                                    break;
                                }
                            }
                            if (vno != null)
                            {
                                break;
                            }
                        }
                        if (vno is long vn)
                        {
                            ftsRr.TryGetValue(vn, out var cur);
                            ftsRr[vn] = cur + wq / (60.0f + rank);
                        }
                    }
                }
            }
        }
        // merge into the pool (semantic.rs:1184-1205)
        var pool = new Dictionary<long, (float A, float F, float T, float X)>();
        foreach (var (vno, a) in aScore)
        {
            pool.TryGetValue(vno, out var cur);
            pool[vno] = (a / MathF.Max(aMax, 1e-9f), cur.F, cur.T, cur.X);
        }
        foreach (var (vno, rr) in ftsRr)
        {
            pool.TryGetValue(vno, out var cur);
            pool[vno] = (cur.A, MathF.Min(rr * 60.0f, 1.0f), cur.T, cur.X);
        }
        foreach (var (vno, t) in topicScore)
        {
            pool.TryGetValue(vno, out var cur);
            pool[vno] = (cur.A, cur.F, t / MathF.Max(tMax, 1e-9f), cur.X);
        }
        foreach (var (vno, x) in xrefScore)
        {
            pool.TryGetValue(vno, out var cur);
            pool[vno] = (cur.A, cur.F, cur.T, x / MathF.Max(xMax, 1e-9f));
        }
        var ranked = pool
            .Select(kv => (kv.Key, kv.Value.A, kv.Value.F, kv.Value.T, kv.Value.X))
            .OrderByDescending(c => c.A * 0.25f + c.F * 0.25f + c.T * 0.2f + c.X * 0.05f)
            .ThenBy(c => c.Key) // oracle tie order is HashMap-random; vno keeps this port deterministic
            .Take(MaxCandidates)
            .ToList();
        return (ranked, ftsContentHit);
    }

    /// <summary>
    /// term_alias expansion: exact key lookup, else Russian stem fallback for Cyrillic tokens
    /// of ≥4 letters; function words never expand; tokens dedup in order (semantic.rs:1285-1356).
    /// </summary>
    public static string ExpandAliases(TopicIndexReader idx, string nq)
    {
        var rows = idx.TermAliasAll();
        if (rows.Count == 0)
        {
            return nq;
        }
        var aliasExact = new Dictionary<string, string>();
        var aliasStem = new Dictionary<string, List<string>>();
        foreach (var (k, t) in rows)
        {
            aliasExact[k] = t;
            var stem = IsCyrillic(k) ? SnowballStemmer.StemRussian(k) : SnowballStemmer.StemEnglish(k);
            if (!aliasStem.TryGetValue(stem, out var keys))
            {
                keys = new List<string>();
                aliasStem[stem] = keys;
            }
            if (!keys.Contains(k) && keys.Count < 2)
            {
                keys.Add(k);
            }
        }
        var toks = new List<string>();
        var outNorms = new HashSet<string>();
        foreach (var tok in nq.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (outNorms.Add(tok))
            {
                toks.Add(tok);
            }
            if (IsFn(tok))
            {
                continue;
            }
            var keys = new List<string>();
            if (aliasExact.ContainsKey(tok))
            {
                keys.Add(tok);
            }
            else if (IsCyrillic(tok) && tok.Length >= 4)
            {
                var stem = SnowballStemmer.StemRussian(tok);
                if (aliasStem.TryGetValue(stem, out var ks))
                {
                    keys.AddRange(ks);
                }
            }
            foreach (var k in keys)
            {
                foreach (var w in aliasExact[k].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (outNorms.Add(w))
                    {
                        toks.Add(w);
                    }
                }
            }
        }
        return string.Join(" ", toks);
    }

    /// <summary>
    /// search_ranked: the full pipeline up to the final sorted score list, without snippets
    /// (semantic.rs:1275-1520). Legacy branch only — the live index is dim 256; the harrier
    /// ONNX branch (dim 640) is intentionally out of scope.
    /// </summary>
    public static List<TopicRankedHit> SearchRanked(
        TopicIndexReader idx, ModuleReader? tm, string? tmPath, string query)
    {
        var nq = Norm(query);
        if (nq.Length == 0)
        {
            return new List<TopicRankedHit>();
        }
        nq = ExpandAliases(idx, nq);
        var dim = idx.VectorDim();
        var matches = MatchTerms(idx, nq);
        var qv = QueryVector(idx, dim, matches);
        var vnoOfEng = idx.OffVerseMap();
        var (cands, ftsContentHit) = FusedCandidates(idx, tm, tmPath, matches, nq, vnoOfEng);
        // empty-result threshold: no content anchor, no template, no content FTS hit (semantic.rs:1442-1444)
        if (!matches.ContentAnchor && matches.Tmpl.Count == 0 && !ftsContentHit)
        {
            return new List<TopicRankedHit>();
        }
        // final score: legacy 0.20·(0.5d+0.5)+0.10a+0.20f+0.45t+0.05x (semantic.rs:1487)
        var scored = new List<TopicRankedHit>(cands.Count);
        foreach (var (vno, a, f, t, x) in cands)
        {
            var row = idx.VecVerse(vno);
            if (row == null)
            {
                continue;
            }
            var v = TopicBlob.Dequant(row.Value.Blob, dim);
            if (v == null)
            {
                continue;
            }
            // qv null (OOV): the D channel is off, the constant summand does not change order (semantic.rs:1467-1469)
            var d = qv != null ? TopicBlob.Cosine(qv, v) : 0.0f;
            var fused = 0.20f * (d * 0.5f + 0.5f) + 0.10f * a + 0.20f * f + 0.45f * t + 0.05f * x;
            scored.Add(new TopicRankedHit(fused, vno, row.Value.BookId, row.Value.Chapter, row.Value.Verse));
        }
        // pericope smoothing: +0.04 when ≥2 top-150 candidates sit within ±3 in the same chapter
        // (semantic.rs:1499-1518); sorted before the top-150 cut exactly like the oracle
        scored = scored
            .OrderByDescending(s => s.Score)
            .ThenBy(s => s.Vno) // oracle ties are HashMap-random; vno keeps this port deterministic
            .ToList();
        var top150 = new HashSet<long>(scored.Take(150).Select(s => s.Vno));
        var chOf = scored.ToDictionary(s => s.Vno, s => (s.BookId, s.Chapter));
        for (var i = 0; i < scored.Count; i++)
        {
            var s = scored[i];
            var (bid, ch) = chOf[s.Vno];
            var nbr = 0;
            for (long dv = 1; dv <= 3; dv++)
            {
                foreach (var cand in new[] { s.Vno - dv, s.Vno + dv })
                {
                    if (top150.Contains(cand) && chOf.TryGetValue(cand, out var cc) && cc == (bid, ch))
                    {
                        nbr++;
                    }
                }
            }
            if (nbr >= 2)
            {
                scored[i] = s with { Score = s.Score + 0.04f };
            }
        }
        return scored
            .OrderByDescending(s => s.Score)
            .ThenBy(s => s.Vno)
            .ToList();
    }
}
