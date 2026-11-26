namespace TodoApp.Services;

public sealed partial class Loc
{
    static IEnumerable<KeyValuePair<string, (string Zh, string En)>> ControlsStrings() => new KeyValuePair<string, (string Zh, string En)>[]
    {
        new("Controls.DateJumpTip", ("点击选择月份或年份", "Click to pick month or year")),
        new("Controls.DateJumpMonthTip", ("点击选择年份", "Click to pick year")),
        new("Controls.DateYearFmt", ("{0}年", "{0}")),
        new("Controls.DateYearRangeFmt", ("{0} - {1} 年", "{0} - {1}")),
    };
}
