using System.Text.Json;
using Automaatkorrektor.Core;

namespace Automaatkorrektor.Tests;

public class TartuNlpCorrectorTests
{
    [Fact]
    public async Task Sends_only_the_text_and_its_language()
    {
        using var server = new LoopbackServer(200, Response());
        await Correct(server, "Tere, õhtu! 👋");

        var request = Assert.Single(server.Requests);
        Assert.StartsWith("POST /v2 HTTP/1.1", request);
        var body = JsonDocument.Parse(request[(request.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..]);
        Assert.Equal(
            [("language", "et"), ("text", "Tere, õhtu! 👋")],
            body.RootElement.EnumerateObject().Select(property => (property.Name, property.Value.GetString()!))
        );
    }

    [Fact]
    public async Task Describes_changes_and_shows_the_word_next_to_an_added_comma()
    {
        using var server = new LoopbackServer(
            200,
            Response(
                Sentence(
                    "Ta ütles et ta tuleb homme koolis.",
                    "Ta ütles, et ta tuleb homme kooli.",
                    Change("", ",", 8, 8, 8, 9),
                    Change("koolis", "kooli", 27, 33, 28, 33)
                )
            )
        );
        var result = await Correct(server, "Ta ütles et ta tuleb homme koolis.");
        Assert.Equal(
            [new Suggestion("ütles", "ütles,", "lühike"), new Suggestion("koolis", "kooli", "lühike", Word: "koolis")],
            WithoutContext(result)
        );
        Assert.Equal("Ta ütles, et ta tuleb homme kooli.", result.CorrectedText);
    }

    [Fact]
    public async Task Suggestions_show_where_they_are_in_the_sentence()
    {
        const string Original = "Ma arvan et see väga pikk lause jätkub veel ja ta tuleb homme koolis.";
        using var server = new LoopbackServer(
            200,
            Response(
                Sentence(
                    Original,
                    "Ma arvan, et see väga pikk lause jätkub veel ja ta tuleb homme kooli.",
                    Change("", ",", 8, 8, 8, 9),
                    Change("koolis", "kooli", 62, 68, 63, 68)
                )
            )
        );
        Assert.Equal(
            [
                new SuggestionContext("Ma ", "arvan", " et see väga pikk lause jätkub…"),
                new SuggestionContext("…jätkub veel ja ta tuleb homme ", "koolis", "."),
            ],
            (await Correct(server, Original)).Suggestions.Select(suggestion => suggestion.Context)
        );
    }

    [Fact]
    public async Task Applying_one_suggestion_renews_the_context_of_the_others()
    {
        const string First = "Ma arvann et se on hea. ";
        const string Second = "Ta tuleb homme koolis.";
        using var server = new LoopbackServer(
            200,
            Response(
                Sentence(
                    First,
                    "Ma arvan et see on hea. ",
                    Change("arvann", "arvan", 3, 9, 3, 8),
                    Change("se", "see", 13, 15, 12, 15)
                ),
                Sentence(Second, "Ta tuleb homme kooli.", Change("koolis", "kooli", 15, 21, 15, 20))
            )
        );
        var rest = (await Correct(server, First + Second)).After(0, [1, 2])!;
        Assert.Equal("Ma arvan et se on hea. Ta tuleb homme koolis.", rest.Original);
        Assert.Equal(
            [new SuggestionContext("Ma arvan et ", "se", " on hea."), new SuggestionContext("Ta tuleb homme ", "koolis", ".")],
            rest.Suggestions.Select(suggestion => suggestion.Context)
        );

        var last = rest.After(1, [0])!;
        Assert.Equal("Ma arvan et se on hea. Ta tuleb homme kooli.", last.Original);
        Assert.Equal("Ma arvan et see on hea. Ta tuleb homme kooli.", last.CorrectedText);
        Assert.Equal([new TextChange(12, 2, "see")], last.ChangesFor([0]));
        Assert.Equal(new SuggestionContext("Ma arvan et ", "se", " on hea."), Assert.Single(last.Suggestions).Context);
    }

    [Theory]
    [InlineData("Tere", 0, 4, null, null)]
    [InlineData("üks\r\nkaks kolm\r\nneli", 5, 9, "", " kolm")]
    [InlineData("üks\tkaks", 4, 8, null, null)]
    [InlineData("abcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyz x", 53, 54, "…", "")]
    public void Context_stays_on_one_line_and_short(string text, int start, int end, string? left, string? right)
    {
        var context = SuggestionContext.Around(text, start, end);
        Assert.Equal((left, right), (context?.Left, context?.Right));
    }

    [Fact]
    public async Task Images_are_not_sent_and_stay_in_the_text()
    {
        using var server = new LoopbackServer(
            200,
            Response(
                Sentence("Tere Eriika", "Tere, Erika", Change("Eriika", "Erika", 5, 11, 6, 11)),
                Sentence("koolis\nTa tuleb", "kooli\nTa tuleb.", Change("koolis", "kooli", 0, 6, 0, 5), Change("", ".", 15, 15, 14, 15))
            )
        );
        var result = await Correct(server, "Tere Eriika\uFFFC\uFFFCkoolis\uFFFCTa tuleb");
        Assert.DoesNotContain(server.Requests, request => request.Contains('\uFFFC') || request.Contains("uFFFC"));
        Assert.EndsWith("\uFFFC\uFFFCkooli\uFFFCTa tuleb.", result.CorrectedText);
        Assert.All(result.Suggestions, suggestion => Assert.DoesNotContain('\uFFFC', suggestion.Before + suggestion.After));
    }

    [Fact]
    public async Task A_correction_never_removes_an_image_inside_a_sentence()
    {
        using var server = new LoopbackServer(
            200,
            Response(
                Sentence(
                    "Homme ma   lähen koolis.",
                    "Homme lähen kooli.",
                    Change("ma   lähen", "lähen", 6, 16, 6, 11),
                    Change("koolis", "kooli", 17, 23, 12, 17)
                )
            )
        );
        var result = await Correct(server, "Homme ma \uFFFC lähen koolis.");
        Assert.Equal("koolis", Assert.Single(result.Suggestions).Before);
        Assert.Equal("Homme ma \uFFFC lähen kooli.", result.CorrectedText);
    }

    [Theory]
    [InlineData("Lähen \uFFFC kooli", "Lähen   kooli")]
    [InlineData("Lähen \n\uFFFC\n\uFFFC\n kooli", "Lähen       kooli")]
    [InlineData("Erika\uFFFCHea", "Erika\nHea")]
    [InlineData("Erika \n\uFFFC\nHea", "Erika \n\n\nHea")]
    [InlineData("Üks \n kaks", "Üks \n kaks")]
    public void Hiding_images_keeps_positions(string text, string expected)
    {
        Assert.Equal(expected, EmbeddedObjects.Hide(text));
        Assert.Equal(text.Length, expected.Length);
    }

    [Theory]
    [InlineData("Erika\uFFFC\uFFFCHea", "Erika\nHea")]
    [InlineData("Tore \uFFFC päev", "Tore  päev")]
    [InlineData("Lähen \n\uFFFC\n kooli", "Lähen  kooli")]
    [InlineData("\uFFFCTere\uFFFC", "Tere")]
    public void Copied_text_has_no_images(string text, string expected) =>
        Assert.Equal(expected, EmbeddedObjects.Remove(text));

    [Fact]
    public async Task Positions_after_an_emoji_are_understood()
    {
        using var server = new LoopbackServer(
            200,
            Response(Sentence("Tore 😀 päev", "Tore 😀 päev.", Change("", ".", 11, 11, 11, 12)))
        );
        var suggestion = Assert.Single((await Correct(server, "Tore 😀 päev")).Suggestions);
        Assert.Equal(("päev", "päev."), (suggestion.Before, suggestion.After));
    }

    [Fact]
    public async Task Text_added_or_removed_at_the_start_shows_the_next_word()
    {
        using var server = new LoopbackServer(
            200,
            Response(
                Sentence("on hea.", "See on hea.", Change("", "See", 0, 0, 0, 3)),
                Sentence("no tere.", "tere.", Change("no", "", 0, 2, 0, 0))
            )
        );
        var suggestions = (await Correct(server, "on hea. no tere.")).Suggestions;
        Assert.Equal(
            [("on", "See on"), ("no tere.", "tere.")],
            suggestions.Select(suggestion => (suggestion.Before, suggestion.After))
        );
    }

    [Fact]
    public async Task Only_the_listed_changes_are_applied()
    {
        const string First = "Esimene\r\nlause  on siin.";
        const string Second = "„Teine“ lause (laus)";
        using var server = new LoopbackServer(
            200,
            Response(
                Sentence(First, "Esimene lause on siin."),
                Sentence(Second, "Teine lause (lause).", Change("laus", "lause", 15, 19, 13, 18), Change("", ".", 20, 20, 19, 20))
            )
        );
        var result = await Correct(server, $"  {First}\r\n\r\n{Second}\r\n");
        Assert.Equal("  Esimene\r\nlause  on siin.\r\n\r\n„Teine“ lause (lause).\r\n", result.CorrectedText);
    }

    [Fact]
    public async Task Neighbouring_changes_of_one_place_are_one_suggestion()
    {
        using var server = new LoopbackServer(
            200,
            Response(Sentence("Aitähh", "Aitäh!", Change("Aitähh", "Aitäh", 0, 6, 0, 5), Change("", "!", 6, 6, 5, 6)))
        );
        var result = await Correct(server, "Aitähh");
        Assert.Equal([new Suggestion("Aitähh", "Aitäh!", "lühike\nlühike", Word: "Aitähh")], WithoutContext(result));
        Assert.Equal("Aitäh!", result.CorrectedText);
    }

    [Fact]
    public async Task Changes_that_look_the_same_are_left_out()
    {
        using var server = new LoopbackServer(
            200,
            Response(Sentence("10\u00A0000 so\u0303na", "10 000 sõna", Change("10\u00A0000", "10 000", 0, 6, 0, 6), Change("so\u0303na", "sõna", 7, 12, 7, 11)))
        );
        var result = await Correct(server, "10\u00A0000 so\u0303na");
        Assert.Empty(result.Suggestions);
        Assert.Equal("10\u00A0000 so\u0303na", result.CorrectedText);
    }

    [Theory]
    [InlineData("ostan leiba nüüd siin", "ostan siin", "leiba nüüd", "", 6, 16, 6, 6, "ostan siin")]
    [InlineData("tere vana.", "tere.", "vana", "", 5, 9, 4, 4, "tere.")]
    [InlineData("Ta hea.", "Ta on hea.", "", "on", 3, 3, 3, 5, "Ta on hea.")]
    [InlineData("kas a\\b", "kas a või b", "\\", "või", 5, 6, 6, 9, "kas a või b")]
    public async Task Spaces_around_added_and_removed_words_stay_right(
        string original,
        string corrected,
        string before,
        string after,
        int start,
        int end,
        int newStart,
        int newEnd,
        string expected
    )
    {
        using var server = new LoopbackServer(
            200,
            Response(Sentence(original, corrected, Change(before, after, start, end, newStart, newEnd)))
        );
        Assert.Equal(expected, (await Correct(server, original)).CorrectedText);
    }

    [Fact]
    public async Task A_sentence_its_changes_do_not_explain_is_shown_whole()
    {
        using var server = new LoopbackServer(
            200,
            Response(Sentence("This is it.", "See lause on see.", Change("This", "See", 0, 4, 0, 3)))
        );
        var result = await Correct(server, "This is it.");
        Assert.Equal("This is it.", Assert.Single(result.Suggestions).Before);
        Assert.Equal("See lause on see.", result.CorrectedText);
    }

    [Fact]
    public async Task Out_of_order_positions_do_not_crash()
    {
        using var server = new LoopbackServer(
            200,
            Response(Sentence("a b", "b a", Change("a", "a", 0, 1, 2, 3), Change("b", "b", 2, 3, 0, 1)))
        );
        Assert.Equal("b a", (await Correct(server, "a b")).CorrectedText);
    }

    [Fact]
    public async Task Merged_lines_are_corrected_one_by_one()
    {
        const string List = "Osta:\r\n- leib\r\n- kaks õun\r\nNimi\t25";
        using var server = new LoopbackServer(
            200,
            request =>
                JsonDocument.Parse(request).RootElement.GetProperty("text").GetString() switch
                {
                    List => Response(
                        Sentence(List, "Osta: leib, kaks õuna.", Change("\r\n- leib\r\n-", "leib,", 5, 16, 6, 11))
                    ),
                    "leib" => Response(Sentence("leib", "Leib.", Change("leib", "Leib", 0, 4, 0, 4), Change("", ".", 4, 4, 4, 5))),
                    "kaks õun" => Response(Sentence("kaks õun", "kaks õuna", Change("õun", "õuna", 5, 8, 5, 9))),
                    var other => Response(Sentence(other!, other!)),
                }
        );
        var result = await Correct(server, List);
        Assert.Equal("Osta:\r\n- leib\r\n- kaks õuna\r\nNimi\t25", result.CorrectedText);
        Assert.Equal([new Suggestion("õun", "õuna", "lühike", Word: "õun")], WithoutContext(result));
        Assert.Equal(5, server.Requests.Count); // The whole text, "Osta:", two items and "Nimi", but not "25".
    }

    [Fact]
    public async Task Too_many_merged_lines_are_refused()
    {
        var list = string.Join("\n", Enumerable.Repeat("rida", TartuNlpCorrector.MaximumFragments + 1));
        using var server = new LoopbackServer(200, Response(Sentence(list, "rida", Change(list, "rida", 0, list.Length, 0, 4))));
        var error = await Assert.ThrowsAsync<ServiceException>(() => Correct(server, list));
        Assert.Equal(ServiceFailure.TooManyLines, error.Failure);
        Assert.Single(server.Requests);
    }

    [Theory]
    [InlineData("Hoopis muu tekst.")]
    [InlineData("Tere. Puuduv lause.")]
    public async Task Unmatched_answer_gives_no_corrected_text(string text)
    {
        using var server = new LoopbackServer(200, Response(Sentence("Tere.", "Tere!")));
        Assert.Null((await Correct(server, text)).CorrectedText);
    }

    [Fact]
    public async Task Wrong_positions_show_the_whole_sentence()
    {
        using var server = new LoopbackServer(
            200,
            Response(Sentence("Tere", "Tere.", Change("", ".", 900, 900, -4, 2)))
        );
        var result = await Correct(server, "Tere");
        Assert.Equal(("Tere", "Tere."), (Assert.Single(result.Suggestions).Before, result.Suggestions[0].After));
        Assert.Equal("Tere.", result.CorrectedText);
    }

    [Theory]
    [InlineData(200, "{}", ServiceFailure.InvalidResponse)]
    [InlineData(200, "null", ServiceFailure.InvalidResponse)]
    [InlineData(200, "{\"corrections\":null}", ServiceFailure.InvalidResponse)]
    [InlineData(200, "{\"corrections\":[null]}", ServiceFailure.InvalidResponse)]
    [InlineData(
        200,
        "{\"corrections\":[{\"original\":null,\"corrected\":\"a\",\"changes\":[]}]}",
        ServiceFailure.InvalidResponse
    )]
    [InlineData(413, "", ServiceFailure.SentenceTooLong)]
    [InlineData(422, "", ServiceFailure.OtherHttpError)]
    [InlineData(429, "", ServiceFailure.RateLimited)]
    [InlineData(502, "", ServiceFailure.ServerError)]
    public async Task Bad_responses_map_to_failures(int status, string body, ServiceFailure expected)
    {
        using var server = new LoopbackServer(status, body);
        var error = await Assert.ThrowsAsync<ServiceException>(() => Correct(server, "Tere"));
        Assert.Equal(expected, error.Failure);
    }

    [Fact]
    public async Task Redirects_are_not_followed()
    {
        using var target = new LoopbackServer(200, Response());
        using var server = new LoopbackServer(307, "", $"Location: {target.Url}/v2\r\n");
        var error = await Assert.ThrowsAsync<ServiceException>(() => Correct(server, "Tere"));
        Assert.Equal(ServiceFailure.OtherHttpError, error.Failure);
        Assert.Empty(target.Requests);
    }

    [Fact]
    public async Task Oversized_response_is_invalid()
    {
        using var server = new LoopbackServer(200, new string(' ', 4_300_000) + Response());
        var error = await Assert.ThrowsAsync<ServiceException>(() => Correct(server, "Tere"));
        Assert.Equal(ServiceFailure.InvalidResponse, error.Failure);
    }

    [Fact]
    public async Task Silent_server_times_out_and_cancellation_stays_cancellation()
    {
        using var server = new LoopbackServer(status: null, "");
        using var corrector = new TartuNlpCorrector(server.Url, TimeSpan.FromMilliseconds(200));
        var error = await Assert.ThrowsAsync<ServiceException>(
            () => corrector.CorrectAsync("Tere", CancellationToken.None)
        );
        Assert.Equal(ServiceFailure.Timeout, error.Failure);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => corrector.CorrectAsync("Tere", new CancellationToken(canceled: true))
        );
    }

