# Automaatkorrektor Windowsile

Arendusversioon. Kontrollib Notepadis, Firefoxis või Chrome'is valitud teksti keelt
ja soovitab eestikeelsele tekstile parandusi.

## Kasutamine

Vajalik on Windows 10 või 11, [.NET 10 SDK](https://dotnet.microsoft.com/download)
ja eraldi töötav [Eesti keele tuvastaja](https://github.com/RenePruul/eesti-keele-tuvastaja).

```powershell
dotnet run --project apps/windows/App
```

1. Vali tekst Notepadis või mõnel Firefoxi või Chrome'i tekstiväljal, näiteks Gmaili kirjas.
2. Vajuta **Ctrl + Shift + F9** või klõpsa kella kõrval Automaatkorrektori ikoonil.
3. Eestikeelse teksti puhul vajuta soovi korral **Soovita parandusi**.

Parandusi pakub Tartu Ülikooli avalik [TartuNLP korrektor](https://api.tartunlp.ai/grammar/docs).
Valitud tekst saadetakse sinna interneti kaudu ainult pärast sinu luba ja nupule vajutamist.
Rakendus sinu teksti ise ei muuda: parandatud teksti saab kopeerida.

Vaikimisi kasutatakse kohalikku keeletuvastuse teenust aadressil `http://127.0.0.1:8000`. Teenust
saab muuta valiku **Seaded → Näita täpsemaid seadeid** all. Teise arvutisse saadetakse
teksti ainult HTTPS-iga ja pärast sinu luba.

Google Docsis tuleb kontroll enne lubada: **Seaded → Luba kontroll Google Docsis**.
Docs ei näita valitud teksti teistele rakendustele, seetõttu kopeeritakse see lõikelauale
ja taastatakse lõikelaua varasem sisu. Tekst võib jääda Windowsi lõikelaua ajalukku.

Paroolivälju, muudetavuseta teksti ega administraatorina käivitatud rakendusi ei loeta.
Esimene kontroll pärast brauseri käivitamist võib võtta paar sekundit.

## Arendamine

```powershell
dotnet test apps/windows/Automaatkorrektor.slnx
```

- `Core` – reeglid, seaded ja keeleteenuse klient, ilma Windowsi liideseta;
- `App` – tegumiriba aken, seaded, kiirklahv ja teksti lugemine;
- `Tests` – `Core`-i testid.
