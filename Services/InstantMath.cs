using System.Globalization;

namespace TodoApp.Services;

// Only the finite grammar below is accepted. There are no identifiers, calls, or external providers.
internal static class InstantMath
{
    enum Kind { Number, Time, Bytes, Length, Mass }
    readonly record struct Unit(Kind Kind, decimal Scale, string Name);
    readonly record struct Amount(decimal Base, Kind Kind);
    static readonly Dictionary<string, Unit> Units = BuildUnits();
    static Dictionary<string, Unit> BuildUnits()
    {
        var units = new Dictionary<string, Unit>(StringComparer.OrdinalIgnoreCase);
        void Add(Kind kind, decimal factor, string name, params string[] aliases)
        {
            units.Add(name, new(kind, factor, name));
            foreach (string alias in aliases) units.Add(alias, units[name]);
        }
        Add(Kind.Time, 1, "s", "sec", "秒");
        Add(Kind.Time, 60, "min", "分钟", "分");
        Add(Kind.Time, 3600, "h", "hr", "小时");
        Add(Kind.Time, 86400, "d", "天");
        Add(Kind.Bytes, 1, "B", "字节");
        decimal dec = 1, bin = 1;
        foreach (var size in "KMGT")
        {
            Add(Kind.Bytes, dec *= 1000, size + "B");
            Add(Kind.Bytes, bin *= 1024, size + "iB");
        }
        Add(Kind.Length, 1, "m", "米");
        Add(Kind.Length, .01m, "cm", "厘米");
        Add(Kind.Length, .001m, "mm", "毫米");
        Add(Kind.Length, 1000, "km", "千米", "公里");
        Add(Kind.Mass, 1, "g", "克");
        Add(Kind.Mass, 1000, "kg", "公斤", "千克");
        return units;
    }

    internal static SearchResult Calculate(string input)
    {
        static SearchResult Error(string key) => new(SearchKind.MathError, "", Loc.Get(key), Loc.Get("Calc.Sample"));
        if (input.Length > 256) return Error("Calc.Limit");
        if (input.Length == 0) return Error("Calc.Title");
        try
        {
            var normalized = input.Replace('×', '*').Replace('÷', '/').Replace('−', '-')
                .Replace('（', '(').Replace('）', ')').Replace('：', ':').Replace("->", "→")
                .Replace(" to ", "→", StringComparison.OrdinalIgnoreCase).Replace('转', '→');
            string[] parts = normalized.Split('→', StringSplitOptions.TrimEntries);
            if (parts.Length > 2) throw new FormatException();
            string text = parts[0];
            int colon = text.IndexOf(':');
            if (colon >= 0)
            {
                int sign = text.IndexOfAny(['+', '-']);
                if (parts.Length != 1 || sign <= colon || !TodoQuickParse.TryParseClockTime(text[..sign].Trim(), out var at))
                    throw new FormatException();
                var change = new Parser(text[sign..]).Read();
                if (change.Kind != Kind.Time || change.Base != decimal.Truncate(change.Base)) throw new FormatException();
                decimal seconds = (decimal)at.TotalSeconds + change.Base;
                var days = decimal.Floor(seconds / 86400);
                var rest = TimeSpan.FromSeconds((double)(seconds - days * 86400));
                string clock = rest.ToString(rest.Seconds != 0 ? @"hh\:mm\:ss" : @"hh\:mm", CultureInfo.InvariantCulture);
                if (days != 0) clock += " (" + Loc.F("Calc.Days", days.ToString("+0;-0", CultureInfo.InvariantCulture)) + ")";
                return new(SearchKind.Math, clock, clock, Loc.Get("Calc.Tip"));
            }

            var raw = new Parser(text).Read();
            if (raw.Kind == Kind.Number)
            {
                if (parts.Length != 1) throw new FormatException();
                return new(SearchKind.Math, Number(raw.Base), Number(raw.Base), Loc.Get("Calc.Tip"));
            }
            string target = parts.Length == 2 ? parts[1] : raw.Kind switch
            {
                Kind.Time => EndsWithUnit(text, 60, raw.Kind) ? "h" : "min",
                Kind.Length => EndsWithUnit(text, 1, raw.Kind) ? "cm" : "m",
                Kind.Mass => EndsWithUnit(text, 1, raw.Kind) ? "kg" : "g",
                _ => SizeTarget(text)
            };
            if (!Units.TryGetValue(target, out var unit) || unit.Kind != raw.Kind) throw new FormatException();
            string value = Number(raw.Base / unit.Scale) + " " + unit.Name;
            var hint = raw.Kind == Kind.Bytes ? Loc.Get("Calc.Size") : Loc.Get("Calc.Tip");
            return new(SearchKind.Math, value, value, hint);
        }
        catch (DivideByZeroException) { return Error("Calc.Zero"); }
        catch (OverflowException) { return Error("Calc.Range"); }
        catch (InvalidOperationException) { return Error("Calc.Limit"); }
        catch (FormatException) { return Error("Calc.Bad"); }
    }

