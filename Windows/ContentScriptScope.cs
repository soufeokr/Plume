using System.Text;

namespace Plume;

/// <summary>
/// Portée globale des scripts de contenu, comme dans Chrome : chaque fichier y est un script à part du même monde isolé,
/// si bien que ses déclarations de premier niveau (var, let, const, function, class) sont vues par les fichiers suivants
/// et par les modules qu'il importe (Acrobat : initDcLocalStorage défini dans content-script-utils.js, utilisé par
/// ch-content-script-dend.js et par dist/FloatingActionButton.js). Plume exécute chaque fichier dans sa propre fonction
/// (moment d'exécution, chrome.*) : il relève donc ces noms et les publie sur l'objet global du monde par des accesseurs
/// vivants (lecture et écriture passent par la vraie variable du fichier).
/// Le relevé est lexical (chaînes, gabarits, commentaires, expressions régulières) ; au moindre doute, rien n'est publié.
/// </summary>
public static class ContentScriptScope
{
    enum K { Ident, Num, Str, Tpl, Regex, Punct, End }

    readonly struct Tok
    {
        public readonly K Kind;
        public readonly string Text;
        public readonly bool NewLineBefore;
        public readonly int End;
        public Tok(K kind, string text, bool nl, int end) { Kind = kind; Text = text; NewLineBefore = nl; End = end; }
        public bool Is(string p) => (Kind == K.Punct || Kind == K.Ident) && Text == p;
    }

    static readonly HashSet<string> RegexAfterWord = new() { "return", "typeof", "instanceof", "in", "of", "new", "delete", "void", "throw", "case", "do", "else", "yield", "await" };
    static readonly HashSet<string> Reserved = new()
    {
        "break", "case", "catch", "class", "const", "continue", "debugger", "default", "delete", "do", "else", "export", "extends", "finally", "for",
        "function", "if", "import", "in", "instanceof", "new", "return", "super", "switch", "this", "throw", "try", "typeof", "var", "void", "while",
        "with", "yield", "let", "enum", "null", "true", "false",
    };
    /// <summary>Jamais publiés : l'API passée au fichier, et des noms du langage.</summary>
    static readonly HashSet<string> Skip = new() { "chrome", "browser", "undefined", "arguments", "eval", "globalThis", "window", "self" };

    sealed class Lexer
    {
        readonly string s;
        int i;
        string? prevSig;   // dernier jeton significatif (pour / : division ou expression régulière)
        K prevKind = K.End;
        public Lexer(string src) { s = src; }

        public List<Tok> All()
        {
            var list = new List<Tok>();
            while (true)
            {
                var t = Next(false);
                list.Add(t);
                if (t.Kind == K.End) return list;
            }
        }

        bool RegexAllowed() =>
            prevKind == K.End ? true :
            prevKind is K.Num or K.Str or K.Tpl or K.Regex ? false :
            prevKind == K.Ident ? RegexAfterWord.Contains(prevSig!) :
            prevSig is not (")" or "]");

