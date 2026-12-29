# Automaatkorrektor Windowsile

## Kasutamine

Vajalik on Windows 10 või 11, [.NET 10 SDK](https://dotnet.microsoft.com/download)
ja internetiühendus.

```powershell
dotnet run --project apps/windows/App
```

1. Klõpsa Notepadis või mõnel Firefoxi või Chrome'i tekstiväljal, näiteks Gmaili kirjas.
   Kui soovid parandada ainult osa tekstist, vali see. Google Docsis tuleb tekst alati valida.
2. Vajuta **Ctrl + Shift + F9** või klõpsa kella kõrval Automaatkorrektori ikoonil.
3. Vaata soovitused üle. Ebasobiva soovituse jäta vahele; õigesti kirjutatud nime või
   erisõna saad lisada isiklikku sõnastikku.
4. Vajuta soovituse juures **Paranda** või paranda kõik korraga nupuga **Paranda kõik** või
   sama kiirklahviga. **Esc** sulgeb soovitused.
5. Kui tulemus ei sobi, vajuta lõpus **Võta tagasi**: see võtab tagasi kõik tehtud parandused. Kui oled teksti vahepeal muutnud, kasuta
   rakenduses **Ctrl + Z**.

Seadetes saab valida, et Automaatkorrektor käivitub koos Windowsiga.

Parandusi pakub Tartu Ülikooli avalik [TartuNLP korrektor](https://api.tartunlp.ai/grammar/docs).
Valitud tekst või, kui midagi pole valitud, kogu välja tekst saadetakse sinna interneti kaudu ainult siis, kui oled
selleks loa andnud ja vajutad kiirklahvi või nuppu. Esimesel korral küsib rakendus luba ise.
Enne saatmist kontrollib rakendus sinu arvutis, kas tekst on eesti keeles. Muus keeles tekst
saadetakse ainult siis, kui vajutad **Paranda ikkagi**.
Rakendus muudab sinu teksti ainult siis, kui vajutad **Paranda**, **Paranda kõik** või
soovituste nägemise ajal kiirklahvi. Parandatud teksti saab ka kopeerida.

## Arendamine

```powershell
dotnet test apps/windows/Automaatkorrektor.slnx
```

- `Core` – reeglid, seaded, keeletuvastus ja korrektori klient, ilma Windowsi liideseta;
- `App` – tegumiriba aken, seaded, kiirklahv ja teksti lugemine;
- `Tests` – `Core`-i testid.

Keeletuvastus kasutab [py3langid 0.4.0](https://pypi.org/project/py3langid/0.4.0/) mudelit
(BSD-3-litsents) ja annab samad vastused nagu
[eesti-keele-tuvastaja](https://github.com/RenePruul/eesti-keele-tuvastaja). Fail
`Core/Model/language-model.br` on tehtud skriptidega `tools/convert_language_model.py` ja
`tools/compress_language_model.cs`.
