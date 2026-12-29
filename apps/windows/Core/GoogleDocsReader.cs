namespace Automaatkorrektor.Core;

public static class GoogleDocs
{
    public static bool IsDocumentAddress(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && uri.Host == "docs.google.com"
        && uri.AbsolutePath.StartsWith("/document/", StringComparison.Ordinal);
}

/// <summary>Copies the selection of the active application and puts the clipboard back.</summary>
public interface ISelectionCopier
{
    /// <returns>The copied text, or null when nothing was copied.</returns>
    Task<string?> CopyAsync(CancellationToken cancellation);
}

/// <summary>
/// Google Docs draws its text as an image, so the selection can only be copied. This happens
/// only inside a Google Docs document and only when the user has allowed it in settings.
/// </summary>
public sealed class GoogleDocsReader(
    ISelectionReader otherFields,
    Func<CancellationToken, Task<bool>> isDocumentFocused,
    Func<bool> isAllowed,
    ISelectionCopier copier
) : ISelectionReader
{
    public async Task<string> ReadAsync(CancellationToken cancellation, int maximumLength = SelectedTextReader.MaximumLength)
    {
        if (!await isDocumentFocused(cancellation))
        {
            return await otherFields.ReadAsync(cancellation, maximumLength);
        }

        if (!isAllowed())
        {
            throw new SelectionException(SelectionProblem.GoogleDocsNotAllowed);
        }

        var text = await copier.CopyAsync(cancellation);
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new SelectionException(SelectionProblem.NoSelection);
        }

        if (text.Length > maximumLength)
        {
            throw new SelectionException(SelectionProblem.TooLong);
        }

        if (!await isDocumentFocused(cancellation))
        {
            throw new SelectionException(SelectionProblem.FocusChanged);
        }

        return text;
    }

    /// <summary>A document can be very long and selecting all of it would lose the user's place.</summary>
    public async Task<string> ReadFieldAsync(CancellationToken cancellation, int maximumLength = SelectedTextReader.MaximumLength) =>
        await isDocumentFocused(cancellation)
            ? throw new SelectionException(SelectionProblem.NoSelection)
            : await otherFields.ReadFieldAsync(cancellation, maximumLength);
}