    static string Number(decimal number) => number == 0 ? "0" : number.ToString("G29", CultureInfo.InvariantCulture);
    static string Suffix(string text)
    {
        int i = text.Length;
        while (i > 0 && char.IsLetter(text[i - 1])) i--;
        return text[i..];
    }
    static bool EndsWithUnit(string text, decimal scale, Kind kind) =>
        Units.TryGetValue(Suffix(text), out var unit) && unit.Scale == scale && unit.Kind == kind;
    static string SizeTarget(string text) => Suffix(text).ToUpperInvariant() switch
    {
        "B" or "字节" => "KB",
        "KB" => "MB",
        "MB" => "GB",
        "GB" => "TB",
        "TB" => "GB",
        "KIB" => "MiB",
        "MIB" => "GiB",
        "GIB" => "TiB",
        "TIB" => "GiB",
        _ => "B"
    };

    sealed class Parser(string text)
    {
        int _at;
        void Skip() { while (_at < text.Length && char.IsWhiteSpace(text[_at])) _at++; }
        bool Eat(char value)
        {
            Skip();
            if (_at >= text.Length || text[_at] != value) return false;
            _at++;
            return true;
        }

        internal Amount Read()
        {
            var value = Sum(0);
            Skip();
            return _at == text.Length ? value : throw new FormatException();
        }

        Amount Sum(int depth)
        {
            if (depth > 16) throw new InvalidOperationException();
            var left = Product(depth);
            while (true)
            {
                bool add = Eat('+');
                if (!add && !Eat('-')) return left;
                var right = Product(depth);
                if (left.Kind != right.Kind) throw new FormatException();
                left = left with { Base = add ? left.Base + right.Base : left.Base - right.Base };
            }
        }

        Amount Product(int depth)
        {
            var left = Value(depth);
            while (true)
            {
                bool multiply = Eat('*');
                if (!multiply && !Eat('/')) return left;
                var right = Value(depth);
                if (right.Kind == Kind.Number)
                    left = new(multiply ? left.Base * right.Base : left.Base / right.Base, left.Kind);
                else if (multiply && left.Kind == Kind.Number) left = new(left.Base * right.Base, right.Kind);
                else if (!multiply && left.Kind == right.Kind) left = new(left.Base / right.Base, Kind.Number);
                else throw new FormatException();
            }
        }

        Amount Value(int depth)
        {
            decimal sign = Eat('-') ? -1 : 1;
            if (sign > 0) Eat('+');
            Amount value;
            if (Eat('('))
            {
                value = Sum(depth + 1);
                if (!Eat(')')) throw new FormatException();
            }
            else
            {
                Skip();
                int start = _at;
                while (_at < text.Length && (char.IsAsciiDigit(text[_at]) || text[_at] == '.')) _at++;
                if (_at == start || _at - start > 29 ||
                    !decimal.TryParse(text.AsSpan(start, _at - start), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
                    throw new FormatException();
                value = new(number, Kind.Number);
            }
            Skip();
            int prefix = _at;
            while (_at < text.Length && char.IsLetter(text[_at])) _at++;
            if (_at != prefix)
            {
                if (value.Kind != Kind.Number || !Units.TryGetValue(text[prefix.._at], out var unit)) throw new FormatException();
                value = new(value.Base * unit.Scale, unit.Kind);
            }
            return value with { Base = sign * value.Base };
        }
    }
}
