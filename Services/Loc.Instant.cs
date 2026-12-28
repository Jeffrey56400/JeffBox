namespace TodoApp.Services;

public sealed partial class Loc
{
    static IEnumerable<KeyValuePair<string, (string Zh, string En)>> InstantStrings() =>
        new Dictionary<string, (string Zh, string En)>
        {
            ["Calc.Title"] = ("即时计算", "Calculate"),
            ["Calc.Copy"] = ("复制结果", "Copy result"),
            ["Calc.Copied"] = ("已复制计算结果", "Result copied"),
            ["Calc.Tip"] = ("Enter 复制结果 · 可用 → 或 to 指定目标单位", "Enter copies · Use → or to for a target unit"),
            ["Calc.Sample"] = ("试试 129*3+46、15:40+45min 或 1024MB → MiB", "Try 129*3+46, 15:40+45min, or 1024MB → MiB"),
            ["Calc.Bad"] = ("算式或单位不匹配", "Check the expression or units"),
            ["Calc.Zero"] = ("除数不能为零", "Cannot divide by zero"),
            ["Calc.Range"] = ("数值超出范围", "Value out of range"),
            ["Calc.Limit"] = ("算式过长或嵌套过深", "Expression too long or deeply nested"),
            ["Calc.Days"] = ("{0} 天", "{0} days"),
            ["Calc.Clipboard"] = ("剪贴板暂不可用，请重试", "Clipboard unavailable. Try again."),
            ["Calc.Size"] = ("MB 按 1000 进位，MiB 按 1024 进位", "MB uses powers of 1000, MiB powers of 1024"),
            ["Calc.Scope"] = ("计算", "Math"),
        };
}
