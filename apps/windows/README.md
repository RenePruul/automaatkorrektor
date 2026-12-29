# Automaatkorrektor Windowsile

## Kasutamine

Vajalik on Windows 10 või 11, [.NET 10 SDK](https://dotnet.microsoft.com/download)
ja internetiühendus.

```powershell
dotnet run --project apps/windows/App
```

1. Vali tekst Notepadis või mõnel Firefoxi või Chrome'i tekstiväljal, näiteks Gmaili kirjas.
2. Vajuta **Ctrl + Shift + F9** või klõpsa kella kõrval Automaatkorrektori ikoonil.
3. Vaata soovitused üle. Ebasobiva soovituse jäta vahele; õigesti kirjutatud nime või
   erisõna saad lisada isiklikku sõnastikku.
4. Vajuta **Paranda tekstis**. Tagasi saab võtta rakenduses **Ctrl + Z**.


Parandusi pakub Tartu Ülikooli avalik [TartuNLP korrektor](https://api.tartunlp.ai/grammar/docs).
Valitud tekst saadetakse sinna interneti kaudu ainult siis, kui oled
selleks loa andnud ja vajutad kiirklahvi või nuppu. Esimesel korral küsib rakendus luba ise.
Rakendus muudab sinu teksti ainult siis, kui vajutad **Paranda tekstis**. Parandatud teksti saab ka kopeerida.

## Arendamine

```powershell
dotnet test apps/windows/Automaatkorrektor.slnx
```

- `Core` – reeglid, seaded ja teenuste kliendid, ilma Windowsi liideseta;
- `App` – tegumiriba aken, seaded, kiirklahv ja teksti lugemine;
- `Tests` – `Core`-i testid.