    [Fact]
    public async Task Stopped_service_is_unavailable()
    {
        var server = new LoopbackServer(200, "");
        var url = server.Url;
        server.Dispose();
        using var corrector = new TartuNlpCorrector(url, TimeSpan.FromSeconds(10));
        var error = await Assert.ThrowsAsync<ServiceException>(
            () => corrector.CorrectAsync("Tere", CancellationToken.None)
        );
        Assert.Equal(ServiceFailure.Unavailable, error.Failure);
    }

    [Theory]
    [InlineData("spelling", SuggestionKind.Spelling)]
    [InlineData("capitalization", SuggestionKind.Spelling)]
    [InlineData("missing_punctuation", SuggestionKind.Punctuation)]
    [InlineData("case_error", SuggestionKind.Grammar)]
    [InlineData("case_error+spelling", SuggestionKind.Grammar)]
    [InlineData("word_choice", SuggestionKind.Wording)]
    [InlineData("tundmatu", SuggestionKind.Wording)]
    public async Task Error_types_are_grouped(string type, SuggestionKind kind)
    {
        using var server = new LoopbackServer(200, Response(Sentence("Tere maa", "Tere ma", Change("maa", "ma", 5, 8, 5, 7, type))));
        Assert.Equal(kind, Assert.Single((await Correct(server, "Tere maa")).Suggestions).Kind);
    }

