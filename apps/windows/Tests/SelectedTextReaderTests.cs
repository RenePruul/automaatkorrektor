using Automaatkorrektor.Core;

namespace Automaatkorrektor.Tests;

public class SelectedTextReaderTests
{
    [Fact]
    public async Task Eligible_selection_is_returned()
    {
        var element = new FakeElement { Text = "Tere, õhtu!" };
        Assert.Equal("Tere, õhtu!", await Read(element));
        Assert.Equal(1, element.Reads);
    }

    public static TheoryData<FakeElement, SelectionProblem> Ineligible =>
        new()
        {
            { new() { IsSupportedApplication = false }, SelectionProblem.UnsupportedApplication },
            { new() { IsElevated = true }, SelectionProblem.ElevatedApplication },
            { new() { IsPassword = true }, SelectionProblem.PasswordField },
            { new() { IsFocusedTextField = false }, SelectionProblem.UnsupportedField },
            { new() { HasSingleSelection = false }, SelectionProblem.NoSelection },
            { new() { IsEmpty = true }, SelectionProblem.NoSelection },
            { new() { IsReadOnly = true }, SelectionProblem.UnsupportedField },
        };

    [Theory]
    [MemberData(nameof(Ineligible), DisableDiscoveryEnumeration = true)]
    public async Task Ineligible_targets_are_rejected_before_text_is_read(
        FakeElement element,
        SelectionProblem expected
    )
    {
        var error = await Assert.ThrowsAsync<SelectionException>(() => Read(element));
        Assert.Equal(expected, error.Problem);
        Assert.Equal(0, element.Reads);
    }

    [Fact]
    public async Task All_text_is_read_only_while_nothing_is_selected()
    {
        var caret = new SelectedTextReader(() => new FakeElement { HasSingleSelection = false });
        Assert.Equal("Tere", await caret.ReadFieldAsync(CancellationToken.None));
        var selected = new SelectedTextReader(() => new FakeElement());
        var error = await Assert.ThrowsAsync<SelectionException>(() => selected.ReadFieldAsync(CancellationToken.None));
        Assert.Equal(SelectionProblem.NoSelection, error.Problem);
    }

    [Fact]
    public async Task A_password_field_is_not_read_as_a_whole()
    {
        var element = new FakeElement { HasSingleSelection = false, IsPassword = true };
        var error = await Assert.ThrowsAsync<SelectionException>(
            () => new SelectedTextReader(() => element).ReadFieldAsync(CancellationToken.None)
        );
        Assert.Equal((SelectionProblem.PasswordField, 0), (error.Problem, element.Reads));
    }

    [Fact]
    public async Task Missing_focus_is_unsupported()
    {
        var error = await Assert.ThrowsAsync<SelectionException>(() => Read(null));
        Assert.Equal(SelectionProblem.UnsupportedField, error.Problem);
    }

    [Fact]
    public async Task Length_limit_is_inclusive()
    {
        Assert.Equal(10_000, (await Read(new() { Text = new string('a', 10_000) })).Length);
        var error = await Assert.ThrowsAsync<SelectionException>(
            () => Read(new() { Text = new string('a', 10_001) })
        );
        Assert.Equal(SelectionProblem.TooLong, error.Problem);
    }

    [Fact]
    public async Task Whitespace_counts_as_no_selection()
    {
        var error = await Assert.ThrowsAsync<SelectionException>(() => Read(new() { Text = " \r\n\t" }));
        Assert.Equal(SelectionProblem.NoSelection, error.Problem);
    }

    [Fact]
    public async Task Focus_change_during_the_read_discards_the_text()
    {
        FakeElement[] changes =
        [
            new() { Id = 2 },
            new() { ProcessId = 2 },
            new() { IsPassword = true },
            new() { IsFocusedTextField = false },
        ];
        foreach (var after in changes)
        {
            var focus = new Queue<FakeElement>([new FakeElement(), after]);
            var reader = new SelectedTextReader(focus.Dequeue);
            var error = await Assert.ThrowsAsync<SelectionException>(
                () => reader.ReadAsync(CancellationToken.None)
            );
            Assert.Equal(SelectionProblem.FocusChanged, error.Problem);
        }
    }

    [Fact]
    public async Task Hung_or_broken_targets_are_unavailable()
    {
        using var release = new ManualResetEventSlim();
        var hung = new SelectedTextReader(
            () =>
            {
                release.Wait();
                return null;
            },
            TimeSpan.FromMilliseconds(50)
        );
        var broken = new SelectedTextReader(() => throw new InvalidOperationException());
        foreach (var reader in new[] { hung, broken })
        {
            var error = await Assert.ThrowsAsync<SelectionException>(
                () => reader.ReadAsync(CancellationToken.None)
            );
            Assert.Equal(SelectionProblem.Unavailable, error.Problem);
        }

        release.Set();
    }

    private static Task<string> Read(FakeElement? element) =>
        new SelectedTextReader(() => element).ReadAsync(CancellationToken.None);

    public sealed class FakeElement : IFocusedElement, ISelectedRange
    {
        public int Id { get; init; } = 1;
        public int ProcessId { get; init; } = 1;
        public bool IsSupportedApplication { get; init; } = true;
        public bool IsElevated { get; init; }
        public bool IsPassword { get; init; }
        public bool IsFocusedTextField { get; init; } = true;
        public bool HasSingleSelection { get; init; } = true;
        public bool IsEmpty { get; init; }
        public bool IsReadOnly { get; init; }
        public string Text { get; init; } = "Tere";
        public int Reads { get; private set; }

        public ISelectedRange? GetSelection() => HasSingleSelection ? this : null;

        public ISelectedRange? GetAll() => HasSingleSelection ? null : this;

        public bool IsSameAs(IFocusedElement other) => other is FakeElement fake && fake.Id == Id;

        public string GetText(int maximumLength)
        {
            Reads++;
            return Text[..Math.Min(Text.Length, maximumLength)];
        }
    }
}
