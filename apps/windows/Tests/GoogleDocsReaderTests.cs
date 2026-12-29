using Automaatkorrektor.Core;

namespace Automaatkorrektor.Tests;

public class GoogleDocsReaderTests
{
    [Theory]
    [InlineData("https://docs.google.com/document/d/abc/edit?tab=t.0", true)]
    [InlineData("https://docs.google.com/document/u/1/d/abc/edit", true)]
    [InlineData("http://docs.google.com/document/d/abc/edit", false)]
    [InlineData("https://docs.google.com:8443/document/d/abc/edit", false)]
    [InlineData("https://docs.google.com.example.ee/document/d/abc/edit", false)]
    [InlineData("https://example.ee/?x=https://docs.google.com/document/d/abc", false)]
    [InlineData("https://docs.google.com@example.ee/document/d/abc", false)]
    [InlineData("https://docs.google.com/spreadsheets/d/abc/edit", false)]
    [InlineData("https://mail.google.com/mail/u/0/", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Recognises_only_google_docs_documents(string? address, bool expected) =>
        Assert.Equal(expected, GoogleDocs.IsDocumentAddress(address));

    [Fact]
    public async Task Other_fields_never_use_the_clipboard()
    {
        var copier = new FakeCopier("lõikelaud");

        Assert.Equal("väli", await Read(copier, allowed: true, focused: [false]));
        Assert.Equal(0, copier.Copies);
    }

    [Fact]
    public async Task Nothing_is_copied_without_permission()
    {
        var copier = new FakeCopier("lõikelaud");

        await AssertProblem(SelectionProblem.GoogleDocsNotAllowed, Read(copier, allowed: false, focused: [true]));
        Assert.Equal(0, copier.Copies);
    }

    [Fact]
    public async Task Copies_the_selection_once()
    {
        var copier = new FakeCopier("Tere, maailm");

        Assert.Equal("Tere, maailm", await Read(copier, allowed: true, focused: [true, true]));
        Assert.Equal(1, copier.Copies);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \r\n")]
    public async Task Empty_copy_means_no_selection(string? copied) =>
        await AssertProblem(
            SelectionProblem.NoSelection,
            Read(new FakeCopier(copied), allowed: true, focused: [true, true])
        );

    [Fact]
    public async Task Length_limit_applies()
    {
        var longest = new string('a', SelectedTextReader.MaximumLength);

        Assert.Equal(longest, await Read(new FakeCopier(longest), allowed: true, focused: [true, true]));
        await AssertProblem(
            SelectionProblem.TooLong,
            Read(new FakeCopier(longest + "a"), allowed: true, focused: [true, true])
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Only_other_fields_are_read_as_a_whole(bool isDocument)
    {
        var reader = new GoogleDocsReader(new OtherFields(), _ => Task.FromResult(isDocument), () => true, new FakeCopier("x"));
        var read = reader.ReadFieldAsync(CancellationToken.None);
        if (isDocument)
        {
            await AssertProblem(SelectionProblem.NoSelection, read);
        }
        else
        {
            Assert.Equal("kogu väli", await read);
        }
    }

    [Fact]
    public async Task A_longer_text_can_be_allowed_for_checking_a_correction()
    {
        var text = new string('a', SelectedTextReader.MaximumLength + 2);
        var reader = new GoogleDocsReader(new OtherFields(), _ => Task.FromResult(true), () => true, new FakeCopier(text));
        Assert.Equal(text, await reader.ReadAsync(CancellationToken.None, text.Length));
    }

    [Fact]
    public async Task Text_is_dropped_when_focus_leaves_the_document() =>
        await AssertProblem(
            SelectionProblem.FocusChanged,
            Read(new FakeCopier("tekst"), allowed: true, focused: [true, false])
        );

    private static Task<string> Read(FakeCopier copier, bool allowed, bool[] focused)
    {
        var answers = new Queue<bool>(focused);
        return new GoogleDocsReader(
            new OtherFields(),
            _ => Task.FromResult(answers.Dequeue()),
            () => allowed,
            copier
        ).ReadAsync(CancellationToken.None);
    }

    private static async Task AssertProblem(SelectionProblem expected, Task<string> read) =>
        Assert.Equal(expected, (await Assert.ThrowsAsync<SelectionException>(() => read)).Problem);

    private sealed class OtherFields : ISelectionReader
    {
        public Task<string> ReadAsync(CancellationToken cancellation, int maximumLength = SelectedTextReader.MaximumLength) => Task.FromResult("väli");

        public Task<string> ReadFieldAsync(CancellationToken cancellation, int maximumLength = SelectedTextReader.MaximumLength) => Task.FromResult("kogu väli");
    }

    private sealed class FakeCopier(string? text) : ISelectionCopier
    {
        public int Copies { get; private set; }

        public Task<string?> CopyAsync(CancellationToken cancellation)
        {
            Copies++;
            return Task.FromResult(text);
        }
    }
}