    [Fact]
    public async Task Only_accepted_suggestions_are_applied_word_by_word()
    {
        const string Text = "Ma arvann et se on hea.";
        using var server = new LoopbackServer(
            200,
            Response(
                Sentence(
                    Text,
                    "Ma arvan, et see on hea.",
                    Change("arvann", "arvan", 3, 9, 3, 8, "spelling"),
                    Change("", ",", 9, 9, 8, 9, "missing_punctuation"),
                    Change("se", "see", 13, 15, 13, 16, "spelling")
                )
            )
        );
        var result = await Correct(server, Text);
        Assert.Equal(2, result.Suggestions.Count); // The comma belongs to the word before it.
        Assert.True(result.Suggestions[0].IsSingleWord);
        Assert.Equal("Ma arvan, et se on hea.", result.CorrectedWith([0]));
        Assert.Equal("Ma arvann et see on hea.", result.CorrectedWith([1]));
        Assert.Equal(Text, result.CorrectedWith([]));
        Assert.Equal([new TextChange(3, 6, "arvan,"), new TextChange(13, 2, "see")], result.ChangesFor([0, 1]));
        Assert.Equal([new TextChange(13, 2, "see")], result.ChangesFor([1]));
        Assert.Empty(result.ChangesFor([])!);
    }

    private static IEnumerable<Suggestion> WithoutContext(CorrectionResult result) =>
        result.Suggestions.Select(suggestion => suggestion with { Context = null, Place = null });

    private static async Task<CorrectionResult> Correct(LoopbackServer server, string text)
    {
        using var corrector = new TartuNlpCorrector(server.Url, TimeSpan.FromSeconds(5));
        return await corrector.CorrectAsync(text, CancellationToken.None);
    }

    private static string Response(params object[] sentences) =>
        JsonSerializer.Serialize(new { corrections = sentences });

    private static object Sentence(string original, string corrected, params object[] changes) =>
        new
        {
            original,
            corrected,
            changes,
        };

    private static object Change(
        string original,
        string corrected,
        int start,
        int end,
        int newStart,
        int newEnd,
        string type = "other"
    ) =>
        new
        {
            original_text = original,
            corrected_text = corrected,
            char_start_original = start,
            char_end_original = end,
            char_start_corrected = newStart,
            char_end_corrected = newEnd,
            error_type = type,
            explanation = new { @short = "lühike", @long = "pikk" },
        };
}
