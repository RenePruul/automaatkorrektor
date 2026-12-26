# Automaatkorrektor Windowsile

Arendusversioon. Soovitab parandusi eestikeelsele tekstile, mille oled valinud Notepadis,
Firefoxis või Chrome'is.

## Kasutamine

Vajalik on Windows 10 või 11, [.NET 10 SDK](https://dotnet.microsoft.com/download)
ja internetiühendus. Soovitatav on ka eraldi töötav
[Eesti keele tuvastaja](https://github.com/RenePruul/eesti-keele-tuvastaja): see hoiab ära võõrkeelse
teksti saatmise korrektorile. Ilma selleta saadetakse iga valitud tekst.

```powershell
dotnet run --project apps/windows/App
```

1. Vali tekst Notepadis või mõnel Firefoxi või Chrome'i tekstiväljal, näiteks Gmaili kirjas.
2. Vajuta **Ctrl + Shift + F9** või klõpsa kella kõrval Automaatkorrektori ikoonil.
3. Vaata soovitused üle. Ebasobiva soovituse jäta vahele; õigesti kirjutatud nime või
   erisõna saad lisada isiklikku sõnastikku.
4. Vajuta **Paranda tekstis**. Tagasi saab võtta rakenduses **Ctrl + Z**.

Soovitused on rühmitatud: õigekiri, kirjavahemärgid, grammatika ja sõnastus. Enne teksti
muutmist kontrollitakse, et valitud tekst on sama, mida kontrolliti. Notepadis asendatakse
valik korraga, brauseris ainult muutunud sõnad, nii et ülejäänud teksti vormindus jääb alles.
Brauseris ja Google Docsis pannakse parandus teksti lõikelaua kaudu: lõikelaua sisu
taastatakse ja parandust ei jäeta Windowsi lõikelaua ajalukku. Isiklikku sõnastikku saab
muuta valiku **Seaded** all; see on ainult sinu arvutis.

Parandusi pakub Tartu Ülikooli avalik [TartuNLP korrektor](https://api.tartunlp.ai/grammar/docs).
Valitud tekst saadetakse sinna interneti kaudu ainult siis, kui oled
selleks loa andnud ja vajutad kiirklahvi või nuppu. Esimesel korral küsib rakendus luba ise.
Rakendus muudab sinu teksti ainult siis, kui vajutad **Paranda tekstis**. Parandatud teksti saab ka kopeerida.

Vaikimisi kasutatakse kohalikku keeletuvastuse teenust aadressil `http://127.0.0.1:8000`. Teenust
saab muuta valiku **Seaded → Näita täpsemaid seadeid** all. Teise arvutisse saadetakse
teksti ainult HTTPS-iga ja pärast sinu luba.

Google Docsis tuleb kasutamine enne lubada: **Seaded → Luba kasutamine Google Docsis**.
Docs ei näita valitud teksti teistele rakendustele, seetõttu kopeeritakse see lõikelauale
ja taastatakse lõikelaua varasem sisu. Tekst võib jääda Windowsi lõikelaua ajalukku.

Paroolivälju, muudetavuseta teksti ega administraatorina käivitatud rakendusi ei loeta.
Esimene kord pärast brauseri käivitamist võib võtta paar sekundit.

## Arendamine

```powershell
dotnet test apps/windows/Automaatkorrektor.slnx
```

- `Core` – reeglid, seaded ja teenuste kliendid, ilma Windowsi liideseta;
- `App` – tegumiriba aken, seaded, kiirklahv ja teksti lugemine;
- `Tests` – `Core`-i testid.
