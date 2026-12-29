using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Automaatkorrektor.Core;

/// <summary>
/// Keeps technical errors in a file on this computer. Messages of exceptions are left out, because they
/// can quote the text being corrected; only kinds, codes and places in the program are written.
/// </summary>
public sealed class ErrorLog(string path, string version)
{
    private const int MaximumBytes = 200_000;
    private const int MaximumFrames = 20;
    private readonly object _gate = new();

    public string Path { get; } = path;

    /// <summary>The older half, kept when the file has become too long.</summary>
    private string PreviousPath => System.IO.Path.ChangeExtension(Path, ".old.log");

    /// <summary>Never throws: a failure to log must not cause another error.</summary>
    public void Write(Exception error)
    {
        if (IsExpected(error))
        {
            return;
        }

        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                if (new FileInfo(Path) is { Exists: true, Length: > MaximumBytes })
                {
                    File.Move(Path, PreviousPath, overwrite: true);
                }

                File.AppendAllText(Path, Describe(error, DateTimeOffset.Now));
            }
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            // There is nowhere left to report it.
        }
    }

    /// <summary>What the user can solve, such as selecting no text, is not an error of the program.</summary>
    private static bool IsExpected(Exception error) =>
        error switch
        {
            OperationCanceledException => true,
            SelectionException { Problem: var problem } => problem
                is not (
                    SelectionProblem.Unavailable
                    or SelectionProblem.TextChanged
                    or SelectionProblem.PartlyChanged
                    or SelectionProblem.CannotReplace
                    or SelectionProblem.CannotUndo
                    or SelectionProblem.PartlyUndone
                ),
            ServiceException { Failure: ServiceFailure.SentenceTooLong or ServiceFailure.TooManyLines } => true,
            _ => false,
        };

    private string Describe(Exception error, DateTimeOffset time)
    {
        var entry = new StringBuilder();
        entry.AppendLine($"{time:yyyy-MM-dd HH:mm:ss zzz} | {version} | {RuntimeInformation.OSDescription}");
        for (var cause = error; cause is not null; cause = cause.InnerException)
        {
            entry.AppendLine($"{cause.GetType().FullName} {Detail(cause)}".TrimEnd());

            // Without file names, which would contain the folders of whoever built the program.
            var frames = new StackTrace(cause, fNeedFileInfo: false).ToString().Split(Environment.NewLine);
            foreach (var frame in frames.Where(frame => frame.Length > 0).Take(MaximumFrames))
            {
                entry.AppendLine(frame.TrimEnd());
            }
        }

        return entry.AppendLine().ToString();
    }

    private static string Detail(Exception error) =>
        error switch
        {
            SelectionException { Problem: var problem } => problem.ToString(),
            ServiceException { Failure: var failure } => failure.ToString(),
            HttpRequestException { StatusCode: { } status } => $"{(int)status}",
            HttpRequestException { HttpRequestError: var kind } => kind.ToString(),
            _ => $"0x{error.HResult:X8}",
        };
}