        Tok Next(bool _)
        {
            bool nl = false;
            while (i < s.Length)
            {
                char c = s[i];
                if (c == '\n' || c == '\r' || c == '\u2028' || c == '\u2029') { nl = true; i++; }
                else if (char.IsWhiteSpace(c) || c == '\uFEFF') i++;
                else if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') { while (i < s.Length && s[i] != '\n' && s[i] != '\r') i++; }
                else if (c == '/' && i + 1 < s.Length && s[i + 1] == '*')
                {
                    int e = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    if (e < 0) throw new FormatException("commentaire");
                    if (s.AsSpan(i, e - i).IndexOfAny('\n', '\r') >= 0) nl = true;
                    i = e + 2;
                }
                else break;
            }
            if (i >= s.Length) return new Tok(K.End, "", nl, i);
            int start = i;
            char ch = s[i];
            Tok tok;
            if (ch == '"' || ch == '\'') { SkipString(ch); tok = new Tok(K.Str, "", nl, i); }
            else if (ch == '`') { SkipTemplate(); tok = new Tok(K.Tpl, "", nl, i); }
            else if (IsIdStart(ch))
            {
                while (i < s.Length && IsIdPart(s[i])) { if (s[i] == '\\') i += 6; else i++; }
                tok = new Tok(K.Ident, s[start..Math.Min(i, s.Length)], nl, i);
            }
            else if (char.IsDigit(ch) || (ch == '.' && i + 1 < s.Length && char.IsDigit(s[i + 1])))
            {
                while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '.' || s[i] == '_' ||
                       ((s[i] == '+' || s[i] == '-') && (s[i - 1] == 'e' || s[i - 1] == 'E') && !s[start..i].StartsWith("0x", StringComparison.OrdinalIgnoreCase)))) i++;
                tok = new Tok(K.Num, "", nl, i);
            }
            else if (ch == '/' && RegexAllowed()) { SkipRegex(); tok = new Tok(K.Regex, "", nl, i); }
            else
            {
                // Ponctuation : seuls comptent ici « ... », « => », « ?. » ; le reste caractère par caractère
                if (ch == '.' && i + 2 < s.Length && s[i + 1] == '.' && s[i + 2] == '.') i += 3;
                else if (ch == '=' && i + 1 < s.Length && s[i + 1] == '>') i += 2;
                else if (ch == '=' && i + 1 < s.Length && s[i + 1] == '=') { i += 2; if (i < s.Length && s[i] == '=') i++; }
                else i++;
                tok = new Tok(K.Punct, s[start..i], nl, i);
            }
            prevKind = tok.Kind;
            prevSig = tok.Text;
            return tok;
        }

        static bool IsIdStart(char c) => char.IsLetter(c) || c == '$' || c == '_' || c == '\\' || c > 0x7f && !char.IsWhiteSpace(c) && !char.IsPunctuation(c);
        static bool IsIdPart(char c) => IsIdStart(c) || char.IsDigit(c) || c == '\u200c' || c == '\u200d';

        void SkipString(char q)
        {
            i++;
            while (i < s.Length && s[i] != q)
            {
                if (s[i] == '\\') i++;
                else if (s[i] == '\n') throw new FormatException("chaîne");
                i++;
            }
            if (i >= s.Length) throw new FormatException("chaîne");
            i++;
        }

        void SkipTemplate()
        {
            i++;
            while (i < s.Length && s[i] != '`')
            {
                if (s[i] == '\\') { i += 2; continue; }
                if (s[i] == '$' && i + 1 < s.Length && s[i + 1] == '{')
                {
                    i += 2;
                    // Expression du gabarit : jetons jusqu'à l'accolade fermante correspondante
                    int depth = 0;
                    var pk = prevKind; var ps = prevSig;
                    prevKind = K.End; prevSig = null;
                    while (true)
                    {
                        var t = Next(true);
                        if (t.Kind == K.End) throw new FormatException("gabarit");
                        if (t.Kind == K.Punct && t.Text == "{") depth++;
                        else if (t.Kind == K.Punct && t.Text == "}") { if (depth == 0) break; depth--; }
                    }
                    prevKind = pk; prevSig = ps;
                    continue;
                }
                i++;
            }
            if (i >= s.Length) throw new FormatException("gabarit");
            i++;
        }

        void SkipRegex()
        {
            i++;
            bool cls = false;
            while (i < s.Length)
            {
                char c = s[i];
                if (c == '\\') { i += 2; continue; }
                if (c == '\n' || c == '\r') throw new FormatException("expression régulière");
                if (cls) { if (c == ']') cls = false; }
                else if (c == '[') cls = true;
                else if (c == '/') break;
                i++;
            }
            if (i >= s.Length) throw new FormatException("expression régulière");
            i++;
            while (i < s.Length && char.IsLetter(s[i])) i++;
        }
    }

    /// <summary>Noms déclarés au premier niveau du fichier, et position après son prologue (« use strict »). Null si illisible.</summary>
    public static (List<string> Names, int PrologueEnd)? Scan(string code)
    {
        List<Tok> t;
        try { t = new Lexer(code).All(); }
        catch { return null; }
        var names = new List<string>();
        void Add(string n) { if (!Reserved.Contains(n) && !Skip.Contains(n) && !names.Contains(n)) names.Add(n); }

        // Prologue : chaînes seules en tête (« use strict »)
        int p = 0, prologueEnd = 0;
        while (t[p].Kind == K.Str && (t[p + 1].Is(";") || t[p + 1].NewLineBefore || t[p + 1].Kind == K.End))
        {
            if (t[p + 1].Is(";")) { prologueEnd = t[p + 1].End; p += 2; } else { prologueEnd = t[p].End; p++; }
        }

        int depth = 0;
        int n = t.Count;
        bool StatementStart(int k)
        {
            if (k == 0) return true;
            var pv = t[k - 1];
            if (pv.Is(";") || pv.Is("}")) return true;
            if (!t[k].NewLineBefore) return false;
            return pv.Kind is K.Ident or K.Num or K.Str or K.Tpl or K.Regex || pv.Is(")") || pv.Is("]");
        }
        // Saute une expression jusqu'à « , » ou « ; » au niveau courant (ou une fin d'instruction par retour à la ligne)
        int SkipExpr(int k)
        {
            int d = 0;
            for (; k < n; k++)
            {
                var x = t[k];
                if (x.Kind == K.End) return k;
                if (x.Kind == K.Punct)
                {
                    if (x.Text is "(" or "[" or "{") { d++; continue; }
                    if (x.Text is ")" or "]" or "}") { if (d == 0) return k; d--; continue; }
                    if (d == 0 && (x.Text == "," || x.Text == ";")) return k;
                }
                // Fin d'instruction sans « ; » : nouvelle ligne, jeton précédent qui termine une expression, mot qui en commence une
                if (d == 0 && k > 0 && x.NewLineBefore && x.Kind == K.Ident && x.Text is not ("in" or "instanceof" or "of"))
                {
                    var pv = t[k - 1];
                    bool ends = pv.Kind is K.Num or K.Str or K.Tpl or K.Regex || (pv.Kind == K.Ident && !RegexAfterWord.Contains(pv.Text)) || pv.Is(")") || pv.Is("]") || pv.Is("}");
                    if (ends) return k;
                }
            }
            return k;
        }
        // Motif de déstructuration (« {a, b: c, ...d} », « [a, , b = 1] ») : noms liés
        int Pattern(int k)
        {
            var open = t[k].Text;
            var close = open == "{" ? "}" : "]";
            k++;
            while (k < n && !t[k].Is(close))
            {
                if (t[k].Kind == K.End) throw new FormatException("motif");
                if (t[k].Is(",")) { k++; continue; }
                if (t[k].Is("...")) { k++; k = Target(k); continue; }
                if (open == "{")
                {
                    // Clé : nom, chaîne, nombre ou [calculée]
                    int keyStart = k;
                    if (t[k].Is("[")) { k = SkipExpr(k + 1); if (!t[k].Is("]")) throw new FormatException("motif"); k++; }
                    else k++;
                    if (t[k].Is(":")) { k = Target(k + 1); }
                    else if (t[keyStart].Kind == K.Ident) Add(t[keyStart].Text);
                    else throw new FormatException("motif");
                }
                else k = Target(k);
                if (t[k].Is("=")) k = SkipExpr(k + 1);
            }
            return k + 1;
        }
        int Target(int k)
        {
            if (t[k].Kind == K.Ident) { Add(t[k].Text); return k + 1; }
            if (t[k].Is("{") || t[k].Is("[")) return Pattern(k);
            throw new FormatException("cible");
        }

        try
        {
            for (int k = p; k < n; k++)
            {
                var x = t[k];
                if (x.Kind == K.End) break;
                if (x.Kind == K.Punct)
                {
                    if (x.Text is "(" or "[" or "{") depth++;
                    else if (x.Text is ")" or "]" or "}") depth = Math.Max(0, depth - 1);
                    continue;
                }
                if (depth != 0 || x.Kind != K.Ident || !StatementStart(k)) continue;
                int j = k;
                if (x.Text == "async" && t[k + 1].Is("function") && !t[k + 1].NewLineBefore) j = k + 1;
                if (t[j].Text == "function")
                {
                    int m = j + 1;
                    if (t[m].Is("*")) m++;
                    if (t[m].Kind == K.Ident) Add(t[m].Text);
                    continue;
                }
                if (x.Text == "class")
                {
                    if (t[k + 1].Kind == K.Ident && t[k + 1].Text != "extends") Add(t[k + 1].Text);
                    continue;
                }
                if (x.Text is "var" or "const" || (x.Text == "let" && (t[k + 1].Kind == K.Ident || t[k + 1].Is("[") || t[k + 1].Is("{"))))
                {
                    int m = k + 1;
                    while (true)
                    {
                        m = Target(m);
                        if (t[m].Is("=")) m = SkipExpr(m + 1);
                        if (t[m].Is(",")) { m++; continue; }
                        break;
                    }
                    k = m - 1; // le jeton d'arrêt est relu (« ; », « } »…)
                }
            }
        }
        catch { return null; }
        return (names, prologueEnd);
    }

    /// <summary>Code JS qui publie ces noms (accesseurs vivants) : à placer en tête de la fonction du fichier.</summary>
    public static string ExportCall(IEnumerable<string> names)
    {
        var sb = new StringBuilder();
        foreach (var nm in names)
        {
            if (sb.Length > 0) sb.Append(',');
            sb.Append('"').Append(nm).Append("\":[function(){return ").Append(nm).Append("},function(v){").Append(nm).Append("=v}]");
        }
        return sb.Length == 0 ? "" : "\n;__plumeX({" + sb + "});\n";
    }

    /// <summary>Fichier prêt à être placé dans sa fonction : publication de ses noms juste après son prologue.</summary>
    public static string WithExports(string code)
    {
        var scan = Scan(code);
        if (scan is not { } r || r.Names.Count == 0) return code;
        return code[..r.PrologueEnd] + ExportCall(r.Names) + code[r.PrologueEnd..];
    }
}
