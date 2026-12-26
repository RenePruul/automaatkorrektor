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
    public static Presentation For(CheckState state) =>
        state switch
        {
            CheckState.Checking => new("Loen teksti", "Valitud tekst loetakse ja kontrollitakse…", Tone.Progress),
            CheckState.OtherLanguage => new(
                "Tekst ei ole eesti keeles",
                "Korrektor parandab eestikeelset teksti ja võib muu keele eesti keelde tõlkida.",
                Tone.Caution
            ),
            CheckState.Blocked { Problem: var problem } => ForProblem(problem),
            CheckState.ConsentRequired { Origin: var origin } => new(
                "Kaugteenus vajab luba",
                $"Valitud teksti saatmiseks teenusele {origin.Display} on vaja sinu nõusolekut.",
                Tone.Caution
            ),
            CheckState.CorrectionConsentRequired => new(
                "Korrektor vajab luba",
                "Paranduste saamiseks saadetakse valitud tekst Tartu Ülikooli teenusele api.tartunlp.ai.",
                Tone.Caution
            ),
            CheckState.Correcting => new("Otsin parandusi", "Pikema teksti puhul võtab see kauem aega…", Tone.Progress),
            CheckState.Corrected { Result.Suggestions.Count: 0 } => new(
                "Parandusi ei leitud",
                "Korrektoril ei ole sellele tekstile soovitusi.",
                Tone.Success
            ),
            CheckState.Corrected { Result.Suggestions.Count: var count } => new(
                count == 1 ? "1 parandussoovitus" : $"{count} parandussoovitust",
                "Korrektor võib eksida. Vaata soovitused enne kasutamist üle.",
                Tone.Caution
            ),
            CheckState.CorrectionFailed { Failure: var failure } => ForCorrectionFailure(failure),
            _ => new(
                "Automaatkorrektor on valmis",
                """
                1. Vali tekst, mida soovid parandada.
                2. Vajuta kiirklahvi või „Paranda valitud tekst“.
                3. Vaata soovitused üle ja kopeeri parandatud tekst.
                """,
                Tone.Success
            ),
        };

    private static Presentation ForProblem(SelectionProblem problem) =>
        problem switch
        {
            SelectionProblem.NoSelection => new("Teksti pole valitud", "Vali tekst, mida soovid parandada.", Tone.Caution),
            SelectionProblem.ReselectionNeeded => new(
                "Vali tekst uuesti",
                "Brauser on nüüd valmis. Vali tekst uuesti ja proovi veel kord.",
                Tone.Caution
            ),
            SelectionProblem.TooLong => new(
                "Valik on liiga pikk",
                "Korraga saab parandada kuni 10 000 märki.",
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

    private static Presentation ForCorrectionFailure(DetectionFailure failure) =>
        failure switch
        {
            DetectionFailure.Unavailable => new(
                "Korrektor ei vasta",
                "Kontrolli internetiühendust ja proovi uuesti.",
                Tone.Failure
            ),
            DetectionFailure.Timeout => new(
                "Korrektor ei vasta",
                "Teenus ei vastanud õigeks ajaks. Proovi lühema tekstiga.",
                Tone.Failure
            ),
            DetectionFailure.InsecureConnection => new(
                "Ühendus pole turvaline",
                "Korrektori sertifikaati ei saanud kinnitada. Teksti ei saadetud.",
                Tone.Failure
            ),
            DetectionFailure.SentenceTooLong => new(
                "Lause on liiga pikk",
                "Vali lühem tekst või jaga pikk lause osadeks.",
                Tone.Caution
            ),
            DetectionFailure.TooManyLines => new(
                "Valikus on liiga palju ridu",
                "Pika loendi või tabeli puhul vali korraga vähem ridu.",
                Tone.Caution
            ),
            DetectionFailure.RateLimited => new(
                "Liiga palju päringuid",
                "Oota veidi ja proovi uuesti.",
                Tone.Caution
            ),
            _ => new("Parandusi ei saanud küsida", "Korrektori teenusega tekkis probleem.", Tone.Failure),
        };
}
