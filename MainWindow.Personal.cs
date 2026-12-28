using System.IO;
using System.Windows;
using TodoApp.Models;
using TodoApp.Services;

namespace TodoApp;

public partial class MainWindow
{
    internal async Task OpenToolNote(string file, NoteLink? link = null)
    {
        if (!CanCapture) return;
        ShowFromTray();
        if (link == null) await ActivateSearchResultAsync(new(SearchKind.Note, file, "", ""));
        else if (await EnsureMdView().OpenAtAsync(file, link.Line, link))
        {
            CloseOverlaysBeforeToolSwitch();
            SwitchTool(ToolTab.Md);
        }
    }

    void OpenPersonalRecord_Click(object sender, RoutedEventArgs e)
    {
        if (_detailVm?.Item.LifeLink?.Split('/') is not [string key, string field]) return;
        OpenToolbox(field == "loan" ? "Home" : "Warranty", new ToolInput(Source: key));
    }

    internal TodoViewModel? FindReminder(string key) =>
        _all.SelectMany(t => t.Flatten()).FirstOrDefault(t => t.Item.LifeLink == key && !t.IsDone);

    internal bool HasActiveLifeTask(LifeItem row) =>
        _all.SelectMany(t => t.Flatten()).Any(t => t.Item.LifeLink?.StartsWith(row.Id.ToString("N") + "/", StringComparison.Ordinal) == true && !t.IsDone);

    internal bool SetLifeReminder(LifeItem row, string type, DateTime? trigger)
    {
        if (!CanCapture || _suppressSave || TodoStorage.LastLoadFailed) return false;
        var key = row.Key(type);
        var task = FindReminder(key);
        if (trigger == null)
        {
            if (task == null) return true;
            if (task.Item.Recurrence != TodoRecurrence.None) return false;
            var result = new SearchResult(SearchKind.Todo, task.Id.ToString(), task.Text, "");
            return ChangeSearchTask(result).Undo != null;
        }
        var date = row.Dates().Single(x => x.Type == type);
        string title = date.Action + " · " + row.Name;
        if (task == null)
        {
            var saved = InsertTaskBatch([new(new TodoItem { Text = title, DueAt = trigger, Remind = true, LifeLink = key, LifeTitle=title,LifeAnchor=date.When,LifeScheduled=trigger })], out _);
            return saved.Undo != null;
        }
        return ApplyLifeSync([new(task,date.When,title,trigger.Value)]);
    }

    internal sealed record ReminderEdit(TodoViewModel Task,DateTime Anchor,string Title,DateTime Trigger)
    {
        internal string BeforeTitle {get;}=Task.Text;
        internal DateTime? BeforeDate {get;}=Task.DueAt;
        internal bool ReminderOn {get;}=Task.Remind;
        internal int Advance {get;}=Task.RemindAdvanceMinutes;
        internal DateTime? Snooze {get;}=Task.Item.SnoozedUntil;
        internal bool Stale=>Task.IsDone || Task.Text!=BeforeTitle || Task.DueAt!=BeforeDate ||
            Task.Remind!=ReminderOn || Task.RemindAdvanceMinutes!=Advance || Task.Item.SnoozedUntil!=Snooze;
        internal bool Manual=>Task.Item.LifeScheduled==null || BeforeDate!=Task.Item.LifeScheduled ||
            Task.Item.LifeTitle!=BeforeTitle || !ReminderOn || Advance!=0 || Snooze!=null;
        internal bool Different=>BeforeTitle!=Title || BeforeDate!=Trigger || !ReminderOn || Advance!=0 ||
            Task.Item.LifeAnchor.HasValue && Task.Item.LifeAnchor.Value.Date!=Anchor.Date;
        internal string Summary=>BeforeTitle+" · "+BeforeDate?.ToString("g")+Environment.NewLine+"→ "+Title+" · "+Trigger.ToString("g")+
            (Manual?Environment.NewLine+ToolFiles.T("已有自定提醒或旧版设置，请核对。","Check custom or legacy reminder settings."):"");
    }

    internal Dictionary<string,TodoViewModel> ReminderIndex()
    {
        var index=new Dictionary<string,TodoViewModel>(StringComparer.Ordinal);
        foreach(var item in _all.SelectMany(t=>t.Flatten()))
            if(!item.IsDone && item.Item.LifeLink is string key)index.TryAdd(key,item);
        return index;
    }

    internal List<ReminderEdit> PlanReminders(LifeItem before,LifeItem after,IReadOnlyDictionary<string,TodoViewModel>? index=null)
    {
        var result=new List<ReminderEdit>();
        foreach(var next in after.Dates())
        {
            var key=after.Key(next.Type);
            var task=index==null?FindReminder(key):index.GetValueOrDefault(key);
            if(task==null)continue;
            var old=before.Dates().FirstOrDefault(x=>x.Type==next.Type);
            var start=task.Item.LifeAnchor??before.Deferred.GetValueOrDefault(next.Type,old.When==default?next.When:old.When);
            var scheduled=task.Item.LifeScheduled??task.DueAt??start.AddHours(9);
            int lead=Math.Clamp((start.Date-scheduled.Date).Days,0,365);
            var trigger=next.When.Date.AddDays(-lead).Add(scheduled.TimeOfDay);
            result.Add(new(task,next.When,next.Action+" · "+after.Name,trigger));
        }
        return result;
    }

    internal bool ApplyLifeSync(IReadOnlyList<ReminderEdit> edits)
    {
        if(edits.Count==0)return true;
        if(!CanCapture || _suppressSave || TodoStorage.LastLoadFailed || edits.Any(e=>e.Stale || e.Task.Item.Recurrence!=TodoRecurrence.None ||
            _timedTask==e.Task || e.Task.Item.LifeLink==null || FindReminder(e.Task.Item.LifeLink)!=e.Task))return false;
        if(edits.Any(e=>e.Task==_detailVm))CloseDetail();
        if(edits.Any(e=>e.Stale))return false;
        var prior=edits.Select(e=>(e,e.Task.Item.LifeAnchor,e.Task.Item.LifeTitle,e.Task.Item.LifeScheduled)).ToArray();
        bool Flush()
        {
            ScheduleTodoSave();ApplyFilter();RescheduleReminderTimer();
            return TodoStorage.TryFlush().Success;
        }
        foreach(var edit in edits)
        {
            var task=edit.Task;
            task.Text=edit.Title;
            task.DueAt=edit.Trigger;
            task.Remind=true;task.RemindAdvanceMinutes=0;task.Item.SnoozedUntil=null;
            task.Item.LifeTitle=edit.Title;task.Item.LifeAnchor=edit.Anchor;task.Item.LifeScheduled=edit.Trigger;
        }
        if(Flush())return true;
        foreach(var (e,anchor,name,scheduled) in prior)
        {
            e.Task.Text=e.BeforeTitle;e.Task.DueAt=e.BeforeDate;e.Task.Remind=e.ReminderOn;
            e.Task.RemindAdvanceMinutes=e.Advance;e.Task.Item.SnoozedUntil=e.Snooze;
            e.Task.Item.LifeTitle=name;e.Task.Item.LifeAnchor=anchor;e.Task.Item.LifeScheduled=scheduled;
        }
        Flush();
        return false;
    }
}
