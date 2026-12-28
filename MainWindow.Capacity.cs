using System.Windows;
using TodoApp.Models;
using TodoApp.Services;
using TodoApp.Views;

namespace TodoApp;

public partial class MainWindow
{
    internal TodoItem[] PlanningRows() => _all.SelectMany(t => t.Flatten()).Select(t => t.Item).ToArray();

    internal QuickChange CommitSuggestion(TimeSuggestion selection, DateTime now)
    {
        var vm = FindVmById(selection.Id);
        if (vm == null || !CanCapture || vm.IsDone || _timedTask == vm || vm.Item.PlanAt != null ||
           selection.Start == null || selection.Risk || selection.Name != vm.Text || selection.Due != vm.DueAt ||
           selection.Duration != vm.Item.EstimatedMinutes || selection.Duration <= 0 ||
           selection.Start.Value.AddMinutes(selection.Duration) <= now ||
           selection.Due < selection.Start.Value.AddMinutes(selection.Duration)) return new(Loc.Get("Actions.Stale"));
        var current = PlannerFor(vm).Suggest(selection.Start.Value, selection.Duration);
        if (current?.Start != selection.Start || now > selection.Start.Value.AddMinutes(1)) return new(Loc.Get("Actions.Stale"));
        return SetTimePlan(vm, selection.Start, selection.Duration);
    }

    internal void EditCapacity(Guid id)
    {
        if (FindVmById(id) is not { } vm || !CanCapture) return;
        ShowFromTray(); RevealTask(vm); OpenTimePlan(vm, null);
    }
    internal QuickChange CommitWeek(WeekProposal proposal, DateTime now)
    {
        bool Writable()=>CanCapture && !_suppressSave && !TodoStorage.LastLoadFailed;
        QuickChange Stale()=>new(Loc.Get("Actions.Stale"));
        if (!Writable() || !proposal.Feasible || proposal.Hours!=_settings.PlanningHours ||
            now>proposal.From.AddMinutes(1) || now<proposal.From.AddMinutes(-1))return Stale();
        var fresh=WeekProposal.Create(PlanningRows(),proposal.Rows.Select(r=>r.Id),_settings.PlanningHours,proposal.From);
        if(!fresh.Feasible || !fresh.Rows.SequenceEqual(proposal.Rows))return Stale();
        var tasks=new List<(TodoViewModel Task,TimeSuggestion Plan)>();
        foreach(var row in fresh.Rows)
        {
            if(FindVmById(row.Id) is not {} task || task==_timedTask || task==_detailVm)return Stale();
            tasks.Add((task,row));
        }
        bool Persist(bool apply)
        {
            foreach(var pair in tasks)
                pair.Task.Item.PlannedStart=apply?pair.Plan.Start:null;
            foreach(var pair in tasks)pair.Task.RefreshPlan();
            if(_detailVm!=null && tasks.Any(pair=>pair.Task==_detailVm))PlanStatus.Text=_detailVm.PlanText;
            ScheduleTodoSave();
            ApplyFilter();
            return TodoStorage.TryFlush().Success;
        }
        if(!Persist(true)){Persist(false);return new(Loc.Get("Actions.Failed"));}
        bool Undo()
        {
            if(!Writable() || tasks.Any(pair=>FindVmById(pair.Plan.Id)!=pair.Task || pair.Task==_timedTask ||
                pair.Task==_detailVm || pair.Task.IsDone || pair.Task.Item.PlannedStart!=pair.Plan.Start ||
                pair.Task.Text!=pair.Plan.Name || pair.Task.DueAt!=pair.Plan.Due || pair.Task.Item.EstimatedMinutes!=pair.Plan.Duration))
                return false;
            if(Persist(false))return true;
            Persist(true);
            return false;
        }
        return new(Loc.Get("Actions.Saved")+" · "+tasks.Count,Undo);
    }
    void OpenCapacity_Click(object sender, RoutedEventArgs e) => OpenToolbox("Week");
    internal void CapacitySettings(Window owner) => ShowWorkReview(owner);
}
