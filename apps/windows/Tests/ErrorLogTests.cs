using System.Net;
using Automaatkorrektor.Core;

namespace Automaatkorrektor.Tests;

public sealed class ErrorLogTests : IDisposable
{
    private const string UserText = "Minu salajane kiri";
    private readonly string _directory = Directory.CreateTempSubdirectory("automaatkorrektor-").FullName;
    private readonly ErrorLog _log;

    public ErrorLogTests() => _log = new ErrorLog(Path.Combine(_directory, "data", "errors.log"), "1.2.3");

    private string Content => File.Exists(_log.Path) ? File.ReadAllText(_log.Path) : string.Empty;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void An_error_is_written_with_its_cause_and_place_but_without_messages()
    {
        _log.Write(Thrown(new SelectionException(SelectionProblem.Unavailable, Thrown(new ArgumentException(UserText)))));
        Assert.Contains("1.2.3", Content);
        Assert.Contains("SelectionException Unavailable", Content);
        Assert.Contains("System.ArgumentException 0x80070057", Content);
        Assert.Contains(nameof(Thrown), Content);
        Assert.DoesNotContain(UserText, Content);
        Assert.DoesNotContain(".cs", Content);
    }

    [Fact]
    public void A_refused_request_is_written_with_its_status()
    {
        var cause = new HttpRequestException(UserText, null, HttpStatusCode.BadGateway);
        _log.Write(new ServiceException(ServiceFailure.ServerError, cause));
        Assert.Contains("ServiceException ServerError", Content);
        Assert.Contains("HttpRequestException 502", Content);
        Assert.DoesNotContain(UserText, Content);
    }

    [Fact]
    public void What_the_user_can_solve_is_not_written()
    {
        _log.Write(new SelectionException(SelectionProblem.NoSelection));
        _log.Write(new SelectionException(SelectionProblem.PasswordField));
        _log.Write(new ServiceException(ServiceFailure.SentenceTooLong));
        _log.Write(new TaskCanceledException());
        Assert.False(File.Exists(_log.Path));
    }

    [Fact]
    public void A_long_log_is_put_aside_once()
    {
        _log.Write(new InvalidOperationException());
        File.AppendAllText(_log.Path, new string('x', 200_000));
        _log.Write(new InvalidOperationException());
        Assert.True(new FileInfo(_log.Path).Length < 1_000);
        Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(_log.Path)!).Length);
    }

    [Fact]
    public void A_file_in_use_does_not_cause_another_error()
    {
        _log.Write(new InvalidOperationException());
        using var other = File.Open(_log.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        _log.Write(new InvalidOperationException());
    }

    private static Exception Thrown(Exception error)
    {
        try
        {
            throw error;
        }
        catch (Exception caught)
        {
            return caught;
        }
    }
}
