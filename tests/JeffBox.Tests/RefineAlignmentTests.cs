using TodoApp.Services;

namespace JeffBox.Tests;

public sealed class RefineAlignmentTests
{
    [Fact]
    public void DistinguishesAnEmptyLineFromAMissingOne()
    {
        var result = PreviewAlignment.Compare("one\r\ntwo\r\nlast", "one\n\ntwo\nnew");
        Assert.False(result.Limited);
        Assert.Collection(result.Changes, first =>
        {
            Assert.Null(first.Original); Assert.Equal(2, first.Current);
            Assert.Equal(0, first.Range.AfterLength);
        }, second =>
        {
            Assert.Equal(3, second.Original); Assert.Equal(4, second.Current);
            Assert.Equal(10, second.Range.From);
            Assert.Equal(9, second.Range.To);
        });
    }

    [Fact]
    public void LargeRepeatedInputsAreBoundedAndRemainNavigable()
    {
        var paragraphs = string.Join('\n', Enumerable.Repeat("a", 12000));
        var comparison = PreviewAlignment.Compare("x\n" + paragraphs + "\ny", "z\n" + paragraphs + "\nw");
        Assert.True(comparison.Limited);
        Assert.Equal(2, comparison.Changes.Count);
        Assert.ThrowsAny<OperationCanceledException>(() => PreviewAlignment.Compare("a", "b", new(true)));
    }

    [Fact]
    public void AlignmentIsLosslessAndKeepsTheLongestOrderedSubsequence()
    {
        var random = new Random(3613);
        string[] MakeLines() => Enumerable.Range(0, random.Next(1, 28)).Select(n => new[] { "甲", "🍀", "", "bbb", "𠮷", "U" }[random.Next(6)]).ToArray();
        for (int round = 0; round < 240; round++)
        {
            var old = MakeLines(); var current = MakeLines();
            string a = string.Join("\r\n", old), b = string.Join('\n', current);
            var scan = PreviewAlignment.Compare(a, b);
            var score = new int[old.Length + 1, current.Length + 1];
            for (int i = 0; i < old.Length; i++)
                for (int j = 0; j < current.Length; j++)
                    score[i + 1, j + 1] = old[i] == current[j] ? score[i, j] + 1 : Math.Max(score[i, j + 1], score[i + 1, j]);
            var unchangedA = old.ToList(); var unchangedB = current.ToList();
            foreach (var row in scan.Changes.AsEnumerable().Reverse())
            {
                if (row.Original is int i)
                {
                    Assert.Equal(old[i - 1], a.Substring(row.Range.From, row.Range.BeforeLength));
                    unchangedA.RemoveAt(i - 1);
                }
                if (row.Current is int j)
                {
                    Assert.Equal(current[j - 1], b.Substring(row.Range.To, row.Range.AfterLength));
                    unchangedB.RemoveAt(j - 1);
                }
            }
            Assert.Equal(unchangedA, unchangedB);
            Assert.Equal(score[old.Length, current.Length], unchangedA.Count);
        }
    }
}
