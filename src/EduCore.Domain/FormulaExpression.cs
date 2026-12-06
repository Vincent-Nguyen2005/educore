using System.Globalization;

namespace EduCore.Domain;

/// <summary>
/// Safe grading-formula language. A hand-written recursive-descent parser builds an AST; nothing is ever compiled or
/// evaluated as code. Allowed: decimal literals, variables CC/GK/CK (case-insensitive), + - * / unary minus,
/// parentheses, comparisons (&lt; &lt;= &gt; &gt;= == !=), the conditional c ? a : b, and functions min(a,b,..),
/// max(a,b,..), round(x) / round(x, digits). Anything else is a validation error.
/// Example: "CK &lt; 3 ? 0 : round(0.1*CC + 0.3*GK + 0.6*CK, 2)".
/// </summary>
public sealed class FormulaExpression
{
    public const int MaxLength = 500;
    public static readonly string[] Variables = ["CC", "GK", "CK"];
    private readonly Node _root;
    public string Source { get; }

    private FormulaExpression(string source, Node root) { Source = source; _root = root; }

    public static FormulaExpression Parse(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) throw new FormulaException("Biểu thức trống.");
        if (source.Length > MaxLength) throw new FormulaException($"Biểu thức dài quá {MaxLength} ký tự.");
        var parser = new Parser(Tokenize(source));
        var root = parser.ParseTop();
        return new FormulaExpression(source.Trim(), root);
    }

    /// <summary>Parses and checks the formula on a grid of sample inputs: no division by zero and every result within 0–10.</summary>
    public static (bool Ok, string? Error) Validate(string? source)
    {
        try
        {
            var expression = Parse(source);
            decimal[] samples = [0m, 2.5m, 5m, 7.5m, 10m];
            foreach (var cc in samples) foreach (var gk in samples) foreach (var ck in samples)
            {
                var value = expression.Evaluate(cc, gk, ck);
                if (value is < 0 or > 10) return (false, $"Kết quả {value} ngoài khoảng 0–10 (CC={cc}, GK={gk}, CK={ck}).");
            }
            return (true, null);
        }
        catch (FormulaException ex) { return (false, ex.Message); }
    }

    public decimal Evaluate(decimal cc, decimal gk, decimal ck)
    {
        var value = _root.Eval(new Dictionary<string, decimal> { ["CC"] = cc, ["GK"] = gk, ["CK"] = ck });
        return Math.Round(value, 2, MidpointRounding.AwayFromZero);
    }

    // ---------------- lexer ----------------
    private enum T { Num, Id, Op, LParen, RParen, Comma, Question, Colon, End }
    private sealed record Token(T Kind, string Text, int Pos);

    private static List<Token> Tokenize(string s)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (char.IsDigit(c) || (c == '.' && i + 1 < s.Length && char.IsDigit(s[i + 1])))
            {
                var start = i;
                while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.')) i++;
                tokens.Add(new Token(T.Num, s[start..i], start));
                continue;
            }
            if (char.IsLetter(c))
            {
                var start = i;
                while (i < s.Length && char.IsLetterOrDigit(s[i])) i++;
                tokens.Add(new Token(T.Id, s[start..i], start));
                continue;
            }
            var two = i + 1 < s.Length ? s.Substring(i, 2) : "";
            if (two is "<=" or ">=" or "==" or "!=") { tokens.Add(new Token(T.Op, two, i)); i += 2; continue; }
            switch (c)
            {
                case '+' or '-' or '*' or '/' or '<' or '>': tokens.Add(new Token(T.Op, c.ToString(), i)); break;
                case '(': tokens.Add(new Token(T.LParen, "(", i)); break;
                case ')': tokens.Add(new Token(T.RParen, ")", i)); break;
                case ',': tokens.Add(new Token(T.Comma, ",", i)); break;
                case '?': tokens.Add(new Token(T.Question, "?", i)); break;
                case ':': tokens.Add(new Token(T.Colon, ":", i)); break;
                default: throw new FormulaException($"Ký tự không được phép '{c}' tại vị trí {i + 1}.");
            }
            i++;
        }
        tokens.Add(new Token(T.End, "", s.Length));
        return tokens;
    }

    // ---------------- parser ----------------
    private sealed class Parser(List<Token> tokens)
    {
        private int _i;
        private int _depth;
        private Token Peek => tokens[_i];
        private Token Next() => tokens[_i++];

        public Node ParseTop()
        {
            var node = Conditional();
            if (Peek.Kind != T.End) throw new FormulaException($"Thừa ký hiệu '{Peek.Text}' tại vị trí {Peek.Pos + 1}.");
            return node;
        }

        private Node Conditional()
        {
            if (++_depth > 32) throw new FormulaException("Biểu thức lồng quá sâu.");
            try
            {
                var condition = Comparison();
                if (Peek.Kind != T.Question) return condition;
                Next();
                var whenTrue = Conditional();
                Expect(T.Colon, "':'");
                var whenFalse = Conditional();
                return new Cond(condition, whenTrue, whenFalse);
            }
            finally { _depth--; }
        }

        private Node Comparison()
        {
            var left = Additive();
            if (Peek.Kind == T.Op && Peek.Text is "<" or "<=" or ">" or ">=" or "==" or "!=")
            {
                var op = Next().Text;
                return new Bin(op, left, Additive());
            }
            return left;
        }

        private Node Additive()
        {
            var left = Term();
            while (Peek.Kind == T.Op && Peek.Text is "+" or "-") { var op = Next().Text; left = new Bin(op, left, Term()); }
            return left;
        }

        private Node Term()
        {
            var left = Unary();
            while (Peek.Kind == T.Op && Peek.Text is "*" or "/") { var op = Next().Text; left = new Bin(op, left, Unary()); }
            return left;
        }

        private Node Unary()
        {
            if (Peek.Kind == T.Op && Peek.Text == "-") { Next(); return new Neg(Unary()); }
            if (Peek.Kind == T.Op && Peek.Text == "+") { Next(); return Unary(); }
            return Primary();
        }

        private Node Primary()
        {
            var t = Next();
            switch (t.Kind)
            {
                case T.Num:
                    if (!decimal.TryParse(t.Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
                        throw new FormulaException($"Số không hợp lệ '{t.Text}'.");
                    return new Num(number);
                case T.LParen:
                    var inner = Conditional();
                    Expect(T.RParen, "')'");
                    return inner;
                case T.Id:
                    var name = t.Text.ToUpperInvariant();
                    if (Peek.Kind == T.LParen)
                    {
                        if (name is not ("MIN" or "MAX" or "ROUND")) throw new FormulaException($"Hàm không được phép '{t.Text}'. Chỉ có min, max, round.");
                        Next();
                        var args = new List<Node> { Conditional() };
                        while (Peek.Kind == T.Comma) { Next(); args.Add(Conditional()); }
                        Expect(T.RParen, "')'");
                        if (name == "ROUND" && args.Count is not (1 or 2)) throw new FormulaException("round(x) hoặc round(x, số chữ số).");
                        if (name != "ROUND" && args.Count < 2) throw new FormulaException($"{t.Text.ToLowerInvariant()} cần ít nhất 2 đối số.");
                        return new Call(name, args);
                    }
                    if (!Variables.Contains(name)) throw new FormulaException($"Biến không được khai báo '{t.Text}'. Chỉ dùng CC, GK, CK.");
                    return new Var(name);
                default:
                    throw new FormulaException(t.Kind == T.End ? "Biểu thức kết thúc đột ngột." : $"Ký hiệu không mong đợi '{t.Text}' tại vị trí {t.Pos + 1}.");
            }
        }

        private void Expect(T kind, string what)
        {
            if (Peek.Kind != kind) throw new FormulaException($"Thiếu {what} tại vị trí {Peek.Pos + 1}.");
            Next();
        }
    }

    // ---------------- AST ----------------
    private abstract record Node { public abstract decimal Eval(IReadOnlyDictionary<string, decimal> vars); }
    private sealed record Num(decimal Value) : Node { public override decimal Eval(IReadOnlyDictionary<string, decimal> v) => Value; }
    private sealed record Var(string Name) : Node { public override decimal Eval(IReadOnlyDictionary<string, decimal> v) => v[Name]; }
    private sealed record Neg(Node Inner) : Node { public override decimal Eval(IReadOnlyDictionary<string, decimal> v) => -Inner.Eval(v); }
    private sealed record Cond(Node Test, Node A, Node B) : Node
    {
        public override decimal Eval(IReadOnlyDictionary<string, decimal> v) => Test.Eval(v) != 0 ? A.Eval(v) : B.Eval(v);
    }
    private sealed record Bin(string Op, Node L, Node R) : Node
    {
        public override decimal Eval(IReadOnlyDictionary<string, decimal> v)
        {
            var a = L.Eval(v); var b = R.Eval(v);
            return Op switch
            {
                "+" => a + b, "-" => a - b, "*" => a * b,
                "/" => b == 0 ? throw new FormulaException("Chia cho 0.") : a / b,
                "<" => a < b ? 1 : 0, "<=" => a <= b ? 1 : 0, ">" => a > b ? 1 : 0, ">=" => a >= b ? 1 : 0,
                "==" => a == b ? 1 : 0, "!=" => a != b ? 1 : 0,
                _ => throw new FormulaException($"Toán tử không hỗ trợ {Op}.")
            };
        }
    }
    private sealed record Call(string Name, List<Node> Args) : Node
    {
        public override decimal Eval(IReadOnlyDictionary<string, decimal> v)
        {
            var values = Args.Select(a => a.Eval(v)).ToList();
            return Name switch
            {
                "MIN" => values.Min(), "MAX" => values.Max(),
                _ => Math.Round(values[0], values.Count == 2 ? (int)Math.Clamp(values[1], 0, 4) : 0, MidpointRounding.AwayFromZero)
            };
        }
    }
}

public sealed class FormulaException(string message) : Exception(message);
