using System.IO;
using System.Text.Json;
using static TodoApp.Services.ToolFiles;

namespace TodoApp.Services;

internal sealed record GuideMark(double X, double Y, double EndX, double EndY, bool Arrow);
internal sealed record GuideFrame(string Source, string Digest, string Caption, GuideMark[] Marks);
internal sealed record GuideDraft(string Title, GuideFrame[] Steps)
{
    internal static void Save(string file, string title, IReadOnlyList<SourcePicture> steps, CancellationToken token)
    {
        if (steps.Count is 0 or > 100) throw new InvalidDataException(Loc.Get("Box.Empty"));
        var frames = steps.Select(p =>
        {
            token.ThrowIfCancellationRequested();
            return new GuideFrame(p.PathName, p.Signature(), p.Caption, p.Marks.Select(m => new GuideMark(
                m.From.X, m.From.Y, m.To.X, m.To.Y, m.Arrow)).ToArray());
        }).ToArray();
        var text = JsonSerializer.Serialize(new GuideDraft(title, frames));
        if (text.Length > 2000000) throw new InvalidDataException(Loc.Get("Box.Large"));
        token.ThrowIfCancellationRequested();
        Write(file, text);
    }

    internal static GuideDraft Read(string file)
    {
        LocalFiles.Validate(file);
        if (new FileInfo(file).Length > 2000000) throw new InvalidDataException(Loc.Get("Box.Large"));
        var draft = JsonSerializer.Deserialize<GuideDraft>(File.ReadAllText(file));
        if (draft == null || draft.Title == null || draft.Title.Length > 52 || draft.Steps is not { Length: > 0 and <= 100 } ||
            draft.Steps.Any(f => f == null || f.Caption == null || f.Caption.Length > 135 || f.Marks is not { Length: <= 2000 } || f.Marks.Any(m => m == null ||
            new[] { m.X, m.Y, m.EndX, m.EndY }.Any(n => !double.IsFinite(n) || n < 0 || n > 1)) || f.Digest?.Length != 64))
            throw new InvalidDataException(Loc.Get("Actions.Failed"));
        foreach (var step in draft.Steps) LocalPath(step.Source);
        return draft;
    }

    internal List<SourcePicture> Load(CancellationToken token)
    {
        var pictures = new List<SourcePicture>();
        foreach (var step in Steps)
        {
            token.ThrowIfCancellationRequested();
            var frame = new SourcePicture(step.Source) { Caption = step.Caption };
            if (frame.Signature() != step.Digest) throw new InvalidDataException(Loc.Get("Box.Stale") + " · " + step.Source);
            frame.Marks.AddRange(step.Marks.Select(m => new PictureMark(new(m.X, m.Y), new(m.EndX, m.EndY), m.Arrow)));
            pictures.Add(frame);
        }
        return pictures;
    }
}
