namespace Automaatkorrektor.Core;

public enum Tone
{
    Progress,
    Success,
    Caution,
    Failure,
}

public sealed record Presentation(string Title, string Detail, Tone Tone)
{
    /// <param name="shown">How many suggestions are still shown, when it differs from the result.</param>
    public static Presentation For(CheckState state, int? shown = null) =>
        (state, shown) switch
        {
            (CheckState.Checking, _) => new("Loen teksti", "Teksti loetakse ja kontrollitakse…", Tone.Progress),
            (CheckState.OtherLanguage, _) => new(
                "Tekst ei ole eesti keeles",
                "Korrektor parandab eestikeelset teksti ja võib muu keele eesti keelde tõlkida.",
                Tone.Caution
            ),
            (CheckState.Blocked { Problem: var problem }, _) => ForProblem(problem),
            (CheckState.CorrectionConsentRequired, _) => new(
                "Korrektor vajab luba",
                "Valitud tekst saadetakse Tartu Ülikooli teenusele api.tartunlp.ai. Kui midagi pole valitud, saadetakse kogu välja tekst.",
                Tone.Caution
            ),
            (CheckState.Correcting, _) => new("Otsin parandusi", "Pikema teksti puhul võtab see kauem aega…", Tone.Progress),
            (CheckState.Applying { Rest: { Suggestions.Count: var left } }, _) => ForSuggestions(left),
            (CheckState.Applying, _) => new("Parandan teksti", "Parandused lisatakse teksti…", Tone.Progress),
            (CheckState.Applied { CanUndo: true }, _) => new(
                "Tekst on parandatud",
                "Kui tulemus ei sobi, võta parandused tagasi.",
                Tone.Success
            ),
            (CheckState.Undoing, _) => new("Võtan tagasi", "Endine tekst taastatakse…", Tone.Progress),
            (CheckState.Undone, _) => new("Parandused on tagasi võetud", "Endine tekst on taastatud.", Tone.Success),
            (CheckState.Applied, _) => new(
                "Tekst on parandatud",
                "Tagasi võtmiseks vajuta rakenduses Ctrl + Z.",
                Tone.Success
            ),
            (CheckState.Corrected { AlreadyApplied: > 0 }, 0) => new(
                "Kõik soovitused on läbi vaadatud",
                "Tehtud parandused on tekstis.",
                Tone.Success
            ),
            (CheckState.Corrected { Result.Suggestions.Count: > 0 }, 0) => new(
                "Kõik soovitused on läbi vaadatud",
                "Teksti ei muudetud.",
                Tone.Success
            ),
            (CheckState.Corrected { Result.Suggestions.Count: 0 }, _) => new(
                "Parandusi ei leitud",
                "Korrektoril ei ole sellele tekstile soovitusi.",
                Tone.Success
            ),
            (CheckState.Corrected { IsWholeField: true, Problem: SelectionProblem.TextChanged, Result.Suggestions.Count: var total }, var visible) =>
                ForSuggestions(visible ?? total) with
                {
                    Detail = "Tekst on muutunud. Kontrolli see uuesti.",
                },
            (CheckState.Corrected { Problem: { } problem, Result.Suggestions.Count: var total }, var visible) =>
                ForSuggestions(visible ?? total) with
                {
                    Detail = problem
                        is SelectionProblem.NoSelection
                            or SelectionProblem.ReselectionNeeded
                            or SelectionProblem.TextChanged
                        ? "Jätkamiseks vali sama tekst uuesti."
                        : ForProblem(problem).Detail,
                },
            (CheckState.Corrected { Result.Suggestions.Count: var total }, var visible) => ForSuggestions(visible ?? total),
            (CheckState.CorrectionFailed { Failure: var failure }, _) => ForCorrectionFailure(failure),
            _ => new(
                "Automaatkorrektor on valmis",
                """
                1. Klõpsa tekstiväljal või vali osa tekstist.
                2. Vajuta kiirklahvi või „Paranda tekst“.
                3. Paranda soovitused ükshaaval või kõik korraga.
                """,
                Tone.Success
            ),
        };

    private static Presentation ForSuggestions(int count) =>
        new(
            count == 1 ? "1 parandussoovitus" : $"{count} parandussoovitust",
            count == 1 ? "Korrektor võib eksida. Vaata see üle." : "Korrektor võib eksida. Vaata need üle.",
            Tone.Caution
        );

