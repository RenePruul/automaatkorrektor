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
            CheckState.Checking => new("Kontrollin keelt", "Valitud teksti keel tuvastatakse…", Tone.Progress),
            CheckState.Verdict { Value: LanguageVerdict.Estonian } => new(
                "Eesti keel",
                "Valitud tekst on eesti keeles.",
                Tone.Success
            ),
            CheckState.Verdict { Value: LanguageVerdict.NotEstonian } => new(
                "Muu keel",
                "Valitud tekst ei ole eesti keeles.",
                Tone.Caution
            ),
            CheckState.Verdict => new(
                "Ebakindel",
                "Keele tuvastamiseks ei ole piisavalt kindlust.",
                Tone.Caution
            ),
            CheckState.Blocked { Problem: var problem } => ForProblem(problem),
            CheckState.ConsentRequired { Origin: var origin } => new(
                "Kaugteenus vajab luba",
                $"Valitud teksti saatmiseks teenusele {origin.Display} on vaja sinu nõusolekut.",
                Tone.Caution
            ),
            CheckState.Failed { Failure: var failure } => ForFailure(failure),
            CheckState.CorrectionConsentRequired => new(
                "Korrektor vajab luba",
                "Parandussoovituste saamiseks saadetakse valitud tekst Tartu Ülikooli teenusele api.tartunlp.ai.",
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
            _ => new("Programm on tööks valmis", "Vali Notepadis, Firefoxis või Chrome'is tekst ja käivita kontroll.", Tone.Success),
        };

    private static Presentation ForProblem(SelectionProblem problem) =>
        problem switch
        {
            SelectionProblem.NoSelection => new("Teksti pole valitud", "Vali kontrollimiseks tekst.", Tone.Caution),
            SelectionProblem.ReselectionNeeded => new(
                "Vali tekst uuesti",
                "Brauser on nüüd valmis. Vali tekst uuesti ja käivita kontroll.",
                Tone.Caution
            ),
            SelectionProblem.TooLong => new(
                "Valik on liiga pikk",
                "Korraga saab kontrollida kuni 10 000 märki.",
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
                "Aktiivne tekstiväli muutus kontrolli ajal. Proovi uuesti.",
                Tone.Caution
            ),
            SelectionProblem.Unavailable => new(
                "Teksti ei saanud lugeda",
                "Rakendus ei vastanud. Proovi uuesti.",
                Tone.Failure
            ),
            _ => new(
                "Tekstivälja ei toetata",
                "Praegu saab kontrollida muudetavat teksti Notepadis, Firefoxis ja Chrome'is.",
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
            DetectionFailure.RateLimited => ForFailure(failure),
            _ => new("Parandusi ei saanud küsida", "Korrektori teenusega tekkis probleem.", Tone.Failure),
        };

    private static Presentation ForFailure(DetectionFailure failure) =>
        failure switch
        {
            DetectionFailure.Unavailable => new(
                "Keeleteenus ei vasta",
                "Kontrolli, kas keeleteenus töötab, ja proovi uuesti.",
                Tone.Failure
            ),
            DetectionFailure.Timeout => new(
                "Keeleteenus ei vasta",
                "Teenus ei vastanud õigeks ajaks. Proovi uuesti.",
                Tone.Failure
            ),
            DetectionFailure.InsecureConnection => new(
                "Ühendus pole turvaline",
                "Keeleteenuse sertifikaati ei saanud kinnitada. Teksti ei saadetud.",
                Tone.Failure
            ),
            DetectionFailure.RateLimited => new(
                "Liiga palju päringuid",
                "Oota veidi ja proovi uuesti.",
                Tone.Caution
            ),
            _ => new("Kontroll ebaõnnestus", "Keeletuvastuse teenusega tekkis probleem.", Tone.Failure),
        };
}
