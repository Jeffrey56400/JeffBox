namespace TodoApp.Services;

public sealed partial class Loc
{
    static IEnumerable<KeyValuePair<string, (string Zh, string En)>> ControlsStrings() => new KeyValuePair<string, (string Zh, string En)>[]
    {
        new("Controls.DateJumpTip", ("点击选择月份或年份", "Click to pick month or year")),
        new("Controls.DateJumpMonthTip", ("点击选择年份", "Click to pick year")),
        new("Controls.DateYearFmt", ("{0}年", "{0}")),
        new("Controls.DateYearRangeFmt", ("{0} - {1} 年", "{0} - {1}")),
        new("Controls.DateFieldName", ("选择日期", "Pick date")),
        new("Controls.DatePrevName", ("上一页", "Previous")),
        new("Controls.DateNextName", ("下一页", "Next")),
        new("Controls.HotkeyBoxName", ("快捷键输入框：{0}", "Hotkey input: {0}")),
        new("Controls.HotkeyOffName", ("停用{0}", "Disable {0}")),
        new("Controls.DialogInputName", ("输入内容", "Dialog text input")),
    };
}