    private static Presentation ForProblem(SelectionProblem problem) =>
        problem switch
        {
            SelectionProblem.NoSelection => new("Teksti ei leitud", "Klõpsa tekstiväljal või vali tekst, mida soovid parandada.", Tone.Caution),
            SelectionProblem.ReselectionNeeded => new(
                "Vali tekst uuesti",
                "Brauser on nüüd valmis. Vali tekst uuesti. Kogu välja parandamiseks vajuta kohe kiirklahvi.",
                Tone.Caution
            ),
            SelectionProblem.TooLong => new(
                "Tekst on liiga pikk",
                "Korraga saab parandada kuni 10 000 märki. Vali lühem osa.",
                Tone.Caution
            ),
            SelectionProblem.GoogleDocsNotAllowed => new(
                "Google Docs on välja lülitatud",
                "Selle kasutamiseks luba seadetes tekst lõikelaua kaudu lugeda.",
                Tone.Caution
            ),
            SelectionProblem.ElevatedApplication => new(
                "Teksti ei saa lugeda",
                "Rakendus töötab administraatorina. Ava see tavaliste õigustega.",
                Tone.Caution
            ),
            SelectionProblem.PartlyChanged => new(
                "Osa parandusi jäi tegemata",
                "Kontrolli teksti. Tehtud parandused saab tagasi võtta, kui vajutad rakenduses Ctrl + Z.",
                Tone.Failure
            ),
            SelectionProblem.CannotReplace => new(
                "Parandusi ei saanud teksti panna",
                "Teksti ei muudetud. Kopeeri parandatud tekst ja kleebi see ise.",
                Tone.Failure
            ),
            SelectionProblem.CannotUndo => new(
                "Ei saanud tagasi võtta",
                "Tekst on pärast parandamist muutunud. Vajadusel vajuta rakenduses Ctrl + Z.",
                Tone.Caution
            ),
            SelectionProblem.PartlyUndone => new(
                "Kõike ei saanud tagasi võtta",
                "Kontrolli teksti. Vajadusel vajuta rakenduses Ctrl + Z.",
                Tone.Failure
            ),
            SelectionProblem.TextChanged => new(
                "Tekst on muutunud",
                "Tekst muutus pärast kontrolli. Parandusi ei tehtud. Proovi veel kord.",
                Tone.Caution
            ),
            SelectionProblem.FocusChanged => new(
                "Aken vahetus",
                "Aktiivne tekstiväli muutus lugemise ajal. Proovi uuesti.",
                Tone.Caution
            ),
            SelectionProblem.Unavailable => new(
                "Teksti ei saanud lugeda",
                "Rakendus ei vastanud. Proovi uuesti.",
                Tone.Failure
            ),
            SelectionProblem.PasswordField => new(
                "Paroolivälja ei loeta",
                "Turvalisuse huvides paroole ei loeta ega saadeta.",
                Tone.Caution
            ),
            SelectionProblem.UnsupportedApplication => new(
                "Selles rakenduses ei saa parandada",
                "Seda rakendust praegu ei toetata.",
                Tone.Failure
            ),
            _ => new(
                "Tekstivälja ei toetata",
                "Parandada saab ainult muudetavat teksti.",
                Tone.Caution
            ),
        };

    private static Presentation ForCorrectionFailure(ServiceFailure failure) =>
        failure switch
        {
            ServiceFailure.Unavailable => new(
                "Korrektor ei vasta",
                "Kontrolli internetiühendust ja proovi uuesti.",
                Tone.Failure
            ),
            ServiceFailure.Timeout => new(
                "Korrektor ei vasta",
                "Teenus ei vastanud õigeks ajaks. Proovi lühema tekstiga.",
                Tone.Failure
            ),
            ServiceFailure.InsecureConnection => new(
                "Ühendus pole turvaline",
                "Korrektori sertifikaati ei saanud kinnitada. Teksti ei saadetud.",
                Tone.Failure
            ),
            ServiceFailure.SentenceTooLong => new(
                "Lause on liiga pikk",
                "Vali lühem tekst või jaga pikk lause osadeks.",
                Tone.Caution
            ),
            ServiceFailure.TooManyLines => new(
                "Valikus on liiga palju ridu",
                "Pika loendi või tabeli puhul vali korraga vähem ridu.",
                Tone.Caution
            ),
            ServiceFailure.RateLimited => new(
                "Liiga palju päringuid",
                "Oota veidi ja proovi uuesti.",
                Tone.Caution
            ),
            _ => new("Parandusi ei saanud küsida", "Korrektori teenusega tekkis probleem.", Tone.Failure),
        };
}
