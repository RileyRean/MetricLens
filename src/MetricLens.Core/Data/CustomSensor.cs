using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace MetricLens.Data
{
    // A sensor the user defines from other sensors ("CPU + GPU power", "clock per watt"), kept in the viewer's settings and
    // computed in the viewer when a run is loaded. Its series id is "/derived/custom/<slug>", made from the name only, so
    // the same definition has the same id in every run and runs can be compared by it (AI_README rule 5).
    public sealed class CustomSensorDef
    {
        public const string IdPrefix = "/derived/custom/";
        public const int MaxName = 60, MaxUnit = 16;

        public string Name { get; set; } = "";
        public string Unit { get; set; } = "";
        // Series ids in braces with + - * / and parentheses, numbers allowed: "{/amdcpu/0/power/0} + {/gpu-nvidia/0/power/0}".
        public string Expression { get; set; } = "";

        public string Slug { get { return CustomSensors.Slug(Name); } }
        public string Id { get { return IdPrefix + Slug; } }
    }

    // A small, safe expression language: series ids in braces, numbers, + - * /, unary minus and parentheses. Parsed by
    // hand into a postfix program (no reflection, no code generation, no eval) and run with a small stack per sample.
    public sealed class CustomExpression
    {
        public const int MaxLength = 1000, MaxRefs = 16, MaxDepth = 32, MaxTokens = 200, MaxIdLength = 300;
        // Series a definition must use: a sum, difference, ratio or product of existing series.
        public const int MinRefs = 2;

        enum Op : byte { Push, Ref, Add, Sub, Mul, Div, Neg }

        struct Step { public Op Op; public double Value; public int Ref; }

        readonly Step[] _prog;
        readonly int _stack;

        // The distinct series ids it reads, in the order they first appear.
        public readonly IReadOnlyList<string> Refs;
        // How many series references it has (the same id twice counts twice).
        public readonly int RefCount;

        CustomExpression(Step[] prog, int stack, List<string> refs, int refCount)
        {
            _prog = prog;
            _stack = stack;
            Refs = refs;
            RefCount = refCount;
        }

        // Parses text. Returns null and a reason for anything it does not accept.
        public static CustomExpression Parse(string text, out string error)
        {
            error = "";
            if (string.IsNullOrWhiteSpace(text)) { error = "Enter an expression."; return null; }
            if (text.Length > MaxLength) { error = "The expression is longer than " + MaxLength + " characters."; return null; }
            var p = new Parser(text);
            try
            {
                p.Next();
                p.Expr(0);
                if (p.Kind != Tok.End) throw new FormatException("Unexpected " + p.Describe() + " at position " + (p.TokStart + 1) + ".");
                if (p.RefCount < MinRefs) throw new FormatException("Use at least " + MinRefs + " sensors (a sum, difference, ratio or product of sensors).");
                return new CustomExpression(p.Prog.ToArray(), p.MaxStack, p.RefIds, p.RefCount);
            }
            catch (FormatException ex)
            {
                error = ex.Message;
                return null;
            }
        }

        // The value for one sample; inputs[i] is the value of Refs[i]. NaN when an input is NaN, on a division by zero and
        // when the result is not a finite number.
        public double Eval(IReadOnlyList<double> inputs, double[] stack = null)
        {
            if (stack == null || stack.Length < _stack) stack = new double[Math.Max(1, _stack)];
            int sp = 0;
            for (int i = 0; i < _prog.Length; i++)
            {
                var s = _prog[i];
                switch (s.Op)
                {
                    case Op.Push: stack[sp++] = s.Value; break;
                    case Op.Ref:
                        {
                            double v = s.Ref < inputs.Count ? inputs[s.Ref] : double.NaN;
                            if (double.IsNaN(v) || double.IsInfinity(v)) return double.NaN;
                            stack[sp++] = v;
                            break;
                        }
                    case Op.Neg: stack[sp - 1] = -stack[sp - 1]; break;
                    default:
                        {
                            double b = stack[--sp], a = stack[sp - 1], r;
                            if (s.Op == Op.Add) r = a + b;
                            else if (s.Op == Op.Sub) r = a - b;
                            else if (s.Op == Op.Mul) r = a * b;
                            else
                            {
                                if (b == 0) return double.NaN;
                                r = a / b;
                            }
                            stack[sp - 1] = r;
                            break;
                        }
                }
            }
            double res = sp == 1 ? stack[0] : double.NaN;
            return double.IsNaN(res) || double.IsInfinity(res) ? double.NaN : res;
        }

        public int StackSize { get { return Math.Max(1, _stack); } }

        enum Tok { End, Num, Id, Plus, Minus, Star, Slash, LParen, RParen }

        sealed class Parser
        {
            readonly string _s;
            int _pos;
            public Tok Kind;
            public int TokStart;
            double _num;
            string _id = "";
            int _tokens;
            int _depth;
            int _sp;
            public int MaxStack;
            public int RefCount;
            public readonly List<Step> Prog = new List<Step>();
            public readonly List<string> RefIds = new List<string>();

            public Parser(string s) { _s = s; }

            public string Describe()
            {
                switch (Kind)
                {
                    case Tok.End: return "end of the expression";
                    case Tok.Num: return "number";
                    case Tok.Id: return "sensor";
                    case Tok.LParen: return "'('";
                    case Tok.RParen: return "')'";
                    default: return "'" + _s[TokStart] + "'";
                }
            }

            public void Next()
            {
                if (++_tokens > MaxTokens) throw new FormatException("The expression has more than " + MaxTokens + " parts.");
                while (_pos < _s.Length && char.IsWhiteSpace(_s[_pos])) _pos++;
                TokStart = _pos;
                if (_pos >= _s.Length) { Kind = Tok.End; return; }
                char c = _s[_pos];
                switch (c)
                {
                    case '+': _pos++; Kind = Tok.Plus; return;
                    case '-': _pos++; Kind = Tok.Minus; return;
                    case '*': _pos++; Kind = Tok.Star; return;
                    case '/': _pos++; Kind = Tok.Slash; return;
                    case '(': _pos++; Kind = Tok.LParen; return;
                    case ')': _pos++; Kind = Tok.RParen; return;
                    case '{':
                        {
                            int end = _s.IndexOf('}', _pos + 1);
                            if (end < 0) throw new FormatException("A sensor id that starts at position " + (_pos + 1) + " has no closing '}'.");
                            string id = _s.Substring(_pos + 1, end - _pos - 1).Trim();
                            if (id.Length == 0) throw new FormatException("Empty sensor id at position " + (_pos + 1) + ".");
                            if (id.Length > MaxIdLength) throw new FormatException("A sensor id is longer than " + MaxIdLength + " characters.");
                            if (id.IndexOf('{') >= 0) throw new FormatException("'{' inside a sensor id at position " + (_pos + 1) + ".");
                            foreach (char ch in id) if (char.IsControl(ch)) throw new FormatException("A sensor id has a control character.");
                            _id = id;
                            _pos = end + 1;
                            Kind = Tok.Id;
                            return;
                        }
                }
                if (char.IsDigit(c) || c == '.')
                {
                    int start = _pos;
                    while (_pos < _s.Length && (char.IsDigit(_s[_pos]) || _s[_pos] == '.')) _pos++;
                    // An exponent: 1e3, 2.5E-2.
                    if (_pos < _s.Length && (_s[_pos] == 'e' || _s[_pos] == 'E'))
                    {
                        int save = _pos++;
                        if (_pos < _s.Length && (_s[_pos] == '+' || _s[_pos] == '-')) _pos++;
                        if (_pos < _s.Length && char.IsDigit(_s[_pos])) { while (_pos < _s.Length && char.IsDigit(_s[_pos])) _pos++; }
                        else _pos = save;
                    }
                    string t = _s.Substring(start, _pos - start);
                    if (!double.TryParse(t, NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out _num)
                        || double.IsInfinity(_num) || double.IsNaN(_num))
                        throw new FormatException("'" + t + "' is not a number.");
                    Kind = Tok.Num;
                    return;
                }
                throw new FormatException("'" + c + "' at position " + (_pos + 1) + " is not allowed: use sensor ids in braces, numbers, + - * / and parentheses.");
            }

            void Emit(Op op, double value = 0, int r = 0)
            {
                Prog.Add(new Step { Op = op, Value = value, Ref = r });
                if (op == Op.Push || op == Op.Ref) { if (++_sp > MaxStack) MaxStack = _sp; }
                else if (op != Op.Neg) _sp--;
            }

            // expr := term (('+'|'-') term)*
            public void Expr(int unused)
            {
                if (++_depth > MaxDepth) throw new FormatException("The expression is nested more than " + MaxDepth + " levels deep.");
                Term();
                while (Kind == Tok.Plus || Kind == Tok.Minus)
                {
                    var op = Kind == Tok.Plus ? Op.Add : Op.Sub;
                    Next();
                    Term();
                    Emit(op);
                }
                _depth--;
            }

            // term := unary (('*'|'/') unary)*
            void Term()
            {
                Unary();
                while (Kind == Tok.Star || Kind == Tok.Slash)
                {
                    var op = Kind == Tok.Star ? Op.Mul : Op.Div;
                    Next();
                    Unary();
                    Emit(op);
                }
            }

            // unary := ('-'|'+') unary | primary
            void Unary()
            {
                if (Kind == Tok.Minus || Kind == Tok.Plus)
                {
                    bool neg = Kind == Tok.Minus;
                    if (++_depth > MaxDepth) throw new FormatException("The expression is nested more than " + MaxDepth + " levels deep.");
                    Next();
                    Unary();
                    _depth--;
                    if (neg) Emit(Op.Neg);
                    return;
                }
                Primary();
            }

            // primary := number | {id} | '(' expr ')'
            void Primary()
            {
                switch (Kind)
                {
                    case Tok.Num: Emit(Op.Push, _num); Next(); return;
                    case Tok.Id:
                        {
                            int i = RefIds.FindIndex(x => string.Equals(x, _id, StringComparison.OrdinalIgnoreCase));
                            if (i < 0)
                            {
                                if (RefIds.Count >= MaxRefs) throw new FormatException("Use at most " + MaxRefs + " different sensors.");
                                RefIds.Add(_id);
                                i = RefIds.Count - 1;
                            }
                            RefCount++;
                            Emit(Op.Ref, 0, i);
                            Next();
                            return;
                        }
                    case Tok.LParen:
                        Next();
                        Expr(0);
                        if (Kind != Tok.RParen) throw new FormatException("Missing ')' at position " + (TokStart + 1) + ".");
                        Next();
                        return;
                    default:
                        throw new FormatException("Expected a sensor, a number or '(' but found " + Describe() + " at position " + (TokStart + 1) + ".");
                }
            }
        }
    }

    // Custom sensors of a recording: the series added for each definition, with what they read, so a live run can compute
    // the samples it gets later (Extend).
    public sealed class CustomSeriesSet
    {
        sealed class Item
        {
            public SeriesData Target;
            public CustomExpression Expr;
            public SeriesData[] Inputs;
        }

        readonly Recording _rec;
        readonly List<Item> _items = new List<Item>();
        double[] _inputs = new double[0], _stack = new double[0];

        internal CustomSeriesSet(Recording rec) { _rec = rec; }

        // The ids added to the recording.
        public IEnumerable<string> Ids { get { return _items.Select(i => i.Target.Info.Id); } }
        public int Count { get { return _items.Count; } }

        internal void Add(SeriesData target, CustomExpression expr, SeriesData[] inputs)
        {
            _items.Add(new Item { Target = target, Expr = expr, Inputs = inputs });
            if (inputs.Length > _inputs.Length) _inputs = new double[inputs.Length];
            if (expr.StackSize > _stack.Length) _stack = new double[expr.StackSize];
        }

        // Computes the samples the recording got since the last call (all of them the first time). A sample row dropped by
        // the reader (a row cut by a crash) is dropped here too.
        public void Extend()
        {
            int n = _rec.Count;
            var view = new ArraySegmentList(_inputs);
            foreach (var it in _items)
            {
                var vals = it.Target.Values;
                if (vals.Count > n) vals.RemoveRange(n, vals.Count - n);
                for (int i = vals.Count; i < n; i++)
                {
                    for (int k = 0; k < it.Inputs.Length; k++)
                    {
                        var iv = it.Inputs[k].Values;
                        _inputs[k] = i < iv.Count ? iv[i] : double.NaN;
                    }
                    view.Count = it.Inputs.Length;
                    vals.Add((float)it.Expr.Eval(view, _stack));
                }
            }
        }

        // Takes the custom series out of the recording again (the definitions changed).
        public void Remove()
        {
            foreach (var it in _items)
            {
                _rec.Series.Remove(it.Target);
                _rec.ById.Remove(it.Target.Info.Id);
            }
            _items.Clear();
        }

        // A read-only view of the first Count values of an array, without allocating per sample.
        sealed class ArraySegmentList : IReadOnlyList<double>
        {
            readonly double[] _a;
            public int Count { get; set; }
            public ArraySegmentList(double[] a) { _a = a; }
            public double this[int index] { get { return _a[index]; } }
            public IEnumerator<double> GetEnumerator() { for (int i = 0; i < Count; i++) yield return _a[i]; }
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() { return GetEnumerator(); }
        }
    }

    public static class CustomSensors
    {
        public const int MaxDefinitions = 32;

        // "CPU + GPU power" -> "cpu-gpu-power"; "Clock/W" -> "clock-w". Lowercase ASCII letters and digits joined by '-'.
        public static string Slug(string name)
        {
            var sb = new StringBuilder();
            bool dash = false;
            foreach (char c0 in (name ?? "").Trim().ToLowerInvariant())
            {
                char c = c0;
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
                {
                    if (dash && sb.Length > 0) sb.Append('-');
                    sb.Append(c);
                    dash = false;
                }
                else dash = true;
                if (sb.Length >= 48) break;
            }
            return sb.Length > 0 ? sb.ToString() : "sensor";
        }

        // Checks a definition; returns null when it can be used, else why not. others: the definitions already there (a
        // name that gives the same id as one of them is refused).
        public static string Check(CustomSensorDef d, IEnumerable<CustomSensorDef> others = null)
        {
            if (d == null) return "Nothing to check.";
            string name = (d.Name ?? "").Trim();
            if (name.Length == 0) return "Enter a name.";
            if (name.Length > CustomSensorDef.MaxName) return "The name is longer than " + CustomSensorDef.MaxName + " characters.";
            if ((d.Name ?? "").Any(char.IsControl)) return "The name has a control character.";
            if ((d.Unit ?? "").Length > CustomSensorDef.MaxUnit) return "The unit is longer than " + CustomSensorDef.MaxUnit + " characters.";
            if ((d.Unit ?? "").Any(char.IsControl)) return "The unit has a control character.";
            if (others != null && others.Any(o => o != d && o != null && o.Slug == d.Slug)) return "Another custom sensor already has this name (" + d.Id + ").";
            string error;
            var e = CustomExpression.Parse(d.Expression, out error);
            if (e == null) return error;
            if (e.Refs.Any(r => r.StartsWith(CustomSensorDef.IdPrefix, StringComparison.OrdinalIgnoreCase)))
                return "A custom sensor cannot use another custom sensor.";
            return null;
        }

        // Adds a series per usable definition whose inputs the recording has, computed for every sample it has now.
        // A definition with a missing input, a bad expression, or whose id the recording already holds (a saved file with
        // that series keeps its own) is skipped. Returns the set, for Extend (live runs) and Remove.
        public static CustomSeriesSet Apply(Recording rec, IEnumerable<CustomSensorDef> defs)
        {
            var set = new CustomSeriesSet(rec);
            if (rec == null || defs == null) return set;
            var list = defs.Where(d => d != null).Take(MaxDefinitions).ToList();
            foreach (var d in list)
            {
                if (Check(d, list) != null) continue;
                if (rec.Get(d.Id) != null) continue;
                string error;
                var expr = CustomExpression.Parse(d.Expression, out error);
                var inputs = expr.Refs.Select(rec.Get).ToArray();
                if (inputs.Any(x => x == null)) continue;
                string unit = (d.Unit ?? "").Trim();
                var info = new SeriesInfo
                {
                    Id = d.Id, Name = d.Name.Trim(), Hardware = "Custom", Unit = unit,
                    Type = unit.Length > 0 ? Units.TypeFor(unit, d.Name) : "Value"
                };
                var target = new SeriesData { Info = info };
                rec.Series.Add(target);
                rec.ById[info.Id] = target;
                set.Add(target, expr, inputs);
            }
            set.Extend();
            return set;
        }
    }
}
